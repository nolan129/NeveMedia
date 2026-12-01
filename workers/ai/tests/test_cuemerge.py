"""Short offline cues: pure merge rules and fake-engine pipeline contracts."""

import threading
from types import SimpleNamespace
import unittest

from neve_ai.asr import AudioChunk, CueRules, Segment, Word
from neve_ai.cuemerge import ShortCueMerger, is_short, join_text
from neve_ai.errors import Cancelled, check_cancel
from neve_ai.job import run_job
from neve_ai.mt import CachedTranslator


def cue(start, end, text, language="en", cue_id="first"):
    return dict(id=cue_id, startUs=round(start * 1_000_000), endUs=round(end * 1_000_000),
                sourceText=text, sourceLanguage=language, translatedText=None, revision=1, status="final")


def merge(*cues):
    merger, result = ShortCueMerger(), []
    for item in cues:
        result.extend(merger.push(item))
    return result + merger.flush()


class CueMergeTests(unittest.TestCase):
    def test_short_incoming_prefers_previous_over_next(self):
        first = cue(0, 2, "we are ready", cue_id="a")
        short = cue(2.1, 2.5, "now", cue_id="b")
        last = cue(2.6, 4.6, "let us go", cue_id="c")
        result = merge(first, short, last)
        self.assertEqual(["we are ready now", "let us go"], [c["sourceText"] for c in result])
        self.assertEqual(dict(first, endUs=2_500_000, sourceText="we are ready now"), result[0])
        self.assertEqual("we are ready", first["sourceText"])

    def test_short_first_merges_forward(self):
        first = cue(0, 0.4, "please", cue_id="a")
        result = merge(first, cue(0.6, 2, "come here", cue_id="b"))
        self.assertEqual([dict(first, endUs=2_000_000, sourceText="please come here")], result)

    def test_short_tries_next_when_previous_is_too_far(self):
        result = merge(cue(0, 2, "previous sentence"), cue(3, 3.4, "please", cue_id="b"),
                       cue(3.6, 5, "come here", cue_id="c"))
        self.assertEqual(["previous sentence", "please come here"], [c["sourceText"] for c in result])
        self.assertEqual("b", result[1]["id"])

    def test_gap_boundary(self):
        for gap, count in ((0.6, 1), (0.600001, 2)):
            with self.subTest(gap=gap):
                result = merge(cue(0, 2, "first sentence"), cue(2 + gap, 2.9 + gap, "now"))
                self.assertEqual(count, len(result))

    def test_duration_boundary_includes_silence(self):
        for end, count in ((8, 1), (8.000001, 2)):
            with self.subTest(end=end):
                result = merge(cue(0, 7, "a fairly long sentence"), cue(7.6, end, "yes"))
                self.assertEqual(count, len(result))

    def test_cannot_merge_backward_over_eight_seconds_but_can_forward(self):
        result = merge(cue(0, 7.5, "a fairly long sentence"), cue(7.7, 8.2, "yes", cue_id="b"),
                       cue(8.3, 10, "we can go"))
        self.assertEqual(["a fairly long sentence", "yes we can go"], [c["sourceText"] for c in result])

    def test_long_cues_remain_separate_even_when_adjacent(self):
        first, second = cue(0, 1, "two words"), cue(1, 2, "more words")
        self.assertEqual([first, second], merge(first, second))

    def test_cjk_three_character_threshold_excludes_punctuation(self):
        self.assertTrue(is_short(cue(0, 2, "字幕，", "zh")))
        self.assertFalse(is_short(cue(0, 1, "字幕好。", "zh")))
        self.assertTrue(is_short(cue(0, 0.999999, "这是很长的文字", "zh")))

    def test_latin_word_threshold_and_duration(self):
        for text, duration, expected in (("hello!", 2, True), ("two words", 1, False),
                                         ("two words", 0.999999, True), ("xin chào", 1, False),
                                         ("don't", 2, True)):
            with self.subTest(text=text, duration=duration):
                self.assertEqual(expected, is_short(cue(0, duration, text)))

    def test_language_specific_join_and_boundary_punctuation(self):
        for language, left, right, expected in (
                ("zh", "字幕，", "，在这里", "字幕，在这里"),
                ("ja", "字幕", "です", "字幕です"),
                ("ko", "자막", "입니다", "자막입니다"),
                ("th", "สวัสดี", "ครับ", "สวัสดีครับ"),
                ("en", " hello, ", " , world ", " hello, world "),
                ("vi", "xin", "chào", "xin chào")):
            with self.subTest(language=language):
                self.assertEqual(expected, join_text(left, right, language))
        self.assertEqual("wait... please", join_text("wait...", "please", "en"))

    def test_cjk_merge_retains_language(self):
        result = merge(cue(0, 1.5, "字幕，", "zh"), cue(1.7, 3, "，在这里生成", "zh"))
        self.assertEqual(["字幕，在这里生成"], [c["sourceText"] for c in result])
        self.assertEqual("zh", result[0]["sourceLanguage"])

    def test_no_merge_across_language_change(self):
        cues = [cue(0, 0.5, "yes", "en"), cue(0.6, 1, "是", "zh")]
        self.assertEqual(cues, merge(*cues))

    def test_single_pending_flush_is_idempotent(self):
        merger, single = ShortCueMerger(), cue(0, 0.2, "yes")
        self.assertEqual([], merger.push(single))
        self.assertEqual([single], merger.flush())
        self.assertEqual([], merger.flush())
        self.assertEqual([], ShortCueMerger().flush())

    def test_only_one_undecided_cue_is_held(self):
        merger = ShortCueMerger()
        first, second = cue(0, 2, "first sentence"), cue(3, 5, "second sentence")
        self.assertEqual([], merger.push(first))
        self.assertEqual([first], merger.push(second))
        self.assertEqual([second], merger.flush())

    def test_disabled_emits_immediately(self):
        merger, single = ShortCueMerger(enabled=False), cue(0, 0.2, "yes")
        self.assertEqual([single], merger.push(single))
        self.assertEqual([], merger.flush())

    def test_twelve_second_cue_rules_bound_survives(self):
        rules = CueRules()
        normalized = list(rules.cues(Segment(0, 25, "long text", [Word(0, 25, "long text")])))
        first = dict(cue(0, 12, "unused"), **normalized[0])
        result = merge(first, cue(12.1, 12.5, "yes"))
        self.assertEqual([first, cue(12.1, 12.5, "yes")], result)
        self.assertTrue(all(c["endUs"] - c["startUs"] <= 12_000_000 for c in result))

    def test_chain_preserves_order_ids_and_eight_second_merge_bound(self):
        items = [cue(i, i + 0.4, f"word{i}", cue_id=str(i)) for i in range(24)]
        result = merge(*items)
        self.assertEqual(" ".join(c["sourceText"] for c in items), " ".join(c["sourceText"] for c in result))
        self.assertEqual(["0", "8", "16"], [c["id"] for c in result])
        self.assertTrue(all(c["endUs"] - c["startUs"] <= 8_000_000 for c in result))
        self.assertTrue(all(a["startUs"] < b["startUs"] for a, b in zip(result, result[1:])))


