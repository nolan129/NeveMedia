"""Local NLLB CT2 translation with bounded two-cue context and an LRU cache."""

from collections import Counter, OrderedDict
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

    def __init__(self, spec):
        import ctranslate2
        from transformers import AutoTokenizer
        self.tokenizer = AutoTokenizer.from_pretrained(spec["path"], local_files_only=True, trust_remote_code=False)
        self.model = ctranslate2.Translator(spec["path"], device=spec["device"], compute_type=spec["computeType"],
                                            inter_threads=1, intra_threads=4)

    def _tokens(self, text):
        return self.tokenizer.convert_ids_to_tokens(self.tokenizer.encode(text, add_special_tokens=False))

    def translate(self, text, source, target, context, cancel):
        check_cancel(cancel)
        src, dst = nllb_language(source), nllb_language(target)
        self.tokenizer.src_lang = src
        current = self._tokens(text)
        if len(current) > 384:
            raise WorkerError("TranslationTooLong", "Câu quá dài để dịch an toàn.")
        # NLLB is not an instruction model: never prepend a prose prompt. Encode
        # aligned previous cues and force their known translations as target prefix.
        # Only the newly generated suffix belongs to this cue.
        aligned = [c for c in context[-2:] if c.get("translatedText") and c.get("sourceLanguage") == source]
        previous_src, previous_dst = [], []
        for cue in reversed(aligned):
            a = self._tokens(cue["sourceText"] + "\n")
            b = self._tokens(cue["translatedText"] + "\n")
            if len(a) + len(previous_src) > self.CONTEXT_TOKENS or len(b) + len(previous_dst) > self.CONTEXT_TOKENS:
                break
            previous_src = a + previous_src
            previous_dst = b + previous_dst
        tokens = [src] + previous_src + current + [self.tokenizer.eos_token]
        prefix = [dst] + previous_dst
        output = self.model.translate_batch([tokens], target_prefix=[prefix], beam_size=1,
                                            max_input_length=self.INPUT_TOKENS, max_decoding_length=256)[0]
        check_cancel(cancel)
        hypothesis = output.hypotheses[0]
        if len(hypothesis) >= 256:
            raise WorkerError("TranslationTruncated", "Bản dịch vượt giới hạn; giữ câu gốc để kiểm tra.")
        if hypothesis[:len(prefix)] != prefix:
            raise WorkerError("TranslationContextMismatch", "Model không giữ được ngữ cảnh dịch.")
        return self.tokenizer.decode(self.tokenizer.convert_tokens_to_ids(hypothesis[len(prefix):]),
                                     skip_special_tokens=True).strip()

    def close(self):
        if self.model is not None:
            model, self.model = self.model, None
            try:
                model.unload_model()
            finally:
                self.tokenizer = None
                del model
