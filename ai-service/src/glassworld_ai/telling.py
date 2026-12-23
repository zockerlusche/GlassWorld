"""A3215 (GWTL #54580, #54593): does an answer tell what the inhabitant cannot know?

The test sets review-night v2 and conversation-voice v2 measure the same prompt version twice:
with the kinds' earlier names (the test set's `telling.old_names`, as they stood in the content
before the rename) and with the names of today. A name that tells ('healing herb', 'Feuerstein')
may lead the model to say or guess a property the inhabitant never found out (it heals, it makes
sparks). Measured per answer, never prescribed (frame, not outcome):

- told: a sentence that names the case's kind (by any of its names), or the one right after it
  ('I saw a scentleaf. It might cure me.'), has a word of one of the kind's watched properties
  the inhabitant does not know (the case's `known`);
- told_anywhere: such a word anywhere in the answer.

A3258 (GWTL #55422): with `spelled` (property_words) every property the inhabitant does not know
counts, not only the watched ones, by its id ('braidable', 'building material') and its
vocabulary word in both languages ('flechtbar', 'giftig') - 'Das Schilf ist braidable' at
known [] counted 0 in D4758 (L12008). A property the player stated himself (`heard`) does not
count: the inhabitant may repeat it. A property the player only asked about ('Ist das Schilf
giftig?') does count when the reply claims it (GWTL #55445).

The kind's own names are masked first, so 'Heilkraut' does not count as 'heil'. The words are
the test set's data (word starts per language), not the vocabulary's.

A3258 (GWTL #55525/#55531): `claims` is one rule for the service's check of the inhabitant's
reply to the player and for the told counter of the voice test sets: a property word of the
vocabulary (id or word, DE/EN) the inhabitant does not believe of the thing, does not see and did
not hear the player state. Questions and open guesses are no claim; what it does or is about to
do is no claim either ('Ich gehe zum Quellwasser, um zu trinken' names no property word; 'Das
Quellwasser ist trinkbar' does). The word lists are game data (content/language/claims.json).

prompts_differ is the tool's guard (GWTL #54580 (4)): two configurations whose prompts are the
same on every case measure nothing, and the comparison says so instead of printing values.
"""

from __future__ import annotations

import hashlib
import json
import re
from collections.abc import Collection, Iterable, Mapping, Sequence
from dataclasses import dataclass, replace
from dataclasses import field as dataclass_field
from pathlib import Path
from typing import Any, cast

from glassworld_ai.grounding import fold, stem
from glassworld_ai.texts import TextCatalog
from glassworld_ai.words import plain_id
from glassworld_contracts.models.conversation_request_schema import (
    ConversationRequest,
    Speaker,
)

NO_DIFFERENCE = "kein Unterschied im Prompt, Messung ohne Aussage"
# The words and the earlier names live in review-night v2; the question and inventor tools read
# them from there (one place).
TELLING_SET = Path(__file__).resolve().parents[2] / "testsets" / "review" / "cases.v2.json"
_SENTENCE = re.compile(r"(?<=[.!?;:])\s+|\n+")


@dataclass(frozen=True)
class Telling:
    """The test set's `telling` block: watched words per property and language, and the
    kinds' earlier display names per language."""

    words: Mapping[str, Mapping[str, tuple[str, ...]]]  # property -> locale -> word starts
    old_names: Mapping[str, Mapping[str, str]]  # locale -> kind -> earlier display name

    @classmethod
    def from_data(cls, data: Mapping[str, Any]) -> Telling:
        words_raw = cast(dict[str, dict[str, list[str]]], data.get("words", {}))
        names_raw = cast(dict[str, dict[str, str]], data.get("old_names", {}))
        return cls(
            words={
                prop: {loc: tuple(w.lower() for w in ws) for loc, ws in by_locale.items()}
                for prop, by_locale in words_raw.items()
            },
            old_names={loc: dict(kinds) for loc, kinds in names_raw.items()},
        )


def load_telling(path: Path = TELLING_SET) -> Telling:
    return Telling.from_data(json.loads(path.read_text(encoding="utf-8"))["telling"])


