"""Talk only about what is there (Marcel W1737, D675): the inhabitant's answer to the player may
name only things it sees, knows or is doing, and the world's general words. A sentence that names
something else ("Ich lese ein Buch") is not said: the reply is left out (B2644, Marcel
F5296 = B); no stand-in sentence takes its place.

The check is deterministic and works where nouns can be told apart: in German they start with a
capital letter. Words at the start of a sentence are not judged (they are capitalised anyway). For
English the prompt rule alone applies; the test set measures both. All word lists are prompt
settings (data), the world's names come from the content texts.
"""

from __future__ import annotations

import json
import re
from collections.abc import Iterable
from dataclasses import dataclass
from pathlib import Path
from typing import Any, cast

from glassworld_ai.texts import NounList, TextCatalog
from glassworld_ai.words import names_things, own_names, plain_id
from glassworld_ai.words import renamed as as_renamed
from glassworld_contracts.models.conversation_request_schema import ConversationRequest

# Vocabulary kinds whose display texts are general words of the world (not things to invent).
GENERAL_KINDS = ("need", "mood", "weather", "time_of_day", "biome")
# The world's general words by text key: the vocabulary kinds above, and the seasons and times of
# day the clock shows (A3205, GWTL #54336/#54370: the seasons' texts are only time.season.*; a
# vocab.season.* never existed, so 'Winter' counted as an unknown word. The times of day were
# known already through vocab.time_of_day.*, time.phase.* has the same texts).
GENERAL_KEYS = (*(f"vocab.{kind}." for kind in GENERAL_KINDS), "time.season.", "time.phase.")
_WORD = re.compile(r"[^\W\d_]+(?:-[^\W\d_]+)*")
# A changed thing's type (Simulation.Core ProcessSystem.VariantFor): <root>_v<12 hex digits>.
_VARIANT = re.compile(r"_v[0-9a-f]{12}$")
_SENTENCE_END = re.compile(r"[.!?…:]+[\"'»«)]*\s*$")


_UMLAUTS = str.maketrans({"ä": "a", "ö": "o", "ü": "u", "ß": "ss"})
# ae/oe/ue typed for ä/ö/ü - not after a, e or q, where it is au/eu/qu ("blaue", "Feuer", "Quelle")
_TYPED_UMLAUTS = re.compile(r"(?<![aeq])([aou])e")


def fold(text: str, typed_umlauts: bool = False) -> str:
    """Lower case, ä/ö/ü as a/o/u and ß as ss - the one folding of words for comparing them, both
    sides the same. `typed_umlauts` (German only, A3258 GWTL #55637): also 'ae', 'oe', 'ue' as
    typed for ä, ö, ü ('Toepfe' meets 'Töpfe')."""
    low = text.lower().translate(_UMLAUTS)
    return _TYPED_UMLAUTS.sub(r"\1", low) if typed_umlauts else low


def stem(word: str) -> str:
    """Lower case without umlauts and common endings, so 'Blaubeeren' meets 'Blaubeere' and 'Beere',
    'Nüsse' meets 'Haselnuss' and 'Heilkräuter' meets 'Heilkraut' (night
    measurements A1735/A1582: inflected forms of known things were taken for unknown ones). Both
    sides of a comparison go through here, so folding the same way keeps them equal. At least four
    letters stay ('Gras' and 'Gräser' both 'gras')."""
    low = fold(word)
    for endings in (("en", "er", "em", "es", "n", "e", "s"), ("en", "er", "em", "n", "e")):
        # The second round takes no genitive -s: 'Feuers' meets 'Feuer', and
        # 'Feldstein-Vase' keeps its 's' like 'Vasen'.
        for ending in endings:
            double_s = ending == "s" and low.endswith("ss")
            if len(low) - len(ending) >= 4 and low.endswith(ending) and not double_s:
                low = low[: -len(ending)]
                break
        else:
            break
    return low


def spoken_names(request: ConversationRequest, locale: str) -> dict[str, str]:
    """Type id -> the speaker's own name for an invented kind of thing, from every place the
    request labels (#251): beliefs, what it sees, what it does and plans."""
    speaker = request.speaker
    pairs: list[tuple[object, object]] = [
        (entry.subject.id, getattr(entry, "label", None)) for entry in speaker.knowledge or []
    ]
    seen: list[Any] = list(getattr(speaker, "sees_labels", None) or [])
    pairs += [(item.type, item.label) for item in seen]
    doing: Any = speaker.doing
    for step in (doing, doing.planned if doing is not None else None):
        if step is not None and step.target is not None:
            pairs.append((step.target.id, getattr(step, "label", None)))
    return own_names(pairs, locale)


