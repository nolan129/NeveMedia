"""Safe public errors: never forward native exceptions containing source text."""


class Cancelled(Exception):
    pass


class WorkerError(Exception):
    def __init__(self, code: str, message: str):
        super().__init__(message)
        self.code = code


def check_cancel(cancel):
    if cancel.is_set():
        raise Cancelled()


def failure(exc: Exception) -> tuple[str, str]:
    if isinstance(exc, WorkerError):
        return exc.code, str(exc)
    if isinstance(exc, MemoryError) or any(s in str(exc).lower() for s in
                                         ("out of memory", "cuda_error_out_of_memory", "failed to allocate")):
        return "OutOfMemory", "Không đủ bộ nhớ cho model AI."
    if isinstance(exc, FileNotFoundError):
        return "ModelMissing", "Không tìm thấy file hoặc model local."
    if "compute type" in str(exc).lower() or "compute_type" in str(exc).lower():
        return "UnsupportedComputeType", "Thiết bị không hỗ trợ computeType được yêu cầu."
    if any(s in str(exc).lower() for s in ("cuda", "cudnn", "cublas")):
        return "CudaError", "CUDA không khả dụng cho cấu hình model này."
    return "RuntimeError", "Tác vụ AI thất bại; không ghi nội dung media vào log."