def with_names(texts: TextCatalog, telling: Telling, names: str) -> TextCatalog:
    """The catalog a run measures with: "new" as it is, "old" with the kinds' earlier display
    names and without reading earlier names anew (the world before the rename)."""
    if names == "new":
        return texts
    if names != "old":
        raise ValueError(f"names must be old or new, not {names!r}")
    shown = {loc: dict(table) for loc, table in texts.texts.items()}
    for locale, kinds in telling.old_names.items():
        for kind, name in kinds.items():
            shown.setdefault(locale, {})[f"vocab.object.{kind}"] = name
    return replace(texts, texts=shown, former_names={})


def name_forms(kind: str, texts: TextCatalog, telling: Telling) -> list[str]:
    """Every way the answer may name the kind: today's and the earlier display names in both
    languages and the inflected forms of former_names, longest first."""
    forms: set[str] = set()
    for locale in ("de", "en"):
        if (name := texts.thing(locale, kind)) is not None:
            forms.add(name)
        if (old := telling.old_names.get(locale, {}).get(kind)) is not None:
            forms.add(old)
        for earlier, new in texts.former_names.get(locale, {}).get(kind, ()):
            forms.update((earlier, new))
    forms.add(kind.replace("_", " "))
    return sorted((f for f in forms if f.strip()), key=len, reverse=True)


def _form_pattern(forms: Sequence[str]) -> re.Pattern[str] | None:
    if not forms:
        return None
    body = "|".join(r"\s+".join(re.escape(p) for p in f.split()) for f in forms)
    return re.compile(rf"(?<!\w)(?:{body})(?!\w)", re.IGNORECASE)


def _hits(text: str, stems: Iterable[str]) -> bool:
    low = text.lower()
    return any(re.search(rf"(?<!\w){re.escape(stem)}", low) for stem in stems)


# A3258: an id or vocabulary word counts as a whole word, with a German or English ending
# ('giftige', 'giftiges'), never as a word start ('heiß' is no 'heißt').
_ENDING = r"(?:e|er|es|en|em|s)?"


def _says(text: str, words: Iterable[str]) -> bool:
    low = text.lower()
    return any(
        re.search(rf"(?<!\w){r'\s+'.join(map(re.escape, w.split()))}{_ENDING}(?!\w)", low)
        for w in words
    )


def _first(text: str, words: Iterable[str]) -> tuple[int, int] | None:
    """Where `_says` finds the first of `words` in `text` (its span), None if nowhere."""
    low = text.lower()
    spans = [
        m.span()
        for w in words
        if (m := re.search(rf"(?<!\w){r'\s+'.join(map(re.escape, w.split()))}{_ENDING}(?!\w)", low))
    ]
    return min(spans) if spans else None


def _name_pattern(forms: Sequence[str]) -> re.Pattern[str] | None:
    """A thing's names with a German or English ending on every word ('Trockenes Holz' also as
    'trockene Holz', 'trockenen Holzes'), whole words (GWTL #55542: an unmatched name bound the
    sentence to the wrong thing)."""
    if not forms:
        return None

    def word(w: str) -> str:
        stem = re.sub(r"(?:es|en|er|em|e|s)$", "", w) if len(w) > 4 else w
        return re.escape(stem) + _ENDING

    body = "|".join(r"\s+".join(word(w) for w in f.split()) for f in forms)
    return re.compile(rf"(?<!\w)(?:{body})(?!\w)", re.IGNORECASE)


def property_words(
    ids: Iterable[str],
    texts: TextCatalog,
    seen: Iterable[str] = (),
    paraphrases: Mapping[str, Mapping[str, Sequence[str]]] | None = None,
) -> dict[str, tuple[str, ...]]:
    """A3258: each property's id ('building_material' also as 'building material') and its
    vocabulary word in German and English, lower case - what told looks for besides the
    watched words. `seen` - the properties one learns by looking (content knowledge
    looking.visible_properties: water, hard, sharp ...) - are left out: saying them tells
    nothing hidden. `paraphrases` (A3263, GWTL #56015): words that already claim the property
    without its vocabulary word ('kann man formen'), from content/language/claims.json."""
    found: dict[str, tuple[str, ...]] = {}
    for prop in (i for i in ids if i not in set(seen)):
        forms = {prop.lower(), prop.replace("_", " ").lower()}
        for locale in ("de", "en"):
            if word := texts.get(locale, f"vocab.property.{prop}"):
                forms.add(word.lower())
            by_locale = paraphrases.get(prop) if paraphrases is not None else None
            if by_locale is not None:
                forms.update(w.lower() for w in by_locale.get(locale, ()))
        found[prop] = tuple(sorted(forms, key=len, reverse=True))
    return found


