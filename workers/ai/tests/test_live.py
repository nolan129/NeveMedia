"""Offline M3b-1 tests: generated PCM, fake VAD/ASR/MT and duplex pipes."""

import io
import ctypes
import multiprocessing
import queue
import struct
import sys
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

from neve_ai.asr import Segment, WhisperAsr, Word
from neve_ai.errors import WorkerError
from neve_ai.live import (AudioBlock, EnergyGate, HEADER, LiveSession, MtaReader,
                          SileroGate, validate_start)
from neve_ai.mt import CachedTranslator
from neve_ai.protocol import (Controller, EngineProcess, PollingPipe, _engine_main,
                              encode, read_frames, serve)
from test_protocol import (DuplexFixture, FakeEngine, TOKEN, command, session)


def request(**overrides):
    return dict(dict(liveId="live", sourceLanguage="auto", targetLanguage=None,
                     audioPipe=dict(name="NeveMedia.Ai.Audio.test", token=TOKEN)), **overrides)


def packet(seq=0, start=0, frames=1600, value=1000, **changes):
    fields = dict(magic=b"MTA1", version=1, size=48, seq=seq, source=1, generation=1,
                  start=start, rate=16000, channels=1, fmt=1, frames=frames, count=frames * 2)
    fields.update(changes)
    return HEADER.pack(*fields.values()) + struct.pack("<h", value) * frames


class AudioPipe:
    """Interruptible read, tiny writes, optional host token rejection."""
    def __init__(self, expected=TOKEN):
        self.incoming = queue.Queue()
        self.pending = bytearray()
        self.written = bytearray()
        self.closed = False
        self.expected = expected

    def read(self, n):
        while not self.closed:
            if self.pending:
                part = bytes(self.pending[:n])
                del self.pending[:n]
                return part
            part = self.incoming.get(timeout=3)
            if not part:
                return b""
            self.pending.extend(part)
        return b""

    def write(self, data):
        if self.closed:
            raise BrokenPipeError()
        self.written.extend(data[:7])
        if b"\n" in self.written and self.written != (self.expected + "\n").encode():
            self.close()  # Host owns token verification; there is no ack frame.
            raise BrokenPipeError()
        return min(7, len(data))

    def flush(self):
        pass

    def close(self):
        self.closed = True
        self.pending.clear()
        self.incoming.put(b"")


class FakeAsr:
    detected_language = "en"
    def __init__(self, texts=None):
        self.calls = []
        self.texts = iter(texts) if texts is not None else None

    def transcribe(self, chunk, language, beam, cancel):
        self.calls.append((chunk, language, beam))
        text = next(self.texts) if self.texts is not None else "hello"
        yield Segment(0, len(chunk.samples) / 16000, text)


class SpokenAsr(FakeAsr):
    """Recognises the scripted words that fall inside the audio it is given, with word times."""
    def __init__(self, *words, language="en"):
        super().__init__()
        self.script, self.detected_language = words, language

    def transcribe(self, chunk, language, beam, cancel):
        self.calls.append((chunk, language, beam))
        base, end = chunk.start_us / 1e6, chunk.start_us / 1e6 + len(chunk.samples) / 16000
        words = [Word(a - base, b - base, text) for a, b, text in self.script if a >= base - .01 and b <= end + .01]
        if words:
            yield Segment(words[0].start, words[-1].end, "".join(w.text for w in words), words)


def blocking_live_child(connection):
    """Native-call stand-in inside the actual model-process lifecycle."""
    class BlockingAsr(FakeAsr):
        def transcribe(self, *args):
            connection.send(("_Blocking", {}))
            threading.Event().wait()
            return iter(())
    models = SimpleNamespace(asr=BlockingAsr(), translator=None, deferred_translator=None, unload=Mock())
    pipe = AudioPipe()
    pipe.incoming.put(packet(frames=16000))
    def live_factory(*args, **kwargs):
        return LiveSession(*args, **kwargs, vad=FakeVad(), samples=lambda pcm: memoryview(pcm).cast("h"))
    _engine_main(connection, lambda: models, lambda *args, **kwargs: pipe, live_factory)


class Clock:
    def __init__(self):
        self.now = 0
    def __call__(self):
        return self.now


class FakeVad:
    def __init__(self, clock=None):
        self.clock = clock
        self.threads = set()
    def is_speech(self, pcm):
        self.threads.add(threading.get_ident())
        if self.clock:
            self.clock.now += len(pcm) / 32000
        return any(pcm)


