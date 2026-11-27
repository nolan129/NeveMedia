import threading
import unittest

from neve_ai.asr import AudioChunk, Segment
from neve_ai.errors import Cancelled, WorkerError
from neve_ai.job import run_job
from neve_ai.mt import CachedTranslator, LANGUAGES, NllbTranslator, nllb_language, validate_translation


class FakeAsr:
    detected_language = "en"

    def __init__(self, segments=None):
        self.segments = segments if segments is not None else [Segment(0, 1, "hello")]

    def transcribe(self, chunk, language, beam_size, cancel):
        yield from self.segments


class FakeMt:
    def __init__(self, error=None):
        self.calls, self.error, self.closed = [], error, False

    def translate(self, text, source, target, context, cancel):
        self.calls.append((text, source, target, context))
        if self.error:
            raise self.error
        return "dịch " + text

    def close(self):
        self.closed = True


def decoder(request, cancel, progress):
    yield AudioChunk(None, 0, 10_000_000, 10_000_000)


def request(**overrides):
    return dict(dict(jobId="job", path="read-only.mp4", sourceLanguage="auto", targetLanguage=None, vad=True), **overrides)


class JobTests(unittest.TestCase):
    def run_fake(self, req=None, asr=None, mt=None, decode=decoder, cancel=None, clock=None):
        events = []
        kwargs = {"clock": clock} if clock else {}
        run_job(req or request(), asr or FakeAsr(), mt, lambda k, v: events.append((k, v)),
                cancel or threading.Event(), decode, **kwargs)
        return events

    def test_final_cue_contract(self):
        events = self.run_fake()
        cue = next(p["cue"] for k, p in events if k == "CueFinal")
        self.assertEqual((0, 1_000_000, "en", 1, "final", None),
                         (cue["startUs"], cue["endUs"], cue["sourceLanguage"], cue["revision"], cue["status"], cue["translatedText"]))
        self.assertEqual("JobDone", events[-1][0])
        self.assertEqual("en", events[-1][1]["detectedLanguage"])

    def test_streams_before_decode_finishes(self):
        events = []
        def streaming(req, cancel, progress):
            yield AudioChunk(None, 0, 2_000_000, 4_000_000)
            self.assertTrue(any(k == "CueFinal" for k, _ in events))
            yield AudioChunk(None, 2_000_000, 4_000_000, 4_000_000)
        run_job(request(), FakeAsr(), None, lambda k, p: events.append((k, p)), threading.Event(), streaming)
        self.assertEqual(2, events[-1][1]["cueCount"])

    def test_translation_error_keeps_pending(self):
        events = self.run_fake(request(targetLanguage="vi"), mt=FakeMt(RuntimeError("private transcript")))
        cue = next(p["cue"] for k, p in events if k == "CueFinal")
        self.assertEqual("translationPending", cue["status"])
        self.assertIsNone(cue["translatedText"])
        self.assertTrue(any(k == "Warning" for k, _ in events))
        self.assertNotIn("private transcript", repr(events))
        self.assertEqual("JobDone", events[-1][0])

    def test_missing_translation_engine_pending(self):
        events = self.run_fake(request(targetLanguage="vi"))
        self.assertTrue(any(k == "Warning" and p["code"] == "TranslatorMissing" for k, p in events))

    def test_empty_engine_translation_keeps_pending(self):
        class EmptyMt(FakeMt):
            def translate(self, *args):
                return ""
        events = self.run_fake(request(targetLanguage="vi"), mt=EmptyMt())
        self.assertEqual("translationPending", next(p["cue"]["status"] for k, p in events if k == "CueFinal"))

    def test_silence_still_reports_detected_language(self):
        events = self.run_fake(asr=FakeAsr([]))
        self.assertEqual("en", events[-1][1]["detectedLanguage"])

    def test_context_is_exactly_two_previous_cues(self):
        mt = FakeMt()
        segments = [Segment(i, i + 0.5, f"cue{i}") for i in range(5)]
        self.run_fake(request(targetLanguage="vi"), FakeAsr(segments), mt)
        self.assertEqual([0, 1, 2, 2, 2], [len(c[3]) for c in mt.calls])
        self.assertEqual(["cue2", "cue3"], [c["sourceText"] for c in mt.calls[-1][3]])

    def test_cancel_midway_keeps_previous_cues(self):
        cancel, events = threading.Event(), []
        def emit(k, p):
            events.append((k, p))
            if k == "CueFinal":
                cancel.set()
        run_job(request(), FakeAsr([Segment(0, 1, "one"), Segment(1, 2, "two")]), None,
                emit, cancel, decoder)
        self.assertEqual(1, sum(k == "CueFinal" for k, _ in events))
        self.assertEqual("JobCancelled", events[-1][0])
        self.assertFalse(any(k == "JobDone" for k, _ in events))

    def test_cancel_during_translation_preserves_final_asr(self):
        events = self.run_fake(request(targetLanguage="vi"), mt=FakeMt(Cancelled()))
        self.assertEqual("translationPending", next(p["cue"]["status"] for k, p in events if k == "CueFinal"))
        self.assertEqual("JobCancelled", events[-1][0])

    def test_cancel_before_decode(self):
        cancel = threading.Event()
        cancel.set()
        events = self.run_fake(cancel=cancel)
        self.assertEqual("JobCancelled", events[-1][0])
        self.assertFalse(any(k == "CueFinal" for k, _ in events))

    def test_progress_throttled_10hz(self):
        tick = [0.0]
        def clock():
            tick[0] += 0.01
            return tick[0]
        stamps, events = [], []
        def emit(k, p):
            events.append((k, p))
            if k == "JobProgress":
                stamps.append(tick[0])
        segments = [Segment(i / 10, (i + 1) / 10, f"word{i}") for i in range(100)]
        run_job(request(), FakeAsr(segments), None, emit, threading.Event(), decoder, clock)
        self.assertTrue(all(b - a >= 0.1 - 1e-9 for a, b in zip(stamps, stamps[1:])))
        self.assertTrue(all(0 <= p["fraction"] <= 1 and p["realtimeFactor"] >= 0 for k, p in events if k == "JobProgress"))

    def test_silence_finishes_zero_cues(self):
        events = self.run_fake(asr=FakeAsr([]))
        self.assertEqual(0, events[-1][1]["cueCount"])

    def test_out_of_memory_safe_error(self):
        events = self.run_fake(request(targetLanguage="vi"), mt=FakeMt(RuntimeError("CUDA out of memory private")))
        self.assertEqual("JobFailed", events[-1][0])
        self.assertEqual("OutOfMemory", events[-1][1]["code"])
        self.assertNotIn("private", repr(events))

    def test_invalid_time_range(self):
        self.assertEqual("InvalidRequest", self.run_fake(request(startUs=2, endUs=1))[-1][1]["code"])

    def test_negative_track(self):
        self.assertEqual("InvalidRequest", self.run_fake(request(audioStreamIndex=-1))[-1][1]["code"])

    def test_vad_required(self):
        self.assertEqual("InvalidRequest", self.run_fake(request(vad=False))[-1][1]["code"])

    def test_only_beam_one(self):
        self.assertEqual("InvalidRequest", self.run_fake(request(beamSize=2))[-1][1]["code"])

    def test_no_models(self):
        events = []
        run_job(request(), None, None, lambda k, p: events.append((k, p)), threading.Event(), decoder)
        self.assertEqual("ModelsNotLoaded", events[-1][1]["code"])

    def test_decode_error_redacted(self):
        def broken(*args):
            raise RuntimeError("private path and content")
        events = self.run_fake(decode=broken)
        self.assertEqual("JobFailed", events[-1][0])
        self.assertNotIn("private path", repr(events))

    def test_empty_file_duration_no_division_by_zero(self):
        events = self.run_fake(decode=lambda *args: iter(()))
        self.assertEqual(0.0, events[-1][1]["realtimeFactor"])


