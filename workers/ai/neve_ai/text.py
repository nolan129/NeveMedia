"""Standalone local translation. No ASR, downloads, cue context or file output."""

import json

from .errors import WorkerError, check_cancel
from .mt import nllb_language
from .glossary import translate, validate_entries


def source_language(text):
    # Deliberately small heuristic; callers should pass an explicit ISO code when known.
    if any("\u3400" <= c <= "\u9fff" for c in text):
        return "zh"
    if any(c in "ăâđêôơưĂÂĐÊÔƠƯ" or "\u1ea0" <= c <= "\u1ef9" for c in text):
        return "vi"
    return "en"


def translate_text(request, translator, cancel):
    texts = request.get("texts")
    source, target = request.get("sourceLanguage"), request.get("targetLanguage")
    if (not isinstance(texts, list) or not 1 <= len(texts) <= 64
            or any(not isinstance(t, str) or not t.strip() for t in texts)
            or sum(map(len, texts)) > 32768
            or not isinstance(source, str) or not isinstance(target, str)):
        raise WorkerError("InvalidRequest", "Cần 1–64 đoạn văn bản, tối đa 32768 ký tự và ngôn ngữ nguồn/đích.")
    if source != "auto":
        nllb_language(source)
    nllb_language(target)
    check_cancel(cancel)
    if translator is None:
        raise WorkerError("ModelsNotLoaded", "Cần nạp model dịch NLLB-600M local trước khi dịch văn bản.")
    translations = []
    glossary = validate_entries(request.get("glossary"))
    glossary_stats = {}
    for text in texts:
        check_cancel(cancel)
        translations.append(translate(translator, text, source_language(text) if source == "auto" else source,
                                      target, [], cancel, glossary, glossary_stats))
    check_cancel(cancel)
    result = dict(translations=translations)
    if glossary:
        result["glossaryStats"] = glossary_stats
    if len(json.dumps(result, ensure_ascii=False).encode("utf-8")) > 240 * 1024:
        raise WorkerError("TranslationTooLong", "Bản dịch vượt giới hạn phản hồi; hãy chia nhỏ văn bản.")
    return result
