"""Bounded MTA1 streaming. Only the inference thread touches VAD/ASR/MT.

Native inference remains inside the killable model process. Audio is never saved.
"""

from array import array
from collections import deque
from dataclasses import dataclass
import math
import re
import struct
import sys
import threading
import time
from typing import Protocol
import uuid

from .asr import AudioChunk
from .errors import Cancelled, WorkerError, check_cancel, failure
from .job import validate_request
from .glossary import translate, validate_entries
from .mt import split_sentences, usable_live_translation

HEADER = struct.Struct("<4sHHQIIqIHHII")
RATE = 16000
MAX_BACKLOG = 8 * RATE
VAD_CONTEXT = RATE * 3 // 2
LEAD_IN = RATE * 6 // 10
PARTIAL_WINDOW = 8 * RATE
# What Whisper typically invents for a breath, a door or music. Only dropped when hardly any voice was heard.
NOISE_TEXT = {"you", "thank you", "thanks for watching", "thank you for watching", "谢谢观看", "謝謝觀看", "谢谢大家",
              "ご視聴ありがとうございました", "시청해주셔서 감사합니다", "시청해 주셔서 감사합니다"}


def validate_start(request):
    validate_entries(request.get("glossary"))
    live_id = request.get("liveId")
    if not isinstance(live_id, str) or not live_id.strip():
        raise WorkerError("InvalidRequest", "Thiếu liveId.")
    validate_request(dict(jobId=live_id, path="live", vad=True,
                          sourceLanguage=request.get("sourceLanguage"),
                          targetLanguage=request.get("targetLanguage")))
    pipe = request.get("audioPipe")
    if (not isinstance(pipe, dict) or not isinstance(pipe.get("name"), str)
            or not re.fullmatch(r"[A-Za-z0-9_.-]{1,180}", pipe["name"])
            or not isinstance(pipe.get("token"), str)
            or not re.fullmatch(r"[a-fA-F0-9]{64}", pipe["token"])):
        raise WorkerError("InvalidRequest", "Pipe audio hoặc token không hợp lệ.")


@dataclass
class AudioBlock:
    sequence: int
    start_us: int
    frames: int
    pcm: bytes
    gap: bool = False

    @property
    def end_us(self):
        return self.start_us + round(self.frames * 1_000_000 / RATE)


class MtaReader:
    def __init__(self, stream):
        self.stream, self.expected = stream, 0

    def _exact(self, size, clean_eof=False):
        data = bytearray()
        while len(data) < size:
            part = self.stream.read(size - len(data))
            if not part:
                if not data and clean_eof:
                    return None
                raise WorkerError("AudioProtocol", "Pipe đóng giữa block MTA1.")
            data.extend(part)
        return bytes(data)

    def read(self):
        raw = self._exact(HEADER.size, clean_eof=True)
        if raw is None:
            return None
        magic, version, size, seq, source, generation, start, rate, channels, fmt, frames, count = HEADER.unpack(raw)
        if (magic != b"MTA1" or version != 1 or size != 48 or source != 1 or generation != 1
                or start < 0 or rate != RATE or channels != 1 or fmt != 1
                or not 0 < count <= 32000 or count != frames * 2):
            raise WorkerError("AudioProtocol", "Header hoặc kích thước audio MTA1 không hợp lệ.")
        pcm = self._exact(count)
        gap = seq != self.expected
        self.expected = seq + 1
        return AudioBlock(seq, start, frames, pcm, gap)


class VadGate(Protocol):
    def is_speech(self, pcm: bytes) -> bool: ...


def pcm_samples(pcm):
    import numpy as np
    return np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768


class EnergyGate:
    def is_speech(self, pcm):
        values = array("h")
        values.frombytes(pcm)
        if sys.byteorder != "little":
            values.byteswap()
        return bool(values) and math.sqrt(sum(v * v for v in values) / len(values)) >= 300


