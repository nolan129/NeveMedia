import io
import json
import queue
import threading
import time
import unittest
import uuid

from neve_ai.protocol import (Controller, EMPTY_ID, EngineProcess, MAX_FRAME, ProtocolError,
                              Session, encode, envelope, open_pipe, read_frames, serve, valid_id)

TOKEN = "ab" * 32
SESSION = str(uuid.uuid4())


def command(kind="ProbeRuntime", payload=None, sequence=1):
    return envelope(kind, payload or {}, SESSION, sequence, SESSION)


def session():
    s = Session(TOKEN)
    s.accept_hello(command("Hello", {"token": TOKEN}, 0))
    return s


class FakeEngine:
    def __init__(self):
        self.events = queue.Queue()
        self.commands = []
        self.closed = False

    def submit(self, kind, payload):
        self.commands.append((kind, payload))

    def close(self, graceful=False):
        self.closed = True


def blocking_child(connection):
    """Native-call stand-in: ignores cancellation and never completes."""
    connection.recv()
    connection.send(("_Blocking", {}))
    while True:
        time.sleep(0.05)


class ProtocolTests(unittest.TestCase):
    def test_unicode_roundtrip(self):
        msg = command("Test", {"text": "字幕 tiếng Việt"})
        self.assertEqual([msg], list(read_frames(io.BytesIO(encode(msg)))))

    def test_multiple_frames(self):
        msg = command()
        self.assertEqual(2, len(list(read_frames(io.BytesIO(encode(msg) * 2)))))

    def test_partial_reads(self):
        class Tiny(io.BytesIO):
            def read(self, n):
                return super().read(1)
        msg = command()
        self.assertEqual([msg], list(read_frames(Tiny(encode(msg)))))

    def test_crlf(self):
        self.assertEqual(1, len(list(read_frames(io.BytesIO(encode(command())[:-1] + b"\r\n")))))

    def test_exact_limit(self):
        msg = command()
        data = encode(msg)[:-1]
        data += b" " * (MAX_FRAME - len(data))
        self.assertEqual([msg], list(read_frames(io.BytesIO(data + b"\n"))))

    def test_oversize_with_lf(self):
        with self.assertRaises(ProtocolError):
            list(read_frames(io.BytesIO(b" " * (MAX_FRAME + 1) + b"\n")))

    def test_oversize_without_lf(self):
        with self.assertRaises(ProtocolError):
            list(read_frames(io.BytesIO(b" " * (MAX_FRAME + 1))))

    def test_output_oversize(self):
        with self.assertRaises(ProtocolError):
            encode(command(payload={"text": "中" * MAX_FRAME}))

    def test_incomplete_eof(self):
        with self.assertRaises(ProtocolError):
            list(read_frames(io.BytesIO(encode(command())[:-1])))

    def test_empty_eof(self):
        self.assertEqual([], list(read_frames(io.BytesIO())))

    def test_duplicate_key(self):
        data = encode(command()).replace(b'"protocolVersion":1', b'"protocolVersion":1,"protocolVersion":1')
        with self.assertRaises(ProtocolError):
            list(read_frames(io.BytesIO(data)))

    def test_invalid_utf8(self):
        with self.assertRaises(ProtocolError):
            list(read_frames(io.BytesIO(b"\xff\n")))

    def test_bom_rejected(self):
        with self.assertRaises(ProtocolError):
            list(read_frames(io.BytesIO(b"\xef\xbb\xbf" + encode(command()))))

    def test_nan_rejected(self):
        data = encode(command()).replace(b'"payload":{}', b'"payload":{"x":NaN}')
        with self.assertRaises(ProtocolError):
            list(read_frames(io.BytesIO(data)))

    def test_invalid_payload(self):
        msg = command()
        msg["payload"] = []
        with self.assertRaises(ProtocolError):
            encode(msg)

    def test_invalid_version(self):
        msg = command()
        msg["protocolVersion"] = True
        with self.assertRaises(ProtocolError):
            encode(msg)

    def test_bool_sequence_rejected(self):
        msg = command(sequence=True)
        with self.assertRaises(ProtocolError):
            encode(msg)

    def test_valid_identifiers(self):
        self.assertTrue(valid_id(SESSION))
        self.assertTrue(valid_id("01ARZ3NDEKTSV4RRFFQ69G5FAV"))
        self.assertFalse(valid_id("not-an-id"))

    def test_bad_token_format(self):
        with self.assertRaises(ProtocolError):
            Session("secret")

    def test_worker_first_handshake(self):
        s = Session(TOKEN)
        hello = s.initial_hello()
        self.assertEqual(0, hello["sequence"])
        self.assertEqual(EMPTY_ID, hello["sessionId"])
        ack = command("Hello", {"token": TOKEN}, 0)
        ack["correlationId"] = hello["messageId"]
        replies = s.accept_hello(ack)
        self.assertEqual(["WorkerReady"], [x["type"] for x in replies])
        self.assertEqual(1, replies[0]["sequence"])

    def test_host_first_handshake(self):
        replies = Session(TOKEN).accept_hello(command("Hello", {"token": TOKEN}, 0))
        self.assertEqual(["Hello", "WorkerReady"], [x["type"] for x in replies])
        self.assertEqual([0, 1], [x["sequence"] for x in replies])

    def test_wrong_token(self):
        with self.assertRaises(ProtocolError):
            Session(TOKEN).accept_hello(command("Hello", {"token": "cd" * 32}, 0))

    def test_wrong_hello_correlation(self):
        s = Session(TOKEN)
        s.initial_hello()
        with self.assertRaises(ProtocolError):
            s.accept_hello(command("Hello", {"token": TOKEN}, 0))

    def test_empty_session_rejected(self):
        msg = command("Hello", {"token": TOKEN}, 0)
        msg["sessionId"] = EMPTY_ID
        with self.assertRaises(ProtocolError):
            Session(TOKEN).accept_hello(msg)

    def test_sequence_regression(self):
        s = session()
        s.accept(command())
        with self.assertRaises(ProtocolError):
            s.accept(command())

    def test_sequence_gap(self):
        with self.assertRaises(ProtocolError):
            session().accept(command(sequence=2))

    def test_session_mismatch(self):
        msg = command()
        msg["sessionId"] = str(uuid.uuid4())
        with self.assertRaises(ProtocolError):
            session().accept(msg)

    def test_unknown_command(self):
        events = []
        c = Controller(session(), events.append, FakeEngine)
        self.assertTrue(c.command(command("SomethingNew")))
        self.assertEqual("UnknownCommand", events[0]["payload"]["code"])
        self.assertFalse(events[0]["payload"]["terminal"])
        self.assertIsNone(c.engine)

    def test_busy(self):
        events = []
        c = Controller(session(), events.append, FakeEngine)
        c.command(command())
        c.command(command(sequence=2))
        self.assertEqual("Busy", events[-1]["payload"]["code"])
        c.close()

    def test_duplicate_command_no_execution(self):
        events = []
        c = Controller(session(), events.append, FakeEngine)
        cmd = command()
        c.command(cmd)
        replay = dict(cmd, sequence=2)
        c.command(replay)
        self.assertEqual("DuplicateCommand", events[-1]["payload"]["code"])
        self.assertEqual(1, len(c.engine.commands))
        c.close()

    def test_completion_frees_busy(self):
        c = Controller(session(), lambda x: None, FakeEngine)
        c.command(command())
        c.engine.events.put(("_Complete", {}))
        c.poll()
        self.assertIsNone(c.active)
        c.close()

    def test_cancel_preserves_emitted_cues(self):
        events = []
        c = Controller(session(), events.append, FakeEngine)
        c.command(command("TranscribeFile", {"jobId": "job"}))
        old_engine = c.engine
        c.engine.events.put(("CueFinal", {"jobId": "job", "cue": {"sourceText": "valid"}}))
        c.poll()
        c.command(command("CancelJob", {"jobId": "job"}, 2))
        self.assertTrue(old_engine.closed)
        self.assertEqual("CueFinal", events[0]["type"])
        self.assertEqual("JobCancelled", events[1]["type"])
        self.assertIsNone(c.engine)

    def test_cancel_wrong_job_does_not_stop(self):
        events = []
        c = Controller(session(), events.append, FakeEngine)
        c.command(command("TranscribeFile", {"jobId": "job"}))
        engine = c.engine
        c.command(command("CancelJob", {"jobId": "other"}, 2))
        self.assertFalse(engine.closed)
        self.assertEqual("JobNotFound", events[-1]["payload"]["code"])
        c.close()

    def test_shutdown(self):
        c = Controller(session(), lambda x: None, FakeEngine)
        c.command(command())
        engine = c.engine
        self.assertFalse(c.command(command("Shutdown", sequence=2)))
        self.assertTrue(engine.closed)

    def test_process_crash_nonterminal(self):
        events = []
        c = Controller(session(), events.append, FakeEngine)
        c.command(command())
        c.engine.events.put(("_Exited", {}))
        c.poll()
        self.assertEqual("WorkerExited", events[-1]["payload"]["code"])
        self.assertIsNone(c.engine)

    def test_progress_correlation_and_sequence(self):
        events = []
        c = Controller(session(), events.append, FakeEngine)
        cmd = command()
        c.command(cmd)
        c.engine.events.put(("JobProgress", {}))
        c.engine.events.put(("RuntimeInfo", {}))
        c.poll()
        self.assertEqual(cmd["messageId"], events[0]["correlationId"])
        self.assertEqual(cmd["messageId"], events[1]["correlationId"])
        self.assertEqual([2, 3], [e["sequence"] for e in events])
        c.close()

    def test_invalid_pipe_path(self):
        with self.assertRaises(ProtocolError):
            open_pipe("\\remote\\pipe\\name")

    def test_uncooperative_process_cancel_below_one_second(self):
        engine = EngineProcess(blocking_child)
        engine.submit("Block", {})
        self.assertEqual("_Blocking", engine.events.get(timeout=5)[0])
        start = time.monotonic()
        engine.close()
        self.assertLess(time.monotonic() - start, 1.0)


