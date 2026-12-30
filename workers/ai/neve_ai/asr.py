"""PTS-aware bounded decode and word-based final cue normalization."""

from dataclasses import dataclass, field
import math
from pathlib import Path
import re

from .errors import WorkerError, check_cancel

RATE = 16000
MAX_CUE_US = 12_000_000


@dataclass
class Word:
    start: float
    end: float
    text: str


@dataclass
class Segment:
    start: float
    end: float
    text: str
    words: list[Word] = field(default_factory=list)
    no_speech_prob: float = 0.0
    avg_logprob: float = 0.0


@dataclass
class AudioChunk:
    samples: object
    start_us: int
    end_us: int
    total_us: int


def _key(text):
    return re.sub(r"\W+", "", text, flags=re.UNICODE).casefold()


class CueRules:
    def __init__(self):
        self.last_start = -1
        self.recent = []
        self.word_history = []

    def cues(self, segment: Segment, offset_us=0, start_us=0, end_us=None):
        if not segment.text.strip() or segment.no_speech_prob > 0.6 or segment.avg_logprob < -1.0:
            return
        if not all(math.isfinite(x) for x in (segment.start, segment.end)):
            return
        words = segment.words or self._fallback_words(segment)
        group = []
        for word in words:
            if not all(math.isfinite(x) for x in (word.start, word.end)) or word.end <= word.start:
                continue
            a, b = offset_us + round(word.start * 1_000_000), offset_us + round(word.end * 1_000_000)
            if any(a < y and b > x and _key(word.text) == k for x, y, k in self.word_history):
                continue
            # Force a bound even for a malformed single token timestamp.
            word = Word(word.start, min(word.end, word.start + 12), word.text)
            if group and (word.end - group[0].start > 12 or word.start - group[-1].end >= 0.5):
                yield from self._finish(group, offset_us, start_us, end_us)
                group = []
            group.append(word)
            if re.search(r"[.!?。！？;；]$", word.text.strip()):
                yield from self._finish(group, offset_us, start_us, end_us)
                group = []
        if group:
            yield from self._finish(group, offset_us, start_us, end_us)

    @staticmethod
    def _fallback_words(segment):
        # Usually Whisper supplies words; also handle CJK and a missing word list.
        pieces = re.findall(r"\s*[^\W_]+|\s*[^\w\s]", segment.text, re.UNICODE)
        if len(pieces) < 2 and segment.end - segment.start > 12:
            pieces = list(segment.text)
        duration = segment.end - segment.start
        return [Word(segment.start + duration * i / len(pieces),
                     segment.start + duration * (i + 1) / len(pieces), text)
                for i, text in enumerate(pieces)]

    def _finish(self, words, offset, lower, upper):
        text = "".join(w.text for w in words).strip()
        start = max(0, lower, offset + round(words[0].start * 1_000_000))
        end = offset + round(words[-1].end * 1_000_000)
        if upper is not None:
            end = min(end, upper)
        end = min(end, start + MAX_CUE_US)
        if not text or not _key(text) or end <= start or start < self.last_start:
            return
        key = _key(text)
        # Only suppress temporal overlaps; a real later repetition is valid.
        if any(start < old_end and end > old_start and key == old_key
               for old_start, old_end, old_key in self.recent):
            return
        self.recent = [(a, b, k) for a, b, k in self.recent if b > start - MAX_CUE_US][-32:]
        self.recent.append((start, end, key))
        self.word_history = [(a, b, k) for a, b, k in self.word_history if b > start - MAX_CUE_US][-256:]
        self.word_history.extend((offset + round(w.start * 1_000_000), offset + round(w.end * 1_000_000), _key(w.text))
                                 for w in words)
        self.last_start = start
        yield dict(startUs=start, endUs=end, sourceText=text)