def known_words(
    request: ConversationRequest,
    texts: TextCatalog | None,
    locale: str,
    names: Iterable[str],
    general: Iterable[str],
) -> set[str]:
    """Stems of everything the inhabitant may name: what it sees, knows and does (their names in
    the player's language), the world's general words, the inhabitants' names, the settings'
    general words - and every word that was said in this conversation: asked about a bed, the
    inhabitant may ask back "Bett? Was ist das?" (PR2 check D763 G2)."""
    speaker = request.speaker
    types: set[str] = {plain_id(t) for t in speaker.sees or []}
    for entry in speaker.knowledge or []:
        types.add(plain_id(entry.subject.id))
    doing = speaker.doing
    if doing is not None:
        for target in (doing.target, doing.planned.target if doing.planned else None):
            if target is not None:
                types.add(plain_id(target.id))
    words: set[str] = set()
    for type_id in types:
        name = texts.thing(locale, type_id) if texts is not None else None
        words.update(stem(w) for w in _WORD.findall(name or type_id.replace("_", " ")))
    if texts is not None:
        for key, text in texts.texts.get(locale, {}).items():
            if key.startswith(GENERAL_KEYS):
                words.update(stem(w) for w in _WORD.findall(text))
    said = [request.player_text, *(line.text for line in request.recent_lines or [])]
    for text in said:
        words.update(stem(w) for w in _WORD.findall(str(text)))
    for own in spoken_names(request, locale).values():
        words.update(stem(w) for w in _WORD.findall(own))  # its own name for a made thing
    words.update(stem(n) for n in names)
    words.update(stem(g) for g in general)
    return words


@dataclass(frozen=True)
class WordRules:
    """A3140 (D4544): how a newer prompt version's noun check reads a sentence - prompt data
    [settings.grounding], word lists in content/language/general_words.json.

    verbal_nouns: a verb used as a noun after 'zum', 'beim' ... ('nicht zum Trinken', 'etwas zum
    Sammeln') names no thing - unless the word is the name of a thing of this world ('zum
    Brunnen' is still judged). compounds = "edges": a known word makes a compound known only as
    its first or last part ('Stein' for 'Steinaxt' and 'Feuerstein'), never from inside it, and
    only when the other part has at least compound_rest letters, a word of its own ('lach' from
    'Lachen' makes neither 'Flachs' nor 'flach' known). compound_fronts (A3139, L10995): the
    first part of a known compound is known too, with the same rest ('Beeren' of the known
    'Beerenstrauch', 'Nadel' of 'Nadelbaum') - who knows a berry bush has seen its berries.
    determiner_nouns (A3263, GWTL #55678): an English word of the noun list that is also an
    adjective or a verb ('a big green leaf', 'it sounds good') is a noun only right after a
    determiner or a number ('the green', 'a sound')."""

    after: frozenset[str] = frozenset()
    endings: tuple[str, ...] = ()
    things: frozenset[str] = frozenset()
    edges: bool = False
    rest: int = 0
    fronts: bool = False
    determiners: frozenset[str] = frozenset()
    ambiguous: frozenset[str] = frozenset()

    def verbal(self, before: str | None, word: str) -> bool:
        return (
            before is not None
            and before.lower() in self.after
            and word.lower().endswith(self.endings)
            and stem(word) not in self.things
        )

    def bare(self, before: str | None, word: str, noun_follows: bool = False) -> bool:
        """A3263: an adjective or verb of the noun list that is no noun here - a noun only after a
        determiner or a number and with no noun after it ('the green' yes, 'the green leaf' no)."""
        return word.lower() in self.ambiguous and (
            noun_follows
            or not (before is not None and (before.lower() in self.determiners or before.isdigit()))
        )


def thing_aliases(
    settings: dict[str, Any], texts: TextCatalog | None, locale: str
) -> dict[str, tuple[str, ...]] | None:
    """A3140 follow-up (GWTL #52415): other words for a kind of thing (general_words.json
    'aliases') for a prompt with grounding.aliases; None for every other version. The category
    words of a property ('property.container': Gefäß) only with grounding.property_aliases
    (A3139, GWTL #52448) - a version before reads as measured."""
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    if table.get("aliases") is not True or texts is None:
        return None
    every = texts.aliases.get(locale, {})
    if table.get("property_aliases") is True:
        return every
    return {k: v for k, v in every.items() if not k.startswith("property.")}


def variant_roots(settings: dict[str, Any]) -> bool:
    """A3139 (L10995): whether a prompt version names a variant type by its root
    (grounding.variant_roots) - a dried flax is still 'Flachs'. False for every version before."""
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    return table.get("variant_roots") is True


