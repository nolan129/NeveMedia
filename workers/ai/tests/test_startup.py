"""Offline startup regressions: no downloads, model weights or GPU inference."""

import io
import multiprocessing
import os
from pathlib import Path
import queue
import subprocess
import sys
import tempfile
import textwrap
import threading
import unittest
from types import SimpleNamespace
from unittest.mock import Mock, patch

from neve_ai.errors import Cancelled, WorkerError
from neve_ai.models import ModelStore
from neve_ai.mt import NllbTranslator, split_sentences
from neve_ai.protocol import Controller, _engine_main, encode, read_frames, serve
from neve_ai.warmup import MODULES, Warmup
from test_protocol import DuplexFixture, FakeEngine, TOKEN, command, session


class NllbTokenizerTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.spec = dict(path=self.directory.name, device="cpu", computeType="int8")
        self.tokenizer = Mock()
        self.tokenizer.encode.return_value = SimpleNamespace(tokens=["hello", "world"])
        self.tokenizer.token_to_id.side_effect = {"xin": 4, "chào": 5, "</s>": 2}.__getitem__
        self.tokenizer.decode.return_value = " xin chào "
        self.model = Mock()
        self.model.translate_batch.return_value = [SimpleNamespace(hypotheses=[["vie_Latn", "xin", "chào", "</s>"]])]
        self.factory = Mock(return_value=self.model)
        self.engine = NllbTranslator(self.spec, tokenizer=self.tokenizer, model_factory=self.factory)
        self.cancel = threading.Event()
        self.addCleanup(self.engine.close)

    def translate(self, text="hello world"):
        return self.engine.translate(text, "en", "vi", [], self.cancel)

    def test_local_tokenizer_json_factory(self):
        path = Path(self.directory.name) / "tokenizer.json"
        path.write_text("{}", encoding="utf-8")
        loader = Mock(return_value=self.tokenizer)
        with patch.dict(sys.modules, {"tokenizers": SimpleNamespace(Tokenizer=SimpleNamespace(from_file=loader)),
                                      "ctranslate2": SimpleNamespace(Translator=self.factory), "transformers": None}):
            engine = NllbTranslator(self.spec)
        self.addCleanup(engine.close)
        loader.assert_called_once_with(str(path))
        self.factory.assert_called_with(self.spec["path"], device="cpu", compute_type="int8", inter_threads=1, intra_threads=4)

    def test_missing_tokenizer_is_model_missing_before_native_load(self):
        with patch.dict(sys.modules, {"tokenizers": None, "ctranslate2": None}), self.assertRaises(WorkerError) as error:
            NllbTranslator(self.spec)
        self.assertEqual("ModelMissing", error.exception.code)
        self.assertIn("tokenizer.json", str(error.exception))

    def test_exact_source_tokens_and_decoded_ids(self):
        self.assertEqual("xin chào", self.translate())
        self.tokenizer.encode.assert_called_once_with("hello world", add_special_tokens=False)
        self.model.translate_batch.assert_called_once_with([["eng_Latn", "hello", "world", "</s>"]],
            target_prefix=[["vie_Latn"]], beam_size=1, max_input_length=512, max_decoding_length=256)
        self.assertEqual([("xin",), ("chào",), ("</s>",)], [c.args for c in self.tokenizer.token_to_id.call_args_list])
        self.tokenizer.decode.assert_called_once_with([4, 5, 2], skip_special_tokens=True)

    def test_every_sentence_is_translated_in_one_batch(self):
        # Given "How's it feel, Bruce? Feels awful good." as one input, the real model answers only the first sentence.
        self.tokenizer.encode.side_effect = lambda text, **_: SimpleNamespace(tokens=text.split())
        self.tokenizer.decode.side_effect = ["- Cảm giác thế nào, Bruce?", "Rất tốt."]
        self.model.translate_batch.side_effect = lambda batch, **_: [
            SimpleNamespace(hypotheses=[["vie_Latn", "xin", "</s>"]]) for _ in batch]
        self.assertEqual("Cảm giác thế nào, Bruce? Rất tốt.", self.translate("How's it feel, Bruce? Feels awful good."))
        self.model.translate_batch.assert_called_once()
        self.assertEqual([["eng_Latn", "How's", "it", "feel,", "Bruce?", "</s>"], ["eng_Latn", "Feels", "awful", "good.", "</s>"]],
                         self.model.translate_batch.call_args.args[0])
        self.assertEqual([["vie_Latn"]] * 2, self.model.translate_batch.call_args.kwargs["target_prefix"])

    def test_sentence_splitting(self):
        for text, expected in (
                ("Yes, sir. Now!  Go on?", ["Yes, sir.", "Now!", "Go on?"]),
                ("Mr. Smith met Dr. Lee at 4 p.m. yesterday.", ["Mr. Smith met Dr. Lee at 4 p.m. yesterday."]),
                ("The U.S. Army has No. 5. No. I mean it.", ["The U.S. Army has No. 5.", "No.", "I mean it."]),
                ("Well... you know. He said \"Stop!\" Then he left.", ["Well... you know.", "He said \"Stop!\"", "Then he left."]),
                ("It costs 3.50 now", ["It costs 3.50 now"]), ("So do I. You too.", ["So do I.", "You too."]),
                ("你好。你是谁？“走吧！”他说", ["你好。", "你是谁？", "“走吧！”", "他说"]), ("...", ["..."]), ("  ", [])):
            with self.subTest(text=text):
                self.assertEqual(expected, split_sentences(text))

    def test_384_tokens_allowed_385_rejected(self):
        self.tokenizer.encode.return_value = SimpleNamespace(tokens=["word"] * 384)
        self.translate()
        self.assertEqual(386, len(self.model.translate_batch.call_args.args[0][0]))
        self.tokenizer.encode.return_value = SimpleNamespace(tokens=["word"] * 385)
        with self.assertRaises(WorkerError) as error:
            self.translate()
        self.assertEqual("TranslationTooLong", error.exception.code)
        self.assertEqual(1, self.model.translate_batch.call_count)

    def test_truncation_and_language_prefix_mismatch(self):
        for hypothesis, code in ((["vie_Latn"] + ["xin"] * 255, "TranslationTruncated"),
                                 (["fra_Latn", "xin"], "TranslationContextMismatch"),
                                 ([], "TranslationContextMismatch")):
            with self.subTest(code=code), self.assertRaises(WorkerError) as error:
                self.model.translate_batch.return_value = [SimpleNamespace(hypotheses=[hypothesis])]
                self.translate()
            self.assertEqual(code, error.exception.code)
        self.tokenizer.decode.assert_not_called()

    def test_cancel_after_native_call_does_not_decode(self):
        def translate(*args, **kwargs):
            self.cancel.set()
            return [SimpleNamespace(hypotheses=[["vie_Latn", "xin"]])]
        self.model.translate_batch.side_effect = translate
        with self.assertRaises(Cancelled):
            self.translate()
        self.tokenizer.decode.assert_not_called()

    def test_close_idempotent(self):
        self.engine.close()
        self.engine.close()
        self.model.unload_model.assert_called_once_with()

    def test_real_tokenizer_json_without_special_token_postprocessing(self):
        try:
            from tokenizers import Tokenizer, decoders, models, pre_tokenizers, processors
        except ImportError:
            self.skipTest("Runtime chưa có tokenizers; API đã được kiểm bằng fake.")
        tokenizer = Tokenizer(models.WordLevel({"<unk>": 0, "eng_Latn": 1, "</s>": 2,
                                              "hello": 3, "world": 4, "xin": 5, "chào": 6}, unk_token="<unk>"))
        tokenizer.pre_tokenizer = pre_tokenizers.Whitespace()
        tokenizer.decoder = decoders.WordPiece(prefix="##", cleanup=False)
        tokenizer.add_special_tokens(["eng_Latn", "</s>"])
        tokenizer.post_processor = processors.TemplateProcessing(single="eng_Latn $A </s>",
                                                                special_tokens=[("eng_Latn", 1), ("</s>", 2)])
        tokenizer.save(str(Path(self.directory.name) / "tokenizer.json"))
        engine = NllbTranslator(self.spec, model_factory=self.factory)
        self.addCleanup(engine.close)
        self.assertEqual("xin chào", engine.translate("hello world", "en", "vi", [], self.cancel))
        self.assertEqual([["eng_Latn", "hello", "world", "</s>"]], self.model.translate_batch.call_args.args[0])