class MtaTests(unittest.TestCase):
    def test_exact_header_layout_and_payload(self):
        self.assertEqual(48, HEADER.size)
        block = MtaReader(io.BytesIO(packet(start=1234567))).read()
        self.assertEqual((0, 1234567, 1600, 1334567, False),
                         (block.sequence, block.start_us, block.frames, block.end_us, block.gap))

    def test_partial_reads(self):
        class Tiny(io.BytesIO):
            def read(self, n):
                return super().read(min(n, 3))
        block = MtaReader(Tiny(packet())).read()
        self.assertEqual(struct.pack("<h", 1000) * 1600, block.pcm)

    def test_clean_eof(self):
        reader = MtaReader(io.BytesIO(packet()))
        self.assertIsNotNone(reader.read())
        self.assertIsNone(reader.read())

    def test_truncated_header(self):
        with self.assertRaises(WorkerError) as caught:
            MtaReader(io.BytesIO(packet()[:47])).read()
        self.assertEqual("AudioProtocol", caught.exception.code)

    def test_truncated_payload(self):
        with self.assertRaises(WorkerError):
            MtaReader(io.BytesIO(packet()[:-1])).read()

    def test_invalid_headers_rejected_before_payload_read(self):
        for fields in (dict(magic=b"BAD!"), dict(version=2), dict(size=49), dict(rate=8000),
                       dict(channels=2), dict(fmt=2), dict(count=3199), dict(source=2),
                       dict(generation=0), dict(start=-1), dict(frames=0)):
            with self.subTest(fields=fields), self.assertRaises(WorkerError) as caught:
                MtaReader(io.BytesIO(packet(**fields)[:48])).read()
            self.assertEqual("AudioProtocol", caught.exception.code)

    def test_oversize_does_not_read_payload(self):
        with self.assertRaises(WorkerError):
            MtaReader(io.BytesIO(packet(frames=16001)[:48])).read()

    def test_sequence_gap_and_recovery(self):
        reader = MtaReader(io.BytesIO(packet() + packet(seq=2) + packet(seq=3)))
        self.assertEqual([False, True, False], [reader.read().gap for _ in range(3)])

    def test_initial_and_regressing_sequence_are_gaps(self):
        reader = MtaReader(io.BytesIO(packet(seq=5) + packet(seq=4)))
        self.assertTrue(reader.read().gap)
        self.assertTrue(reader.read().gap)


