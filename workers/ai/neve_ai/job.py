"""Single-threaded pipeline. Engines are structural Protocols for offline tests."""

from collections import deque
import time
from typing import Iterable, Protocol
import uuid

from .asr import AudioChunk, CueRules, Segment, decode_chunks
from .cuemerge import ShortCueMerger
from .errors import Cancelled, WorkerError, check_cancel, failure
from .mt import validate_translation
from .glossary import translate, validate_entries


class AsrEngine(Protocol):
    detected_language: str | None

    def transcribe(self, chunk: AudioChunk, language: str, beam_size: int, cancel) -> Iterable[Segment]: ...


class TranslationEngine(Protocol):
    def translate(self, text: str, source: str, target: str, context: list[dict], cancel) -> str: ...


def validate_request(request):
    validate_entries(request.get("glossary"))
    if not isinstance(request.get("jobId"), str) or not request["jobId"]:
        raise WorkerError("InvalidRequest", "Thiếu jobId.")
    if not isinstance(request.get("path"), str) or not request["path"]:
        raise WorkerError("InvalidRequest", "Thiếu đường dẫn media.")
    for key in ("startUs", "endUs", "audioStreamIndex"):
        value = request.get(key)
        if value is not None and (type(value) is not int or value < 0):
            raise WorkerError("InvalidRequest", "Mốc media hoặc audio track không hợp lệ.")
    if request.get("endUs") is not None and request["endUs"] <= (request.get("startUs") or 0):
        raise WorkerError("InvalidRequest", "Khoảng thời gian media không hợp lệ.")
    language = request.get("sourceLanguage")
    if not isinstance(language, str) or (language != "auto" and (len(language) not in (2, 3) or not language.isalpha() or not language.islower())):
        raise WorkerError("InvalidRequest", "Ngôn ngữ nguồn không hợp lệ.")
    target = request.get("targetLanguage")
    if target is not None and (not isinstance(target, str) or len(target) not in (2, 3) or not target.isalpha() or not target.islower()):
        raise WorkerError("InvalidRequest", "Ngôn ngữ đích không hợp lệ.")
    if request.get("vad") is not True or type(request.get("beamSize", 1)) is not int or request.get("beamSize", 1) != 1:
        raise WorkerError("InvalidRequest", "Giao thức v1 yêu cầu VAD và beamSize=1.")
    if "mergeShortCues" in request and type(request["mergeShortCues"]) is not bool:
        raise WorkerError("InvalidRequest", "mergeShortCues phải là boolean.")


