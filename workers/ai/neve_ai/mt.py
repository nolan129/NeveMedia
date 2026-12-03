"""Local NLLB/Qwen CT2 translation with validation and an LRU cache."""

from collections import Counter, OrderedDict
from pathlib import Path
import re

from .errors import WorkerError, check_cancel

LANGUAGES = {"zh": "zho_Hans", "en": "eng_Latn", "vi": "vie_Latn", "ja": "jpn_Jpan",
             "ko": "kor_Hang", "fr": "fra_Latn", "de": "deu_Latn", "es": "spa_Latn",
             "ru": "rus_Cyrl", "th": "tha_Thai", "id": "ind_Latn"}


def nllb_language(iso):
    try:
        return LANGUAGES[iso]
    except KeyError:
        raise WorkerError("UnsupportedLanguage", "Ngôn ngữ dịch chưa được hỗ trợ.") from None


def validate_translation(source, translated):
    if not isinstance(translated, str) or not translated.strip():
        raise WorkerError("TranslationEmpty", "Model không trả bản dịch hợp lệ.")
    numbers = lambda text: Counter(re.findall(r"\d+(?:[.,:/-]\d+)*", text))
    if numbers(source) != numbers(translated):
        raise WorkerError("TranslationNumbersChanged", "Bản dịch thay đổi số; giữ câu gốc để kiểm tra.")
    # Conservative protection for acronyms, mixed-case identifiers and multiword names.
    names = re.findall(r"\b(?:[A-Z][a-z]+(?:[A-Z][A-Za-z]*)+|[A-Z]{2,}|[A-Z][a-z]+(?: [A-Z][a-z]+)+)\b", source)
    if any(name not in translated for name in names):
        raise WorkerError("TranslationNamesChanged", "Bản dịch thay đổi tên riêng; giữ câu gốc để kiểm tra.")
    return translated.strip()


class CachedTranslator:
    def __init__(self, engine, capacity=2048):
        self.engine = engine
        self.capacity = capacity
        self.cache = OrderedDict()

    def translate(self, text, source, target, context, cancel):
        check_cancel(cancel)
        nllb_language(source)
        nllb_language(target)
        key = (source, target, text)
        if key in self.cache:
            self.cache.move_to_end(key)
            return self.cache[key]
        value = text if source == target else self.engine.translate(text, source, target, context[-2:], cancel)
        check_cancel(cancel)
        value = validate_translation(text, value)
        self.cache[key] = value
        if len(self.cache) > self.capacity:
            self.cache.popitem(last=False)
        return value

    def close(self):
        self.cache.clear()
        self.engine.close()


class NllbTranslator:
    CONTEXT_TOKENS = 96
    INPUT_TOKENS = 512

    def __init__(self, spec, tokenizer=None, model_factory=None):
        if tokenizer is None:
            path = Path(spec["path"]) / "tokenizer.json"
            if not path.is_file():
                raise WorkerError("ModelMissing", "Không tìm thấy tokenizer.json của model NLLB local.")
            from tokenizers import Tokenizer
            tokenizer = Tokenizer.from_file(str(path))
        self.tokenizer = tokenizer
        if model_factory is None:
            import ctranslate2
            model_factory = ctranslate2.Translator
        self.model = model_factory(spec["path"], device=spec["device"], compute_type=spec["computeType"],
                                   inter_threads=1, intra_threads=4)

    def _tokens(self, text):
        return self.tokenizer.encode(text, add_special_tokens=False).tokens

    def translate(self, text, source, target, context, cancel):
        check_cancel(cancel)
        src, dst = nllb_language(source), nllb_language(target)
        current = self._tokens(text)
        if len(current) > 384:
            raise WorkerError("TranslationTooLong", "Câu quá dài để dịch an toàn.")
        # NLLB is not an instruction model and has no real context window. Forcing the previous cues' translations as a
        # target prefix (the earlier approach) was measured on the real model to corrupt the START of later cues: dropped
        # first syllables ("Lần" -> "n"), empty outputs, and a hallucinated opening phrase copied across many cues.
        # Each cue is therefore translated on its own; `context` stays in the signature for engines that can use it.
        tokens = [src] + current + ["</s>"]
        prefix = [dst]
        output = self.model.translate_batch([tokens], target_prefix=[prefix], beam_size=1,
                                            max_input_length=self.INPUT_TOKENS, max_decoding_length=256)[0]
        check_cancel(cancel)
        hypothesis = output.hypotheses[0]
        if len(hypothesis) >= 256:
            raise WorkerError("TranslationTruncated", "Bản dịch vượt giới hạn; giữ câu gốc để kiểm tra.")
        if hypothesis[:len(prefix)] != prefix:
            raise WorkerError("TranslationContextMismatch", "Model không giữ được ngữ cảnh dịch.")
        return self.tokenizer.decode([self.tokenizer.token_to_id(token) for token in hypothesis[len(prefix):]],
                                     skip_special_tokens=True).strip()

    def close(self):
        if self.model is not None:
            model, self.model = self.model, None
            try:
                model.unload_model()
            finally:
                self.tokenizer = None
                del model


