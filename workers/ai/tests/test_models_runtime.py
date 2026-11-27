import hashlib
import importlib.metadata
from pathlib import Path
import subprocess
import tempfile
import threading
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from neve_ai.errors import Cancelled, WorkerError, failure
from neve_ai.models import ModelStore, download_model, inventory, validate_download
from neve_ai.runtime import configure_cuda, gpu_info, probe_runtime, version


def download_request(directory, **changes):
    return dict(dict(modelId="model", repository="owner/model", revision="abc123def456", targetDir=directory), **changes)


class ModelsTests(unittest.TestCase):
    def test_fixed_commit(self):
        validate_download(download_request("unused", revision="a" * 40))

    def test_fixed_tag(self):
        validate_download(download_request("unused", revision="v1.2.3"))

    def test_moving_revisions_rejected(self):
        for rev in [None, "main", "master", "HEAD", "latest", "../bad", "refs/heads/main"]:
            with self.subTest(revision=rev), self.assertRaises(WorkerError):
                validate_download(download_request("unused", revision=rev))

    def test_repository_url_rejected(self):
        with self.assertRaises(WorkerError):
            validate_download(download_request("unused", repository="https://evil/model"))

    def test_patterns_traversal_rejected(self):
        with self.assertRaises(WorkerError):
            validate_download(download_request("unused", allowPatterns=["../secret"]))

    def test_inventory_hashes_and_ignores_hub_cache(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "model.bin").write_bytes(b"weights")
            (root / ".cache").mkdir()
            (root / ".cache" / "metadata").write_text("not model")
            files = inventory(root, threading.Event())
            self.assertEqual([dict(name="model.bin", bytes=7, sha256=hashlib.sha256(b"weights").hexdigest())], files)

    def test_inventory_cancel(self):
        with tempfile.TemporaryDirectory() as directory:
            (Path(directory) / "file.bin").write_bytes(b"1")
            cancel = threading.Event()
            cancel.set()
            with self.assertRaises(Cancelled):
                inventory(directory, cancel)

    def test_empty_download_not_ready(self):
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaises(WorkerError):
                inventory(directory, threading.Event())

    def test_existing_model_not_overwritten(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "saved.bin"
            path.write_bytes(b"saved")
            with self.assertRaises(WorkerError):
                download_model(download_request(directory), lambda *args: None, threading.Event(), lambda **kwargs: None)
            self.assertEqual(b"saved", path.read_bytes())

    def test_fake_snapshot_progress_hash_and_revision(self):
        events = []
        with tempfile.TemporaryDirectory() as directory:
            def snapshot(**kwargs):
                self.assertEqual("v1.2.3", kwargs["revision"])
                self.assertEqual(["*.bin"], kwargs["allow_patterns"])
                self.assertNotIn("trust_remote_code", kwargs)
                cls = kwargs["tqdm_class"]
                with cls(total=7, unit="B", name="huggingface_hub.snapshot_download") as progress:
                    (Path(directory) / "model.bin").write_bytes(b"weights")
                    progress.update(7)
            download_model(download_request(directory, revision="v1.2.3", allowPatterns=["*.bin"]),
                           lambda k, p: events.append((k, p)), threading.Event(), snapshot)
        self.assertEqual("DownloadDone", events[-1][0])
        self.assertEqual(7, events[-2][1]["bytesDone"])
        self.assertEqual(7, events[-2][1]["bytesTotal"])
        self.assertEqual(hashlib.sha256(b"weights").hexdigest(), events[-1][1]["files"][0]["sha256"])

    def test_download_cancelled_no_done(self):
        cancel, events = threading.Event(), []
        with tempfile.TemporaryDirectory() as directory:
            def snapshot(**kwargs):
                cancel.set()
                with kwargs["tqdm_class"](total=100, unit="B") as progress:
                    progress.update(10)
            with self.assertRaises(Cancelled):
                download_model(download_request(directory), lambda k, p: events.append((k, p)), cancel, snapshot)
        self.assertFalse(any(k == "DownloadDone" for k, _ in events))

    @patch("neve_ai.models.gpu_info", return_value=(None, None, None))
    @patch("neve_ai.models.configure_cuda")
    def test_replace_releases_old_engines(self, *mocks):
        class Engine:
            def __init__(self, spec):
                self.closed = False
            def close(self):
                self.closed = True
        store = ModelStore(Engine, Engine)
        with tempfile.TemporaryDirectory() as directory:
            spec = dict(path=directory, device="cpu", computeType="int8", id="model")
            store.load(dict(asr=spec, translator=spec))
            first_asr, first_mt = store.asr, store.translator.engine
            store.load(dict(asr=spec, translator=None))
            self.assertTrue(first_asr.closed)
            self.assertTrue(first_mt.closed)
            self.assertIsNone(store.translator)
            store.unload()
            self.assertIsNone(store.asr)

    @patch("neve_ai.models.configure_cuda")
    def test_load_oom_releases_partial_model(self, *mocks):
        engines = []
        class Engine:
            def __init__(self, spec):
                self.closed = False
                engines.append(self)
            def close(self):
                self.closed = True
        def oom(spec):
            raise MemoryError()
        store = ModelStore(Engine, oom)
        with tempfile.TemporaryDirectory() as directory:
            spec = dict(path=directory, device="cpu", computeType="int8")
            with self.assertRaises(MemoryError):
                store.load(dict(asr=spec, translator=spec))
        self.assertTrue(engines[0].closed)
        self.assertIsNone(store.asr)

    def test_missing_model_rejected(self):
        with self.assertRaises(WorkerError):
            ModelStore().load(dict(asr=dict(path="missing-model-not-created", device="cpu", computeType="int8")))

    def test_safe_failure_redaction(self):
        code, message = failure(RuntimeError("private transcript"))
        self.assertEqual("RuntimeError", code)
        self.assertNotIn("private transcript", message)


class RuntimeTests(unittest.TestCase):
    @patch("neve_ai.runtime.configure_cuda")
    @patch("neve_ai.runtime.gpu_info", return_value=("Fake GPU", 6144, 100))
    def test_probe_cuda_and_versions_without_native_runtime(self, *mocks):
        ct2 = SimpleNamespace(get_cuda_device_count=lambda: 1)
        with patch.dict(sys.modules, {"ctranslate2": ct2}), patch("neve_ai.runtime.version", return_value="test-version"):
            result = probe_runtime()
        self.assertTrue(result["cudaAvailable"])
        self.assertEqual("Fake GPU", result["gpuName"])
        self.assertEqual(6144, result["gpuMemoryMiB"])
        self.assertEqual("test-version", result["fasterWhisper"])

    @patch("neve_ai.runtime.subprocess.run")
    def test_nvidia_smi_argv_no_shell_and_timeout(self, run):
        run.return_value = subprocess.CompletedProcess([], 0, "RTX 2060, 6144, 256\n")
        self.assertEqual(("RTX 2060", 6144, 256), gpu_info())
        self.assertIsInstance(run.call_args.args[0], list)
        self.assertNotIn("shell", run.call_args.kwargs)
        self.assertEqual(3, run.call_args.kwargs["timeout"])

    @patch("neve_ai.runtime.subprocess.run", side_effect=FileNotFoundError())
    def test_no_gpu_tool(self, run):
        self.assertEqual((None, None, None), gpu_info())

    @patch("neve_ai.runtime.subprocess.run", side_effect=subprocess.TimeoutExpired("nvidia-smi", 3))
    def test_gpu_tool_timeout(self, run):
        self.assertEqual((None, None, None), gpu_info())

    @patch("neve_ai.runtime.importlib.metadata.version", side_effect=importlib.metadata.PackageNotFoundError())
    def test_missing_distribution(self, metadata):
        self.assertIsNone(version("missing"))

    @patch("neve_ai.runtime.site.getsitepackages", return_value=[])
    def test_no_cuda_wheels_is_safe(self, sites):
        configure_cuda()


if __name__ == "__main__":
    unittest.main()
