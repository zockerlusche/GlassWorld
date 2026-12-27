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
_RENAMING: ContextVar[TextCatalog | None] = ContextVar("glassworld_renaming", default=None)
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


def in_reach(entry: Any) -> float:
    """A3308: a need's value as a share of what it can reach - where the world never lets it fall
    below a floor, the floor is 0. As InventionSystem.InReach in the core."""
    value, floor = float(entry.value), float(getattr(entry, "floor", None) or 0.0)
    return max(0.0, value - floor) / (1.0 - floor) if 0.0 < floor < 1.0 else value


def humanize(identifier: str) -> str:
    names = _THING_NAMES.get()
    if names is not None:
        name = names.get(_VARIANT_MARK.sub("", identifier))
        if name is not None:
            return name  # A3215: a kind of thing by its display name, never by its id
    return identifier.replace("_", " ").replace(".", " ")


def display_name(texts: TextCatalog | None, locale: str, identifier: str) -> str | None:
    """A3215 (GWTL #54735): a kind of thing's display name in one language (a changed thing by
    its base kind), None without one."""
    if texts is None:
        return None
    base = _VARIANT_MARK.sub("", identifier)
    return texts.texts.get(locale, {}).get(f"vocab.object.{base}") or None


def in_sentence(name: str, locale: str) -> str:
    """A3235 (v31/v32, GWTL #56214): a display name as it stands inside a sentence - English all
    in lower case ('the red berry'), German the words before the noun ('die rote Beere'); the
    data writes 'Red berry' and 'Rote Beere' as headings. One-word German names stay."""
    words = name.split()
    if locale == "en":
        return " ".join(w.lower() for w in words)
    return " ".join([*(w.lower() for w in words[:-1]), *words[-1:]])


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
    renaming = _RENAMING.set(texts)  # A3215 (GWTL #54621): inhabitant_text reads old texts anew
    try:
        yield
    finally:
        _RENAMING.reset(renaming)
        _THING_NAMES.reset(token)


def former_pairs(texts: TextCatalog | None) -> list[tuple[str, str]]:
    """A3215 (GWTL #54589/#54621): every (earlier form, new form) pair of the renamed kinds, both
    languages, longest earlier form first (content/language/former_names.json)."""
    if texts is None:
        return []
    pairs = [p for kinds in texts.former_names.values() for ps in kinds.values() for p in ps]
    return sorted(pairs, key=lambda p: -len(p[0]))


def _former_pattern(olds: Iterable[str]) -> re.Pattern[str] | None:
    bodies = [r"\s+".join(re.escape(part) for part in old.split()) for old in olds]
    if not bodies:
        return None
    return re.compile(rf"(?<![\w\[\-])(?:{'|'.join(bodies)})(?![\w\]\-])", re.IGNORECASE)


def renamed(text: str, texts: TextCatalog | None, keep: Iterable[str] = ()) -> str:
    """A3215 (GWTL #54589/#54621): an inhabitant's text written before the rename with every
    earlier name of a renamed kind as its new form ('Found a flint' -> 'Found a grey nodule
    stone', 'den Feuerstein' -> 'den grauen Knollenstein') - whole words only ('nettled' stays),
    never inside [ ] or an id. `keep`: names the inhabitants gave (an invention, a child, a
    nickname) - they stay as written. Only for inhabitants' texts, never the player's words."""
    pairs = former_pairs(texts)
    pattern = _former_pattern(old for old, _ in pairs)
    if pattern is None or not text:
        return text
    lookup = {" ".join(old.lower().split()): (old, new) for old, new in pairs}
    kept = sorted({k for k in keep if k and k.strip()}, key=len, reverse=True)
    masks: dict[str, str] = {}
    for n, name in enumerate(kept):
        mark = f"\x00{n}\x00"
        hit = re.compile(rf"(?<!\w){re.escape(name)}(?!\w)", re.IGNORECASE)
        if hit.search(text):
            text = hit.sub(lambda m, mark=mark: masks.setdefault(mark, m.group(0)) and mark, text)

    def replace(match: re.Match[str]) -> str:
        old, new = lookup[" ".join(match.group(0).lower().split())]
        if old[:1].islower() and match.group(0)[:1].isupper():
            return new[:1].upper() + new[1:]
        return new

    text = pattern.sub(replace, text)
    for mark, original in masks.items():
        text = text.replace(mark, original)
    return text


# Keys of a request whose text is a name someone gave (never renamed, GWTL #54621).
_GIVEN_NAME_KEYS = frozenset({"name", "called", "own_name", "label", "known_name", "nickname"})


def given_names(data: object) -> list[str]:
    """A3215 (GWTL #54621): every name in a request that someone gave - an invention's label, a
    person's or child's name, a nickname - in both languages; renamed() keeps them as written."""
    found: list[str] = []

    def walk(node: object, key: str = "") -> None:
        if isinstance(node, dict):
            for k, v in cast(dict[str, object], node).items():
                walk(v, k if k not in ("de", "en") else key)
        elif isinstance(node, list):
            for v in cast(list[object], node):
                walk(v, key)
        elif isinstance(node, str) and key in _GIVEN_NAME_KEYS:
            found.append(node)

    walk(data)
    return found


def inhabitant_text(text: str, keep: Iterable[str] = ()) -> str:
    """An inhabitant's own text (life story, thought, saying, talk line, idea) as a prompt that
    names things (inside naming_things with thing_words = "names") shows it: earlier names read
    as the new ones (renamed), `keep` (given_names) as written. Every other version, and any
    text outside a prompt build, stays as it is."""
    texts = _RENAMING.get()
    return renamed(text, texts, keep) if texts is not None else text


def named_values(
    settings: Mapping[str, Any], texts: TextCatalog | None, build: Callable[[], dict[str, str]]
) -> dict[str, str]:
    """A prompt's values, built inside naming_things (A3215)."""
    with naming_things(settings, texts):
        return build()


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