def renamed_texts(settings: dict[str, Any]) -> bool:
    """A3215 (GWTL #54589): the word check reads old texts with the display names of renamed
    kinds when the prompt does (thing_words = "names") - else 'flint' from an old life story
    would pass in a thought the prompt never showed it in."""
    return names_things(settings)


def memory_words(
    settings: dict[str, Any], memory: object, texts: TextCatalog | None = None
) -> set[str]:
    """A3139 (GWTL #52448): the stems of the inhabitant's own memory text for a prompt with
    grounding.memory_words - a name learned before the recent days stands only there, and whom
    it knows it may name. Empty for every other version."""
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    if table.get("memory_words") is not True or not isinstance(memory, str):
        return set()
    if renamed_texts(settings):
        memory = as_renamed(memory, texts)  # A3215: as the prompt shows it
    return {stem(w) for w in _WORD.findall(memory)}


def heard_words(text: str) -> set[str]:
    """The stems of every word of a line - what the other one has just heard (talk v7)."""
    return {stem(w) for w in _WORD.findall(text)}


def word_rules(
    settings: dict[str, Any], texts: TextCatalog | None, locale: str
) -> WordRules | None:
    """The reading rules a prompt version switches on; None for a version without them (every
    released version before A3140 reads as it was measured)."""
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    rule = (
        texts.verbal_rules.get(locale)
        if table.get("verbal_nouns") is True and texts is not None
        else None
    )
    edges = table.get("compounds") == "edges"
    rest = int(table.get("compound_rest", 0))
    fronts = edges and table.get("compound_fronts") is True
    bare = (
        texts.determiner_rules.get(locale)
        if table.get("determiner_nouns") is True and texts is not None
        else None
    )
    if rule is None and not edges and bare is None:
        return None
    pair = bare or ((), ())
    determiners = frozenset(w.lower() for w in pair[0])
    ambiguous = frozenset(w.lower() for w in pair[1])
    if rule is None:
        return WordRules(
            edges=edges, rest=rest, fronts=fronts, determiners=determiners, ambiguous=ambiguous
        )
    after, endings = rule
    return WordRules(
        frozenset(w.lower() for w in after),
        tuple(e.lower() for e in endings),
        frozenset(world_things(texts, locale)),
        edges,
        rest,
        fronts,
        determiners,
        ambiguous,
    )


def everyday_words(
    settings: dict[str, Any], texts: TextCatalog | None, locale: str
) -> frozenset[str]:
    """A3263 (GWTL #55678): the shared everyday and nature words (general_words.json 'everyday')
    for a prompt with grounding.everyday_words, as stems that count only as the whole word -
    'Blatt' never makes 'Blattsuppe' known, 'Boden' never 'Bodenplatte'. Empty for every other
    version."""
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    if table.get("everyday_words") is not True or texts is None:
        return frozenset()
    words = texts.everyday_words.get(locale, ())
    nouns = noun_list(texts, locale)
    return frozenset(stem(nouns.base(w) if nouns is not None else w) for w in words)


def unknown_nouns(
    text: str,
    words: set[str],
    heads: bool = False,
    only: set[str] | None = None,
    nouns: NounList | None = None,
    rules: WordRules | None = None,
    exact: frozenset[str] = frozenset(),
) -> list[str]:
    """Capitalised words inside a sentence that name nothing the inhabitant may name. With
    `heads` a word counts as known only as itself, as a compound containing a known word, or as
    the head of a known compound ('Stein' for 'Feuerstein') - never as its first part ('Feuer'
    for 'Feuerstein', W1937). With `nouns` (English, A1818): every word the noun list knows is
    judged, wherever it stands, by its base form ('baskets' as 'basket'). `rules`: A3140. `exact`
    (A3263): stems known only as the whole word (everyday_words)."""
    found: list[str] = []
    start = True
    before: str | None = None
    edges = rules.rest if rules is not None and rules.edges else None
    fronts = rules is not None and rules.fronts
    following: set[int] = (
        _following_nouns(text, nouns) if rules is not None and rules.ambiguous else set()
    )
    index = -1
    for match in re.finditer(r"\S+", text):
        token = match.group(0)
        number = token.strip(".,;:!?()\"'")
        if number.isdigit():
            before = number  # A3263: '2 sounds' - a number stands before a noun like a determiner
        for word in _WORD.findall(token):
            index += 1
            noun = nouns.is_noun(word) if nouns is not None else not start and word[:1].isupper()
            if noun and rules is not None and rules.verbal(before, word):
                noun = False
            judged = nouns.base(word) if nouns is not None else word
            if noun and rules is not None and rules.bare(before, judged, index in following):
                noun = False  # A3263: 'a big green leaf' - green is no noun here
            if (
                noun
                and (only is None or stem(judged) in only)
                and stem(judged) not in exact
                and not _known(judged, words, heads, edges, fronts)
            ):
                found.append(word)
            start = False
            before = word
        if _SENTENCE_END.search(token):
            start = True
            before = None
    return found