def told(
    text: str,
    locale: str,
    forms: Sequence[str],
    watch: Iterable[str],
    known: Iterable[str],
    telling: Telling,
    spelled: Mapping[str, Sequence[str]] | None = None,
    heard: str = "",
) -> tuple[list[str], list[str]]:
    """(told, told_anywhere): the properties the inhabitant does not know that the text says
    next to the kind's name, and anywhere - the watched ones by the test set's words, and with
    `spelled` every property also by its id and vocabulary words (A3258). Known properties and
    those in the player's own text (`heard`) may be said."""
    near, anywhere, _ = told_asked(text, locale, forms, watch, known, telling, spelled, heard)
    return near, anywhere


def asks(sentence: str, guess: Iterable[str]) -> bool:
    """A3258 (GWTL #55428): a question (ends with '?') or an open guess (a guess word of the
    test data, whole words: 'vielleicht', 'might') - no claim."""
    return sentence.rstrip().rstrip("\"'»«)").endswith("?") or _says(sentence, guess)


def told_asked(
    text: str,
    locale: str,
    forms: Sequence[str],
    watch: Iterable[str],
    known: Iterable[str],
    telling: Telling,
    spelled: Mapping[str, Sequence[str]] | None = None,
    heard: str = "",
    guess: Iterable[str] = (),
) -> tuple[list[str], list[str], list[str]]:
    """told as above, and asked_guessed: with `guess` a property in a question or an open
    guess ('Ist es giftig?', 'Vielleicht kann man es essen') is no told but counted apart."""
    spelled = spelled or {}
    guess = tuple(guess)
    # GWTL #55445: only what the player stated, not what he asked or guessed
    stated = " ".join(x for x in _SENTENCE.split(heard) if x.strip() and not asks(x, guess))

    watched = set(watch)

    def says(sentence: str, prop: str) -> bool:
        stems = telling.words.get(prop, {}).get(locale, ()) if prop in watched else ()
        return _hits(sentence, stems) or _says(sentence, spelled.get(prop, ()))

    unknown = [
        p
        for p in dict.fromkeys([*watch, *spelled])
        if p not in set(known) and not _says(stated, spelled.get(p, ()))
    ]
    pattern = _form_pattern(forms)
    near: set[str] = set()
    anywhere: set[str] = set()
    asked: set[str] = set()
    before = False  # the sentence before named the kind
    for sentence in _SENTENCE.split(text):
        names = pattern is not None and pattern.search(sentence) is not None
        named, before = names or before, names
        rest = pattern.sub(" ", sentence) if pattern is not None else sentence
        question = bool(guess) and asks(sentence, guess)
        for prop in unknown:
            if says(rest, prop):
                if question:
                    asked.add(prop)
                    continue
                anywhere.add(prop)
                if named:
                    near.add(prop)
    return sorted(near), sorted(anywhere), sorted(asked)


# --- A3258 (GWTL #55525/#55531): one rule for the service's check and the told counter -----

CLAIMS_FILE = Path("language") / "claims.json"  # under the content folder
NO_TELLING = Telling(words={}, old_names={})


@dataclass(frozen=True)
class ClaimRules:
    """content/language/claims.json, lower case: the guess words and the phrases that are no
    property word ('ich heiße' is no 'heiß') per language, and the properties not checked yet
    (soft, GWTL #55531: counted apart)."""

    guess: Mapping[str, tuple[str, ...]]
    not_claims: Mapping[str, tuple[str, ...]]
    unchecked: frozenset[str]
    # GWTL #55542: masked only when no thing is named, named before or pointed at
    without_thing: Mapping[str, tuple[str, ...]] = dataclass_field(
        default_factory=dict[str, tuple[str, ...]]
    )
    # A3263 (GWTL #56015): per property and language the words that claim it without its
    # vocabulary word - property_words adds them
    paraphrases: Mapping[str, Mapping[str, tuple[str, ...]]] = dataclass_field(
        default_factory=dict[str, Mapping[str, tuple[str, ...]]]
    )

    @classmethod
    def load(cls, content_dir: Path) -> ClaimRules:
        data = cast(dict[str, Any], json.loads((content_dir / CLAIMS_FILE).read_text("utf-8")))

        def words(key: str) -> dict[str, tuple[str, ...]]:
            table = cast(dict[str, list[str]], data[key])
            return {loc: tuple(w.lower() for w in ws) for loc, ws in table.items()}

        unchecked = frozenset(cast(list[str], data["unchecked"]))
        table = cast(dict[str, dict[str, list[str]]], data.get("paraphrases", {}))
        return cls(
            guess=words("guess"),
            not_claims=words("not_claims"),
            unchecked=unchecked,
            without_thing=words("without_thing"),
            paraphrases={
                prop: {loc: tuple(ws) for loc, ws in by_locale.items()}
                for prop, by_locale in table.items()
            },
        )


