import tempfile
import threading
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

from neve_ai.errors import Cancelled, WorkerError
from neve_ai.models import ModelStore
from neve_ai.mt import CachedTranslator
from neve_ai.protocol import Controller, dispatch
from neve_ai.text import translate_text
from test_protocol import FakeEngine, command, session


class TextTests(unittest.TestCase):
    def setUp(self):
        self.cancel = threading.Event()
        self.engine = Mock()
        self.engine.translate.side_effect = lambda text, source, target, context, cancel: text
        self.translator = CachedTranslator(self.engine)

    def request(self, **changes):
        return dict(dict(jobId="text-job", texts=["hello", "world"], sourceLanguage="en", targetLanguage="vi"), **changes)

    def test_dispatch_preserves_order_and_does_not_require_asr(self):
        events = []
        dispatch("TranslateText", self.request(), Mock(translator=self.translator),
                 lambda *e: events.append(e), self.cancel)
        self.assertEqual([("TextTranslated", {"translations": ["hello", "world"]})], events)
        self.assertEqual([], self.engine.translate.call_args_list[0].args[3])

    def test_auto_detects_each_paragraph(self):
        translate_text(self.request(texts=["hello", "你好", "xin chào bạn"], sourceLanguage="auto", targetLanguage="fr"), self.translator, self.cancel)
        self.assertEqual(["en", "zh", "vi"], [c.args[1] for c in self.engine.translate.call_args_list])

    def test_explicit_source_and_vietnamese_to_english(self):
        result = translate_text(self.request(texts=["xin chào"], sourceLanguage="vi", targetLanguage="en"), self.translator, self.cancel)
        self.assertEqual(["xin chào"], result["translations"])
        self.assertEqual(("vi", "en"), self.engine.translate.call_args.args[1:3])

    def test_invalid_requests(self):
        for changes in [dict(texts=[]), dict(texts="hello"), dict(texts=[None]), dict(texts=[" "]),
                        dict(texts=["x"] * 65), dict(texts=["x" * 32769]),
                        dict(sourceLanguage=None), dict(targetLanguage="auto"), dict(sourceLanguage="unknown")]:
            with self.subTest(changes=changes), self.assertRaises(WorkerError):
                translate_text(self.request(**changes), self.translator, self.cancel)
        self.engine.translate.assert_not_called()

    def test_missing_loaded_model_is_clear(self):
        with self.assertRaises(WorkerError) as error:
            translate_text(self.request(), None, self.cancel)
        self.assertEqual("ModelsNotLoaded", error.exception.code)
        self.assertIn("NLLB-600M", str(error.exception))

    def test_failure_does_not_return_partial_result(self):
        self.engine.translate.side_effect = ["hello", WorkerError("TranslationEmpty", "empty")]
        with self.assertRaises(WorkerError):
            translate_text(self.request(), self.translator, self.cancel)

    def test_reuses_number_validation(self):
        self.engine.translate.return_value = "wrong"
        self.engine.translate.side_effect = None
        with self.assertRaises(WorkerError) as error:
            translate_text(self.request(texts=["hello 42"]), self.translator, self.cancel)
        self.assertEqual("TranslationNumbersChanged", error.exception.code)

    def test_cancel_during_inference_discards_result(self):
        def infer(*args):
            self.cancel.set()
            return "hello"
        self.engine.translate.side_effect = infer
        with self.assertRaises(Cancelled):
            translate_text(self.request(), self.translator, self.cancel)
        self.assertEqual(1, self.engine.translate.call_count)

    def test_load_text_translator_releases_old_models_without_asr(self):
        with tempfile.TemporaryDirectory() as directory, patch("neve_ai.models.configure_cuda"):
            for name in ("model.bin", "tokenizer.json"):
                (Path(directory) / name).write_text("fake")
            factory = Mock(return_value=self.engine)
            asr_factory = Mock(side_effect=AssertionError("ASR must not load"))
            store = ModelStore(asr_factory=asr_factory, mt_factory=factory)
            old_asr, old_mt = Mock(), Mock()
            store.asr, store.translator = old_asr, old_mt
            spec = dict(id="nllb", path=directory, kind="nllb", device="cpu", computeType="int8")
            events = []
            dispatch("LoadTextTranslator", dict(translator=spec), store, lambda *e: events.append(e), self.cancel)
            self.assertEqual("ModelsLoaded", events[0][0])
            self.assertIsNone(store.asr)
            old_asr.close.assert_called_once()
            old_mt.close.assert_called_once()
            asr_factory.assert_not_called()
            factory.assert_called_once_with(spec)
            store.unload()
            self.engine.close.assert_called_once()

    def test_missing_files_and_qwen_rejected_before_loading(self):
        with tempfile.TemporaryDirectory() as directory:
            factory = Mock()
            store = ModelStore(mt_factory=factory)
            for kind, expected in [("nllb", "ModelMissing"), ("qwen", "InvalidRequest")]:
                with self.assertRaises(WorkerError) as error:
                    store.load_text_translator(dict(translator=dict(path=directory, kind=kind, device="cpu", computeType="int8")))
                self.assertEqual(expected, error.exception.code)
            factory.assert_not_called()

    def test_controller_routes_and_cancels_text_job(self):
        events, engine = [], FakeEngine()
        controller = Controller(session(), events.append, lambda: engine)
        controller.command(command("TranslateText", self.request()))
        self.assertEqual("TranslateText", engine.commands[0][0])
        controller.command(command("CancelJob", dict(jobId="text-job"), sequence=2))
        self.assertTrue(engine.closed)
        self.assertIn("JobCancelled", [e["type"] for e in events])
