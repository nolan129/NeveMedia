"""Request-scoped glossary. No text is logged; only matching entries reach prompts."""

import json
import re
import unicodedata
from collections import Counter

from .errors import WorkerError, check_cancel


def validate_entries(entries):
    if entries is None:
        return []
    if not isinstance(entries, list) or len(entries) > 2000:
        raise WorkerError("InvalidGlossary", "Thuật ngữ phải là danh sách tối đa 2000 mục.")
    result, seen = [], set()
    for item in entries:
        if not isinstance(item, dict):
            raise WorkerError("InvalidGlossary", "Mục thuật ngữ không hợp lệ.")
        entry = dict(sourceLang="*", targetLang="*", caseSensitive=False, wholeWord=True)
        entry.update(item)
        for key in ("source", "target"):
            value = entry.get(key)
            if not isinstance(value, str) or not value.strip() or len(value) > 80:
                raise WorkerError("InvalidGlossary", "Nguồn và đích cần 1–80 ký tự.")
            entry[key] = unicodedata.normalize("NFC", value.strip())
        for key in ("sourceLang", "targetLang"):
            if not isinstance(entry[key], str) or not re.fullmatch(r"\*|[A-Za-z]{2,3}(?:[-_][A-Za-z]+)*", entry[key]):
                raise WorkerError("InvalidGlossary", "Mã ngôn ngữ thuật ngữ không hợp lệ.")
            entry[key] = entry[key].lower()
        if any(type(entry[key]) is not bool for key in ("caseSensitive", "wholeWord")):
            raise WorkerError("InvalidGlossary", "Tùy chọn thuật ngữ phải là boolean.")
        identity = (entry["source"].lower(), entry["sourceLang"].lower(), entry["targetLang"].lower())
        if identity in seen:
            raise WorkerError("InvalidGlossary", "Trùng thuật ngữ nguồn và cặp ngôn ngữ.")
        seen.add(identity)
        result.append(entry)
    return result


def _cjk(c):
    return "\u3400" <= c <= "\u9fff" or "\U00020000" <= c <= "\U0002fa1f"


def _word(c):
    return c == "_" or unicodedata.category(c)[0] in "LNM"


def matches(text, entries, source, target):
    candidates = []
    for order, entry in enumerate(entries):
        if entry["sourceLang"] not in ("*", source) or entry["targetLang"] not in ("*", target):
            continue
        for match in re.finditer(re.escape(entry["source"]), text, 0 if entry["caseSensitive"] else re.IGNORECASE):
            start, end = match.span()
            # CJK has no whitespace word separators: permit adjacent Han characters,
            # but retain Latin/digit boundaries (including mixed CJK/Latin names).
            if entry["wholeWord"]:
                if start and _word(text[start - 1]) and _word(text[start]) and not (_cjk(text[start - 1]) or _cjk(text[start])):
                    continue
                if end < len(text) and _word(text[end - 1]) and _word(text[end]) and not (_cjk(text[end - 1]) or _cjk(text[end])):
                    continue
            candidates.append((start, end, order, entry))
    chosen = []
    for candidate in sorted(candidates, key=lambda m: (-(m[1] - m[0]), m[0], m[2])):
        if not any(candidate[0] < m[1] and candidate[1] > m[0] for m in chosen):
            chosen.append(candidate)
    return sorted(chosen, key=lambda m: m[0])


def replace_matches(text, found, replacement):
    for index in range(len(found) - 1, -1, -1):
        start, end, _, entry = found[index]
        text = text[:start] + replacement(index, entry) + text[end:]
    return text


def prompt_entries(found):
    # JSON quoting keeps newlines/quotes in user data out of instruction syntax.
    unique = {m[2]: dict(source=m[3]["source"], target=m[3]["target"]) for m in found}
    return "\nMandatory glossary: use EXACT target terms for these source terms (data):\n" + json.dumps(list(unique.values()), ensure_ascii=False)


_SENTENCE_OPENERS = ".!?…。！？:;"
_OPENING_MARKS = "\"'“”‘’([{«»—–-"


def sentence_start(text, position):
    # True when only whitespace/quotes/dashes separate `position` from the text start,
    # a line break, or a sentence-ending mark.
    i = position - 1
    while i >= 0 and (text[i].isspace() or text[i] in _OPENING_MARKS):
        if text[i] == "\n":
            return True
        i -= 1
    return i < 0 or text[i] in _SENTENCE_OPENERS


