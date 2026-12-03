import json
import re
import threading
import unittest
from types import SimpleNamespace

from neve_ai.errors import WorkerError
from neve_ai.glossary import canonicalize_targets, matches, translate, validate_entries
from neve_ai.mt import CachedTranslator, QwenTranslator
from neve_ai.protocol import dispatch
from neve_ai.text import translate_text


class Echo:
    def __init__(self, damage=False):
        self.calls = []
        self.damage = damage

    def translate(self, text, source, target, context, cancel):
        self.calls.append(text)
        return re.sub(r"ZXQGLOSS\w+QXZ", "broken", text) if self.damage else text

    def close(self):
        pass


class GlossaryTests(unittest.TestCase):
    def setUp(self):
        self.entries = validate_entries([dict(source="Aurora", target="Cực Quang", sourceLang="en", targetLang="vi")])
        self.cancel = threading.Event()

    def test_matching_case_word_unicode_overlap(self):
        self.assertEqual(2, len(matches("Aurora AURORA Auroras", self.entries, "en", "vi")))
        entries = validate_entries([dict(source="神经网络", target="mạng nơ ron"), dict(source="网络", target="mạng"), dict(source="Đặng", target="tên")])
        found = matches("这个神经网络可以用 ĐẶNG", entries, "zh", "vi")
        self.assertEqual(["神经网络", "Đặng"], [m[3]["source"] for m in found])
        self.assertFalse(matches("Aurora", self.entries, "zh", "vi"))
        self.entries[0]["caseSensitive"] = True
        self.assertFalse(matches("aurora", self.entries, "en", "vi"))

    def test_placeholder_unique_roundtrip_repeated_terms_and_target_collision(self):
        echo = Echo()
        text = "Aurora and Aurora ZXQGLOSSAQXZ"
        stats = {}
        self.assertEqual("Cực Quang and Cực Quang ZXQGLOSSAQXZ", translate(echo, text, "en", "vi", [], self.cancel, self.entries, stats))
        self.assertNotIn("Aurora", echo.calls[0])
        self.assertEqual(dict(occurrences=2, retained=2, fallbacks=0), stats)

    def test_lost_placeholder_retranslates_original_and_never_leaks_broken_token(self):
        echo = Echo(damage=True)
        stats = {}
        self.assertEqual("Cực Quang is here", translate(echo, "Aurora is here", "en", "vi", [], self.cancel, self.entries, stats))
        self.assertEqual("Aurora is here", echo.calls[1]); self.assertEqual(1, stats["fallbacks"])

    def test_glossary_bypasses_original_name_validation_and_does_not_poison_cache(self):
        cached = CachedTranslator(Echo())
        self.assertEqual("Cực Quang", translate(cached, "Aurora", "en", "vi", [], self.cancel, self.entries))
        self.assertEqual("Aurora", translate(cached, "Aurora", "en", "vi", [], self.cancel))
        self.entries[0]["target"] = "Bình Minh"
        self.assertEqual("Bình Minh", translate(cached, "Aurora", "en", "vi", [], self.cancel, self.entries))

    def test_qwen_prompt_only_matching_pairs_and_quoted_data(self):
        engine = QwenTranslator.__new__(QwenTranslator)
        captured = []
        class Tokenizer:
            def apply_chat_template(self, messages, **kwargs):
                captured.extend(messages)
                return "prompt"
            def encode(self, text, **kwargs): return [1]
            def convert_ids_to_tokens(self, ids): return ["token"]
            def decode(self, ids, **kwargs): return "Cực Quang ở đây"
        engine.tokenizer = Tokenizer()
        engine.model = SimpleNamespace(generate_batch=lambda *a, **k: [SimpleNamespace(sequences_ids=[[1]])])
        entries = self.entries + validate_entries([dict(source="SECRET", target="private unrelated")])
        self.assertEqual("Cực Quang ở đây", translate(engine, "Aurora is here", "en", "vi", [], self.cancel, entries))
        self.assertIn("Mandatory glossary", captured[0]["content"])
        self.assertIn("Cực Quang", captured[0]["content"])
        self.assertNotIn("SECRET", captured[0]["content"])
        self.assertEqual("Aurora is here", captured[1]["content"])

    def test_validation_and_old_text_commands(self):
        with self.assertRaises(WorkerError): validate_entries([dict(source="x", target="y")] * 2)
        with self.assertRaises(WorkerError): validate_entries([dict(source="x" * 81, target="y")])
        request = dict(texts=["Aurora"], sourceLanguage="en", targetLanguage="vi")
        self.assertEqual(["Aurora"], translate_text(request, Echo(), self.cancel)["translations"])
        request["glossary"] = self.entries
        self.assertEqual(["Cực Quang"], translate_text(request, Echo(), self.cancel)["translations"])

    def test_target_casing_is_canonical_without_guessing_synonyms(self):
        entries = validate_entries([dict(source="neural network", target="mạng nơ ron")])
        found = matches("neural network", entries, "en", "vi")
        # A sentence opening keeps its capital letter; everywhere else the declared spelling wins.
        self.assertEqual("Mạng nơ ron ở đây", canonicalize_targets("Mạng nơ ron ở đây", found))
        self.assertEqual("Ở đây có mạng nơ ron", canonicalize_targets("Ở đây có Mạng nơ ron", found))
        self.assertEqual("Xong. Mạng nơ ron chạy, mạng nơ ron dừng", canonicalize_targets("Xong. Mạng nơ ron chạy, Mạng Nơ Ron dừng", found))
        self.assertEqual("\"Mạng nơ ron\" ở đây", canonicalize_targets("\"Mạng nơ ron\" ở đây", found))
        self.assertEqual("Mạng nơ-ron ở đây", canonicalize_targets("Mạng nơ-ron ở đây", found))

    def test_sentence_opening_capital_counts_as_retained_but_other_case_does_not(self):
        from neve_ai.glossary import count_term, sentence_start
        self.assertTrue(sentence_start("Mạng nơ ron", 0)); self.assertTrue(sentence_start("Xong. Mạng", 6))
        self.assertTrue(sentence_start("Dòng một\nMạng", 9)); self.assertTrue(sentence_start("- Mạng", 2)); self.assertFalse(sentence_start("Có Mạng", 3))
        self.assertEqual(1, count_term("Mạng nơ ron ở đây", "mạng nơ ron"))
        self.assertEqual(0, count_term("Có Mạng nơ ron", "mạng nơ ron"))
        self.assertEqual(2, count_term("Xong. Mạng nơ ron và mạng nơ ron", "mạng nơ ron"))
        self.assertEqual(0, count_term("MẠNG NƠ RON", "mạng nơ ron"))
        self.assertEqual(1, count_term("Cực Quang", "Cực Quang")); self.assertEqual(0, count_term("cực quang", "Cực Quang"))

    def test_failed_retention_reports_counts_without_inserting_target(self):
        engine = SimpleNamespace(translate=lambda *args: "bản dịch khác")
        stats = {}
        with self.assertRaises(WorkerError) as error:
            translate(engine, "Aurora", "en", "vi", [], self.cancel, self.entries, stats)
        self.assertEqual("GlossaryNotRetained", error.exception.code)
        self.assertEqual(1, stats["occurrences"]); self.assertEqual(0, stats["retained"])

    def test_same_language_uses_pure_replacement_and_matching_cache_is_reused(self):
        engine = CachedTranslator(Echo())
        entries = validate_entries([dict(source="Aurora", target="Cực Quang")])
        self.assertEqual("Cực Quang", translate(engine, "Aurora", "vi", "vi", [], self.cancel, entries))
        self.assertEqual([], engine.engine.calls)
        self.assertEqual("Cực Quang", translate(engine, "Aurora", "en", "vi", [], self.cancel, entries))
        self.assertEqual("Cực Quang", translate(engine, "Aurora", "en", "vi", [], self.cancel, entries))
        self.assertEqual(1, len(engine.engine.calls))

    def test_chunk_snapshot_limit_reset_and_reference(self):
        models = SimpleNamespace(translator=Echo())
        events = []
        emit = lambda kind, body: events.append((kind, body))
        dispatch("SetGlossary", dict(entries=self.entries, reset=True), models, emit, self.cancel)
        dispatch("TranslateText", dict(texts=["Aurora"], sourceLanguage="en", targetLanguage="vi", glossaryRef=True), models, emit, self.cancel)
        self.assertEqual(["Cực Quang"], events[-1][1]["translations"])
        dispatch("TranslateText", dict(texts=["Aurora"], sourceLanguage="en", targetLanguage="vi"), models, emit, self.cancel)
        self.assertEqual(["Aurora"], events[-1][1]["translations"])
        dispatch("SetGlossary", dict(entries=[], reset=True), models, emit, self.cancel)
        self.assertEqual([], models.glossary)
        with self.assertRaises(WorkerError): dispatch("SetGlossary", dict(entries=self.entries * 65, reset=True), models, emit, self.cancel)


if __name__ == "__main__":
    unittest.main()
