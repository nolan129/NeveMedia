"""Bounded NDJSON control pipe and a killable, persistent model process.

Only the writer thread writes the duplex pipe; only the reader reads it. Native
inference cannot hold the command reader, so CancelJob can terminate it promptly.
"""

import hmac
import json
import multiprocessing
import os
import queue
import re
import sys
import threading
import time
import uuid

from .errors import WorkerError, failure

MAX_FRAME = 256 * 1024
EMPTY_ID = str(uuid.UUID(int=0))
COMMANDS = {"ProbeRuntime", "DownloadModel", "LoadModels", "UnloadModels", "TranscribeFile", "CancelJob", "Shutdown"}


class ProtocolError(ValueError):
    pass


def _pairs(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ProtocolError("Duplicate JSON key")
        result[key] = value
    return result


def valid_id(value):
    return isinstance(value, str) and bool(re.fullmatch(
        r"(?:[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[0-7][0-9A-HJKMNP-TV-Z]{25})", value))


def validate_envelope(message):
    if not isinstance(message, dict) or set(message) != {
            "protocolVersion", "messageId", "correlationId", "sessionId", "sequence", "type", "payload"}:
        raise ProtocolError("Invalid envelope")
    if type(message["protocolVersion"]) is not int or message["protocolVersion"] != 1:
        raise ProtocolError("Unsupported version")
    if any(not valid_id(message[k]) for k in ("messageId", "correlationId", "sessionId")):
        raise ProtocolError("Invalid identifier")
    if type(message["sequence"]) is not int or message["sequence"] < 0:
        raise ProtocolError("Invalid sequence")
    if not isinstance(message["type"], str) or not message["type"] or not isinstance(message["payload"], dict):
        raise ProtocolError("Invalid message type/payload")
    return message


def encode(message):
    validate_envelope(message)
    try:
        data = json.dumps(message, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")
    except (ValueError, UnicodeError, RecursionError) as exc:
        raise ProtocolError("Invalid output JSON") from exc
    if len(data) > MAX_FRAME:
        raise ProtocolError("Frame exceeds 256 KiB")
    return data + b"\n"


def read_frames(stream):
    pending = bytearray()
    while True:
        chunk = stream.read(4096)
        if not chunk:
            if pending:
                raise ProtocolError("EOF inside frame")
            return
        pending.extend(chunk)
        while (newline := pending.find(b"\n")) >= 0:
            if newline > MAX_FRAME:
                raise ProtocolError("Frame exceeds 256 KiB")
            line = bytes(pending[:newline])
            del pending[:newline + 1]
            try:
                message = json.loads(line.decode("utf-8"), object_pairs_hook=_pairs,
                                     parse_constant=lambda _: (_ for _ in ()).throw(ProtocolError("Nonfinite JSON")))
            except (ValueError, UnicodeError, RecursionError) as exc:
                raise ProtocolError("Malformed JSON frame") from exc
            yield validate_envelope(message)
        if len(pending) > MAX_FRAME:
            raise ProtocolError("Frame exceeds 256 KiB")


def envelope(kind, payload, session=EMPTY_ID, sequence=0, correlation=EMPTY_ID):
    return dict(protocolVersion=1, messageId=str(uuid.uuid4()), correlationId=correlation,
                sessionId=session, sequence=sequence, type=kind, payload=payload)


class Session:
    def __init__(self, token):
        if not isinstance(token, str) or not re.fullmatch(r"[a-fA-F0-9]{64}", token):
            raise ProtocolError("Invalid authentication token")
        self.token = token
        self.session_id = None
        self.in_sequence = self.out_sequence = 0
        self.hello = None
        self.seen_ids = set()

    def initial_hello(self):
        self.hello = envelope("Hello", {"token": self.token})
        return self.hello

    def accept_hello(self, message):
        validate_envelope(message)
        token = message["payload"].get("token")
        if (message["type"] != "Hello" or message["sequence"] != 0 or not isinstance(token, str)
                or not re.fullmatch(r"[a-fA-F0-9]{64}", token)
                or not hmac.compare_digest(token, self.token) or message["sessionId"] == EMPTY_ID):
            raise ProtocolError("Handshake rejected")
        if self.hello and message["correlationId"] != self.hello["messageId"]:
            raise ProtocolError("Handshake correlation rejected")
        self.session_id = message["sessionId"]
        self.seen_ids.add(message["messageId"])
        replies = []
        # Also accept a host-initiated Hello (the commands table in Ai/README).
        if self.hello is None:
            replies.append(envelope("Hello", {"token": self.token}, self.session_id, 0, message["messageId"]))
        replies.append(self.event("WorkerReady", {"pythonVersion": sys.version.split()[0]}, message["messageId"]))
        return replies

    def accept(self, message):
        validate_envelope(message)
        if self.session_id is None or message["sessionId"] != self.session_id:
            raise ProtocolError("Session mismatch")
        if message["sequence"] != self.in_sequence + 1:
            raise ProtocolError("Sequence mismatch")
        self.in_sequence = message["sequence"]
        if message["messageId"] in self.seen_ids:
            raise WorkerError("DuplicateCommand", "Không thực thi lại messageId đã nhận.")
        if len(self.seen_ids) >= 4096:
            raise ProtocolError("Session command limit reached")
        self.seen_ids.add(message["messageId"])

    def event(self, kind, payload, correlation=None):
        self.out_sequence += 1
        return envelope(kind, payload, self.session_id, self.out_sequence, correlation or self.session_id)


def dispatch(kind, payload, models, emit, cancel):
    """Runs only in the model child, on one thread."""
    from .job import run_job
    from .models import download_model
    from .runtime import probe_runtime
    if kind == "ProbeRuntime":
        emit("RuntimeInfo", probe_runtime())
    elif kind == "DownloadModel":
        download_model(payload, emit, cancel)
    elif kind == "LoadModels":
        emit("ModelsLoaded", models.load(payload))
    elif kind == "UnloadModels":
        models.unload()
        emit("ModelsUnloaded", {})
    elif kind == "TranscribeFile":
        run_job(payload, models.asr, models.translator, emit, cancel, model_store=models)
    else:
        emit("JobFailed", dict(code="UnknownCommand", message="Lệnh AI không được hỗ trợ.", terminal=False))


def _engine_main(connection):
    # Avoid hub progress/model logs disclosing media text or flooding stdio.
    import logging
    logging.disable(logging.CRITICAL)
    os.environ["HF_HUB_DISABLE_TELEMETRY"] = "1"
    os.environ["TOKENIZERS_PARALLELISM"] = "false"
    from .models import ModelStore
    models = ModelStore()
    cancel = threading.Event()
    try:
        while True:
            kind, payload = connection.recv()
            if kind == "_Shutdown":
                break
            def emit(event, body):
                if event == "JobFailed" and body.get("code") == "OutOfMemory":
                    models.unload()
                connection.send((event, body))
            try:
                dispatch(kind, payload, models, emit, cancel)
            except Exception as exc:
                code, message = failure(exc)
                if kind == "LoadModels" and code == "RuntimeError":
                    code, message = "ModelLoadFailed", "Không nạp được model local."
                emit("JobFailed", dict(code=code, message=message, terminal=False, **(
                    {"jobId": payload["jobId"]} if "jobId" in payload else {})))
            connection.send(("_Complete", {}))
    except (EOFError, BrokenPipeError, OSError):
        pass
    finally:
        models.unload()
        connection.close()


class EngineProcess:
    """No model is loaded in the control process. Reader remains cancellable."""
    def __init__(self, target=_engine_main):
        ctx = multiprocessing.get_context("spawn")
        self.connection, child = ctx.Pipe()
        self.events = queue.Queue(maxsize=256)
        self.stopped = threading.Event()
        self.process = ctx.Process(target=target, args=(child,), daemon=True)
        self.process.start()
        child.close()
        self.reader = threading.Thread(target=self._read, daemon=True)
        self.reader.start()

    def _read(self):
        try:
            while not self.stopped.is_set():
                event = self.connection.recv()
                while not self.stopped.is_set():
                    try:
                        self.events.put(event, timeout=0.05)
                        break
                    except queue.Full:
                        continue
        except (EOFError, OSError):
            if not self.stopped.is_set():
                try:
                    self.events.put(("_Exited", {}), timeout=0.1)
                except queue.Full:
                    pass

    def submit(self, kind, payload):
        self.connection.send((kind, payload))

    def close(self, graceful=False):
        self.stopped.set()
        if graceful and self.process.is_alive():
            try:
                self.connection.send(("_Shutdown", {}))
                self.process.join(0.15)
            except (OSError, EOFError):
                pass  # A disconnected child is reaped below as well.
        if self.process.is_alive():
            self.process.terminate()
            self.process.join(0.35)
        if self.process.is_alive():
            self.process.kill()
            self.process.join(0.35)
        # Close only after terminating native code; this also releases GPU memory.
        self.connection.close()
        self.reader.join(0.05)
        if not self.process.is_alive():
            self.process.close()


class Controller:
    def __init__(self, session, send, engine_factory=EngineProcess):
        self.session, self.send = session, send
        self.engine_factory = engine_factory
        self.engine = self.active = None

    def emit(self, kind, payload, correlation=None):
        self.send(self.session.event(kind, payload, correlation))

    def failed(self, command, code, message):
        payload = dict(code=code, message=message, terminal=False)
        if "jobId" in command["payload"]:
            payload["jobId"] = command["payload"]["jobId"]
        self.emit("JobFailed", payload, command["messageId"])

    def command(self, command):
        try:
            self.session.accept(command)
        except WorkerError as exc:
            self.failed(command, exc.code, str(exc))
            return True
        kind, payload = command["type"], command["payload"]
        if kind == "Shutdown":
            self.close(graceful=True)
            return False
        if kind not in COMMANDS:
            self.failed(command, "UnknownCommand", "Lệnh AI không được hỗ trợ.")
        elif kind == "CancelJob":
            job_id = payload.get("jobId")
            current = self.active["payload"] if self.active else {}
            active_id = current.get("jobId", current.get("modelId"))
            if not job_id or not self.active or job_id != active_id:
                self.failed(command, "JobNotFound", "Không có tác vụ tương ứng đang chạy.")
            else:
                self.close()
                self.emit("JobCancelled", dict(jobId=job_id), command["messageId"])
                self.emit("Warning", dict(code="ModelsUnloadedAfterCancel", message="Đã hủy process AI; cần nạp lại model."))
        elif self.active:
            self.failed(command, "Busy", "Worker đang xử lý một tác vụ khác.")
        else:
            try:
                if self.engine is None:
                    self.engine = self.engine_factory()
                self.active = command
                self.engine.submit(kind, payload)
            except Exception as exc:
                self.close()
                code, message = failure(exc)
                self.failed(command, code, message)
        return True

    def poll(self):
        if self.engine is None:
            return
        # Bounded batch ensures a busy event producer cannot starve CancelJob.
        for _ in range(32):
            try:
                kind, payload = self.engine.events.get_nowait()
            except queue.Empty:
                break
            if kind == "_Exited":
                if self.active:
                    self.failed(self.active, "WorkerExited", "Process model đã kết thúc bất ngờ.")
                self.close()
                break
            if kind == "_Complete":
                self.active = None
            elif self.active:
                # All v1 events belong to the command, including streamed cues.
                self.emit(kind, payload, self.active["messageId"])

    def close(self, graceful=False):
        if self.engine:
            self.engine.close(graceful=graceful)
        self.engine = self.active = None


def serve(stream, token, engine_factory=EngineProcess):
    incoming, outgoing = queue.Queue(maxsize=64), queue.Queue(maxsize=256)
    stopped = threading.Event()
    malformed = threading.Event()

    def reader():
        try:
            for message in read_frames(stream):
                incoming.put(message, timeout=0.2)
        except ProtocolError:
            malformed.set()
            stopped.set()
        except (OSError, ValueError, queue.Full):
            stopped.set()
        finally:
            try:
                incoming.put(None, timeout=0.1)
            except queue.Full:
                stopped.set()

    def writer():
        try:
            while True:
                data = outgoing.get()
                if data is None:
                    return
                view = memoryview(data)
                while view:
                    written = stream.write(view)
                    if not written:
                        raise BrokenPipeError()
                    view = view[written:]
                stream.flush()
        except (OSError, ValueError):
            stopped.set()

    def send(message):
        try:
            outgoing.put(encode(message), timeout=0.1)
        except queue.Full:
            raise ProtocolError("Host is not consuming events") from None

    session = Session(token)
    control = Controller(session, send, engine_factory)
    read_thread = threading.Thread(target=reader, daemon=True)
    write_thread = threading.Thread(target=writer, daemon=True)
    read_thread.start()
    write_thread.start()
    try:
        # AI v1 commands table: host initiates Hello, worker echoes then Ready.
        hello = incoming.get(timeout=15)
        if hello is None:
            return 2 if malformed.is_set() else 0
        for message in session.accept_hello(hello):
            send(message)
        running = True
        while running and not stopped.is_set():
            control.poll()
            try:
                command = incoming.get(timeout=0.01)
            except queue.Empty:
                continue
            if command is None:
                break
            running = control.command(command)
        return 2 if malformed.is_set() else 0
    except (ProtocolError, queue.Empty, OSError):
        return 2
    finally:
        control.close()
        try:
            outgoing.put(None, timeout=0.1)
        except queue.Full:
            pass
        write_thread.join(0.2)
        stopped.set()

class PollingPipe:
    """Windows named pipe opened as a synchronous handle: a blocking ReadFile on one thread would block WriteFile on
    another thread (same file object), deadlocking the handshake. read() therefore polls PeekNamedPipe and only calls
    ReadFile when bytes are already available, so the writer thread is never starved."""

    def __init__(self, raw):
        import ctypes
        import msvcrt
        self._raw = raw
        self._k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        self._handle = ctypes.c_void_p(msvcrt.get_osfhandle(raw.fileno()))
        self._ctypes = ctypes

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

    def close(self):
        self._raw.close()

    def flush(self):
        pass

    def write(self, data):
        return self._raw.write(data)

    def read(self, size=4096):
        ct = self._ctypes
        available = ct.c_ulong(0)
        while True:
            if not self._k32.PeekNamedPipe(self._handle, None, 0, None, ct.byref(available), None):
                return b""                      # broken pipe / host closed
            if available.value:
                break
            time.sleep(0.003)
        want = min(size, available.value)
        buffer = ct.create_string_buffer(want)
        read = ct.c_ulong(0)
        if not self._k32.ReadFile(self._handle, buffer, want, ct.byref(read), None):
            return b""
        return buffer.raw[:read.value]

def open_pipe(name, timeout=15):
    if not re.fullmatch(r"[A-Za-z0-9_.-]{1,180}", name):
        raise ProtocolError("Invalid local pipe name")
    if os.name != "nt":
        raise ProtocolError("Windows named pipe required")
    deadline = time.monotonic() + timeout
    while True:
        try:
            return PollingPipe(open("\\\\.\\pipe\\" + name, "r+b", buffering=0))
        except OSError as exc:
            if time.monotonic() >= deadline or getattr(exc, "winerror", None) not in (2, 231):
                raise
            time.sleep(0.05)