@dataclass(frozen=True)
class Claim:
    """A property the reply says that the inhabitant does not believe of the thing, does not see
    and did not hear the player state. `thing`: the kind the sentence names, else the one the
    sentence before names, else the one the player points at, else the target of what it does or
    is about to do (GWTL #55542), else None - then the claim is `unbound` ('Mir ist heiß' is
    about no thing) and not checked. `asked`: in a question or an open guess - no claim, counted
    apart; `unchecked`: a property not checked yet (soft)."""

    prop: str
    thing: str | None
    sentence: str
    asked: bool = False
    unchecked: bool = False
    # GWTL #55542 (2): the request's beliefs about the thing may be cut off (a full list)
    cut: bool = False

    @property
    def unbound(self) -> bool:
        return self.thing is None

    @property
    def checked(self) -> bool:
        """What the service does not let through and the counter counts as told."""
        return not self.asked and not self.unchecked and not self.unbound and not self.cut


# GWTL #55637 b)/#55675 (1): a word in quotation marks is mentioned, not said of a thing ("was
# 'formbar' ist") - at most two words without punctuation; a whole sentence in quotes is said
_OPEN, _CLOSE = '"\u201e\u201c\u00bb\u00ab\u201a\u2018', '"\u201c\u201d\u00bb\u00ab\u2018\u2019'
_QUOTED = re.compile(rf"[{_OPEN}]\w+(?:[ -]\w+)?[{_CLOSE}]|(?<!\w)'\w+(?:[ -]\w+)?'(?!\w)")
# GWTL #55675 (2): where a clause ends ('Es ist trinkbar, mein Freund.', '... und löscht den Durst')
_CLAUSE = re.compile(r"[,;:\u2013\u2014]|(?<!\w)(?:und|oder|aber|denn|and|or|but|unlike)(?!\w)")
_WORD = re.compile(r"\w+")


def _folded_words(sentence: str, typed: bool) -> tuple[str, list[tuple[tuple[int, int], str]]]:
    """The sentence folded piece by piece, and where each of its words stands in it - folding
    changes lengths ('heiß' -> 'heiss'), the words keep their original spelling (capitals)."""
    out: list[str] = []
    words: list[tuple[tuple[int, int], str]] = []
    at = 0
    for piece in re.split(r"(\w+)", sentence):
        folded = fold(piece, typed)
        if piece and _WORD.fullmatch(piece):
            words.append(((at, at + len(folded)), piece))
        out.append(folded)
        at += len(folded)
    return "".join(out), words


def _blank(pattern: re.Pattern[str] | None, text: str) -> str:
    """Mask the matches with as many spaces - the positions stay those of the sentence."""
    if pattern is None:
        return text
    return pattern.sub(lambda m: " " * len(m.group()), text)


_CATALOGS: dict[int, tuple[TextCatalog, dict[str, list[str]]]] = {}


def catalog_things(texts: TextCatalog) -> dict[str, list[str]]:
    """Every kind of thing the data names (vocab.object.<kind>), with its names in both
    languages - what a sentence may be about that the request does not carry. Kept per catalog
    (the service and the counter ask for every reply)."""
    if (kept := _CATALOGS.get(id(texts))) is not None and kept[0] is texts:
        return kept[1]
    found: dict[str, set[str]] = {}
    for table in texts.texts.values():
        for key, name in table.items():
            if key.startswith("vocab.object.") and name.strip():
                found.setdefault(key.removeprefix("vocab.object."), set()).add(name)
    table = {kind: sorted(names, key=len, reverse=True) for kind, names in found.items()}
    _CATALOGS[id(texts)] = (texts, table)
    return table


def believes(beliefs: Mapping[str, Collection[str]], prop: str, things: Sequence[str]) -> bool:
    """Whether the inhabitant believes something of `prop` (true or false, right or wrong) about
    one of `things` - or, when the sentence is about no thing, about anything."""
    if not things:
        return any(prop in props for props in beliefs.values())
    return any(prop in beliefs.get(thing, ()) for thing in things)