class WarmupTests(unittest.TestCase):
    def test_background_imports_once_and_no_weights(self):
        events, entered, release = queue.Queue(), threading.Event(), threading.Event()
        def importing(name):
            if name == MODULES[0]:
                entered.set()
                if not release.wait(2):
                    raise RuntimeError("Test warmup timed out")
        warmup = Warmup(lambda k, p: events.put((k, p)))
        with patch("neve_ai.warmup.configure_cuda") as cuda, patch("neve_ai.live.SileroGate") as gate, \
                patch("neve_ai.warmup.importlib.import_module", side_effect=importing) as imports:
            try:
                warmup.start()
                self.assertTrue(entered.wait(1))
                self.assertFalse(warmup.done.is_set())
                warmup.start()
                self.assertTrue(events.empty())
            finally:
                release.set()
                self.assertTrue(warmup.done.wait(2))
            first = events.get_nowait()
            warmup.start()
            self.assertEqual(first, events.get_nowait())
            cuda.assert_called_once_with()
            gate.assert_called_once_with()
            self.assertEqual(list(MODULES), [call.args[0] for call in imports.call_args_list])
        self.assertEqual("_WarmedUp", first[0])
        self.assertGreaterEqual(first[1]["seconds"], 0)
        self.assertNotIn("failed", first[1])

    def test_import_or_cuda_failure_warns_and_always_releases_barrier(self):
        for broken in ("numpy", "configure_cuda"):
            with self.subTest(broken=broken):
                events = []
                def importing(name):
                    if name == broken:
                        raise ImportError("private runtime path")
                warmup = Warmup(lambda k, p: events.append((k, p)))
                with patch("neve_ai.warmup.configure_cuda", side_effect=OSError("private path") if broken == "configure_cuda" else None), \
                        patch("neve_ai.live.SileroGate"), \
                        patch("neve_ai.warmup.importlib.import_module", side_effect=importing) as imports:
                    warmup.start()
                    self.assertTrue(warmup.done.wait(2))
                self.assertEqual(["_WarmupWarning", "_WarmedUp"], [k for k, p in events])
                self.assertTrue(events[-1][1]["failed"])
                self.assertEqual(len(MODULES), imports.call_count)
                self.assertNotIn("private", repr(events))

    def test_loadmodels_waits_for_warmup_in_same_engine(self):
        parent, child = multiprocessing.Pipe()
        entered, release = threading.Event(), threading.Event()
        loaded = threading.Event()
        store = SimpleNamespace(unload=Mock(), load=Mock(side_effect=lambda p: (loaded.set() or {"ok": True})))
        def importing(name):
            if name == MODULES[0]:
                entered.set()
                if not release.wait(3):
                    raise RuntimeError("Test warmup timed out")
        thread = threading.Thread(target=_engine_main, args=(child, lambda: store), daemon=True)
        with patch("neve_ai.warmup.configure_cuda"), patch("neve_ai.live.SileroGate"), \
                patch("neve_ai.warmup.importlib.import_module", side_effect=importing):
            thread.start()
            try:
                parent.send(("Warmup", {}))
                self.assertTrue(entered.wait(1))
                parent.send(("LoadModels", {}))
                self.assertFalse(loaded.wait(.05))
                release.set()
                for expected in ("_WarmedUp", "ModelsLoaded", "_Complete"):
                    self.assertTrue(parent.poll(2))
                    self.assertEqual(expected, parent.recv()[0])
                self.assertTrue(loaded.is_set())
            finally:
                release.set()
                parent.send(("_Shutdown", {}))
                thread.join(2)
                parent.close()
        self.assertFalse(thread.is_alive())
        store.load.assert_called_once_with({})