class LeadInFragmentTests(unittest.TestCase):
    def run_merger(self, cues):
        merger = ShortCueMerger()
        out = []
        for item in cues:
            out.extend(merger.push(item))
        return out + merger.flush()

    def test_short_lead_in_after_finished_sentence_joins_the_next_cue_not_the_previous(self):
        # Observed on a real zh clip: "请注意," was glued to the previous sentence and its meaning was lost in translation.
        out = self.run_merger([cue(7.42, 11.92, "字幕全部在本地生成，不需要任何云服务。", "zh", "a"),
                               cue(12.5, 13.36, "请注意,", "zh", "b"),
                               cue(13.92, 19.22, "转写要把名字和数字,比如2026年,保持正确。", "zh", "c")])
        self.assertEqual(["a", "b"], [c["id"] for c in out])
        self.assertEqual("字幕全部在本地生成，不需要任何云服务。", out[0]["sourceText"])
        self.assertEqual("请注意,转写要把名字和数字,比如2026年,保持正确。", out[1]["sourceText"])
        self.assertEqual((12_500_000, 19_220_000), (out[1]["startUs"], out[1]["endUs"]))

    def test_short_fragment_without_terminal_or_continuation_still_joins_previous(self):
        out = self.run_merger([cue(0, 4, "this is a long enough first line", "en", "a"),
                               cue(4.2, 4.8, "okay", "en", "b")])
        self.assertEqual(["a"], [c["id"] for c in out])
        self.assertEqual("this is a long enough first line okay", out[0]["sourceText"])

    def test_short_cue_after_finished_sentence_stays_alone_when_nothing_follows(self):
        out = self.run_merger([cue(0, 4, "That is the whole story.", "en", "a"), cue(4.2, 4.8, "Right.", "en", "b")])
        self.assertEqual(["a", "b"], [c["id"] for c in out])


class FakeAsr:
    def __init__(self, segments, language="en"):
        self.segments, self.detected_language = segments, language

    def transcribe(self, *args):
        yield from self.segments


class FakeMt:
    def __init__(self, order):
        self.calls, self.order = [], order

    def translate(self, text, source, target, context, cancel):
        self.order.append("translate")
        self.calls.append((text, source, target, list(context)))
        return "dịch " + text


def decoder(*args):
    yield AudioChunk(None, 0, 10_000_000, 10_000_000)