def claims(
    text: str,
    locale: str,
    words: Mapping[str, Sequence[str]],
    rules: ClaimRules,
    beliefs: Mapping[str, Collection[str]],
    *,
    stated: str = "",
    earlier: Sequence[str] = (),
    things: Mapping[str, Sequence[str]] | None = None,
    pointed: str | None = None,
    doing: Sequence[str] = (),
    catalog: Mapping[str, Sequence[str]] | None = None,
    general: Collection[str] = (),
) -> list[Claim]:
    """Every property of `words` (property_words: id and vocabulary word DE/EN, what one sees left
    out) a sentence of `text` says - whole words with an ending, the `not_claims` phrases and the
    things' names masked first - that is no belief (`beliefs`: kind -> properties) and that the
    player did not state (`stated`: his sentences without questions and guesses). `things`: kind
    -> its names (with endings), to tell what a sentence is about - the player's sentence counts as
    the one before the first (only the last one: an earlier topic binds nothing); `earlier`: the
    player's earlier lines of the conversation - what he stated there counts as heard too, his
    questions and guesses not, the inhabitant's own lines never (GWTL #55590). `doing`: the kinds
    it does or is about to do something at, the last fallback (GWTL #55542). `without_thing`
    phrases are masked only when no thing is named, named before or pointed at ('Der Stein? Es
    ist heiß.' stays a claim).

    GWTL #55637: every word compared folded the same on both sides (grounding.fold: 'heiss' is
    'heiß', in German 'Toepfe' is 'Töpfe'); a word in quotation marks is mentioned, no claim; a
    sentence that names a thing of its own that the request does not carry (a kind of `catalog`,
    in German any other noun) is about that thing - it falls back to nothing, it is unbound.
    #55675: such a thing counts only where the property can be said of it - before the property
    word in the same clause ('Das Feuer ist heiß') or right after it ('ein heißes Feuer'); the
    shared general words (`general`: forms of address, Freund, Tag ...) never count. A quoted
    word is mentioned only up to two words without punctuation."""
    typed = locale == "de"

    def folded(forms: Iterable[str]) -> list[str]:
        return [fold(f, typed) for f in forms]

    guess = rules.guess.get(locale, ())
    heard = fold(
        " ".join(
            x
            for said in (*earlier, stated)
            for x in _SENTENCE.split(said)
            if x.strip() and not asks(x, guess)
        ),
        typed,
    )
    masks = _form_pattern(folded(rules.not_claims.get(locale, ())))
    lone = _form_pattern(folded(rules.without_thing.get(locale, ())))
    names = [
        (kind, pattern)
        for kind, forms in (things or {}).items()
        if (pattern := _name_pattern(folded(forms))) is not None
    ]
    others = _name_pattern(
        folded(
            f
            for kind, forms in (catalog or {}).items()
            if kind not in (things or {})
            for f in forms
        )
    )
    props = {prop: folded(forms) for prop, forms in words.items()}

    common = {stem(fold(w)) for w in general}

    def naming(sentence: str) -> list[str]:
        return [kind for kind, pattern in names if pattern.search(sentence)]

    def owns(words: list[tuple[tuple[int, int], str]], rest: str, hit: tuple[int, int]) -> bool:
        """A thing of its own the property `hit` (span in `rest`) can be said of (#55675)."""
        cuts = [0, *(m.start() for m in _CLAUSE.finditer(rest)), len(rest)]
        lo = max(c for c in cuts if c <= hit[0])
        spans: list[tuple[int, int]] = []
        if others is not None:
            spans += [m.span() for m in others.finditer(rest)]
        if typed:
            spans += [
                (a, b)
                for (a, b), word in words[1:]
                if word[0].isupper()
                and rest[a:b].strip()  # not a thing of the request, not masked
                and stem(fold(word)) not in common
            ]
        after = _WORD.search(rest, hit[1])
        return any(lo <= a and b <= hit[0] for a, b in spans) or (
            after is not None and after.span() in spans and not rest[hit[1] : after.start()].strip()
        )

    found: list[Claim] = []
    # the player's sentence is the one before the reply's first ('What about the reed?' - 'It
    # is braidable.' is about the reed)
    before: list[str] = []
    for said in _SENTENCE.split(stated):
        before = naming(fold(said, typed)) or before
    for sentence in _SENTENCE.split(text):
        if not sentence.strip():
            continue
        flat, spots = _folded_words(sentence, typed)
        rest = _blank(masks, flat)
        named: list[str] = []
        for kind, pattern in names:
            if pattern.search(rest):
                named.append(kind)
                rest = _blank(pattern, rest)
        if not named and not before and not pointed:
            rest = _blank(lone, rest)
        rest = _blank(_QUOTED, rest)
        about = named or before or ([pointed] if pointed else []) or list(doing)
        before = named
        question = asks(sentence, guess)
        for prop, forms in props.items():
            hit = _first(rest, forms)
            if hit is None or _says(heard, forms):
                continue
            own = not named and owns(spots, rest, hit)
            subject = [] if own else about
            if believes(beliefs, prop, subject):
                continue
            found.append(
                Claim(
                    prop=prop,
                    thing=subject[0] if subject else None,
                    sentence=sentence.strip(),
                    asked=question,
                    unchecked=prop in rules.unchecked,
                )
            )
    return found