class LiveTests(unittest.TestCase):
    def make_live(self, req=None, asr=None, translator=None, emit=None):
        events, clock = [], Clock()
        live = LiveSession(req or request(), AudioPipe(), asr or FakeAsr(), translator,
                           emit or (lambda k, p: events.append((k, p))), vad=FakeVad(clock),
                           samples=lambda pcm: memoryview(pcm).cast("h"), clock=clock)
        return live, events

    def feed(self, live, seconds, start=0, speech=True):
        frames = round(seconds * 16000)
        while frames:
            take = min(frames, 16000)
            live._process(AudioBlock(0, start, take, struct.pack("<h", 1000 if speech else 0) * take))
            frames -= take
            start += round(take * 1000000 / 16000)
        return start

    @staticmethod
    def cues(events):
        return [p["cue"] for k, p in events if k == "LiveCue"]

    def test_partial_final_same_id_revisions_and_session_times(self):
        live, events = self.make_live(asr=FakeAsr(["hello", "hello world", "hello world"]))
        end = self.feed(live, 1.6, 12300000)
        self.feed(live, .5, end, False)
        cues = self.cues(events)
        self.assertEqual(["partial", "partial", "final"], [c["status"] for c in cues])
        self.assertEqual([1, 2, 3], [c["revision"] for c in cues])
        self.assertEqual(1, len({c["id"] for c in cues}))
        self.assertEqual((12300000, end), (cues[-1]["startUs"], cues[-1]["endUs"]))
        self.assertEqual(1, live.cue_count)

    def test_unchanged_partial_suppressed_final_still_emits(self):
        live, events = self.make_live()
        self.feed(live, 3)
        live._finish()
        self.assertEqual(["partial", "final"], [c["status"] for c in self.cues(events)])
        self.assertEqual([1, 2], [c["revision"] for c in self.cues(events)])

    def test_asr_offsets_are_added_to_header_session_time(self):
        class OffsetAsr(FakeAsr):
            def transcribe(self, *args):
                yield Segment(.2, .6, "hello")
        live, events = self.make_live(asr=OffsetAsr())
        self.feed(live, 1, 5000000)
        live._finish()
        for cue in self.cues(events):
            self.assertEqual((5200000, 5600000), (cue["startUs"], cue["endUs"]))

    def test_partials_are_wall_clock_throttled(self):
        live, events = self.make_live(asr=FakeAsr(["one", "two"]))
        live.vad = FakeVad()  # Clock stays fixed while backlog is processed.
        self.feed(live, 3)
        self.assertEqual(1, len(self.cues(events)))

    def test_silence_never_calls_asr_or_emits_cues(self):
        live, events = self.make_live()
        self.feed(live, 3, speech=False)
        live._finish()
        self.assertEqual([], self.cues(events))
        self.assertEqual([], live.asr.calls)

    def test_499ms_silence_does_not_finalize(self):
        live, events = self.make_live()
        end = self.feed(live, .8)
        end = self.feed(live, .499, end, False)
        self.assertFalse(any(c["status"] == "final" for c in self.cues(events)))
        self.feed(live, .001, end, False)
        self.assertEqual("final", self.cues(events)[-1]["status"])

    def test_ten_second_split_and_bounded_asr_windows(self):
        live, events = self.make_live()
        self.feed(live, 11.25, 15000)
        live._finish()
        finals = [c for c in self.cues(events) if c["status"] == "final"]
        self.assertEqual(2, len(finals))
        self.assertNotEqual(finals[0]["id"], finals[1]["id"])
        self.assertEqual(10000000, finals[0]["endUs"] - finals[0]["startUs"])
        self.assertEqual(finals[0]["endUs"], finals[1]["startUs"])
        self.assertTrue(all(len(c.samples) <= 160000 and beam == 1 for c, _, beam in live.asr.calls))
        self.assertTrue(all(len(c.samples) <= 128000 for c, _, _ in live.asr.calls if len(c.samples) != 160000))

    def test_ten_second_split_exact_with_unaligned_blocks(self):
        live, events = self.make_live()
        self.feed(live, .055)
        self.feed(live, 10.945, 55000)
        live._finish()
        final = [c for c in self.cues(events) if c["status"] == "final"]
        self.assertEqual(10000000, final[0]["endUs"])

    def test_auto_language_fixed_after_first_detection(self):
        live, _ = self.make_live()
        self.feed(live, 2)
        live._finish()
        self.feed(live, 1, 3000000)
        live._finish()
        self.assertEqual("auto", live.asr.calls[0][1])
        self.assertTrue(all(language == "en" for _, language, _ in live.asr.calls[1:]))

    def test_explicit_source_language_remains_fixed(self):
        live, _ = self.make_live(request(sourceLanguage="zh"))
        self.feed(live, 1)
        live._finish()
        self.assertEqual("zh", live.language)

    def test_missing_language_detection_does_not_emit_auto_cue(self):
        live, events = self.make_live()
        live.asr.detected_language = None
        with self.assertRaises(WorkerError) as caught:
            self.feed(live, 1)
        self.assertEqual("LanguageNotDetected", caught.exception.code)
        self.assertEqual([], self.cues(events))

    def test_partial_and_final_are_translated_with_bounded_context(self):
        mt = SimpleNamespace(translate=Mock(side_effect=lambda text, *args: "dịch " + text))
        live, events = self.make_live(request(targetLanguage="vi"), translator=mt)
        for i in range(4):
            self.feed(live, 1, i * 2000000)
            live._finish()
        self.assertEqual([0, 0, 1, 1, 2, 2, 2, 2], [len(call.args[3]) for call in mt.translate.call_args_list])
        self.assertEqual(["partial", "final"] * 4, [c["status"] for c in self.cues(events)])
        self.assertTrue(all(c["translatedText"] for c in self.cues(events)))

    def test_partial_translation_errors_stay_silent_until_the_final(self):
        mt = SimpleNamespace(translate=Mock(side_effect=RuntimeError("private text")))
        live, events = self.make_live(request(targetLanguage="vi"), translator=mt)
        self.feed(live, 1)
        self.assertIsNone(self.cues(events)[-1]["translatedText"])
        self.assertFalse(any(k == "Warning" for k, _ in events))
        live._finish()
        self.assertEqual(1, sum(k == "Warning" for k, _ in events))

    def test_slow_translator_translates_finals_only(self):
        live, events = self.make_live(request(targetLanguage="vi"))
        def slow(text, *args):
            live.clock.now += .8
            return "dịch"
        live.translator = SimpleNamespace(translate=slow)
        for i in range(3):
            self.feed(live, 1, i * 2000000)
            live._finish()
        partials = [c["translatedText"] for c in self.cues(events) if c["status"] == "partial"]
        self.assertEqual(["dịch", None, None], partials)
        self.assertEqual(["dịch"] * 3, [c["translatedText"] for c in self.cues(events) if c["status"] == "final"])

    def test_previews_give_way_when_audio_piles_up(self):
        mt = SimpleNamespace(translate=Mock(return_value="dịch"))
        live, events = self.make_live(request(targetLanguage="vi"), translator=mt)
        live.queued = 2 * 16000
        self.feed(live, .8)
        self.assertEqual([None], [c["translatedText"] for c in self.cues(events)])
        live.queued = 4 * 16000
        self.feed(live, 2, 800000)
        self.assertEqual(1, len(live.asr.calls))
        live._finish()
        self.assertEqual("dịch", self.cues(events)[-1]["translatedText"])

    def test_settled_sentence_becomes_its_own_cue_without_waiting_for_silence(self):
        asr = SpokenAsr((.1, .4, " Come"), (.4, .8, " in."), (1.0, 1.3, " Please"), (1.3, 1.7, " sit"), (1.7, 2.6, " down."))
        mt = SimpleNamespace(translate=Mock(side_effect=lambda text, *args: "<" + text + ">"))
        live, events = self.make_live(request(targetLanguage="vi"), asr=asr, translator=mt)
        end = self.feed(live, 2.7)
        first = next(c for c in self.cues(events) if c["status"] == "final")
        self.assertEqual(("Come in.", "<Come in.>", 100000, 800000),
                         (first["sourceText"], first["translatedText"], first["startUs"], first["endUs"]))
        self.feed(live, .5, end, False)
        finals = [c for c in self.cues(events) if c["status"] == "final"]
        self.assertEqual(["Come in.", "Please sit down."], [c["sourceText"] for c in finals])
        self.assertNotEqual(finals[0]["id"], finals[1]["id"])
        self.assertLessEqual(finals[0]["endUs"], finals[1]["startUs"])

    def test_one_word_heard_differently_does_not_hold_a_sentence_back(self):
        class Wavering(SpokenAsr):
            def transcribe(self, *args):
                name = " Hildy" if len(self.calls) % 2 else " Hilde"
                self.script = ((.1, .5, name), (.5, .9, " left."), (1.0, 1.4, " We"), (1.4, 2.6, " stay."))
                return super().transcribe(*args)
        live, events = self.make_live(asr=Wavering())
        self.feed(live, 2.7)
        finals = [c["sourceText"] for c in self.cues(events) if c["status"] == "final"]
        self.assertEqual(1, len(finals))
        self.assertRegex(finals[0], "^Hild[ye] left[.]$")

    def test_speech_without_pauses_is_cut_between_words(self):
        words = [(i * .5 + .05, i * .5 + .45, f" word{i}") for i in range(24)]
        live, events = self.make_live(asr=SpokenAsr(*words))
        self.feed(live, 12)
        live._finish()
        finals = [c for c in self.cues(events) if c["status"] == "final"]
        self.assertEqual("".join(w[2] for w in words).split(), " ".join(c["sourceText"] for c in finals).split())
        self.assertTrue(all(c["endUs"] - c["startUs"] < 8000000 for c in finals))

    def test_audio_just_before_speech_is_recognised_too(self):
        live, events = self.make_live()
        end = self.feed(live, 2, speech=False)
        self.feed(live, 1, end)
        live._finish()
        self.assertEqual(16000 + 9600, len(live.asr.calls[-1][0].samples))
        self.assertEqual(end - 600000, self.cues(events)[-1]["startUs"])

    def test_nothing_is_carried_across_a_break(self):
        live, _ = self.make_live()
        live.vad.reset = Mock()
        live._enqueue(AudioBlock(0, 0, 16000, b"\0\0" * 16000))
        live._enqueue(AudioBlock(1, 9000000, 16000, b"\xe8\x03" * 16000))
        live.eof = True
        live._run()
        live.vad.reset.assert_called_once_with()
        self.assertEqual(9000000, live.asr.calls[0][0].start_us)
        self.assertEqual(16000, len(live.asr.calls[-1][0].samples))

    def test_noise_phrase_is_dropped_only_when_hardly_any_voice_was_heard(self):
        for seconds, expected in ((.3, 0), (.6, 1)):
            with self.subTest(seconds=seconds):
                live, events = self.make_live(asr=FakeAsr(["Thank you."]))
                self.feed(live, seconds)
                live._finish()
                self.assertEqual(expected, len(self.cues(events)))
                self.assertEqual("en" if expected else "auto", live.language)

    def test_translation_errors_and_validation_keep_pending(self):
        for result in (RuntimeError("private text"), ""):
            with self.subTest(result=result):
                mt = SimpleNamespace(translate=Mock(side_effect=result if isinstance(result, Exception) else None,
                                                   return_value=result))
                live, events = self.make_live(request(targetLanguage="vi"), translator=mt)
                self.feed(live, 1)
                live._finish()
                cue = self.cues(events)[-1]
                self.assertEqual("translationPending", cue["status"])
                self.assertIsNone(cue["translatedText"])
                self.assertTrue(any(k == "Warning" for k, _ in events))
                self.assertNotIn("private text", repr(events))

    def test_live_shows_translations_the_file_checks_would_hold_back(self):
        for source, translated, shown in (("But Hildy's not like that.", "Nhưng Hildy không phải thế.", True),
                                          ("four o'clock.", "4 giờ.", True), ("It costs 10,000.", "Giá 10.000.", True),
                                          ("Room 12.", "Phòng 21.", False)):
            with self.subTest(source=source):
                mt = CachedTranslator(SimpleNamespace(translate=Mock(return_value=translated)))
                live, events = self.make_live(request(targetLanguage="vi"), asr=FakeAsr([source] * 2), translator=mt)
                self.feed(live, 1)
                live._finish()
                cue = self.cues(events)[-1]
                self.assertEqual(("final", translated) if shown else ("translationPending", None),
                                 (cue["status"], cue["translatedText"]))

    def test_target_null_never_translates(self):
        mt = SimpleNamespace(translate=Mock())
        live, _ = self.make_live(translator=mt)
        self.feed(live, 1)
        live._finish()
        mt.translate.assert_not_called()

    def test_missing_translator_keeps_pending(self):
        live, events = self.make_live(request(targetLanguage="vi"))
        self.feed(live, 1)
        live._finish()
        self.assertEqual("translationPending", self.cues(events)[-1]["status"])

    def test_backlog_drops_oldest_and_emits_gap_degraded(self):
        live, events = self.make_live()
        for i in range(12):
            live._enqueue(AudioBlock(i, i * 1000000, 16000, b"\0\0" * 16000))
        self.assertEqual(list(range(4, 12)), [b.sequence for b in live.blocks])
        self.assertEqual(8, live.backlog_seconds)
        self.assertEqual([], events)  # Reader never emits, never calls a model.
        live.eof = True
        live._run()
        gap = self.cues(events)[0]
        self.assertEqual((0, 4000000, "", "gap"), (gap["startUs"], gap["endUs"], gap["sourceText"], gap["status"]))
        self.assertTrue(any(k == "LiveStatus" and p["state"] == "degraded" for k, p in events))
        self.assertTrue(any(k == "Warning" and p["code"] == "LiveBacklog" for k, p in events))
        self.assertEqual([], live.asr.calls)

    def test_queue_count_bounded_for_tiny_packets(self):
        live, _ = self.make_live()
        for i in range(1000):
            live._enqueue(AudioBlock(i, i * 63, 1, b"\0\0"))
        self.assertLessEqual(len(live.blocks), 512)

    def test_sequence_gap_closes_active_utterance(self):
        live, events = self.make_live()
        live._enqueue(AudioBlock(0, 1000000, 16000, b"\xe8\x03" * 16000))
        live._enqueue(AudioBlock(2, 3000000, 16000, b"\xe8\x03" * 16000, True))
        live.eof = True
        live._run()
        cues = self.cues(events)
        self.assertEqual(["partial", "final", "gap", "partial", "final"], [c["status"] for c in cues])
        self.assertEqual((2000000, 3000000), (cues[2]["startUs"], cues[2]["endUs"]))
        self.assertNotEqual(cues[0]["id"], cues[3]["id"])
        self.assertTrue(any(k == "Warning" and p["code"] == "AudioGap" for k, p in events))

    def test_timestamp_jump_with_continuous_sequence_is_silence_not_gap(self):
        live, events = self.make_live()
        live._enqueue(AudioBlock(0, 1000000, 16000, b"\xe8\x03" * 16000))
        live._enqueue(AudioBlock(1, 9000000, 16000, b"\0\0" * 16000))  # loopback paused, sequence continuous
        live.eof = True
        live._run()
        cues = self.cues(events)
        self.assertNotIn("gap", [c["status"] for c in cues])
        self.assertFalse(any(k == "Warning" for k, p in events))
        self.assertFalse(any(k == "LiveStatus" and p["state"] == "degraded" for k, p in events))
        self.assertEqual("final", cues[-1]["status"])

    def test_status_change_and_backlog_rate_limit(self):
        live, events = self.make_live()
        live._status("listening")
        for i in range(5):
            live._enqueue(AudioBlock(i, i * 1000000, 16000, b"\0\0" * 16000))
            live._status("listening")
        self.assertEqual(1, len(events))
        live.clock.now = 1
        live._status("listening")
        self.assertEqual(2, len(events))
        live._status("speech")
        self.assertEqual(3, len(events))

    def test_threaded_eof_finalizes_closes_pipe_and_clears_buffers(self):
        live, events = self.make_live()
        live.stream.incoming.put(packet(frames=16000))
        live.stream.incoming.put(b"")
        live.start()
        self.assertTrue(live.done.wait(2))
        self.assertTrue(live.stop())
        self.assertTrue(live.stream.closed)
        self.assertEqual("final", self.cues(events)[-1]["status"])
        self.assertEqual(0, len(live.audio) + len(live.blocks) + len(live.context))
        self.assertNotIn(live.reader_thread.ident, live.vad.threads)

    def test_stop_interrupts_idle_reader(self):
        live, _ = self.make_live()
        live.start()
        started = time.monotonic()
        self.assertTrue(live.stop())
        self.assertLess(time.monotonic() - started, 1)
        self.assertTrue(live.stream.closed)

    def test_malformed_audio_fails_publicly_and_closes(self):
        live, events = self.make_live()
        live.stream.incoming.put(packet(magic=b"oops"))
        live.start()
        self.assertTrue(live.done.wait(2))
        live.stop()
        self.assertEqual("AudioProtocol", next(p["code"] for k, p in events if k == "JobFailed"))
        self.assertTrue(live.stream.closed)

    def test_slow_asr_never_blocks_audio_reader(self):
        entered, release = threading.Event(), threading.Event()
        class SlowAsr(FakeAsr):
            def transcribe(self, *args):
                entered.set()
                release.wait(2)
                return super().transcribe(*args)
        live, events = self.make_live(asr=SlowAsr())
        live.stream.incoming.put(packet(frames=16000))
        live.start()
        self.addCleanup(release.set)
        self.assertTrue(entered.wait(1))
        for i in range(1, 25):
            live.stream.incoming.put(packet(seq=i, start=i * 1000000, frames=16000))
        live.stream.incoming.put(b"")
        live.reader_thread.join(1)
        self.assertFalse(live.reader_thread.is_alive())
        self.assertLessEqual(live.backlog_seconds, 8)
        self.assertEqual(18, live.blocks[0].sequence)
        release.set()
        self.assertTrue(live.done.wait(2))
        live.stop()
        self.assertTrue(any(k == "Warning" and p["code"] == "LiveBacklog" for k, p in events))