def _following_nouns(text: str, nouns: NounList | None) -> set[int]:
    """A3263: the positions of words a noun follows directly, in the same phrase (no punctuation
    between) - 'green' in 'the green leaf'. Counted as unknown_nouns counts its words."""
    found: set[int] = set()
    index = -1
    last: tuple[int, bool] | None = None  # position of the word before, punctuation after it
    for match in re.finditer(r"\S+", text):
        token = match.group(0)
        words = list(_WORD.finditer(token))
        for n, word in enumerate(words):
            index += 1
            is_noun = nouns.is_noun(word.group(0)) if nouns is not None else False
            if last is not None and not last[1] and is_noun:
                found.add(last[0])
            end = words[n + 1].start() if n + 1 < len(words) else len(token)
            last = (index, bool(token[word.end() : end].strip()))
        if not words:
            last = None  # a number or a dash between: no direct follower
    return found


def _known(
    word: str,
    words: set[str],
    heads: bool = False,
    edges: int | None = None,
    fronts: bool = False,
) -> bool:
    """`edges` (A3140): a known word counts only at the start or end of a compound whose other
    part has at least that many letters; None keeps the measured rule (anywhere inside).
    `fronts` (A3139): with `edges` also the first part of a known compound ('Beeren' of
    'Beerenstrauch'), with the same rest."""
    own = stem(word)
    if (
        fronts
        and edges is not None
        and len(own) >= 4
        and any(len(w) - len(own) >= edges and w.startswith(own) for w in words)
    ):
        return True
    if heads:
        return any(
            own == w
            or (
                len(w) >= 4
                and (
                    (len(own) - len(w) >= edges and (own.startswith(w) or own.endswith(w)))
                    if edges is not None
                    else w in own
                )
            )
            or (len(own) >= 4 and w.endswith(own))
            for w in words
        )
    return any(own == w or (len(w) >= 4 and (w in own or own in w)) for w in words)


_NAME_KEYS = frozenset({"name", "called", "own_name", "text", "summary", "label", "known_name"})
_TEXT_KEYS = frozenset({"text", "summary"})  # A3215: written texts, not names someone gave


def world_things(texts: TextCatalog | None, locale: str) -> set[str]:
    """Stems of the words in the names of every kind of thing of this world (content texts
    vocab.object.*): 'Rote Beere' gives 'rot' and 'beere'. A thought's noun is judged only when it
    is one of them (A1613): a thing of this world the inhabitant does not know is a leak of
    knowledge; a wish for something the world does not have, or an abstract word, is not."""
    if texts is None:
        return set()
    return {
        stem(w)
        for key, text in texts.texts.get(locale, {}).items()
        if key.startswith("vocab.object.")
        for w in _WORD.findall(text)
        if len(w) >= 3
    }


def request_words(
    data: object,
    texts: TextCatalog | None,
    locale: str,
    general: Iterable[str],
    aliases: dict[str, tuple[str, ...]] | None = None,
    roots: bool = False,
    renamed: bool = False,
) -> set[str]:
    """Stems of everything a decision request lets the inhabitant name (TL #22567, W1937): every
    kind of thing the request mentions (seen, known, an option's target or topic, a building) by
    its name in the player's language, every name it carries (own names of made things, people,
    itself), the words of its memory, the world's general words (needs, moods, weather ...) and
    the prompt's general words. Walks the request as JSON, so a new field is covered too.
    `roots` (A3139, L10995): a changed thing's variant type ('flax_v85eec4a9eac3', dried flax)
    is named by the kind it came from - see variant_roots. `renamed` (A3215, GWTL #54589): a text
    written before the rename (a life story, a thought) gives the display names of renamed kinds,
    not their earlier names - as the prompt shows it (see renamed_texts)."""
    words: set[str] = set()

    def add(text: str) -> None:
        words.update(stem(w) for w in _WORD.findall(text))

    def walk(node: object, key: str = "") -> None:
        if isinstance(node, dict):
            table = cast(dict[str, object], node)
            if set(table) >= {"de", "en"} and isinstance(table.get(locale), str):
                add(str(table[locale]))  # a name in both languages
            for k, v in table.items():
                walk(v, k)
        elif isinstance(node, list):
            for v in cast(list[object], node):
                walk(v, key)
        elif isinstance(node, str):
            thing = texts.thing(locale, node) if texts is not None else None
            if thing is None and roots and texts is not None and _VARIANT.search(node):
                node = _VARIANT.sub("", node)  # A3139: a variant by its root's name
                thing = texts.thing(locale, node)
            if thing:
                add(thing)  # a kind of thing by its name
                for other in (aliases or {}).get(node, ()):
                    add(other)  # A3140: another word for it ('Quelle' for spring water)
            elif key in _NAME_KEYS:
                # A3215: an inhabitant's text as the prompt shows it - never a given name
                add(as_renamed(node, texts) if renamed and key in _TEXT_KEYS else node)
            if key == "property":
                for other in (aliases or {}).get(f"property.{node}", ()):
                    add(other)  # A3139: a known property's category word ('Gefäß', container)

    walk(data)
    if texts is not None:
        for key, text in texts.texts.get(locale, {}).items():
            if key.startswith(GENERAL_KEYS):
                add(text)
    for g in general:
        add(g)
    return words