class QwenTranslator:
    LANGUAGE_NAMES = dict(zh="Chinese", en="English", ja="Japanese", ko="Korean", fr="French",
                          de="German", es="Spanish", ru="Russian", th="Thai", id="Indonesian", vi="Vietnamese")
    SYSTEM_PROMPT = ("You are a professional subtitle translator. Translate the user's {language} text into natural, "
                     "concise spoken Vietnamese. Keep names and numbers. Output ONLY the Vietnamese translation, nothing else.")

    def __init__(self, spec):
        import ctranslate2
        from transformers import AutoTokenizer
        self.tokenizer = AutoTokenizer.from_pretrained(spec["path"], local_files_only=True, trust_remote_code=False)
        self.model = ctranslate2.Generator(spec["path"], device=spec["device"], compute_type=spec["computeType"])

    @staticmethod
    def _clean(text):
        text = re.sub(r"<think>.*?(?:</think>|\Z)", "", text, flags=re.DOTALL | re.IGNORECASE).strip()
        wrappers = {'"': '"', "'": "'", "“": "”", "‘": "’", "«": "»", "(": ")", "[": "]", "{": "}"}
        while text:
            previous = text
            text = re.sub(r"^Bản dịch\s*:\s*", "", text, flags=re.IGNORECASE).strip()
            if len(text) >= 2 and wrappers.get(text[0]) == text[-1]:
                text = text[1:-1].strip()
            if text == previous:
                break
        if not text:
            raise WorkerError("TranslationEmpty", "Model không trả bản dịch hợp lệ.")
        return text

    def translate(self, text, source, target, context, cancel, glossary=None):
        check_cancel(cancel)
        if source not in self.LANGUAGE_NAMES or target != "vi":
            raise WorkerError("UnsupportedLanguage", "Ngôn ngữ dịch chưa được hỗ trợ.")
        # Cue text is data in a separate user message; no preceding cues enter the prompt.
        messages = [dict(role="system", content=self.SYSTEM_PROMPT.format(language=self.LANGUAGE_NAMES[source])),
                    dict(role="user", content=text)]
        if glossary:
            from .glossary import prompt_entries
            messages[0]["content"] += prompt_entries(glossary)
        prompt = self.tokenizer.apply_chat_template(messages, tokenize=False, add_generation_prompt=True)
        tokens = self.tokenizer.convert_ids_to_tokens(self.tokenizer.encode(prompt, add_special_tokens=False))
        max_length = 160 if len(self.tokenizer.encode(text, add_special_tokens=False)) > 64 else 96
        output = self.model.generate_batch([tokens], max_length=max_length, sampling_topk=1, beam_size=1,
                                           include_prompt_in_result=False)[0]
        check_cancel(cancel)
        translated = self.tokenizer.decode(output.sequences_ids[0], skip_special_tokens=True)
        return self._clean(translated)

    def close(self):
        if self.model is not None:
            model, self.model = self.model, None
            try:
                model.unload_model()
            finally:
                self.tokenizer = None
                del model