class GateTests(unittest.TestCase):
    def test_rms_silence_and_speech(self):
        self.assertFalse(EnergyGate().is_speech(b"\0\0" * 1600))
        self.assertTrue(EnergyGate().is_speech(b"\xe8\x03" * 1600))

    def test_silero_interface_uses_installed_api(self):
        detect, options = Mock(return_value=[dict(start=0, end=100)]), Mock()
        with patch.dict(sys.modules, {"faster_whisper.vad": SimpleNamespace(
                get_speech_timestamps=detect, VadOptions=options)}):
            gate = SileroGate()
        with patch("neve_ai.live.pcm_samples", return_value="samples"):
            self.assertTrue(gate.is_speech(b"pcm"))
        detect.assert_called_once_with("samples", options.return_value, sampling_rate=16000)

    def test_silero_judges_each_slice_with_the_audio_before_it(self):
        with patch.dict(sys.modules, {"faster_whisper.vad": None}):
            gate = SileroGate()
        gate.detect = Mock(side_effect=[[dict(start=0, end=1600)], [dict(start=0, end=1600)], []])
        with patch("neve_ai.live.pcm_samples", side_effect=lambda pcm: pcm):
            self.assertTrue(gate.is_speech(b"\1\0" * 1600))
            self.assertFalse(gate.is_speech(b"\0\0" * 1600))  # The voice ended before this slice.
            self.assertFalse(gate.is_speech(b"\0\0" * 40000))
            self.assertEqual([3200, 6400, 48000], [len(call.args[0]) for call in gate.detect.call_args_list])
            gate.reset()
            gate.detect.side_effect = [[]]
            gate.is_speech(b"\0\0" * 1600)
        self.assertEqual(3200, len(gate.detect.call_args.args[0]))

    def test_unavailable_silero_falls_back(self):
        with patch.dict(sys.modules, {"faster_whisper.vad": None}):
            gate = SileroGate()
        self.assertFalse(gate.is_speech(b"\0\0" * 1600))
        self.assertTrue(gate.is_speech(b"\xe8\x03" * 1600))

    def test_silero_runtime_failure_falls_back(self):
        with patch.dict(sys.modules, {"faster_whisper.vad": None}):
            gate = SileroGate()
        gate.detect = Mock(side_effect=RuntimeError("unavailable"))
        with patch("neve_ai.live.pcm_samples", return_value="samples"):
            self.assertTrue(gate.is_speech(b"\xe8\x03" * 1600))
        self.assertIsNone(gate.detect)

    def test_onnx_specific_missing_asset_exception_falls_back(self):
        class MissingOnnxAsset(Exception):
            pass
        with patch.dict(sys.modules, {"faster_whisper.vad": None}):
            gate = SileroGate()
        gate.detect = Mock(side_effect=MissingOnnxAsset())
        with patch("neve_ai.live.pcm_samples", return_value="samples"):
            self.assertTrue(gate.is_speech(b"\xe8\x03" * 16000))

    def test_vad_out_of_memory_is_not_swallowed(self):
        with patch.dict(sys.modules, {"faster_whisper.vad": None}):
            gate = SileroGate()
        gate.detect = Mock(side_effect=MemoryError())
        with patch("neve_ai.live.pcm_samples", return_value="samples"), self.assertRaises(MemoryError):
            gate.is_speech(b"pcm")

    def test_whisper_remains_transcribe_beam_one(self):
        asr = object.__new__(WhisperAsr)
        asr.model = Mock()
        asr.model.transcribe.return_value = ([], SimpleNamespace(language="en"))
        live = LiveSession(request(), AudioPipe(), asr, None, Mock(), vad=FakeVad(), samples=lambda x: "samples")
        live._process(AudioBlock(0, 0, 16000, b"\xe8\x03" * 16000))
        self.assertEqual("transcribe", asr.model.transcribe.call_args.kwargs["task"])
        self.assertEqual(1, asr.model.transcribe.call_args.kwargs["beam_size"])
        self.assertFalse(asr.model.transcribe.call_args.kwargs["vad_filter"])

    def test_rms_fallback_does_not_reenter_whisper_vad(self):
        asr = object.__new__(WhisperAsr)
        asr.model = Mock()
        asr.model.transcribe.return_value = ([], SimpleNamespace(language="en"))
        with patch.dict(sys.modules, {"faster_whisper.vad": None}):
            live = LiveSession(request(), AudioPipe(), asr, None, Mock(), vad=SileroGate(), samples=lambda x: "samples")
        live._process(AudioBlock(0, 0, 16000, b"\xe8\x03" * 16000))
        self.assertFalse(asr.model.transcribe.call_args.kwargs["vad_filter"])