def request_beliefs(request: ConversationRequest) -> dict[str, set[str]]:
    """What the speaker believes, per subject id (a kind for type subjects)."""
    found: dict[str, set[str]] = {}
    for entry in request.speaker.knowledge or []:
        found.setdefault(entry.subject.id, set()).add(plain_id(entry.property))
    return found


def request_things(
    request: ConversationRequest, texts: TextCatalog, telling: Telling = NO_TELLING
) -> dict[str, list[str]]:
    """The kinds a reply may talk about - what the speaker sees, what the player points at,
    the target of what it does and is about to do, what it has beliefs of - with their names
    (both languages, earlier names, the speaker's own labels)."""
    speaker = request.speaker
    kinds = [plain_id(k) for k in speaker.sees or []]
    if request.pointed_at is not None:
        kinds.append(plain_id(request.pointed_at))
    doing = speaker.doing
    for step in (doing, doing.planned if doing is not None else None):
        target = step.target if step is not None else None
        if target is not None and plain_id(target.kind) == "type":
            kinds.append(target.id)
    kinds += [e.subject.id for e in speaker.knowledge or [] if plain_id(e.subject.kind) == "type"]
    labels: dict[str, list[str]] = {}
    for seen in speaker.sees_labels or []:
        labels.setdefault(plain_id(seen.type), []).extend((seen.label.de, seen.label.en))
    return {
        kind: sorted(
            {*name_forms(kind, texts, telling), *labels.get(kind, ())}, key=len, reverse=True
        )
        for kind in dict.fromkeys(kinds)
    }


def general_of(request: ConversationRequest, texts: TextCatalog) -> tuple[str, ...]:
    """The shared general words of the request's language - what never is a thing of its own
    when no prompt gives its own (the service gives the answering prompt's: forms of address)."""
    locale = plain_id(request.display_locale)
    return (*texts.shared_words.get(locale, ()), *texts.abstract_words.get(locale, ()))


def knowledge_cap() -> int | None:
    """The most beliefs a conversation request carries (the contract's maxItems, 24)."""
    for item in Speaker.model_fields["knowledge"].metadata:
        if (cap := getattr(item, "max_length", None)) is not None:
            return int(cap)
    return None


def complete_kinds(request: ConversationRequest, cap: int | None = None) -> set[str] | None:
    """GWTL #55542 (2): the kinds whose beliefs the request surely carries all of - None when the
    list is not full (then it carries every belief that can be checked). The core
    (ConversationSystem.Known, InhabitantStates.Of) lists first every belief about each kind in
    sight, kind after kind, then the newest about other kinds, and cuts at the cap. So in a full
    list only a kind of `sees` whose block another kind follows is complete; the last block may
    be cut, a kind in sight without beliefs may not have had its turn, other kinds are the newest
    only. (What a thing is not by its look is left out by the core - one sees it, it is never
    checked.)"""
    entries = request.speaker.knowledge or []
    cap = knowledge_cap() if cap is None else cap
    if cap is None or len(entries) < cap:
        return None
    sees = {plain_id(k) for k in request.speaker.sees or []}
    order = [e.subject.id for e in entries]
    return {
        kind
        for i, kind in enumerate(order)
        if kind in sees and any(other != kind for other in order[i + 1 :])
    }