class WarmupControllerTests(unittest.TestCase):
    def setUp(self):
        self.events = []
        self.control = Controller(session(), self.events.append, FakeEngine)
        self.addCleanup(self.control.close)

    def test_warmup_stays_idle_and_allows_loadmodels(self):
        warm = command("Warmup")
        load = command("LoadModels", sequence=2)
        self.control.command(warm)
        self.assertIsNone(self.control.active)  # Warmup must not extend the host's busy/idle lease.
        self.control.command(load)
        self.assertEqual([("Warmup", {}), ("LoadModels", {})], self.control.engine.commands)
        self.control.engine.events.put(("_WarmedUp", {"seconds": 1.2}))
        self.control.poll()
        self.assertIs(load, self.control.active)  # Warmup completion cannot clear another command.
        self.assertEqual(warm["messageId"], self.events[-1]["correlationId"])
        self.control.engine.events.put(("ModelsLoaded", {"ok": True}))
        self.control.engine.events.put(("_Complete", {}))
        self.control.poll()
        self.assertIsNone(self.control.active)
        self.assertEqual(load["messageId"], self.events[-1]["correlationId"])

    def test_repeated_requests_share_work_then_reply_from_cache(self):
        commands = [command("Warmup", sequence=i) for i in range(1, 4)]
        for cmd in commands[:2]:
            self.control.command(cmd)
        self.assertEqual([("Warmup", {})], self.control.engine.commands)
        self.control.engine.events.put(("_WarmedUp", {"seconds": .1}))
        self.control.poll()
        self.control.command(commands[2])
        self.assertEqual([("Warmup", {})], self.control.engine.commands)
        self.assertEqual([c["messageId"] for c in commands], [e["correlationId"] for e in self.events])
        self.assertEqual(["WarmedUp"] * 3, [e["type"] for e in self.events])

    def test_failure_is_warning_and_warmedup_not_jobfailed(self):
        self.control.command(command("Warmup"))
        self.control.engine.events.put(("_WarmupWarning", dict(code="WarmupFailed", message="Không đủ thư viện AI.")))
        self.control.engine.events.put(("_WarmedUp", dict(seconds=.2, failed=True)))
        self.control.poll()
        self.assertEqual(["Warning", "WarmedUp"], [e["type"] for e in self.events])
        self.assertTrue(self.events[-1]["payload"]["failed"])

    def test_crash_or_factory_failure_clears_warmup_without_jobfailed(self):
        for factory_failure in (False, True):
            with self.subTest(factory_failure=factory_failure):
                events = []
                factory = Mock(side_effect=OSError()) if factory_failure else FakeEngine
                control = Controller(session(), events.append, factory)
                control.command(command("Warmup"))
                if not factory_failure:
                    control.engine.events.put(("_Exited", {}))
                    control.poll()
                self.assertEqual(["Warning", "WarmedUp"], [e["type"] for e in events])
                self.assertTrue(events[-1]["payload"]["failed"])
                self.assertIsNone(control.engine)
                self.assertEqual([], control.warmup_commands)

    def test_engine_replacement_invalidates_warmup_cache(self):
        self.control.command(command("Warmup"))
        self.control.engine.events.put(("_WarmedUp", {"seconds": 1}))
        self.control.poll()
        old = self.control.engine
        self.control.close()
        self.control.command(command("Warmup", sequence=2))
        self.assertIsNot(old, self.control.engine)
        self.assertEqual([("Warmup", {})], self.control.engine.commands)

    def test_warmup_send_failure_does_not_lose_active_job_failure(self):
        active = command("TranscribeFile", {"jobId": "job"})
        warm = command("Warmup", sequence=2)
        self.control.command(active)
        engine = self.control.engine
        engine.submit = Mock(side_effect=BrokenPipeError())
        self.control.command(warm)
        self.assertTrue(engine.closed)
        self.assertEqual(["Warning", "WarmedUp", "JobFailed"], [e["type"] for e in self.events])
        self.assertEqual(active["messageId"], self.events[-1]["correlationId"])
        self.assertEqual("job", self.events[-1]["payload"]["jobId"])
        self.assertEqual(warm["messageId"], self.events[1]["correlationId"])

    def test_handshake_and_shutdown_do_not_wait_for_pending_warmup(self):
        pipe = DuplexFixture()
        engines = []
        def factory():
            engine = FakeEngine()  # Pending imports never complete.
            engines.append(engine)
            return engine
        for msg in (command("Hello", {"token": TOKEN}, 0), command("Warmup"), command("Shutdown", sequence=2)):
            pipe.incoming.put(encode(msg))
        pipe.incoming.put(b"")
        self.assertEqual(0, serve(pipe, TOKEN, factory))
        events = list(read_frames(io.BytesIO(pipe.outgoing)))
        self.assertEqual(["Hello", "WorkerReady"], [e["type"] for e in events[:2]])
        self.assertTrue(engines[0].closed)