class PollingAudioPipeTests(unittest.TestCase):
    def make_pipe(self):
        pipe = object.__new__(PollingPipe)
        pipe._raw, pipe._k32 = Mock(), Mock()
        pipe._ctypes, pipe._handle = ctypes, None
        pipe._closed, pipe._io_lock = threading.Event(), threading.Lock()
        return pipe

    def test_close_interrupts_idle_peek_loop(self):
        pipe = self.make_pipe()
        pipe._k32.PeekNamedPipe.return_value = 1
        result = []
        thread = threading.Thread(target=lambda: result.append(pipe.read(48)))
        thread.start()
        pipe.close()
        thread.join(1)
        self.assertFalse(thread.is_alive())
        self.assertEqual([b""], result)
        pipe._raw.close.assert_called_once()
        pipe._k32.ReadFile.assert_not_called()

    def test_reads_only_available_bytes(self):
        pipe = self.make_pipe()
        def peek(*args):
            args[4]._obj.value = 3
            return 1
        def read(handle, buffer, want, count, overlapped):
            self.assertEqual(3, want)
            ctypes.memmove(buffer, b"abc", 3)
            count._obj.value = 3
            return 1
        pipe._k32.PeekNamedPipe.side_effect = peek
        pipe._k32.ReadFile.side_effect = read
        self.assertEqual(b"abc", pipe.read(48))


