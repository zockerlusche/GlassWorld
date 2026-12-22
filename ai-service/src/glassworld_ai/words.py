"""Shared wording helpers for prompts: numbers to words, ids to readable text.

Deterministic, so rendered prompts can be snapshot-tested.
"""

from __future__ import annotations

import random
import re
from collections.abc import Callable, Collection, Generator, Iterable, Mapping, Sequence
from contextlib import contextmanager
from contextvars import ContextVar
from dataclasses import dataclass
from typing import TYPE_CHECKING, Any, cast

from glassworld_ai.vocabulary import Vocabulary

if TYPE_CHECKING:
    from glassworld_ai.texts import TextCatalog

# A3215: the names humanize gives kinds of things while a prompt with thing_words = "names" is
# built (None = ids read as words, as every released version was measured).
_THING_NAMES: ContextVar[Mapping[str, str] | None] = ContextVar("thing_names", default=None)
# A changed thing's type (Simulation.Core ProcessSystem.VariantFor): <root>_v<12 hex digits>.
_VARIANT_MARK = re.compile(r"_v[0-9a-f]{12}$")


class ContextError(Exception):
    """The prompt settings are incomplete."""


def plain_id(value: object) -> str:
    """Plain string of an id or enum (generated contract types may wrap ids in a RootModel)."""
    value = getattr(value, "root", value)
    value = getattr(value, "value", value)
    return str(value)


def bands(settings: dict[str, Any], key: str) -> list[tuple[float, str]]:
    table: object = settings.get(key)
    raw: object = cast(dict[str, object], table).get("bands") if isinstance(table, dict) else None
    if not isinstance(raw, list) or not raw:
        raise ContextError(f"prompt setting {key}.bands missing")
    return [(float(b[0]), str(b[1])) for b in raw]  # pyright: ignore[reportUnknownArgumentType,reportUnknownVariableType]


def word(table: Sequence[tuple[float, str]], value: float) -> str:
    """The word of the first band whose upper bound is above `value` (last band otherwise)."""
    for bound, text in table:
        if value < bound:
            return text
    return table[-1][1]


def humanize(identifier: str) -> str:
    names = _THING_NAMES.get()
    if names is not None:
        name = names.get(_VARIANT_MARK.sub("", identifier))
        if name is not None:
            return name  # A3215: a kind of thing by its display name, never by its id
    return identifier.replace("_", " ").replace(".", " ")


def thing_names(texts: TextCatalog | None) -> dict[str, str]:
    """A3215: every kind of thing's English display name ('scentleaf'), first letter small as
    the ids read before; an invention or a kind without a name is not in it."""
    if texts is None:
        return {}
    prefix = "vocab.object."
    return {
        key[len(prefix) :]: text[:1].lower() + text[1:]
        for key, text in texts.texts.get("en", {}).items()
        if key.startswith(prefix) and text
    }


def names_things(settings: Mapping[str, Any]) -> bool:
    """A3215: the prompt version names kinds of things by their display names."""
    return settings.get("thing_words") == "names"


@contextmanager
def naming_things(settings: Mapping[str, Any], texts: TextCatalog | None) -> Generator[None]:
    """Build a prompt's values inside this: with thing_words = "names" (A3215, new versions
    only) humanize names kinds of things by their display names; otherwise nothing changes."""
    if not names_things(settings):
        yield
        return
    if texts is None:
        # Without the texts every kind would fall back to its id - the very leak this prevents.
        raise ContextError("thing_words = 'names' needs the display names (texts)")
    token = _THING_NAMES.set(thing_names(texts))
    try:
        yield
    finally:
        _THING_NAMES.reset(token)


def former_words(texts: TextCatalog | None) -> dict[str, tuple[str, ...]]:
    """A3215 (GWTL #54589): kind id -> the words a text written before the rename may use for
    it: the words of the id and its earlier display names (content/language/former_names.json).
    Only renamed kinds."""
    if texts is None:
        return {}
    return {
        kind: tuple(dict.fromkeys((kind.replace("_", " "), *words)))
        for kind, words in texts.former_names.items()
    }


def _plural(name: str) -> str:
    if name.endswith("leaf"):
        return name[:-4] + "leaves"
    return name + ("es" if name.endswith(("s", "sh", "ch", "x")) else "s")


def without_former_names(text: str, texts: TextCatalog | None) -> str:
    """A3215 (GWTL #54589): `text` with every earlier name of a renamed kind read as its display
    name ('Found a flint' -> 'Found a grey nodule stone') - whole words, plural too, a capital
    first letter kept; never inside [ ] or as part of an id. The saved text is not changed."""
    names = thing_names(texts)
    for kind, words in former_words(texts).items():
        new = names.get(kind)
        if not new:
            continue
        for old in sorted(words, key=len, reverse=True):
            body = r"\s+".join(re.escape(part) for part in old.split())
            pattern = re.compile(rf"(?<![\w\[\-])({body})(e?s)?(?![\w\]\-])", re.IGNORECASE)

            def replace(match: re.Match[str], new: str = new) -> str:
                shown = _plural(new) if match.group(2) else new
                return shown[:1].upper() + shown[1:] if match.group(1)[:1].isupper() else shown

            text = pattern.sub(replace, text)
    return text