class TranslationTests(unittest.TestCase):
    def test_language_mapping(self):
        expected = dict(zh="zho_Hans", en="eng_Latn", vi="vie_Latn", ja="jpn_Jpan", ko="kor_Hang",
                        fr="fra_Latn", de="deu_Latn", es="spa_Latn", ru="rus_Cyrl", th="tha_Thai", id="ind_Latn")
        for source, target in expected.items():
            with self.subTest(source=source):
                self.assertEqual(target, nllb_language(source))
        self.assertEqual(expected, LANGUAGES)

    def test_unsupported_language(self):
        with self.assertRaises(WorkerError):
            nllb_language("auto")

    def test_cache_key_source_target_text(self):
        engine, cancel = FakeMt(), threading.Event()
        translator = CachedTranslator(engine)
        for source, target in [("en", "vi"), ("en", "vi"), ("zh", "vi"), ("en", "fr")]:
            translator.translate("hello", source, target, [], cancel)
        self.assertEqual(3, len(engine.calls))

    def test_cache_eviction(self):
        engine, cancel = FakeMt(), threading.Event()
        translator = CachedTranslator(engine, capacity=1)
        for text in ["a", "b", "a"]:
            translator.translate(text, "en", "vi", [], cancel)
        self.assertEqual(3, len(engine.calls))

    def test_same_language_no_inference(self):
        engine = FakeMt()
        value = CachedTranslator(engine).translate("original", "vi", "vi", [], threading.Event())
        self.assertEqual("original", value)
        self.assertEqual([], engine.calls)

    def test_cache_close(self):
        engine = FakeMt()
        translator = CachedTranslator(engine)
        translator.translate("a", "en", "vi", [], threading.Event())
        translator.close()
        self.assertEqual(0, len(translator.cache))
        self.assertTrue(engine.closed)

    def test_failed_translation_not_cached(self):
        engine = FakeMt(RuntimeError())
        translator = CachedTranslator(engine)
        for _ in range(2):
            with self.assertRaises(RuntimeError):
                translator.translate("a", "en", "vi", [], threading.Event())
        self.assertEqual(2, len(engine.calls))

    def test_number_change_rejected(self):
        with self.assertRaises(WorkerError):
            validate_translation("2026", "226")

    def test_number_addition_rejected(self):
        with self.assertRaises(WorkerError):
            validate_translation("hello", "xin chào 1")

    def test_name_change_rejected(self):
        with self.assertRaises(WorkerError):
            validate_translation("NeveMedia version 2026", "ứng dụng version 2026")

    def test_names_numbers_retained(self):
        self.assertEqual("NeveMedia năm 2026", validate_translation("NeveMedia year 2026", "NeveMedia năm 2026"))

    def test_empty_translation_rejected(self):
        with self.assertRaises(WorkerError):
            validate_translation("hello", " ")

    def test_adapter_ignores_context_and_forces_only_the_language_prefix(self):
        class Tokenizer:
            eos_token = "</s>"
            src_lang = None
            def encode(self, text, **kwargs):
                return text.split()
            def convert_ids_to_tokens(self, ids):
                return ids
            def convert_tokens_to_ids(self, tokens):
                return tokens
            def decode(self, tokens, **kwargs):
                return " ".join(tokens)
        class Model:
            def translate_batch(self, inputs, **kwargs):
                self.inputs, self.kwargs = inputs, kwargs
                return [type("Result", (), {"hypotheses": [kwargs["target_prefix"][0] + ["new", "translation"]]})()]
        adapter = NllbTranslator.__new__(NllbTranslator)
        adapter.tokenizer, adapter.model = Tokenizer(), Model()
        context = [dict(sourceText="old source " + str(i), translatedText="old target " + str(i), sourceLanguage="en") for i in range(3)]
        result = adapter.translate("current cue", "en", "vi", context, threading.Event())
        self.assertEqual("new translation", result)
        self.assertEqual("eng_Latn", adapter.tokenizer.src_lang)
        self.assertEqual("vie_Latn", adapter.model.kwargs["target_prefix"][0][0])
        # Regression (measured on the real NLLB model): forcing previous translations as a target prefix corrupted the
        # start of later cues (dropped syllables, empty output, a repeated hallucinated opening). Context must not be encoded.
        self.assertEqual(["vie_Latn"], adapter.model.kwargs["target_prefix"][0])
        self.assertEqual(["eng_Latn", "current", "cue", "</s>"], adapter.model.inputs[0])
        self.assertEqual(1, adapter.model.kwargs["beam_size"])


if __name__ == "__main__":
    unittest.main()