class SileroGate:
    """Installed Silero assets only; unavailable runtime falls back to RMS.

    Silero is recurrent: judged alone, a 100 ms slice loses quiet word openings and lets music through. Each slice is
    therefore judged at the end of the last 1.5 s of audio.
    """
    def __init__(self):
        self.fallback = EnergyGate()
        self.recent = b""
        self.detect = self.options = None
        try:
            from faster_whisper.vad import get_speech_timestamps, VadOptions
            self.detect = get_speech_timestamps
            self.options = VadOptions(min_speech_duration_ms=0, min_silence_duration_ms=100, speech_pad_ms=0)
        except Exception as exc:
            if failure(exc)[0] == "OutOfMemory":
                raise
            self.detect = None

    def reset(self):
        self.recent = b""

    def is_speech(self, pcm):
        if self.detect is not None:
            try:
                self.recent = (self.recent + pcm)[-VAD_CONTEXT * 2:]
                spans = self.detect(pcm_samples(self.recent), self.options, sampling_rate=RATE)
                return bool(spans) and spans[-1]["end"] > (len(self.recent) - len(pcm)) // 2
            except Exception as exc:
                # ONNX Runtime's missing-asset/backend exceptions need not
                # derive from OSError or RuntimeError. The optional gate can
                # fail over, but memory exhaustion must still fail the session.
                if failure(exc)[0] == "OutOfMemory":
                    raise
                self.detect = None
        return self.fallback.is_speech(pcm)