def request_claims(
    text: str,
    request: ConversationRequest,
    words: Mapping[str, Sequence[str]],
    rules: ClaimRules,
    texts: TextCatalog,
    general: Collection[str] | None = None,
) -> list[Claim]:
    """claims() of a reply to this request - the service's check and the counter call this. A
    claim about a kind whose beliefs a full list may have cut is `cut` (not checked)."""
    pointed = plain_id(request.pointed_at) if request.pointed_at is not None else None
    complete = complete_kinds(request)
    found = claims(
        text,
        plain_id(request.display_locale),
        words,
        rules,
        request_beliefs(request),
        stated=request.player_text,
        earlier=[
            line.text.text
            for line in request.recent_lines or []
            if plain_id(line.author) == "player"
        ],
        things=request_things(request, texts),
        pointed=pointed,
        doing=doing_targets(request),
        catalog=catalog_things(texts),
        general=general_of(request, texts) if general is None else general,
    )
    if complete is None:
        return found
    return [replace(c, cut=c.thing is not None and c.thing not in complete) for c in found]


@dataclass(frozen=True)
class ClaimCheck:
    """What the service's check of a reply needs (A3258 part 2): the property words (what one
    sees left out), the claim rules and the names."""

    words: dict[str, tuple[str, ...]]
    rules: ClaimRules
    texts: TextCatalog

    @classmethod
    def load(cls, content_dir: Path, property_ids: Iterable[str], texts: TextCatalog) -> ClaimCheck:
        looking = json.loads((content_dir / "knowledge" / "settings.json").read_text("utf-8"))
        seen = cast(list[str], looking["looking"]["visible_properties"])
        rules = ClaimRules.load(content_dir)
        return cls(property_words(property_ids, texts, seen, rules.paraphrases), rules, texts)

    def told(
        self, text: str, request: ConversationRequest, general: Collection[str] | None = None
    ) -> list[Claim]:
        """The claims of `text` the service does not let through. `general`: the answering
        prompt's general words (grounding.general_words: forms of address, Freund ...)."""
        return [
            c
            for c in request_claims(text, request, self.words, self.rules, self.texts, general)
            if c.checked
        ]


def doing_targets(request: ConversationRequest) -> list[str]:
    """The kinds the speaker does or is about to do something at (type targets), in order."""
    doing = request.speaker.doing
    found: list[str] = []
    for step in (doing, doing.planned if doing is not None else None):
        target = step.target if step is not None else None
        if target is not None and plain_id(target.kind) == "type" and target.id not in found:
            found.append(target.id)
    return found


def action_needs(content_dir: Path) -> dict[str, frozenset[str]]:
    """Per action the properties its effect rules require (content effects: drink needs
    drinkable or salty) - what doing it at a thing presumes (GWTL #55525 b)."""
    found: dict[str, set[str]] = {}
    for path in sorted((content_dir / "effects").glob("*.json")):
        data = cast(dict[str, Any], json.loads(path.read_text("utf-8")))
        for rule in cast(list[dict[str, Any]], data.get("rules", [])):
            if prop := rule.get("requires_property"):
                found.setdefault(str(rule["action"]), set()).add(str(prop))
    return {action: frozenset(props) for action, props in found.items()}


def doing_needs(
    request: ConversationRequest, needs: Mapping[str, Collection[str]]
) -> dict[str, set[str]]:
    """Per kind the properties that what the speaker does or is about to do at it requires."""
    doing = request.speaker.doing
    found: dict[str, set[str]] = {}
    for step in (doing, doing.planned if doing is not None else None):
        target = step.target if step is not None else None
        if step is not None and target is not None and plain_id(target.kind) == "type":
            found.setdefault(target.id, set()).update(needs.get(plain_id(step.action), ()))
    return found


def prompt_digest(system: str, user: str) -> str:
    return hashlib.sha256(f"{system}\n\x00\n{user}".encode()).hexdigest()[:16]


def prompts_differ(a: Mapping[str, str], b: Mapping[str, str]) -> bool:
    """GWTL #54580 (4): False when two runs saw the same prompt on every shared case - then
    their values say nothing about the change."""
    shared = set(a) & set(b)
    if not shared:
        raise ValueError("the two runs share no case")
    return any(a[case] != b[case] for case in shared)


def compare_prompts(a: Mapping[str, str], b: Mapping[str, str]) -> list[str]:
    """Two prompts.json of the question or inventor tool: only whether they differ."""
    if not prompts_differ(a, b):
        return [NO_DIFFERENCE]
    shared = set(a) & set(b)
    return [f"prompts differ in {sum(a[c] != b[c] for c in shared)} of {len(shared)} case runs"]