def decode_chunks(request, cancel, progress):
    """Read-only PyAV decode; use actual resampled PTS, not the requested seek time.

    At most 30s PCM is retained. Stream offsets normalize against container start,
    preserving audio delay relative to video. PTS gaps split chunks (no fake speech).
    """
    import av
    import numpy as np
    if not Path(request["path"]).is_file():
        raise WorkerError("SourceMissing", "Không tìm thấy file media local.")
    lower = request.get("startUs") or 0
    upper = request.get("endUs")
    with av.open(request["path"], mode="r", metadata_errors="ignore") as container:
        index = request.get("audioStreamIndex")
        tracks = list(container.streams.audio)
        stream = next((s for s in tracks if s.index == index), None) if index is not None else next(iter(tracks), None)
        if stream is None:
            raise WorkerError("AudioStreamMissing", "Không tìm thấy audio track được chọn.")
        origin = int(container.start_time) if container.start_time is not None else int(
            (stream.start_time or 0) * stream.time_base * 1_000_000)
        duration = int(container.duration or 0)
        limit = upper if upper is not None else duration
        total = max(0, limit - lower)
        resampler = av.AudioResampler(format="s16", layout="mono", rate=RATE)
        parts, count, chunk_start = [], 0, None
        expected = None

        def accept(frame):
            nonlocal parts, count, chunk_start, expected
            check_cancel(cancel)
            if frame.pts is None:
                raise WorkerError("TimestampMissing", "Audio không có PTS tin cậy.")
            pts = round(frame.pts * frame.time_base * 1_000_000) - origin
            data = frame.to_ndarray().reshape(-1)
            left = max(0, math.ceil((lower - pts) * RATE / 1_000_000))
            right = len(data) if upper is None else min(len(data), math.ceil((upper - pts) * RATE / 1_000_000))
            if right <= left:
                return
            pts += round(left * 1_000_000 / RATE)
            data = data[left:right]
            if count and expected is not None and abs(pts - expected) > 2_000:
                yield AudioChunk(np.concatenate(parts).astype(np.float32) / 32768,
                                 chunk_start, chunk_start + round(count * 1_000_000 / RATE), total)
                parts, count, chunk_start = [], 0, None
            while len(data):
                if chunk_start is None:
                    chunk_start = pts
                take = min(len(data), RATE * 30 - count)
                parts.append(data[:take].copy())
                count += take
                data = data[take:]
                pts += round(take * 1_000_000 / RATE)
                expected = pts
                if count == RATE * 30:
                    yield AudioChunk(np.concatenate(parts).astype(np.float32) / 32768,
                                     chunk_start, chunk_start + 30_000_000, total)
                    parts, count, chunk_start = [], 0, None

        # Sequential decode deliberately avoids ambiguous seek/preroll/edit-list offsets.
        for frame in container.decode(stream):
            check_cancel(cancel)
            for output in resampler.resample(frame):
                yield from accept(output)
            if upper is not None and frame.pts is not None and round(frame.pts * frame.time_base * 1_000_000) - origin >= upper:
                break
        for output in resampler.resample(None):
            yield from accept(output)
        if count:
            yield AudioChunk(np.concatenate(parts).astype(np.float32) / 32768,
                             chunk_start, chunk_start + round(count * 1_000_000 / RATE), total)


class WhisperAsr:
    def __init__(self, spec):
        from faster_whisper import WhisperModel
        self.model = WhisperModel(spec["path"], device=spec["device"], compute_type=spec["computeType"],
                                  local_files_only=True, cpu_threads=4, num_workers=1)
        self.detected_language = None

    def transcribe(self, chunk, language, beam_size, cancel):
        yield from self._transcribe(chunk, language, beam_size, cancel, vad_filter=True)

    def transcribe_live(self, chunk, language, beam_size, cancel):
        # LiveSession already gates audio. Reapplying Silero here would defeat
        # the RMS fallback when the optional VAD runtime/assets are unavailable.
        # At most one retry and a token limit: up to five retries, or a repetition loop, stalled live for seconds on
        # audio whose result is discarded anyway. 10 s of speech needs far fewer than 200 tokens.
        yield from self._transcribe(chunk, language, beam_size, cancel, vad_filter=False,
                                    temperature=[0.0, 0.4], max_new_tokens=200)

    def _transcribe(self, chunk, language, beam_size, cancel, *, vad_filter, **limits):
        check_cancel(cancel)
        segments, info = self.model.transcribe(
            chunk.samples, task="transcribe", language=None if language == "auto" else language,
            beam_size=beam_size, vad_filter=vad_filter, vad_parameters={"min_silence_duration_ms": 500},
            condition_on_previous_text=False, word_timestamps=True, **limits)
        self.detected_language = info.language
        for segment in segments:
            check_cancel(cancel)
            yield Segment(segment.start, segment.end, segment.text,
                          [Word(w.start, w.end, w.word) for w in (segment.words or [])],
                          segment.no_speech_prob, segment.avg_logprob)

    def close(self):
        if self.model is not None:
            model, self.model = self.model, None
            try:
                model.model.unload_model()
            finally:
                del model