def run_job(request, asr: AsrEngine, translator: TranslationEngine | None, emit, cancel,
            decoder=decode_chunks, clock=time.monotonic, *, model_store=None):
    job_id = request.get("jobId")
    started = clock()
    cue_count, processed, total = 0, 0, 0
    last_progress = float("-inf")
    rules, context = CueRules(), deque(maxlen=2)
    detected = None if request.get("sourceLanguage") == "auto" else request.get("sourceLanguage")
    lower = request.get("startUs") or 0
    deferred = (model_store is not None and model_store.deferred_translator is not None
                and bool(request.get("targetLanguage")))
    pending = []
    merger = ShortCueMerger(enabled=request.get("mergeShortCues", True))
    glossary, glossary_stats = [], {}

    def progress(stage, position=None):
        nonlocal last_progress, processed
        if position is not None:
            processed = max(processed, position - lower)
        now = clock()
        if now - last_progress < 0.1:
            return
        last_progress = now
        emit("JobProgress", dict(jobId=job_id, fraction=min(0.999, processed / total) if total else 0.0,
                                 processedUs=processed, cueCount=cue_count,
                                 realtimeFactor=(now - started) / (processed / 1_000_000) if processed else 0.0,
                                 stage=stage))

    def publish(cue, *, cancelled=False):
        nonlocal cue_count
        if cancelled or cancel.is_set():
            if request.get("targetLanguage"):
                cue["status"] = "translationPending"
            emit("CueFinal", dict(jobId=job_id, cue=cue))
            cue_count += 1
            if not cancelled:
                raise Cancelled()
            return
        if deferred:
            cue["status"] = "translationPending"
            pending.append(cue)
        elif request.get("targetLanguage"):
            try:
                if translator is None:
                    raise WorkerError("TranslatorMissing", "Chưa nạp model dịch; giữ câu gốc.")
                progress("translate")
                cue["translatedText"] = translate(translator, cue["sourceText"], cue["sourceLanguage"],
                                                  request["targetLanguage"], list(context), cancel, glossary, glossary_stats)
            except Cancelled:
                # Preserve the final ASR cue even if cancellation interrupts MT.
                cue["status"] = "translationPending"
                emit("CueFinal", dict(jobId=job_id, cue=cue))
                cue_count += 1
                raise
            except Exception as exc:
                code, message = failure(exc)
                if code == "OutOfMemory":
                    raise
                cue["status"] = "translationPending"
                emit("Warning", dict(code=code, message=message))
        emit("CueFinal", dict(jobId=job_id, cue=cue))
        cue_count += 1
        context.append(cue)

    try:
        validate_request(request)
        glossary = validate_entries(request.get("glossary"))
        check_cancel(cancel)
        if asr is None:
            raise WorkerError("ModelsNotLoaded", "Cần nạp model ASR trước khi tạo phụ đề.")
        progress("decode")
        for chunk in decoder(request, cancel, progress):
            check_cancel(cancel)
            total = max(total, chunk.total_us)
            progress("vad")
            for segment in asr.transcribe(chunk, request["sourceLanguage"], request.get("beamSize", 1), cancel):
                check_cancel(cancel)
                detected = asr.detected_language or detected
                if detected is None:
                    raise WorkerError("LanguageNotDetected", "Chưa xác định được ngôn ngữ câu gốc.")
                progress("asr", chunk.start_us + round(segment.end * 1_000_000))
                for normalized in rules.cues(segment, chunk.start_us, lower, request.get("endUs")):
                    check_cancel(cancel)
                    cue = dict(id=str(uuid.uuid4()), **normalized, translatedText=None,
                               sourceLanguage=detected, revision=1, status="final")
                    for decided in merger.push(cue):
                        publish(decided)
            detected = asr.detected_language or detected
            # Silence must also advance progress.
            progress("asr", chunk.end_us)
        for cue in merger.flush():
            publish(cue)
        check_cancel(cancel)
        if deferred:
            model_store.release_asr()
            asr = None
            check_cancel(cancel)
            translator = model_store.load_deferred_translator()
            check_cancel(cancel)
            # Stage transition must be visible even if ASR finished inside the throttle window.
            last_progress = float("-inf")
            progress("translate")
            for cue in pending:
                check_cancel(cancel)
                progress("translate")
                check_cancel(cancel)
                try:
                    # The shared cache bypasses inference for equal languages; Qwen still only supports target vi.
                    if request["targetLanguage"] != "vi":
                        raise WorkerError("UnsupportedLanguage", "Ngôn ngữ dịch chưa được hỗ trợ.")
                    translated = translate(translator, cue["sourceText"], cue["sourceLanguage"],
                                           request["targetLanguage"], [], cancel, glossary, glossary_stats)
                    check_cancel(cancel)
                except Cancelled:
                    raise
                except Exception as exc:
                    check_cancel(cancel)
                    code, message = failure(exc)
                    emit("Warning", dict(code=code, message=message))
                    continue
                check_cancel(cancel)
                emit("CueFinal", dict(jobId=job_id, cue=dict(cue, translatedText=translated,
                                                            revision=2, status="final")))
            check_cancel(cancel)
        seconds = max(0, clock() - started)
        emit("JobDone", dict(jobId=job_id, cueCount=cue_count, detectedLanguage=detected,
                             glossaryStats=glossary_stats,
                             seconds=seconds, realtimeFactor=seconds / (processed / 1_000_000) if processed else 0.0))
    except Cancelled:
        for cue in merger.flush():
            publish(cue, cancelled=True)
        emit("JobCancelled", dict(jobId=job_id))
    except Exception as exc:
        code, message = failure(exc)
        emit("JobFailed", dict(jobId=job_id, code=code, message=message, terminal=False))
