"""Pure, one-cue lookahead for short offline subtitle cues."""

import re
import unicodedata


SHORT_US = 1_000_000
MAX_GAP_US = 600_000
MAX_MERGED_US = 8_000_000
NO_SPACE_LANGUAGES = frozenset(("zh", "ja", "ko", "th"))


TERMINAL = "。！？.!?…"
CONTINUATION = ",，、:：;；"


def ends_with(text, characters):
    stripped = text.rstrip()
    return bool(stripped) and stripped[-1] in characters


def is_short(cue):
    if cue["endUs"] - cue["startUs"] < SHORT_US:
        return True
    text = cue["sourceText"]
    if cue["sourceLanguage"] in NO_SPACE_LANGUAGES:
        # Count content, excluding whitespace and punctuation.
        return sum(c.isalnum() for c in text) < 3
    return len(re.findall(r"[^\W_]+(?:['’-][^\W_]+)*", text)) < 2


def join_text(left, right, language):
    left, right = left.rstrip(), right.lstrip()
    # Only deduplicate punctuation at the join; preserve punctuation inside cues.
    while left and right and left[-1] == right[0] and unicodedata.category(right[0]).startswith("P"):
        right = right[1:].lstrip()
    separator = "" if language in NO_SPACE_LANGUAGES or not left or not right else " "
    return left + separator + right


class ShortCueMerger:
    """Consume normalized cues; never mutate inputs or revisit emitted cues.

    CueRules bounds individual cues to 12 seconds. Merges have a stricter
    8-second bound, including the gap, so cannot exceed that existing limit.
    """

    def __init__(self, enabled=True):
        self.enabled = enabled
        self._pending = None

    @staticmethod
    def _can_merge(first, second):
        return (first["sourceLanguage"] == second["sourceLanguage"]
                and first["startUs"] <= second["startUs"]
                and first["endUs"] <= second["endUs"]
                and second["startUs"] - first["endUs"] <= MAX_GAP_US
                and second["endUs"] - first["startUs"] <= MAX_MERGED_US)

    def push(self, cue):
        if not self.enabled:
            return [cue]
        previous = self._pending
        if previous is None:
            self._pending = cue
            return []
        # A short incoming cue belongs to its predecessor first. Otherwise a
        # short pending cue can attach forward to this incoming cue.
        if (is_short(cue) or is_short(previous)) and self._can_merge(previous, cue):
            if (is_short(cue) and not is_short(previous)
                    and (ends_with(previous["sourceText"], TERMINAL) or ends_with(cue["sourceText"], CONTINUATION))):
                # Real regression ("字幕全部在本地生成。" + "请注意,"): a short lead-in fragment such as "请注意," belongs to
                # the NEXT cue, and a short cue after a finished sentence must not be glued to it. Keep it pending.
                self._pending = cue
                return [previous]
            self._pending = dict(previous, endUs=cue["endUs"],
                                 sourceText=join_text(previous["sourceText"], cue["sourceText"],
                                                      previous["sourceLanguage"]))
            return []
        self._pending = cue
        return [previous]

    def flush(self):
        cue, self._pending = self._pending, None
        return [] if cue is None else [cue]