def named_values(
    settings: Mapping[str, Any], texts: TextCatalog | None, build: Callable[[], dict[str, str]]
) -> dict[str, str]:
    """A prompt's values, built inside naming_things. With thing_words = "names" (A3215) every
    value also reads earlier names of renamed kinds as their display names (GWTL #54589) - one
    place for every prompt, whatever the source of the text (a life story, a thought)."""
    with naming_things(settings, texts):
        values = build()
    if not names_things(settings):
        return values
    return {key: without_former_names(value, texts) for key, value in values.items()}


def vocab_line(vocab: Vocabulary, kind: str, entry_id: str) -> str:
    description = vocab.describe(kind, entry_id)
    return f"{humanize(entry_id)} ({description})" if description else humanize(entry_id)


def table(settings: dict[str, Any], key: str) -> dict[str, str]:
    """A prompt setting that maps ids to words, e.g. [settings.source_words]."""
    raw: object = settings.get(key)
    if not isinstance(raw, dict):
        raise ContextError(f"prompt setting {key} missing")
    return {str(k): str(v) for k, v in cast(dict[object, object], raw).items()}


def quote(text: str) -> str:
    """Generated text (memory summary) as a quoted data block: every line starts with "> ", so
    nothing in it can look like a heading or an instruction of the prompt."""
    return "\n".join(
        "> " + line.strip().lstrip("#").strip() for line in text.splitlines() if line.strip()
    )


def subject_name(subject: Any, settings: dict[str, Any]) -> str:
    """Readable name of a Subject: "thing 'red berry bush'", "person 'inh-0002'", ..."""
    kinds = table(settings, "subject_kinds")
    kind = plain_id(subject.kind)
    return f"{kinds.get(kind, kind)} '{humanize(plain_id(subject.id))}'"


# D1017 G1: what a fading belief (sure: false) says in every prompt that lists beliefs.
UNSURE = "you think so, but are no longer sure"

# Words for knowledge sources that came after a prompt version was released (review GW2 #579): a
# released version stays as it was measured, so a new source is named here once, for every version
# whose own [settings.source_words] lacks it. A version that has the source keeps its own words.
SHARED_SOURCE_WORDS: dict[str, str] = {
    "voice": "a voice from outside said so",  # B6 R20, A1536: the player's tip
    "origin": "you know it from home",  # B9 R24: what one brought from where one came from
}


def source_words(settings: dict[str, Any]) -> dict[str, str]:
    """The version's source words over the shared ones (a version's own words win)."""
    raw: object = settings.get("source_words")
    own = (
        {str(k): str(v) for k, v in cast(dict[object, object], raw).items()}
        if isinstance(raw, dict)
        else {}
    )
    return SHARED_SOURCE_WORDS | own


def unsure(entry: Any) -> bool:
    """D1017 G1 (GW1 D1077): a fading belief comes with sure: false; absent means sure."""
    return getattr(entry, "sure", None) is False


def worth_saying(entries: Iterable[Any], quiet: Collection[str]) -> list[Any]:
    """The beliefs a prompt lists (A3149, GWTL #52673): without the negative value of a property
    marked silent_when_false (`quiet`, Vocabulary.silent_when_false) - 'spring water is not
    portion' says nothing and would take one of the few belief places. Order kept."""
    return [e for e in entries if e.value or plain_id(e.property) not in quiet]


def knows_people(settings: Mapping[str, Any]) -> bool:
    """A3215 (GWTL #54524/#54527): the prompt names people only as the inhabitant knows them."""
    return settings.get("people_words") == "known"


def person_words(
    ident: str, names: Mapping[str, str], family: Mapping[str, str], here: Collection[str]
) -> str | None:
    """A3215 (GWTL #54524): a person as this inhabitant knows them - the name it has for them,
    else the tie it knows ('your child'), else in sight 'someone [id]' as in the person block;
    None = 'someone'. Never a name it does not know (B2462)."""
    if ident in names:
        return f'"{names[ident]}"'
    if ident in family:
        return family[ident]
    if ident in here:
        return f"someone [{ident}]"
    return None


def subject_as_known(
    subject: Any,
    settings: dict[str, Any],
    people: Callable[[str], str | None] | None = None,
    things_here: Collection[str] = (),
) -> str:
    """A3215 (GWTL #54524/#54530): a subject as the inhabitant knows it, for prompts with
    people_words = "known". A person: `people` (e.g. person_words), else 'someone'. A single
    thing: 'a thing [id]' when the prompt shows it with that id, else 'a thing'. A kind of thing:
    subject_name (display names under naming_things)."""
    kind, ident = plain_id(subject.kind), plain_id(subject.id)
    if kind == "inhabitant":
        return (people(ident) if people is not None else None) or "someone"
    if kind == "object":
        return f"a thing [{ident}]" if ident in things_here else "a thing"
    return subject_name(subject, settings)