class LiveControllerTests(unittest.TestCase):
    def setUp(self):
        self.events = []
        self.control = Controller(session(), self.events.append, FakeEngine)
        self.sequence = 0
        self.addCleanup(self.control.close)

    def send(self, kind, payload=None):
        self.sequence += 1
        return self.control.command(command(kind, payload, self.sequence))

    def test_start_live_excludes_start_file_load_unload(self):
        self.send("StartLive", request())
        for kind in ("StartLive", "TranscribeFile", "LoadModels", "UnloadModels"):
            self.send(kind, request())
            self.assertEqual("LiveBusy", self.events[-1]["payload"]["code"])
        self.assertEqual(1, len(self.control.engine.commands))

    def test_file_job_excludes_start_live(self):
        self.send("TranscribeFile", {"jobId": "job"})
        self.send("StartLive", request())
        self.assertEqual("LiveBusy", self.events[-1]["payload"]["code"])

    def test_invalid_start_does_not_create_or_unload_engine(self):
        for change in (dict(liveId=""), dict(liveId=" "), dict(liveId=1), dict(sourceLanguage="EN"),
                       dict(sourceLanguage=None), dict(targetLanguage=1), dict(audioPipe=None),
                       dict(audioPipe=dict(name="\\remote\\pipe", token=TOKEN)),
                       dict(audioPipe=dict(name="local", token="oops"))):
            self.send("StartLive", request(**change))
            self.assertEqual("InvalidRequest", self.events[-1]["payload"]["code"])
        self.assertIsNone(self.control.engine)

    def test_stop_sends_command_and_reports_count(self):
        self.send("StartLive", request())
        engine = self.control.engine
        self.send("StopLive", dict(liveId="live"))
        self.assertEqual(("StopLive", dict(liveId="live")), engine.commands[-1])
        engine.events.put(("LiveStopped", dict(liveId="live", cueCount=3)))
        engine.events.put(("_Complete", {}))
        self.control.poll()
        self.assertEqual(3, self.events[-1]["payload"]["cueCount"])
        self.assertIsNone(self.control.active)
        self.assertFalse(engine.closed)
        self.send("StopLive", dict(liveId="live"))
        self.assertEqual("LiveStopped", self.events[-1]["type"])

    def test_wrong_stop_and_cancel_leave_live_running(self):
        self.send("StartLive", request())
        for kind, payload in (("StopLive", dict(liveId="other")), ("CancelJob", dict(jobId="other"))):
            self.send(kind, payload)
            self.assertEqual("JobNotFound", self.events[-1]["payload"]["code"])
            self.assertFalse(self.control.engine.closed)

    def test_cancel_live_uses_interruptible_stop(self):
        self.send("StartLive", request())
        self.send("CancelJob", dict(jobId="live"))
        self.control.engine.events.put(("LiveStopped", dict(liveId="live", cueCount=2)))
        self.control.engine.events.put(("_Complete", {}))
        self.control.poll()
        self.assertEqual(["LiveStopped", "JobCancelled"], [e["type"] for e in self.events])

    def test_stop_timeout_reaps_model_and_emits_stopped(self):
        self.send("StartLive", request())
        engine = self.control.engine
        self.send("StopLive", dict(liveId="live"))
        self.control.stop_deadline = 0
        self.control.poll()
        self.assertTrue(engine.closed)
        self.assertEqual("LiveStopped", self.events[-2]["type"])
        self.assertEqual("ModelsUnloadedAfterCancel", self.events[-1]["payload"]["code"])

    def test_real_process_stops_uncooperative_live_in_under_one_second(self):
        engine = EngineProcess(blocking_live_child)
        self.control.engine_factory = lambda: engine
        self.send("StartLive", request())
        while engine.events.get(timeout=5)[0] != "_Blocking":
            pass
        started = time.monotonic()
        self.send("StopLive", dict(liveId="live"))
        while self.control.engine is not None and time.monotonic() - started < 1:
            self.control.poll()
            time.sleep(.005)
        self.assertIsNone(self.control.engine)
        self.assertLess(time.monotonic() - started, 1)
        self.assertEqual("LiveStopped", self.events[-2]["type"])

    def test_shutdown_stops_live_before_closing_engine(self):
        self.send("StartLive", request())
        engine = self.control.engine
        self.assertFalse(self.send("Shutdown"))
        self.assertTrue(engine.closed)
        self.assertEqual("StopLive", engine.commands[-1][0])

    def test_control_eof_stops_live(self):
        pipe, engines = DuplexFixture(), []
        def factory():
            engine = FakeEngine()
            engines.append(engine)
            return engine
        for msg in (command("Hello", {"token": TOKEN}, 0), command("StartLive", request())):
            pipe.incoming.put(encode(msg))
        pipe.incoming.put(b"")
        self.assertEqual(0, serve(pipe, TOKEN, factory))
        self.assertTrue(engines[0].closed)
        self.assertEqual("StopLive", engines[0].commands[-1][0])

    def test_concurrent_emit_has_atomic_ndjson_and_sequence(self):
        pipe = DuplexFixture()
        def send(message):
            data = memoryview(encode(message))
            while data:
                n = pipe.write(data)
                data = data[n:]
        controller = Controller(session(), send, FakeEngine)
        threads = [threading.Thread(target=lambda: [controller.emit("Warning", dict(code="x", message="中文"))
                                                   for _ in range(40)]) for _ in range(4)]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join()
        messages = list(read_frames(io.BytesIO(pipe.outgoing)))
        self.assertEqual(list(range(2, 162)), [m["sequence"] for m in messages])


