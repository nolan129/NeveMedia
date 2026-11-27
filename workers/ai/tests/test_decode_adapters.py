from fractions import Fraction
import sys
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import numpy as np

from neve_ai.asr import AudioChunk, WhisperAsr, decode_chunks
from neve_ai.errors import Cancelled, WorkerError


class Frame:
    def __init__(self, pts, samples=1600):
        self.pts = pts
        self.time_base = Fraction(1, 16000)
        self.samples = samples

    def to_ndarray(self):
        return np.ones((1, self.samples), dtype=np.int16) * 16384


class Container:
    start_time = 5_000_000
    duration = 2_000_000

    def __init__(self, frames):
        self.frames = frames
        self.streams = SimpleNamespace(audio=[SimpleNamespace(index=2, start_time=80000, time_base=Fraction(1, 16000)),
                                              SimpleNamespace(index=4, start_time=80000, time_base=Fraction(1, 16000))])
        self.selected = None
        self.closed = False

    def __enter__(self):
        return self

    def __exit__(self, *args):
        self.closed = True

    def decode(self, stream):
        self.selected = stream.index
        yield from self.frames


class DecodeTests(unittest.TestCase):
    def decode(self, container, cancel=None, **overrides):
        req = dict(dict(path="local.mp4", startUs=None, endUs=None), **overrides)
        class Resampler:
            def __init__(self, **kwargs):
                self.kwargs = kwargs
            def resample(self, frame):
                return [] if frame is None else [frame]
        av = SimpleNamespace(open=lambda *a, **kw: container, AudioResampler=Resampler)
        with patch.dict(sys.modules, {"av": av}), patch("neve_ai.asr.Path.is_file", return_value=True):
            return list(decode_chunks(req, cancel or threading.Event(), lambda *args: None))

    def test_pts_normalized_against_container_origin(self):
        container = Container([Frame(80000)])
        chunks = self.decode(container)
        self.assertEqual((0, 100_000), (chunks[0].start_us, chunks[0].end_us))
        self.assertEqual(2, container.selected)
        self.assertTrue(container.closed)
        self.assertAlmostEqual(0.5, float(chunks[0].samples[0]))

    def test_selected_audio_stream_is_absolute_index(self):
        container = Container([Frame(80000)])
        self.decode(container, audioStreamIndex=4)
        self.assertEqual(4, container.selected)

    def test_missing_audio_track_fails(self):
        with self.assertRaises(WorkerError):
            self.decode(Container([]), audioStreamIndex=1)

    def test_range_uses_actual_pts_after_preroll(self):
        container = Container([Frame(80000, samples=16000)])
        chunks = self.decode(container, **{"startUs": 250_000, "endUs": 750_000})
        self.assertEqual((250_000, 750_000), (chunks[0].start_us, chunks[0].end_us))
        self.assertEqual(8000, len(chunks[0].samples))

    def test_audio_delay_relative_to_video_is_preserved(self):
        chunks = self.decode(Container([Frame(88000)]))
        self.assertEqual(500_000, chunks[0].start_us)

    def test_pts_gap_splits_pcm(self):
        chunks = self.decode(Container([Frame(80000), Frame(96000)]))
        self.assertEqual(2, len(chunks))
        self.assertEqual(1_000_000, chunks[1].start_us)

    def test_buffer_is_bounded_at_30_seconds(self):
        container = Container([Frame(80000, samples=16000 * 65)])
        chunks = self.decode(container)
        self.assertEqual(3, len(chunks))
        self.assertTrue(all(len(chunk.samples) <= 30 * 16000 for chunk in chunks))

    def test_missing_pts_fails_instead_of_inventing_timestamp(self):
        with self.assertRaises(WorkerError):
            self.decode(Container([Frame(None)]))

    def test_cancel_closes_media_handle(self):
        cancel = threading.Event()
        cancel.set()
        container = Container([Frame(80000)])
        with self.assertRaises(Cancelled):
            self.decode(container, cancel=cancel)
        self.assertTrue(container.closed)

    def test_remote_source_not_opened(self):
        with patch("neve_ai.asr.Path.is_file", return_value=False), self.assertRaises(WorkerError):
            list(decode_chunks(dict(path="https://remote/media"), threading.Event(), lambda *a: None))


class WhisperAdapterTests(unittest.TestCase):
    def test_local_model_and_transcribe_configuration(self):
        calls = {}
        class Model:
            def __init__(self, path, **kwargs):
                calls["load"] = (path, kwargs)
            def transcribe(self, samples, **kwargs):
                calls["transcribe"] = kwargs
                word = SimpleNamespace(start=0, end=1, word="Hello")
                segment = SimpleNamespace(start=0, end=1, text="Hello", words=[word], no_speech_prob=0, avg_logprob=0)
                return iter([segment]), SimpleNamespace(language="en")
        with patch.dict(sys.modules, {"faster_whisper": SimpleNamespace(WhisperModel=Model)}):
            adapter = WhisperAsr(dict(path="local-model", device="cpu", computeType="int8"))
            segments = list(adapter.transcribe(AudioChunk(None, 0, 1_000_000, 1_000_000), "auto", 1, threading.Event()))
        self.assertEqual(1, len(segments))
        self.assertTrue(calls["load"][1]["local_files_only"])
        self.assertEqual("transcribe", calls["transcribe"]["task"])
        self.assertIsNone(calls["transcribe"]["language"])
        self.assertTrue(calls["transcribe"]["vad_filter"])
        self.assertTrue(calls["transcribe"]["word_timestamps"])
        self.assertFalse(calls["transcribe"]["condition_on_previous_text"])
        self.assertEqual(500, calls["transcribe"]["vad_parameters"]["min_silence_duration_ms"])


if __name__ == "__main__":
    unittest.main()
