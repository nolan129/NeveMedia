import unittest

from neve_ai.asr import CueRules, Segment, Word


class CueTests(unittest.TestCase):
    def cues(self, segment, **kwargs):
        return list(CueRules().cues(segment, **kwargs))

    def test_trim(self):
        self.assertEqual("hello", self.cues(Segment(0, 1, " hello "))[0]["sourceText"])

    def test_empty(self):
        self.assertEqual([], self.cues(Segment(0, 1, "  ")))

    def test_punctuation_only(self):
        self.assertEqual([], self.cues(Segment(0, 1, "...")))

    def test_high_no_speech(self):
        self.assertEqual([], self.cues(Segment(0, 1, "ghost", no_speech_prob=0.9)))

    def test_low_log_probability(self):
        self.assertEqual([], self.cues(Segment(0, 1, "ghost", avg_logprob=-2)))

    def test_zero_duration(self):
        self.assertEqual([], self.cues(Segment(1, 1, "hello")))

    def test_nonfinite_timestamp(self):
        self.assertEqual([], self.cues(Segment(float("nan"), 1, "hello")))

    def test_nonnegative(self):
        self.assertEqual(0, self.cues(Segment(-1, 1, "hello"))[0]["startUs"])

    def test_offset_and_range(self):
        cue = self.cues(Segment(0, 2, "hello"), offset_us=10_000_000, start_us=10_500_000, end_us=11_500_000)[0]
        self.assertEqual((10_500_000, 11_500_000), (cue["startUs"], cue["endUs"]))

    def test_outside_range(self):
        self.assertEqual([], self.cues(Segment(0, 1, "hello"), start_us=2_000_000))

    def test_long_segment_splits_12_seconds(self):
        words = [Word(i, i + 1, f" w{i}") for i in range(30)]
        cues = self.cues(Segment(0, 30, "words", words))
        self.assertEqual(3, len(cues))
        self.assertTrue(all(0 < c["endUs"] - c["startUs"] <= 12_000_000 for c in cues))

    def test_punctuation_split(self):
        cues = self.cues(Segment(0, 2, "One. Two.", [Word(0, 1, "One."), Word(1, 2, " Two.")]))
        self.assertEqual(["One.", "Two."], [c["sourceText"] for c in cues])

    def test_silence_split(self):
        cues = self.cues(Segment(0, 3, "a b", [Word(0, 1, "a"), Word(2, 3, " b")]))
        self.assertEqual(2, len(cues))

    def test_cjk_without_word_timestamps(self):
        cues = self.cues(Segment(0, 30, "我们正在测试长句字幕是否分割正确"))
        self.assertGreater(len(cues), 1)
        self.assertEqual("我们正在测试长句字幕是否分割正确", "".join(c["sourceText"] for c in cues))

    def test_duplicate_overlap(self):
        rules = CueRules()
        list(rules.cues(Segment(0, 2, "hello")))
        self.assertEqual([], list(rules.cues(Segment(1, 3, "Hello!"))))

    def test_partial_overlap_words(self):
        rules = CueRules()
        list(rules.cues(Segment(0, 2, "hello world", [Word(0, 1, "hello"), Word(1, 2, " world")])))
        cues = list(rules.cues(Segment(1, 3, "world again", [Word(1, 2, "world"), Word(2, 3, " again")])))
        self.assertEqual(["again"], [c["sourceText"] for c in cues])

    def test_later_repetition_kept(self):
        rules = CueRules()
        list(rules.cues(Segment(0, 1, "yes")))
        self.assertEqual(1, len(list(rules.cues(Segment(2, 3, "yes")))))

    def test_out_of_order_dropped(self):
        rules = CueRules()
        list(rules.cues(Segment(10, 11, "later")))
        self.assertEqual([], list(rules.cues(Segment(0, 1, "earlier"))))

    def test_malformed_long_word_bound(self):
        cues = self.cues(Segment(0, 20, "hello", [Word(0, 20, "hello")]))
        self.assertLessEqual(cues[0]["endUs"] - cues[0]["startUs"], 12_000_000)

    def test_trimmed_cue_does_not_shift_timeline(self):
        cue = self.cues(Segment(3, 4, "  source  "), offset_us=20_000_000)[0]
        self.assertEqual(23_000_000, cue["startUs"])


if __name__ == "__main__":
    unittest.main()