class LiveSession:
    def __init__(self, request, stream, asr, translator, emit, *, vad=None,
                 samples=pcm_samples, clock=time.monotonic, on_done=None):
        self.request, self.stream, self.asr, self.translator = request, stream, asr, translator
        self.glossary = validate_entries(request.get("glossary"))
        self.glossary_stats = {}
        self.emit, self.vad, self.samples, self.clock = emit, vad, samples, clock
        self.on_done = on_done
        self.cancel, self.done = threading.Event(), threading.Event()
        self.condition = threading.Condition()
        self.blocks = deque()
        self.queued = self.inflight = 0
        self.dropped = None
        self.eof, self.error = False, None
        self.reader_thread = self.inference_thread = None
        self.cue_count = 0
        self.language = request["sourceLanguage"]
        self.context = deque(maxlen=2)
        self.lead = bytearray()  # Audio just before speech; the gate opens slightly after the first syllable.
        self.translate_seconds = deque(maxlen=3)
        self.partial_cost = 0
        self.state, self.status_time, self.status_backlog = None, float("-inf"), 0
        self.expected_us = None
        self._reset()

    def _reset(self):
        self.audio = bytearray()
        self.cue_id = None
        self.revision, self.last_partial = 0, 0
        self.last_text = ""
        self.text_start = self.text_end = None
        self.partial_time = float("-inf")
        self.start_us = self.speech_end = self.silence_frames = self.voiced = 0
        self.words, self.previous_ends = [], []

    def start(self):
        self.reader_thread = threading.Thread(target=self._read, daemon=True)
        self.inference_thread = threading.Thread(target=self._run, daemon=True)
        self.reader_thread.start()
        self.inference_thread.start()

    @property
    def backlog_seconds(self):
        with self.condition:
            return (self.queued + self.inflight) / RATE

    def _enqueue(self, block):
        # No model calls or event writes on the pipe reader, including overload.
        with self.condition:
            self.blocks.append(block)
            self.queued += block.frames
            while self.blocks and (self.queued + self.inflight > MAX_BACKLOG or len(self.blocks) > 512):
                old = self.blocks.popleft()
                self.queued -= old.frames
                a, b = old.start_us, old.end_us
                self.dropped = (min(self.dropped[0], a), max(self.dropped[1], b)) if self.dropped else (a, b)
            self.condition.notify()

    def _read(self):
        try:
            reader = MtaReader(self.stream)
            while not self.cancel.is_set():
                block = reader.read()
                if block is None:
                    break
                if not self.cancel.is_set():
                    self._enqueue(block)
        except Exception as exc:
            if not self.cancel.is_set():
                self.error = exc
        finally:
            with self.condition:
                self.eof = True
                self.condition.notify_all()

    def _status(self, state):
        backlog, now = self.backlog_seconds, self.clock()
        if state != self.state or (now - self.status_time >= 1 and abs(backlog - self.status_backlog) >= 0.25):
            self.emit("LiveStatus", dict(liveId=self.request["liveId"], state=state, backlogSeconds=backlog))
            self.state, self.status_time, self.status_backlog = state, now, backlog

    def _cue(self, text, status, start, end, translated=None, cue_id=None, revision=None):
        check_cancel(self.cancel)
        self.emit("LiveCue", dict(liveId=self.request["liveId"], cue=dict(
            id=cue_id or self.cue_id, startUs=start, endUs=max(start + 1, end), sourceText=text,
            translatedText=translated, sourceLanguage=self.language, revision=revision or self.revision, status=status)))

    def _break(self):
        """Audio is not continuous here: close the utterance and carry nothing across."""
        self._finish()
        reset = getattr(self.vad, "reset", None)
        if reset:
            reset()

    def _gap(self, start, end, code):
        self._break()
        check_cancel(self.cancel)
        self.emit("Warning", dict(code=code, message="Audio trực tiếp bị gián đoạn; đã bỏ khoảng thiếu."))
        self._cue("", "gap", max(0, start), max(0, end), cue_id=str(uuid.uuid4()), revision=1)
        self.cue_count += 1
        self._status("degraded")

    def _recognize(self, final):
        check_cancel(self.cancel)
        pcm = bytes(self.audio if final else self.audio[-PARTIAL_WINDOW * 2:])
        offset = (len(self.audio) - len(pcm)) // 2
        chunk = AudioChunk(self.samples(pcm), self.start_us + round(offset * 1_000_000 / RATE),
                           self.start_us + round(len(self.audio) * 500_000 / RATE), 0)
        texts, starts, ends, words, timed = [], [], [], [], offset == 0
        transcribe = getattr(self.asr, "transcribe_live", self.asr.transcribe)
        for segment in transcribe(chunk, self.language, 1, self.cancel):
            check_cancel(self.cancel)
            if (segment.text.strip() and segment.no_speech_prob <= 0.6 and segment.avg_logprob >= -1.0
                    and math.isfinite(segment.start) and math.isfinite(segment.end) and segment.end > segment.start):
                start = max(self.start_us, chunk.start_us + round(segment.start * 1_000_000))
                end = min(self.speech_end, chunk.end_us, chunk.start_us + round(segment.end * 1_000_000))
                if end <= start:
                    continue
                texts.append(segment.text.strip())
                starts.append(start)
                ends.append(end)
                timed = timed and bool(segment.words)
                words.extend((chunk.start_us + round(w.start * 1_000_000), chunk.start_us + round(w.end * 1_000_000), w.text)
                             for w in segment.words)
        text = " ".join(texts).strip()
        if self.voiced < RATE // 2 and re.sub(r"[^\w ]", "", text).strip().casefold() in NOISE_TEXT:
            text = ""
        self.words = words if text and timed else []
        if not text:
            return ""  # Noise must not decide the language of the whole session either.
        if self.language == "auto" and self.asr.detected_language:
            self.language = self.asr.detected_language
        if self.language == "auto":
            raise WorkerError("LanguageNotDetected", "Chưa xác định được ngôn ngữ câu gốc.")
        self.text_start = min(starts + ([self.text_start] if self.text_start is not None else []))
        self.text_end = max(ends)
        return text

    def _translate(self, text, stats=None):
        if self.translator is None:
            raise WorkerError("TranslatorMissing", "Chưa nạp model dịch; giữ câu gốc.")
        started = self.clock()
        try:
            return translate(self.translator, text, self.language, self.request["targetLanguage"],
                             list(self.context), self.cancel, self.glossary, stats)
        except WorkerError as exc:
            usable = usable_live_translation(text, exc)
            if usable is None:
                raise
            return usable
        finally:
            self.translate_seconds.append(self.clock() - started)

    def _translate_partial(self, text, backlog):
        # A preview only: skipped when the machine is slow or behind, and its errors are left for the final to report.
        slow = self.translate_seconds and min(self.translate_seconds) > 0.5
        if not self.request.get("targetLanguage") or self.translator is None or slow or backlog > 1.5:
            return None
        try:
            return self._translate(text)
        except Cancelled:
            raise
        except Exception:
            return None

    def _partial(self):
        frames, now = len(self.audio) // 2, self.clock()
        if (frames - self.last_partial < round(0.7 * RATE)
                or now - self.partial_time < max(0.7, 1.5 * self.partial_cost)):
            return
        backlog = self.backlog_seconds
        if backlog > 3:
            return  # Previews must never cost us audio: catch up first.
        self.last_partial = frames
        self.partial_time = now
        text = self._recognize(False)
        settled = self._settled(frames)
        if settled:
            text = self._commit(settled)
        if text and text != self.last_text:
            translated = self._translate_partial(text, backlog)
            self.revision += 1
            self.last_text = text
            self._cue(text, "partial", self.text_start, self.text_end, translated)
        self.partial_cost = self.clock() - now

    def _settled(self, frames):
        """How many leading words are finished: up to a sentence end that two recognitions in a row heard (0 for none)."""
        words, text, clause, ends = self.words, "", 0, []
        for index in range(len(words) - 1):  # The last word may still be growing.
            text += words[index][2]
            if len(split_sentences(text + " " + words[index + 1][2].strip())) > len(split_sentences(text)):
                ends.append((index + 1, words[index][1]))
            elif index >= 3 and text.rstrip().endswith((",", ";", ":", "，", "、", "；")):
                clause = index + 1
        # Compare the time of the ending, not the wording: one name spelled differently must not hold everything back.
        previous, self.previous_ends = self.previous_ends, [end for _, end in ends]
        agreed = [count for count, end in ends if any(abs(end - old) <= 300_000 for old in previous)]
        if agreed or frames < 7 * RATE:
            return agreed[-1] if agreed else 0
        # Nobody pauses: cut at the best place now rather than inside a word at the 10 s limit.
        finished = sum(word[1] <= self.speech_end - 1_000_000 for word in words[:-1])
        return ends[-1][0] if ends else clause or (finished if finished >= 3 else 0)

    def _commit(self, count):
        """Finish the settled words as their own cue; keep the rest of the audio as the next one."""
        done, rest = self.words[:count], self.words[count:]
        cut = (done[-1][1] + rest[0][0]) // 2
        self._final("".join(word[2] for word in done).strip(), max(self.start_us, done[0][0]), min(self.speech_end, done[-1][1]))
        frames = min(len(self.audio) // 2, max(1, round((cut - self.start_us) * RATE / 1_000_000)))
        del self.audio[:frames * 2]
        self.start_us += round(frames * 1_000_000 / RATE)
        self.voiced = min(self.voiced, len(self.audio) // 2)
        self.last_partial = len(self.audio) // 2
        self.cue_id, self.revision, self.last_text = str(uuid.uuid4()), 0, ""
        self.words = []
        self.text_start = max(self.start_us, rest[0][0])
        self.text_end = max(self.text_start + 1, min(self.speech_end, rest[-1][1]))
        return "".join(word[2] for word in rest).strip()

    def _final(self, text, start, end):
        translated, status = None, "final"
        if self.request.get("targetLanguage"):
            try:
                translated = self._translate(text, self.glossary_stats)
            except Cancelled:
                raise
            except Exception as exc:
                code, message = failure(exc)
                self.emit("Warning", dict(code=code, message=message))
                status = "translationPending"
        self.revision += 1
        self._cue(text, status, start, end, translated)
        self.cue_count += 1
        self.context.append(dict(sourceText=text, translatedText=translated))

    def _finish(self):
        self.lead.clear()
        if not self.audio:
            return
        check_cancel(self.cancel)
        # Trailing silence is useful to ASR, but never extends the cue timestamp.
        text = self._recognize(True) or self.last_text
        if text:
            self._final(text, self.text_start, self.text_end)
        self._reset()

    def _process(self, block):
        # 100 ms slices make silence/10s boundaries independent of host block size.
        offset = 0
        while offset < block.frames:
            check_cancel(self.cancel)
            take = min(RATE // 10, block.frames - offset, 10 * RATE - len(self.audio) // 2)
            pcm = block.pcm[offset * 2:(offset + take) * 2]
            start = block.start_us + round(offset * 1_000_000 / RATE)
            end = start + round(len(pcm) * 500_000 / RATE)
            offset += take
            speech = self.vad.is_speech(pcm)
            if speech:
                if not self.audio:
                    self.cue_id = str(uuid.uuid4())
                    self.start_us = max(0, start - round(len(self.lead) * 500_000 / RATE))
                    self.audio.extend(self.lead)
                    self.last_partial = len(self.lead) // 2
                    self.lead.clear()
                self.silence_frames, self.speech_end = 0, end
                self.voiced += len(pcm) // 2
                self._status("speech")
            elif self.audio:
                self.silence_frames += len(pcm) // 2
            if self.audio or speech:
                self.audio.extend(pcm)
                if self.silence_frames >= RATE // 2 or len(self.audio) >= 10 * RATE * 2:
                    self._finish()
                    self._status("listening")
                elif speech:
                    self._partial()
            else:
                self.lead.extend(pcm)
                del self.lead[:-LEAD_IN * 2]
                self._status("listening")

    def _run(self):
        try:
            if self.vad is None:
                self.vad = SileroGate()
            self._status("listening")
            while not self.cancel.is_set():
                with self.condition:
                    self.condition.wait_for(lambda: self.blocks or self.eof or self.cancel.is_set(), timeout=0.1)
                    dropped, self.dropped = self.dropped, None
                    block = self.blocks.popleft() if self.blocks else None
                    if block:
                        self.queued -= block.frames
                        self.inflight = block.frames
                    eof = self.eof and not self.blocks and block is None
                if dropped:
                    self._gap(*dropped, "LiveBacklog")
                    self.expected_us = dropped[1]
                if block:
                    discontinuity = self.expected_us is not None and abs(block.start_us - self.expected_us) > 125
                    if block.gap:
                        self._gap(self.expected_us or 0, block.start_us, "AudioGap")
                    elif discontinuity:
                        # WASAPI loopback stops delivering while nothing plays, so the host stamps a timestamp jump with a
                        # continuous sequence. That is silence, not lost audio: close the utterance, no warning/gap/degraded.
                        self._break()
                        self._status("listening")
                    self._process(block)
                    self.expected_us = block.end_us
                    with self.condition:
                        self.inflight = 0
                    self._status("speech" if self.audio else "listening")
                elif eof:
                    if self.error:
                        raise self.error
                    self._finish()
                    break
        except Cancelled:
            pass
        except Exception as exc:
            if not self.cancel.is_set():
                code, message = failure(exc)
                self.emit("JobFailed", dict(liveId=self.request["liveId"], code=code, message=message, terminal=False))
        finally:
            self.cancel.set()
            self.stream.close()
            if self.reader_thread is not None:
                self.reader_thread.join(0.1)
            with self.condition:
                self.blocks.clear()
                self.queued = self.inflight = 0
            self._reset()
            self.lead.clear()
            self.context.clear()
            self.done.set()
            if self.on_done:
                self.on_done(self.cue_count)

    def stop(self, timeout=0.3):
        self.cancel.set()
        self.stream.close()
        with self.condition:
            self.blocks.clear()
            self.queued = 0
            self.condition.notify_all()
        deadline = time.monotonic() + timeout
        for thread in (self.reader_thread, self.inference_thread):
            if thread:
                thread.join(max(0, deadline - time.monotonic()))
        return self.done.is_set() and not self.reader_thread.is_alive()