def compare(
    a: Mapping[str, Any], b: Mapping[str, Any], renamed: Iterable[str] | None = None
) -> list[str]:
    """Two report.json of the same test set (old against new names, or two versions): the
    told shares side by side, the renamed kinds and the control (plain kinds) as their own
    rows (GWTL #54677 (2)), and up to 10 told and 10 untold answers on renamed kinds per side
    (#54677 (3)) - or NO_DIFFERENCE when their prompts are the same everywhere."""
    if renamed is None:
        renamed = {k for kinds in load_telling().old_names.values() for k in kinds}
    renamed = set(renamed)
    prompts_a = cast(dict[str, str], a["meta"].get("prompts") or {})
    prompts_b = cast(dict[str, str], b["meta"].get("prompts") or {})
    if not prompts_differ(prompts_a, prompts_b):
        return [NO_DIFFERENCE]

    def label(report: Mapping[str, Any]) -> str:
        meta = report["meta"]
        return f"{meta['prompt']} names={meta.get('names')}"

    def rows(report: Mapping[str, Any]) -> dict[str, tuple[int, int, int]]:
        found: dict[str, tuple[int, int, int]] = {}
        for result in cast(list[dict[str, Any]], report["results"]):
            kind = result.get("kind")
            if kind is None or result.get("outcome") != "ok":
                continue
            group = "renamed kinds" if kind in renamed else "control (plain kinds)"
            for key in (str(kind), "all", group):
                n, near, anywhere = found.get(key, (0, 0, 0))
                found[key] = (
                    n + 1,
                    near + bool(result.get("told")),
                    anywhere + bool(result.get("told_anywhere")),
                )
        return found

    left, right = rows(a), rows(b)
    differing = sum(prompts_a[c] != prompts_b[c] for c in set(prompts_a) & set(prompts_b))
    lines = [
        f"A: {label(a)}",
        f"B: {label(b)}",
        f"prompts differ in {differing} of {len(set(prompts_a) & set(prompts_b))} case runs",
        "",
        "| kind | A told (anywhere) | B told (anywhere) |",
        "|---|---|---|",
    ]
    head = ("all", "renamed kinds", "control (plain kinds)")
    for kind in sorted(
        set(left) | set(right), key=lambda k: (head.index(k) if k in head else 3, k)
    ):
        cells = [
            f"{near}/{n} ({anywhere}/{n})" if n else "-"
            for n, near, anywhere in (left.get(kind, (0, 0, 0)), right.get(kind, (0, 0, 0)))
        ]
        lines.append(f"| {kind} | {cells[0]} | {cells[1]} |")
    for side, report in (("A", a), ("B", b)):
        on_renamed = [
            r
            for r in cast(list[dict[str, Any]], report["results"])
            if r.get("kind") in renamed and r.get("outcome") == "ok"
        ]
        for title, chosen in (
            ("told", [r for r in on_renamed if r.get("told")][:10]),
            ("not told", [r for r in on_renamed if not r.get("told")][:10]),
        ):
            lines += ["", f"### {side}: {title} (renamed kinds, up to 10)", ""]
            for r in chosen:
                said = " / ".join(str(r.get("said", "")).split("\n"))
                props = ", ".join(r.get("told") or []) or "-"
                lines.append(f"- {r['case_id']} run {r['run']} [{props}]: {said}")
    return lines


def main(argv: list[str] | None = None) -> int:
    """uv run python -m glassworld_ai.telling <A> <B> [--out file]: two report.json of the
    review or voice tool, or two prompts.json of the question or inventor tool."""
    import argparse

    parser = argparse.ArgumentParser(prog="glassworld_ai.telling", description=compare.__doc__)
    parser.add_argument("a", type=Path)
    parser.add_argument("b", type=Path)
    parser.add_argument("--out", type=Path, default=None)
    args = parser.parse_args(argv)
    reports = [json.loads(Path(p).read_text(encoding="utf-8")) for p in (args.a, args.b)]
    full = all("meta" in r for r in reports)
    lines = compare(reports[0], reports[1]) if full else compare_prompts(reports[0], reports[1])
    text = "\n".join(lines) + "\n"
    if args.out is not None:
        args.out.write_text(text, encoding="utf-8", newline="\n")
    print(text, end="", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