class StartupIntegrationTests(unittest.TestCase):
    def test_loadmodels_timings_preserve_existing_fields(self):
        with tempfile.TemporaryDirectory() as directory, \
                patch("neve_ai.models.configure_cuda"), patch("neve_ai.models.gpu_info", return_value=(None, None, 42)):
            store = ModelStore(asr_factory=Mock(), mt_factory=Mock())
            self.addCleanup(store.unload)
            spec = dict(path=directory, device="cpu", computeType="int8")
            result = store.load(dict(asr=spec, translator=spec))
        self.assertEqual(42, result["vramMiB"])
        self.assertEqual({key: result[key] for key in ("asrLoadSeconds", "translatorLoadSeconds")}, result["timings"])
        self.assertTrue(all(value >= 0 for value in result["timings"].values()))

    def test_subprocess_nllb_asr_live_and_warmup_do_not_import_transformers(self):
        script = textwrap.dedent('''
            import importlib.abc
            import importlib.util
            import sys
            if any(importlib.util.find_spec(name) is None for name in
                   ("ctranslate2", "faster_whisper", "onnxruntime", "tokenizers", "av", "numpy")):
                sys.exit(77)
            class Block(importlib.abc.MetaPathFinder):
                def find_spec(self, fullname, path=None, target=None):
                    if fullname == "transformers" or fullname.startswith("transformers."):
                        raise AssertionError("Unexpected transformers import")
            sys.meta_path.insert(0, Block())
            from neve_ai.runtime import configure_cuda
            configure_cuda()
            import ctranslate2
            import faster_whisper
            import faster_whisper.vad
            import neve_ai.live
            from neve_ai.asr import WhisperAsr
            from neve_ai.mt import NllbTranslator
            from neve_ai.warmup import Warmup
            from tokenizers import Tokenizer, models
            from types import SimpleNamespace
            from unittest.mock import Mock, patch
            import tempfile
            from pathlib import Path
            with tempfile.TemporaryDirectory() as directory:
                Tokenizer(models.WordLevel({"<unk>": 0}, unk_token="<unk>")).save(str(Path(directory) / "tokenizer.json"))
                spec = dict(path=directory, device="cpu", computeType="int8")
                with patch.object(ctranslate2, "Translator", return_value=Mock()), \\
                        patch.object(faster_whisper, "WhisperModel", return_value=SimpleNamespace(model=Mock())):
                    nllb = NllbTranslator(spec)
                    asr = WhisperAsr(spec)
                    nllb.close()
                    asr.close()
            events = []
            warmup = Warmup(lambda k, p: events.append((k, p)))
            warmup.start()
            assert warmup.done.wait(30), "Warmup timed out"
            assert events[-1][0] == "_WarmedUp" and not events[-1][1].get("failed"), events
            assert not any(name == "transformers" or name.startswith("transformers.") for name in sys.modules)
        ''')
        result = subprocess.run([sys.executable, "-B", "-c", script], cwd=Path(__file__).resolve().parents[1],
                                env=dict(os.environ, HF_HUB_OFFLINE="1", PYTHONDONTWRITEBYTECODE="1"),
                                capture_output=True, text=True, timeout=60,
                                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        if result.returncode == 77:
            self.skipTest("Runtime chưa đủ thư viện native; các đường gọi đã được kiểm bằng fake.")
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