def judged_things(
    settings: dict[str, Any], texts: TextCatalog | None, locale: str
) -> set[str] | None:
    """Which nouns a sentence check judges (prompt data [settings.grounding] judge): 'world' (the
    default, A1613) only names of things of this world; 'all' (A1797, Marcel W2243 'Kaffee')
    every noun - the inhabitants know nothing from elsewhere, so a noun must name something the
    inhabitant knows, sees or remembers, or be one of the general words. None = every noun."""
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    return None if table.get("judge") == "all" else world_things(texts, locale)


def settings_words(settings: dict[str, Any], key: str, locale: str) -> list[str]:
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    lists: object = table.get(key, {})
    if not isinstance(lists, dict):
        return []
    return [str(w) for w in cast(dict[str, list[Any]], lists).get(locale, [])]


def general_words(settings: dict[str, Any], locale: str, texts: TextCatalog | None) -> list[str]:
    """The general words a prompt's noun check accepts. A2842: a prompt with
    grounding.general_words_shared gets the shared list (content/language/general_words.json)
    before its own words, and - for a language judged by a noun list - the base form the check
    compares each word by ('does' is judged as 'doe'), derived here instead of listed. A prompt
    without the flag keeps exactly its own list (released versions behave as before). A3140:
    with grounding.abstract_words also the shared directions and abstract words. A3139: with
    grounding.soil_words also the names of the ground's soils (vocab.soil: Sand, Ton, Fels) -
    every inhabitant walks on them."""
    # A3235 (v31/v32): colours are general words - a separate list so it is seen as such
    own = settings_words(settings, "general_words", locale) + settings_words(
        settings, "colour_words", locale
    )
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    if table.get("general_words_shared") is not True:
        return own
    shared = list(texts.shared_words.get(locale, ())) if texts is not None else []
    if table.get("abstract_words") is True and texts is not None:
        # A3140: directions and abstract words - no things (a test keeps it so).
        shared += list(texts.abstract_words.get(locale, ()))
    if table.get("soil_words") is True and texts is not None:
        shared += [
            text
            for key, text in texts.texts.get(locale, {}).items()
            if key.startswith("vocab.soil.")
        ]
    words = list(dict.fromkeys([*shared, *own]))
    nouns = noun_list(texts, locale)
    if nouns is not None:
        words += [b for b in dict.fromkeys(nouns.base(w) for w in words) if b not in words]
    return words


def noun_list(texts: TextCatalog | None, locale: str) -> NounList | None:
    """A1818: the noun list for judging a language without capitalised nouns (English)."""
    return texts.nouns(locale) if texts is not None else None


def word_kinds(settings: dict[str, Any]) -> tuple[str, int] | None:
    """A3205 (decide v28): the word-kind prompt behind the word check ([settings.grounding]
    word_kinds = "wordkind/kind", word_kinds_version = 1); None = the check alone, as before."""
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    name = table.get("word_kinds")
    if not isinstance(name, str) or not name:
        return None
    return name, int(table.get("word_kinds_version", 1))


def checks_nouns(settings: dict[str, Any], locale: str) -> bool:
    raw: object = settings.get("grounding", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    return locale in [str(x) for x in table.get("noun_locales", [])]


def load_names(content_dir: Path) -> tuple[str, ...]:
    """The inhabitants' own names (content/inhabitants/names.json, W1698); empty without it."""
    path = content_dir / "inhabitants" / "names.json"
    if not path.is_file():
        return ()
    data = json.loads(path.read_text(encoding="utf-8"))
    return tuple(str(n) for n in data.get("names", []))