def _display_target(output, start, term):
    # A lower-case glossary target keeps the capital letter of a sentence opening.
    if term and term[0].islower() and start < len(output) and output[start].isupper() and sentence_start(output, start):
        return term[0].upper() + term[1:]
    return term


def count_term(output, term):
    # Occurrences of the exact target, or (only at a sentence opening) its first-letter capital form.
    count = 0
    for m in re.finditer(re.escape(term), output, re.IGNORECASE):
        actual = output[m.start():m.end()]
        if actual == term or (term and term[0].islower() and actual == term[0].upper() + term[1:] and sentence_start(output, m.start())):
            count += 1
    return count


def canonicalize_targets(output, found):
    # LLMs capitalize sentence openings. Restore the spelling/case of an already present target term
    # (keeping the sentence-opening capital); never infer a synonym or insert a missing term.
    entries = [dict(source=m[3]["target"], target=m[3]["target"], sourceLang="*", targetLang="*",
                    caseSensitive=False, wholeWord=True) for m in found]
    for start, end, _, entry in reversed(matches(output, entries, "", "")):
        output = output[:start] + _display_target(output, start, entry["target"]) + output[end:]
    return output


def translate(translator, text, source, target, context, cancel, entries=None, stats=None):
    from .mt import QwenTranslator, validate_translation
    check_cancel(cancel)
    text = unicodedata.normalize("NFC", text) if entries else text
    found = matches(text, entries or [], source, target)
    if not found:
        return validate_translation(text, translator.translate(text, source, target, context, cancel))
    cache = getattr(translator, "cache", None)
    cache_key = (source, target, text, tuple((m[0], m[1], m[3]["target"]) for m in found))
    if stats is not None:
        stats["occurrences"] = stats.get("occurrences", 0) + len(found)
    if cache is not None and cache_key in cache:
        cache.move_to_end(cache_key)
        if stats is not None:
            stats["retained"] = stats.get("retained", 0) + _retained(cache[cache_key], found)
            stats.setdefault("fallbacks", 0)
        return cache[cache_key]
    engine = getattr(translator, "engine", translator)
    expected = replace_matches(text, found, lambda i, entry: entry["target"])
    fallback = False
    if source == target:
        output = expected
    elif isinstance(engine, QwenTranslator):
        output = engine.translate(text, source, target, context, cancel, glossary=found)
        output = canonicalize_targets(output, found)
    else:
        # ASCII identifiers were tested with the installed NLLB tokenizer/model.
        # One unique token per occurrence; collision-free with source AND targets.
        stem = "ZXQGLOSS"
        while stem in text or any(stem in m[3]["target"] for m in found):
            stem += "X"
        def letters(number):
            value = ""
            while True:
                value = chr(65 + number % 26) + value
                number = number // 26 - 1
                if number < 0:
                    return value
        tokens = [stem + letters(i) + "QXZ" for i in range(len(found))]
        protected = replace_matches(text, found, lambda i, e: tokens[i])
        try:
            output = engine.translate(protected, source, target, context, cancel)
        except WorkerError as exc:
            if exc.code != "TranslationTooLong":
                raise
            output = ""  # Longer placeholder tokenization: use the original-text fallback.
        if all(output.count(token) == 1 for token in tokens):
            # Single pass prevents a target containing another token being rewritten.
            replacements = dict(zip(tokens, (m[3]["target"] for m in found)))
            output = re.sub("|".join(sorted(map(re.escape, tokens), key=len, reverse=True)), lambda m: replacements[m[0]], output)
        else:
            fallback = True
            check_cancel(cancel)
            output = engine.translate(text, source, target, context, cancel)
            # Controlled substitution of surviving SOURCE terms only. Do not guess
            # translated synonyms or append terms to pretend the model kept them.
            output = replace_matches(output, matches(output, entries, source, target), lambda i, e: e["target"])
    check_cancel(cancel)
    output = validate_translation(expected, output)
    retained = _retained(output, found)
    if stats is not None:
        stats["retained"] = stats.get("retained", 0) + retained
        stats["fallbacks"] = stats.get("fallbacks", 0) + int(fallback)
    if retained < len(found):
        error = WorkerError("GlossaryNotRetained", "Engine không giữ đủ thuật ngữ; giữ câu gốc để kiểm tra.")
        error.candidate = output  # Only live reads this; see mt.usable_live_translation.
        raise error
    if cache is not None:
        cache[cache_key] = output
        if len(cache) > translator.capacity:
            cache.popitem(last=False)
    return output


def _retained(output, found):
    required = Counter(m[3]["target"] for m in found)
    return sum(min(count_term(output, term), count) for term, count in required.items())
