"""A3275 (reply v19, GWTL #57066): what a refusal said again in other words may say.

The model fills a gap with something made up ('I cannot kiss anyone' -> 'I cannot leave you
alone', L12589) or turns the no around. The rule prescribes no sentence: a new sentence may only
have words of the inhabitant's own refusal and small general ones, and it keeps the refusal's
negation. The words are data of the prompt (conversation/again: [settings.small_words],
[settings.negations])."""

from __future__ import annotations

import re
from collections.abc import Iterable, Mapping
from dataclasses import dataclass, replace
from fnmatch import fnmatchcase
from typing import Any, cast

_WORD = re.compile(r"[^\W\d_]+(?:'[^\W\d_]+)?")
_PART = re.compile(r"[,;:.!?\u2013\u2014]|\b(?:and|or|but|und|oder|aber)\b", re.IGNORECASE)


_ENDINGS = (
    "en",
    "er",
    "es",
    "em",
    "st",
    "e",
    "n",
    "t",
    "s",
)  # another form of a word, not its core
_CORE_MIN = 4  # letters


def _core(word: str) -> str:
    """'spreche' and 'sprechen' are one word; short ones stay as they are."""
    for ending in _ENDINGS:
        if word.endswith(ending) and len(word) - len(ending) >= _CORE_MIN:
            return word[: -len(ending)]
    return word


def words_of(text: str) -> list[str]:
    """The words of a text, lower case; "don't" is one word, with either apostrophe."""
    return _WORD.findall(text.replace("\u2019", "'").lower())


@dataclass(frozen=True)
class Faithful:
    """The rule for one refusal in one language."""

    allowed: frozenset[str]
    cores: frozenset[str]  # of the refusal's own words: they may come in another form
    negations: tuple[str, ...]  # words; '*' stands for the rest of one ("kein*", "*n't")
    refuses: bool  # the refusal itself has a negation
    willing: frozenset[str]  # 'want', 'can': the no belongs to them

    @classmethod
    def to(cls, own: str, marked: str, settings: Mapping[str, Any], locale: str) -> Faithful:
        """`own`: the refusal as it was said; `marked`: the same without what cannot be said -
        only its words are allowed again."""
        small = _words(settings, "small_words", locale)
        named = cast(Mapping[str, Mapping[str, object]], settings["words"])[locale]
        said_for_it = [w for key in ("deed", "thing") for w in words_of(str(named[key]))]
        negations = tuple(_words(settings, "negations", locale))
        willing = frozenset(_words(settings, "willing", locale))
        its_own = words_of(marked)
        cores = frozenset(_core(w) for w in its_own)
        rule = cls(frozenset({*small, *said_for_it, *its_own}), cores, negations, False, willing)
        return replace(rule, refuses=rule.count(own) > 0)

    def _negates(self, word: str) -> bool:
        return any(fnmatchcase(word, pattern) for pattern in self.negations)

    def count(self, text: str) -> int:
        return sum(self._negates(word) for word in words_of(text))

    def foreign(self, said: str) -> list[str]:
        """The words the refusal does not have and that are no small general ones, once each."""
        return list(
            dict.fromkeys(
                w
                for w in words_of(said)
                if w not in self.allowed and _core(w) not in self.cores and not self._negates(w)
            )
        )

    def keeps_no(self, said: str) -> bool:
        """'I can do that' for a refusal is the opposite, and so are two negations in one part of
        the sentence ('not a person who cannot do that', L12577; 'Nein, das tue ich nicht' has one
        in each). A refusal without a negation asks for nothing."""
        parts = [self.count(part) for part in _PART.split(said)]
        return not self.refuses or (sum(parts) > 0 and max(parts) == 1)

    def wants_it(self, said: str) -> bool:
        """'Not now, I want that': the no stands in another part than the wanting - a yes."""
        return any(
            not self.count(part) and not self.willing.isdisjoint(words_of(part))
            for part in _PART.split(said)
        )

    def lets(self, said: str) -> bool:
        """A sentence said for the refusal; of its own first sentence only keeps_no is asked."""
        return self.keeps_no(said) and not self.wants_it(said) and not self.foreign(said)


def _words(settings: Mapping[str, Any], key: str, locale: str) -> list[str]:
    table = cast(Mapping[str, Iterable[object]], settings[key])
    return [str(w) for w in table[locale]]