def knowledge_line(
    entry: Any,
    settings: dict[str, Any],
    people: Callable[[str], str | None] | None = None,
    about: Callable[[Any], str] | None = None,
) -> str:
    """One belief with its source: what, sure how much, from where (and from whom). With
    people_words = "known" (A3215) what it is about and who told it as the inhabitant knows them
    (`about`, `people`; see subject_as_known) - no teller when it does not know them, never an
    id."""
    table(settings, "source_words")  # the version must have the table (raises without it)
    sources = source_words(settings)
    belief = "is" if entry.value else "is not"
    source = plain_id(entry.source)
    how = sources.get(source, source)
    teller = f" ({plain_id(entry.told_by)})" if entry.told_by is not None else ""
    what = subject_name(entry.subject, settings)
    if knows_people(settings):
        who = people(plain_id(entry.told_by)) if people and entry.told_by is not None else None
        teller = f" ({who})" if who else ""
        what = about(entry.subject) if about else subject_as_known(entry.subject, settings, people)
    fading = f"{UNSURE}; " if unsure(entry) else ""
    return (
        f"- {what} {belief} {humanize(plain_id(entry.property))} "
        f"({fading}sure {entry.confidence:.1f}; {how}{teller})"
    )


def _squeeze(text: str) -> str:
    """Lower case without separators, so 'Inh 0002', 'inh_0002' and 'inh-0002' compare equal."""
    return "".join(ch for ch in text.lower() if ch.isalnum())


def leaked_ids(text: str, hidden_ids: frozenset[str]) -> list[str]:
    """Internal entity ids that show in a player-visible text, in any spelling (review GW1 D1)."""
    squeezed = _squeeze(text)
    return sorted(i for i in hidden_ids if _squeeze(i) and _squeeze(i) in squeezed)


# The id of a kind of thing that came into being in the game (an invention): inv_<hex>.
RUNTIME_TYPE = re.compile(r"\binv[_ ][0-9a-f]{6,}\b")


def own_names(pairs: Iterable[tuple[object, object]], locale: str) -> dict[str, str]:
    """Type id -> the name THIS inhabitant has for it (the optional `label` of a request, #251), in
    `locale`. A name is generated text: one line, no quote characters. First name per type wins."""
    found: dict[str, str] = {}
    for type_id, label in pairs:
        name: object = getattr(label, locale, None) if label is not None else None
        if type_id is None or not isinstance(name, str):
            continue
        shown = " ".join(name.replace('"', "").replace("'", "").split())
        if shown:
            found.setdefault(plain_id(type_id), shown)
    return found


def without_runtime_ids(
    text: str, names: dict[str, str], made: str, *, everywhere: bool = False
) -> str:
    """`text` without any runtime type id: it says nothing to the model and is no word of the
    inhabitant. A named kind carries the inhabitant's own name where the line quotes the kind
    ('...') - or everywhere, for texts without a separate "you call it" part; an unnamed kind is
    the neutral word `made`."""
    for type_id, name in names.items():
        for shown in (type_id, type_id.replace("_", " ")):
            text = text.replace(f"'{shown}'", f"'{name}'")
            if everywhere:
                text = text.replace(shown, name)
    return RUNTIME_TYPE.sub(made, text)


_ARTICLES = r"(?:\b(?:a|an|the|some|der|die|das|den|dem|des|ein|eine|einen|einem|einer)\s+)?"


def without_names(text: str, names: Iterable[str], instead: str) -> str:
    """`text` with every one of `names` (with an article before it, whatever the case) replaced
    by `instead` - for a thing that must stay unnamed although a text written earlier names it."""
    for name in sorted({n for n in names if n and n.strip()}, key=len, reverse=True):
        pattern = _ARTICLES + r"\b" + re.escape(name.strip()).replace(r"\ ", r"\s+") + r"\b"
        text = re.sub(pattern, instead, text, flags=re.IGNORECASE)
    return text


@dataclass(frozen=True)
class ThingKeys:
    """A3215 (GWTL #54270): neutral keys m1, m2 ... for the kinds of things a prompt lets the model
    answer with - an id like 'healing_herb' tells what the thing does, also as a key or in an
    enum. Numbered in an order mixed per request (seed), so m1 is not always the first; the
    service translates the answer back, the contract with the core stays."""

    to_id: Mapping[str, str]

    @classmethod
    def of(cls, type_ids: Iterable[str], seed: int) -> ThingKeys:
        order = list(dict.fromkeys(type_ids))
        random.Random(seed).shuffle(order)
        return cls({f"m{n}": type_id for n, type_id in enumerate(order, start=1)})

    def key(self, type_id: str) -> str:
        for key, known in self.to_id.items():
            if known == type_id:
                return key
        raise KeyError(type_id)

    def keys(self) -> list[str]:
        return list(self.to_id)

    def ids(self, keys: Iterable[str]) -> list[str]:
        """The ids of the keys an answer named (a key the schema allowed always has one)."""
        return [self.to_id[k] for k in keys]