class LiveEngineTests(unittest.TestCase):
    def start_engine(self, *, loaded=True, qwen=False, pipe=None, factory=None):
        self.parent, child = multiprocessing.Pipe()
        self.audio = pipe or AudioPipe()
        self.models = SimpleNamespace(asr=FakeAsr() if loaded else None, translator=None,
                                      deferred_translator={} if qwen else None, unload=Mock())
        self.opened = Mock(return_value=self.audio)
        def live_factory(*args, **kwargs):
            return LiveSession(*args, **kwargs, vad=FakeVad(), samples=lambda pcm: memoryview(pcm).cast("h"))
        self.thread = threading.Thread(target=_engine_main,
            args=(child, lambda: self.models, self.opened, factory or live_factory), daemon=True)
        self.thread.start()
        self.addCleanup(self.cleanup_engine)

    def cleanup_engine(self):
        if self.thread.is_alive():
            self.parent.send(("_Shutdown", {}))
            self.thread.join(2)
        self.parent.close()
        self.assertFalse(self.thread.is_alive())

    def receive(self):
        self.assertTrue(self.parent.poll(2), "Missing engine event")
        return self.parent.recv()

    def test_live_requires_loaded_asr(self):
        self.start_engine(loaded=False)
        self.parent.send(("StartLive", request()))
        kind, body = self.receive()
        self.assertEqual(("JobFailed", "ModelsNotLoaded"), (kind, body["code"]))
        self.assertEqual("live", body["liveId"])
        self.assertEqual("_Complete", self.receive()[0])
        self.opened.assert_not_called()

    def test_qwen_rejected_even_with_no_translation_target(self):
        self.start_engine(qwen=True)
        self.parent.send(("StartLive", request()))
        self.assertEqual("InvalidRequest", self.receive()[1]["code"])
        self.opened.assert_not_called()

    def test_token_first_then_start_stop_closes_audio(self):
        self.start_engine()
        self.parent.send(("StartLive", request()))
        self.assertEqual("LiveStarted", self.receive()[0])
        self.assertEqual((TOKEN + "\n").encode(), self.audio.written)
        self.opened.assert_called_once_with(request()["audioPipe"]["name"], timeout=.5)
        self.parent.send(("StopLive", dict(liveId="live")))
        started = time.monotonic()
        while self.receive()[0] != "LiveStopped":
            pass
        self.assertLess(time.monotonic() - started, 1)
        self.assertTrue(self.audio.closed)
        self.assertEqual("_Complete", self.receive()[0])
        self.assertIsNotNone(self.models.asr)

    def test_wrong_audio_token_rejected_by_host(self):
        self.start_engine(pipe=AudioPipe(expected="cd" * 32))
        self.parent.send(("StartLive", request()))
        self.assertEqual("JobFailed", self.receive()[0])
        self.assertTrue(self.audio.closed)
        self.assertEqual("_Complete", self.receive()[0])

    def test_audio_eof_reports_zero_cues_and_allows_next_live(self):
        self.start_engine()
        self.audio.incoming.put(b"")
        self.parent.send(("StartLive", request()))
        kinds = []
        while not kinds or kinds[-1] != "_Complete":
            kind, body = self.receive()
            kinds.append(kind)
            if kind == "LiveStopped":
                self.assertEqual(0, body["cueCount"])
        self.assertEqual("LiveStarted", kinds[0])
        self.audio = AudioPipe()
        self.opened.return_value = self.audio
        self.parent.send(("StartLive", request(liveId="next")))
        self.assertEqual(("LiveStarted", dict(liveId="next")), self.receive())

    def test_audio_open_failure_keeps_loaded_models(self):
        self.start_engine()
        self.opened.side_effect = OSError("private path")
        self.parent.send(("StartLive", request()))
        kind, body = self.receive()
        self.assertEqual("JobFailed", kind)
        self.assertNotIn("private path", repr(body))
        self.assertIsNotNone(self.models.asr)
        self.models.unload.assert_not_called()

    def test_broken_handshake_closes_pipe(self):
        audio = AudioPipe()
        audio.write = Mock(return_value=0)
        self.start_engine(pipe=audio)
        self.parent.send(("StartLive", request()))
        self.assertEqual("AudioProtocol", self.receive()[1]["code"])
        self.assertTrue(audio.closed)

    def test_shutdown_closes_audio_and_unloads(self):
        self.start_engine()
        self.parent.send(("StartLive", request()))
        self.assertEqual("LiveStarted", self.receive()[0])
        self.parent.send(("_Shutdown", {}))
        self.thread.join(2)
        self.assertFalse(self.thread.is_alive())
        self.assertTrue(self.audio.closed)
        self.models.unload.assert_called_once()


if __name__ == "__main__":
    unittest.main()
