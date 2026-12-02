"""Explicit model installation; inference never downloads or executes remote code."""

import gc
import hashlib
from pathlib import Path
import re
import time

from .errors import WorkerError, check_cancel
from .runtime import configure_cuda, gpu_info


def validate_download(request):
    revision = request.get("revision")
    # The host owns the manifest/tag immutability policy. Reject moving aliases.
    if not isinstance(revision, str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}", revision) or revision.lower() in {
            "main", "master", "head", "latest", "dev", "develop", "stable"}:
        raise WorkerError("InvalidRevision", "Host phải cấp commit hoặc tag cố định.")
    repo = request.get("repository")
    if not isinstance(repo, str) or not re.fullmatch(r"[\w.-]+/[\w.-]+", repo) or ".." in repo:
        raise WorkerError("InvalidRequest", "Repository model không hợp lệ.")
    if not isinstance(request.get("modelId"), str) or not request["modelId"] or not isinstance(request.get("targetDir"), str) or not request["targetDir"]:
        raise WorkerError("InvalidRequest", "Thiếu modelId hoặc thư mục tải.")
    patterns = request.get("allowPatterns")
    if patterns is not None and (not isinstance(patterns, list) or not patterns or any(
            not isinstance(p, str) or not p or ".." in p or p.startswith(("/", "\\")) or ":" in p for p in patterns)):
        raise WorkerError("InvalidRequest", "Danh sách file model không hợp lệ.")


def inventory(directory, cancel):
    root = Path(directory).resolve()
    files = []
    for path in sorted(root.rglob("*")):
        check_cancel(cancel)
        relative = path.relative_to(root)
        if ".cache" in relative.parts:
            continue
        if path.is_symlink() or getattr(path, "is_junction", lambda: False)() or not path.resolve().is_relative_to(root):
            raise WorkerError("UnsafeModelPath", "File model không được trỏ ra ngoài thư mục tải.")
        if not path.is_file():
            continue
        digest, size = hashlib.sha256(), 0
        with path.open("rb") as handle:
            while data := handle.read(1024 * 1024):
                check_cancel(cancel)
                digest.update(data)
                size += len(data)
        files.append(dict(name=relative.as_posix(), bytes=size, sha256=digest.hexdigest()))
    if not files:
        raise WorkerError("ModelMissing", "Không có file model để xác minh.")
    return files


def download_model(request, emit, cancel, snapshot=None):
    validate_download(request)
    root = Path(request["targetDir"])
    if root.exists() and (not root.is_dir() or any(root.iterdir())):
        raise WorkerError("TargetExists", "Cần thư mục staging mới; không ghi đè model đã có.")
    root.mkdir(parents=True, exist_ok=True)
    from huggingface_hub.utils import tqdm
    if snapshot is None:
        from huggingface_hub import snapshot_download
        snapshot = snapshot_download
    state = dict(done=0, total=0, last=0.0)

    class ByteProgress(tqdm):
        def __init__(self, *args, **kwargs):
            # HF 2.4 exposes both transfer and reconstruction bars. Count the
            # logical reconstructed bytes once, not both network and disk bytes.
            self.byte_bar = kwargs.get("unit") in ("B", "byte", "bytes") and not str(kwargs.get("name", "")).endswith(".transfer")
            kwargs["disable"] = True
            super().__init__(*args, **kwargs)
            if self.byte_bar:
                state["total"] = max(state["total"], int(self.total or 0))

        def update(self, n=1):
            check_cancel(cancel)
            # tqdm(disable=True) otherwise never advances .n, while HF reads it.
            self.n += n
            if self.byte_bar:
                state["done"] = max(0, state["done"] + int(n))
                state["total"] = max(state["total"], int(self.total or 0))
                now = time.monotonic()
                if now - state["last"] >= 0.1:
                    state["last"] = now
                    total = max(state["total"], state["done"])
                    emit("DownloadProgress", dict(modelId=request["modelId"], fraction=min(0.999, state["done"] / total) if total else 0,
                                                  bytesDone=state["done"], bytesTotal=total, file=None))
            return super().update(n)

    check_cancel(cancel)
    snapshot(repo_id=request["repository"], revision=request["revision"], local_dir=str(root),
             allow_patterns=request.get("allowPatterns"), tqdm_class=ByteProgress, max_workers=1, token=False)
    check_cancel(cancel)
    files = inventory(root, cancel)
    total = sum(f["bytes"] for f in files)
    emit("DownloadProgress", dict(modelId=request["modelId"], fraction=1.0, bytesDone=total, bytesTotal=total, file=None))
    emit("DownloadDone", dict(modelId=request["modelId"], files=files))


