"""Import-only preparation in the persistent model child, without loading weights."""

import importlib
import threading
import time

from .runtime import configure_cuda

MODULES = ("ctranslate2", "faster_whisper", "faster_whisper.vad", "onnxruntime", "tokenizers", "av", "numpy")


class Warmup:
    def __init__(self, emit):
        self.emit = emit
        self.done = threading.Event()
        self.done.set()
        self.thread = None
        self.result = None

    def start(self):
        # Called only by the model command thread; publish the barrier before spawning.
        if self.thread is None:
            self.done.clear()
            self.thread = threading.Thread(target=self._run, daemon=True)
            self.thread.start()
        elif self.done.is_set():
            self.emit("_WarmedUp", self.result)

    def _run(self):
        start = time.monotonic()
        failed = False
        try:
            try:
                configure_cuda()
            except Exception:
                failed = True
            for name in MODULES:
                try:
                    importlib.import_module(name)
                except Exception:
                    failed = True
            try:
                # Constructor only creates options; no ONNX session or VAD inference.
                from .live import SileroGate
                SileroGate()
            except Exception:
                failed = True
            self.result = dict(seconds=time.monotonic() - start)
            if failed:
                self.result["failed"] = True
                self.emit("_WarmupWarning", dict(code="WarmupFailed",
                          message="Không làm nóng được đầy đủ thư viện AI; vẫn có thể thử nạp model."))
            self.emit("_WarmedUp", self.result)
        finally:
            # Release LoadModels even if the control pipe is closed while emitting.
            self.done.set()