class DuplexFixture:
    """Blocking in-memory duplex transport, including partial writes."""
    def __init__(self):
        self.incoming = queue.Queue()
        self.outgoing = bytearray()
        self.lock = threading.Lock()

    def read(self, n):
        return self.incoming.get(timeout=2)

    def write(self, data):
        with self.lock:
            self.outgoing.extend(data[:7])
        return min(7, len(data))

    def flush(self):
        pass


class ServeTests(unittest.TestCase):
    def test_host_first_full_session_shutdown(self):
        pipe = DuplexFixture()
        pipe.incoming.put(encode(command("Hello", {"token": TOKEN}, 0)))
        pipe.incoming.put(encode(command("Unknown")))
        pipe.incoming.put(encode(command("Shutdown", sequence=2)))
        pipe.incoming.put(b"")
        self.assertEqual(0, serve(pipe, TOKEN, FakeEngine))
        events = list(read_frames(io.BytesIO(pipe.outgoing)))
        self.assertEqual(["Hello", "WorkerReady", "JobFailed"], [e["type"] for e in events])

    def test_pipe_loss_closes_engine(self):
        pipe = DuplexFixture()
        instances = []
        def factory():
            engine = FakeEngine()
            instances.append(engine)
            return engine
        pipe.incoming.put(encode(command("Hello", {"token": TOKEN}, 0)))
        pipe.incoming.put(encode(command("TranscribeFile", {"jobId": "j"})))
        pipe.incoming.put(b"")
        self.assertEqual(0, serve(pipe, TOKEN, factory))
        self.assertTrue(instances[0].closed)

    def test_malformed_frame_exits_nonzero_without_model(self):
        pipe = DuplexFixture()
        pipe.incoming.put(b"not-json\n")
        self.assertEqual(2, serve(pipe, TOKEN, FakeEngine))


class EngineProcessTests(unittest.TestCase):
    def test_real_child_dispatch_reuses_process_after_job_error(self):
        engine = EngineProcess()
        try:
            engine.submit("TranscribeFile", dict(jobId="j", path="unused.mp4", sourceLanguage="auto", vad=True))
            failed = engine.events.get(timeout=5)
            self.assertEqual("JobFailed", failed[0])
            self.assertEqual("ModelsNotLoaded", failed[1]["code"])
            self.assertEqual("_Complete", engine.events.get(timeout=5)[0])
            engine.submit("UnloadModels", {})
            self.assertEqual("ModelsUnloaded", engine.events.get(timeout=5)[0])
            self.assertEqual("_Complete", engine.events.get(timeout=5)[0])
        finally:
            engine.close(graceful=True)


if __name__ == "__main__":
    unittest.main()