class ModelStore:
    def __init__(self, asr_factory=None, mt_factory=None):
        self.asr = self.translator = None
        self.deferred_translator = None
        self.asr_factory = asr_factory
        self.mt_factory = mt_factory

    @staticmethod
    def validate_spec(spec):
        if not isinstance(spec, dict) or not isinstance(spec.get("path"), str) or not Path(spec["path"]).is_dir():
            raise WorkerError("ModelMissing", "Thư mục model local không tồn tại.")
        if spec.get("device") not in ("cpu", "cuda") or spec.get("computeType") not in (
                "int8", "int8_float16", "float16", "float32", "int8_float32"):
            raise WorkerError("InvalidRequest", "Thiết bị hoặc computeType model không hợp lệ.")

    def load(self, request):
        from .asr import WhisperAsr
        from .mt import CachedTranslator, NllbTranslator
        self.validate_spec(request.get("asr"))
        if request.get("translator") is not None:
            self.validate_spec(request["translator"])
            if request["translator"].get("kind", "nllb") not in ("nllb", "qwen"):
                raise WorkerError("InvalidRequest", "Loại model dịch không hợp lệ.")
            if request["translator"].get("kind", "nllb") == "qwen" and self.mt_factory is None:
                # Fail fast (before ASR runs) when the installed runtime predates a new requirement such as jinja2.
                import importlib.util
                missing = [name for name in ("jinja2", "transformers") if importlib.util.find_spec(name) is None]
                if missing:
                    raise WorkerError("RuntimeMissing", "Runtime AI thiếu gói Python " + ", ".join(missing) +
                                      " (cần cho Qwen). Chạy workers\\ai\\Install-AiRuntime.ps1 để cập nhật runtime.")
        self.unload()
        configure_cuda()
        try:
            start = time.monotonic()
            self.asr = (self.asr_factory or WhisperAsr)(request["asr"])
            asr_seconds = time.monotonic() - start
            mt_seconds = 0.0
            if request.get("translator") is not None:
                if request["translator"].get("kind", "nllb") == "qwen":
                    self.deferred_translator = dict(request["translator"])
                else:
                    start = time.monotonic()
                    self.translator = CachedTranslator((self.mt_factory or NllbTranslator)(request["translator"]))
                    mt_seconds = time.monotonic() - start
            return dict(asrLoadSeconds=asr_seconds, translatorLoadSeconds=mt_seconds, vramMiB=gpu_info()[2],
                        timings=dict(asrLoadSeconds=asr_seconds, translatorLoadSeconds=mt_seconds))
        except Exception as original:
            try:
                self.unload()
            except Exception as cleanup:
                raise original from cleanup
            raise

    def load_text_translator(self, request):
        from .mt import CachedTranslator, NllbTranslator
        spec = request.get("translator")
        self.validate_spec(spec)
        if spec.get("kind", "nllb") != "nllb":
            raise WorkerError("InvalidRequest", "Dịch văn bản độc lập chỉ hỗ trợ NLLB-600M local.")
        if not (Path(spec["path"]) / "model.bin").is_file() or not (Path(spec["path"]) / "tokenizer.json").is_file():
            raise WorkerError("ModelMissing", "Thiếu model.bin hoặc tokenizer.json của model dịch NLLB-600M local.")
        self.unload()
        configure_cuda()
        try:
            started = time.monotonic()
            self.translator = CachedTranslator((self.mt_factory or NllbTranslator)(spec))
            return dict(asrLoadSeconds=0, translatorLoadSeconds=time.monotonic() - started)
        except Exception:
            self.unload()
            raise

    def release_asr(self):
        asr, self.asr = self.asr, None
        try:
            if asr is not None:
                # WhisperAsr.close unloads the underlying CTranslate2 model.
                asr.close()
        finally:
            del asr
            gc.collect()
            try:
                import torch
                torch.cuda.empty_cache()
            except Exception:
                # Optional best-effort cache cleanup: CPU-only/absent CUDA is safe.
                # CTranslate2 releases its allocations via unload_model, not a global cache API.
                pass

    def load_deferred_translator(self):
        from .mt import CachedTranslator, QwenTranslator
        if self.deferred_translator is None or self.asr is not None:
            raise WorkerError("InvalidRequest", "Cần giải phóng ASR trước khi nạp model dịch chờ.")
        if self.translator is None:
            self.translator = CachedTranslator((self.mt_factory or QwenTranslator)(self.deferred_translator))
        return self.translator

    def unload(self):
        old, self.asr, self.translator = (self.asr, self.translator), None, None
        self.deferred_translator = None
        error = None
        try:
            for engine in old:
                if engine is not None:
                    try:
                        engine.close()
                    except Exception as exc:
                        error = error or exc
        finally:
            engine = None
            del old
            gc.collect()
        if error is not None:
            raise error