class OfflineMergeJobTests(unittest.TestCase):
    def run_fake(self, segments, *, deferred=False, overrides=None, decode=decoder, emit_hook=None,
                 mt_factory=None, language="en"):
        events, order, cancel = [], [], threading.Event()
        request = dict(jobId="merge-job", path="local.mp4", sourceLanguage="auto", targetLanguage="vi", vad=True)
        request.update(overrides or {})
        mt = mt_factory(order) if mt_factory else FakeMt(order)
        def emit(kind, payload):
            events.append((kind, payload))
            if emit_hook:
                emit_hook(kind, payload, cancel)
        def release():
            self.assertTrue(any(k == "CueFinal" for k, _ in events))
            order.append("release")
        def load():
            self.assertEqual("release", order[-1])
            order.append("load")
            return mt
        store = SimpleNamespace(deferred_translator=object(), release_asr=release, load_deferred_translator=load)
        run_job(request, FakeAsr(segments, language), None if deferred else mt, emit, cancel,
                decoder=decode, model_store=store if deferred else None)
        return events, mt, order

    @staticmethod
    def finals(events):
        return [p["cue"] for k, p in events if k == "CueFinal"]

    def test_inline_translates_only_merged_text_revision_one(self):
        events, mt, _ = self.run_fake([Segment(0, 2, "we are ready"), Segment(2.1, 2.5, "now")])
        cues = self.finals(events)
        self.assertEqual(["we are ready now"], [c[0] for c in mt.calls])
        self.assertEqual(1, len(cues))
        self.assertEqual((0, 2_500_000, "en", 1, "final", "dịch we are ready now"),
                         tuple(cues[0][key] for key in ("startUs", "endUs", "sourceLanguage", "revision", "status", "translatedText")))
        self.assertEqual(("JobDone", 1), (events[-1][0], events[-1][1]["cueCount"]))

    def test_qwen_phase_two_uses_merged_text_and_same_id(self):
        events, mt, order = self.run_fake([Segment(0, 0.4, "please"), Segment(0.5, 2, "come here")], deferred=True)
        first, second = self.finals(events)
        self.assertEqual((1, "translationPending", None), (first["revision"], first["status"], first["translatedText"]))
        self.assertEqual(dict(first, revision=2, status="final", translatedText="dịch please come here"), second)
        self.assertEqual([("please come here", "en", "vi", [])], mt.calls)
        self.assertEqual(["release", "load", "translate"], order)
        self.assertEqual(1, events[-1][1]["cueCount"])

    def test_opt_out_for_inline_and_deferred(self):
        for deferred in (False, True):
            with self.subTest(deferred=deferred):
                events, mt, _ = self.run_fake([Segment(0, 0.4, "please"), Segment(0.5, 2, "come here")],
                                               deferred=deferred, overrides=dict(mergeShortCues=False))
                self.assertEqual(["please", "come here"], [c[0] for c in mt.calls])
                self.assertEqual(2, events[-1][1]["cueCount"])
                self.assertEqual([1, 1, 2, 2] if deferred else [1, 1], [c["revision"] for c in self.finals(events)])

    def test_boolean_validation_is_strict(self):
        for value in (None, 0, 1, "false", [], {}):
            with self.subTest(value=value):
                events, mt, _ = self.run_fake([], overrides=dict(mergeShortCues=value))
                self.assertEqual(("JobFailed", "InvalidRequest"), (events[-1][0], events[-1][1]["code"]))
                self.assertEqual([], mt.calls)

    def test_last_isolated_short_cue_flushes_at_eof(self):
        events, mt, _ = self.run_fake([Segment(0, 0.2, "yes")])
        self.assertEqual(["yes"], [c["sourceText"] for c in self.finals(events)])
        self.assertEqual(["yes"], [c[0] for c in mt.calls])
        self.assertEqual("JobDone", events[-1][0])

    def test_no_translation_still_merges_and_flushes(self):
        events, mt, _ = self.run_fake([Segment(0, 0.3, "please"), Segment(0.4, 2, "come here")],
                                      overrides=dict(targetLanguage=None))
        self.assertEqual([], mt.calls)
        self.assertEqual(["please come here"], [c["sourceText"] for c in self.finals(events)])
        self.assertEqual("final", self.finals(events)[0]["status"])

    def test_cancel_in_asr_flushes_pending_without_translation(self):
        for deferred in (False, True):
            with self.subTest(deferred=deferred):
                def segments(cancel_holder):
                    yield Segment(0, 0.3, "please")
                    cancel_holder[0].set()
                    yield Segment(1, 2, "unprocessed text")
                holder = []
                def decode(req, cancel, progress):
                    holder.append(cancel)
                    yield from decoder()
                events, mt, order = self.run_fake(segments(holder), deferred=deferred, decode=decode)
                self.assertEqual(["please"], [c["sourceText"] for c in self.finals(events)])
                self.assertEqual("translationPending", self.finals(events)[0]["status"])
                self.assertEqual([], mt.calls)
                self.assertEqual([], order)
                self.assertEqual("JobCancelled", events[-1][0])

    def test_cancel_decoder_flushes_merged_pending_once(self):
        def decode(req, cancel, progress):
            yield from decoder()
            cancel.set()
            check_cancel(cancel)
        events, mt, _ = self.run_fake([Segment(0, 0.3, "please"), Segment(0.4, 2, "come here")], decode=decode)
        cues = self.finals(events)
        self.assertEqual(["please come here"], [c["sourceText"] for c in cues])
        self.assertEqual("translationPending", cues[0]["status"])
        self.assertEqual([], mt.calls)
        self.assertEqual("JobCancelled", events[-1][0])

    def test_cancel_during_inline_mt_preserves_decided_and_waiting_cues(self):
        class CancelMt(FakeMt):
            def translate(self, text, source, target, context, cancel):
                cancel.set()
                raise Cancelled()
        events, _, _ = self.run_fake([Segment(0, 2, "first sentence"), Segment(3, 5, "second sentence")],
                                     mt_factory=CancelMt)
        cues = self.finals(events)
        self.assertEqual(["first sentence", "second sentence"], [c["sourceText"] for c in cues])
        self.assertTrue(all(c["status"] == "translationPending" and c["translatedText"] is None for c in cues))
        self.assertEqual("JobCancelled", events[-1][0])

    def test_cancel_from_emit_flushes_next_waiting_cue(self):
        def hook(kind, payload, cancel):
            if kind == "CueFinal":
                cancel.set()
        events, mt, _ = self.run_fake([Segment(0, 2, "first sentence"), Segment(3, 5, "second sentence")], emit_hook=hook)
        cues = self.finals(events)
        self.assertEqual(["first sentence", "second sentence"], [c["sourceText"] for c in cues])
        self.assertEqual(["final", "translationPending"], [c["status"] for c in cues])
        self.assertEqual(1, len(mt.calls))
        self.assertEqual("JobCancelled", events[-1][0])

    def test_qwen_cancel_in_phase_two_keeps_merged_revision_one(self):
        class CancelMt(FakeMt):
            def translate(self, text, source, target, context, cancel):
                cancel.set()
                raise Cancelled()
        events, _, _ = self.run_fake([Segment(0, 0.3, "please"), Segment(0.4, 2, "come here")],
                                     deferred=True, mt_factory=CancelMt)
        cues = self.finals(events)
        self.assertEqual([("please come here", 1, "translationPending")],
                         [(c["sourceText"], c["revision"], c["status"]) for c in cues])
        self.assertEqual("JobCancelled", events[-1][0])

    def test_cross_chunk_merge_and_stream_before_eof(self):
        events = []
        def decode(req, cancel, progress):
            yield AudioChunk(None, 0, 1_000_000, 5_000_000)
            self.assertEqual([], [p for k, p in events if k == "CueFinal"])
            yield AudioChunk(None, 1_000_000, 5_000_000, 5_000_000)
            self.assertEqual(["please come here"], [p["cue"]["sourceText"] for k, p in events if k == "CueFinal"])
        class ChunkAsr:
            detected_language = "en"
            def transcribe(self, chunk, *args):
                if chunk.start_us == 0:
                    yield Segment(0.5, 0.8, "please")
                else:
                    yield Segment(0, 1.5, "come here")
                    yield Segment(2, 4, "second sentence")
        run_job(dict(jobId="chunks", path="local.mp4", sourceLanguage="auto", targetLanguage=None, vad=True),
                ChunkAsr(), None, lambda k, p: events.append((k, p)), threading.Event(), decode)
        self.assertEqual("JobDone", events[-1][0])
        self.assertEqual(2, events[-1][1]["cueCount"])
        self.assertEqual([500_000, 3_000_000], [c["startUs"] for c in self.finals(events)])

    def test_cache_keys_and_context_use_merged_text(self):
        engines = []
        def cached(order):
            engine = FakeMt(order)
            engines.append(engine)
            return CachedTranslator(engine)
        events, _, _ = self.run_fake([Segment(0, 0.3, "please"), Segment(0.4, 2, "come here"),
                                      Segment(3, 3.3, "please"), Segment(3.4, 5, "come here"),
                                      Segment(6, 8, "last sentence")], mt_factory=cached)
        self.assertEqual(["please come here", "last sentence"], [c[0] for c in engines[0].calls])
        self.assertEqual(["please come here", "please come here"],
                         [c["sourceText"] for c in engines[0].calls[-1][3]])
        self.assertEqual(3, events[-1][1]["cueCount"])


if __name__ == "__main__":
    unittest.main()
