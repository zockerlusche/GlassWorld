# jsonschema ships incomplete type information.
# pyright: reportUnknownMemberType=false, reportUnknownArgumentType=false
# pyright: reportUnknownVariableType=false, reportUnknownLambdaType=false
"""The nightly look back of one inhabitant (A1584, B7 R18-R22, B2592, B2687): job kind review.

One call per inhabitant and night replaces memory and dream: from the day's events, the memory,
what the inhabitant knows (its Fundbuch, B2589) and its ideas, the model writes the new memory
summary, a dream, new or grown ideas ("What if I ...?", B2578), intentions for the morning and the
morning mood. What ideas and intentions do is data in the core (frame, not outcome).

The model never sees an id: it names the things it knows and the day's things by their names as the
prompt lists them (measurement L1287: with neutral keys k1, k2 ... it mixed them up), its ideas by
keys i1, i2, .... The service maps names back and checks before anything goes out:
- the summary keeps the budget and names every formative event (as memory; else ask again);
- from review v2 on (A1721, Marcel's test 14.11.: "Tick 8453 showed me an egg", "Driftwood t2 and
  t3") the prompt shows no tick, the service keeps the formative events itself, and the summary,
  the dream and the thoughts may name no tick, no number and no key (else ask again, saying why);
- from v3 on (A1728, 'I met another person named Lena') other people appear by the name the
  inhabitant learned (the events' labels) or as 'someone', and a summary that calls someone by a
  name it never learned is refused;
- roots of an idea and the subject of an intention come only from the input - only its own
  knowledge, its own ideas (R29 "can it come up with it"); an idea or intention that names
  anything else is dropped, the rest stays;
- every text shown to the player (dream, thoughts) passes the content guard and the world check
  of A1613 (no thing of this world it does not know); a text that fails is left out (R19, B2644),
  the rest of the review holds.
"""

from __future__ import annotations

import json
import re
from collections.abc import Collection
from dataclasses import dataclass, replace
from string import Template
from typing import Any, cast

from jsonschema import Draft202012Validator

from glassworld_ai.calllog import CallLog
from glassworld_ai.grounding import (
    WordRules,
    checks_nouns,
    general_words,
    judged_things,
    memory_words,
    noun_list,
    renamed_texts,
    request_words,
    thing_aliases,
    unknown_nouns,
    variant_roots,
    word_rules,
)
from glassworld_ai.jobs import JobOutcome
from glassworld_ai.llm.jobcall import (
    InvalidOutputError,
    ModelCallSettings,
    ask_model,
    fail,
    recorded_answers,
)
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.mock_words import MockWords
from glassworld_ai.prompts import PromptTemplate
from glassworld_ai.queue import ModelQueue
from glassworld_ai.safety import TextGuard
from glassworld_ai.texts import TextCatalog
from glassworld_ai.words import (
    UNSURE,
    ContextError,
    bands,
    given_names,
    humanize,
    in_reach,
    inhabitant_text,
    named_values,
    plain_id,
    quote,
    subject_name,
    unsure,
    worth_saying,
)
from glassworld_ai.words import word as band_word
from glassworld_contracts import GenerationJob

ROLE = "review"
_ID_LIKE = re.compile(r"[a-z0-9]+(?:[_-][a-z0-9]+)+")
# A1721: what a plain text never holds - a tick ('Tick 8453', 'ticks 1, 2'), a key of the prompt
# ('t2', 'k1', 'i3') or a long number (a tick written without the word). Any number of 3+ digits
# counts, also an innocent '100' - an island day needs none (review GW1 #445).
_NOT_PLAIN = re.compile(r"\bticks?\b\s*\d|\b[tki]\d{1,3}\b|\d{3,}", re.IGNORECASE)


def _flag(settings: dict[str, Any] | None, key: str, default: bool) -> bool:
    """A switch of the prompt version (A1721): v1 keeps its ticks and its 'kept'."""
    value = (settings or {}).get(key, default)
    return value if isinstance(value, bool) else default


# A1728: a person called by a name - English ('named Lena', 'called Lena', 'her name is Lena') and
# German ('namens Lena', 'sie heißt Lena', 'hieß', 'genannt Lena'; review GW1 #462).
_CALLED = re.compile(
    r"(?P<before>\b\w+\s+)?\b(?:named|called|name is|name was|namens"
    r"|heißt|heisst|hieß|hiess|genannt)"
    r"\s+(?P<name>[A-ZÄÖÜ][\w'-]+)",
    re.UNICODE,
)
# Speaking of itself ('my name is Elin', 'I am called Elin', 'ich heiße Elin'): its own name is not
# in the job, and naming itself invents nobody (review GW1 #462).
_SELF = {"my", "i", "am", "ich", "mein", "meine"}


def person_names(job: GenerationJob) -> dict[str, str]:
    """A1728: the inhabitants' names this inhabitant learned, by id - from the events' labels
    (the core resolves them by its knowledge only), in the player's language."""
    locale = plain_id(job.display_locale)
    names: dict[str, str] = {}
    for event in review_payload(job).events:
        about, label = event.about, getattr(event, "label", None)
        if about is None or label is None or plain_id(about.kind) != "inhabitant":
            continue
        text = getattr(label, locale, None) or getattr(label, "en", None)
        if isinstance(text, str) and text.strip():
            names[plain_id(about.id)] = text.strip()
    return names


# A2816: memories whose words are a name for the voice (its own name for it, or the voice's own).
_PLAYER_NAME_KINDS = frozenset({"player_named", "player_name_learned", "player_name_retold"})


def player_names(job: GenerationJob) -> set[str]:
    """A2816 (B2535): the names this inhabitant has for the voice, from its memories - a summary may
    call the voice by them (the made-up-name check of A1728 knew only the inhabitants' names)."""
    return {
        str(said).strip()
        for event in review_payload(job).events
        if plain_id(event.kind) in _PLAYER_NAME_KINDS and (said := getattr(event, "said", None))
    }


def made_up_name(text: str, known_names: set[str]) -> str | None:
    """A1728: a name the text calls someone by that is not one it learned, or None."""
    for found in _CALLED.finditer(text):
        before = (found.group("before") or "").strip().lower()
        if before in _SELF:
            continue
        if found.group("name") not in known_names:
            return found.group("name")
    return None


def not_plain(text: str) -> str | None:
    """The first tick, key or long number in a text, or None (A1721)."""
    found = _NOT_PLAIN.search(text)
    return found.group(0) if found else None


@dataclass(frozen=True)
class _Subject:
    kind: str
    id: str


def review_payload(job: GenerationJob) -> Any:
    payload = getattr(job.payload, "review", None)
    if payload is None:
        raise ContextError("job has no review payload")
    return payload


def _keyed(
    pairs: list[tuple[str, str]],
    prefix: str,
    job: GenerationJob,
    texts: TextCatalog | None,
    settings: dict[str, Any] | None,
) -> dict[str, dict[str, str]]:
    """Subjects by the name the prompt shows (player's language); a name two subjects share, or
    none, falls back to a neutral key (prefix + number), so every key names exactly one subject."""
    locale = plain_id(job.display_locale)
    persons = person_names(job) if _flag(settings, "person_names", False) else None
    named = [
        (_name(k, i, settings, texts, locale, persons) if settings is not None else "", k, i)
        for k, i in pairs
    ]
    counts: dict[str, int] = {}
    for name, _, _ in named:
        counts[name] = counts.get(name, 0) + 1
    out: dict[str, dict[str, str]] = {}
    for n, (name, k, i) in enumerate(named, start=1):
        key = name if name and counts[name] == 1 else f"{prefix}{n}"
        out[key] = {"kind": k, "id": i}
    return out


def known(
    job: GenerationJob, texts: TextCatalog | None = None, settings: dict[str, Any] | None = None
) -> dict[str, dict[str, str]]:
    """What the inhabitant knows, by name (or k1, k2, ... where a name is missing or shared)."""
    seen: list[tuple[str, str]] = []
    for entry in review_payload(job).knowledge:
        pair = (plain_id(entry.subject.kind), plain_id(entry.subject.id))
        if pair not in seen:
            seen.append(pair)
    return _keyed(seen, "k", job, texts, settings)


def ideas(job: GenerationJob) -> dict[str, Any]:
    """The inhabitant's ideas by a neutral key (i1, i2, ...)."""
    return {f"i{n}": idea for n, idea in enumerate(review_payload(job).ideas, start=1)}


def day_things(
    job: GenerationJob, texts: TextCatalog | None = None, settings: dict[str, Any] | None = None
) -> dict[str, dict[str, str]]:
    """The day's subjects for the dream's 'about', by name (or t1, t2, ...)."""
    seen: list[tuple[str, str]] = []
    for event in review_payload(job).events:
        if event.about is not None:
            pair = (plain_id(event.about.kind), plain_id(event.about.id))
            if pair not in seen:
                seen.append(pair)
    return _keyed(seen, "t", job, texts, settings)


def _table(settings: dict[str, Any], key: str) -> dict[str, str]:
    raw: object = settings.get(key)
    if not isinstance(raw, dict):
        raise ContextError(f"prompt setting {key} missing")
    return {str(k): str(v) for k, v in cast(dict[object, object], raw).items()}


def _name(
    kind: str,
    ident: str,
    settings: dict[str, Any] | None,
    texts: TextCatalog | None,
    locale: str,
    persons: dict[str, str] | None = None,
) -> str:
    settings = settings or {}
    if kind == "inhabitant":
        if persons and ident in persons:
            return persons[ident]
        return _table(settings, "subject_kinds").get("inhabitant", "another person")
    found = texts.thing(locale, ident) if texts is not None and kind == "type" else None
    if found:
        return found
    if ident.startswith("inv_"):
        return str(settings.get("made_thing", "a made thing"))
    return subject_name(_Subject(kind, ident), settings)


def _level(value: float) -> str:
    return "low" if value < 0.3 else "medium" if value < 0.7 else "high"


def _need_word(value: float, settings: dict[str, Any]) -> str:
    """v14 (A3308): the word for a need by [settings.need_words] (data); the versions before,
    which stay as released, do not carry them and use the levels of the traits."""
    return (
        band_word(bands(settings, "need_words"), value)
        if "need_words" in settings
        else _level(value)
    )


def callings(job: GenerationJob) -> list[tuple[str, str | None]]:
    """A1651: the inhabitant's callings (field, name or None), in the order the core found them."""
    raw: object = getattr(review_payload(job), "callings", None)
    out: list[tuple[str, str | None]] = []
    for item in cast(list[Any], raw or []):
        name = getattr(item, "name", None)
        out.append((plain_id(item.field), str(name) if name else None))
    return out


def unnamed_callings(job: GenerationJob) -> list[str]:
    """A1651: the callings the inhabitant has not named yet."""
    return [field for field, name in callings(job) if name is None]


# A1651: a calling's name: one to three plain words (letters, - or space).
_CALLING_NAME = re.compile(r"[^\W\d_]+(?:[- ][^\W\d_]+){0,2}")


def calling_name_problem(name: str, guard: TextGuard) -> str | None:
    """Why a calling's name is not taken (None = it is): the content guard, then plain words."""
    if not guard.check(name).allowed:
        return "content guard"
    if not _CALLING_NAME.fullmatch(name):
        return "not one to three plain words"
    return None


def build_values(
    job: GenerationJob,
    template: PromptTemplate,
    texts: TextCatalog | None = None,
    quiet: Collection[str] = (),
) -> dict[str, str]:
    """A3215 (GWTL #54270): with thing_words = "names" (new versions only) kinds of things
    by their display names, never by their ids (words.naming_things)."""
    return named_values(
        template.settings,
        texts,
        lambda: _build_values(job=job, template=template, texts=texts, quiet=quiet),
    )


def _build_values(
    job: GenerationJob,
    template: PromptTemplate,
    texts: TextCatalog | None = None,
    quiet: Collection[str] = (),
) -> dict[str, str]:
    """`quiet` (A3149): the properties whose negative belief the knowledge list leaves out."""
    payload = review_payload(job)
    settings = template.settings
    locale = plain_id(job.display_locale)
    language = _table(settings, "language_names").get(locale)
    if language is None:
        raise ContextError(f"no language name for {locale}")

    persons = person_names(job) if _flag(settings, "person_names", False) else None
    unnamed_raw: object = settings.get("unnamed_person")
    unnamed = (
        str(cast(dict[str, object], unnamed_raw).get(locale, '"someone"'))
        if isinstance(unnamed_raw, dict)
        else '"someone"'
    )

    def name(raw: Any) -> str:
        return _name(plain_id(raw.kind), plain_id(raw.id), settings, texts, locale, persons)

    events = []
    formative = sorted({e.tick for e in payload.events if e.formative})
    # v9 (A2809, B2585): the words of the voice, as they were said - only with the prompt's table.
    said_words = _table(settings, "said") if isinstance(settings.get("said"), dict) else {}
    for event in sorted(payload.events, key=lambda e: (e.tick, plain_id(e.kind))):
        about = f" ({name(event.about)})" if event.about is not None else ""
        outcome = getattr(event, "outcome", None)
        came = f", {humanize(plain_id(outcome))}" if outcome is not None else ""
        said = getattr(event, "said", None)
        heard = ""
        if said and said_words:
            words = " ".join(str(said).replace('"', "'").split())
            line = said_words.get(plain_id(event.kind)) or said_words.get("default", '"$said"')
            heard = ": " + line.replace("$said", words)
        mark = " - FORMATIVE, keep it" if event.formative else ""
        when = f"[tick {event.tick}] " if _flag(settings, "event_ticks", True) else ""
        events.append(f"- {when}{humanize(plain_id(event.kind))}{about}{came}{heard}{mark}")
    keys = known(job, texts, settings)
    beliefs: dict[str, list[str]] = {}
    for entry in worth_saying(payload.knowledge, quiet):  # A3149
        pair = {"kind": plain_id(entry.subject.kind), "id": plain_id(entry.subject.id)}
        key = next(k for k, s in keys.items() if s == pair)
        word = "is" if entry.value else "is not"
        fading = f" ({UNSURE})" if unsure(entry) else ""
        beliefs.setdefault(key, []).append(f"{word} {humanize(plain_id(entry.property))}{fading}")
    knowledge = [f"- {key}: {', '.join(beliefs.get(key, []))}" for key in keys]
    keep = given_names(job.model_dump(mode="json"))  # A3215 (GWTL #54621): own texts read anew
    own = [
        f"- {key}: {inhabitant_text(str(idea.text), keep)} (grown {float(idea.strength):.1f})"
        for key, idea in ideas(job).items()
    ]
    things = [f"- {key}" for key in day_things(job, texts, settings)]
    reach = settings.get("needs_in_reach") is True  # v15 (A3308)
    needs = ", ".join(
        f"{humanize(plain_id(n.id))} "
        f"{_need_word(in_reach(n) if reach else float(n.value), settings)}"
        for n in payload.needs
    )
    traits = ", ".join(
        f"{humanize(plain_id(t.id))} {_level(float(t.value))}" for t in payload.traits
    )
    memory = inhabitant_text(payload.memory.strip(), keep)
    mood = plain_id(payload.mood) if payload.mood is not None else None

    def field_name(field: str) -> str:
        shown = texts.get(locale, f"vocab.activity_field.{field}") if texts is not None else None
        return f"{humanize(field)} ({shown})" if shown else humanize(field)

    calling_lines = [
        f"- {field_name(field)}: " + (f'you call it "{name}"' if name else "it has no name yet")
        for field, name in callings(job)
    ]
    days = cast(list[Any], getattr(payload, "recent_days", None) or [])
    life_lines = [
        f"- day {int(d.day)}: {', '.join(field_name(plain_id(f)) for f in d.fields) or '-'}"
        for d in sorted(days, key=lambda d: int(d.day))
    ]
    return {
        "callings": "\n".join(calling_lines) or "- (none yet)",
        "life": "\n".join(life_lines) or "- (nothing counted yet)",
        "language": language,
        "memory": quote(memory) if memory else "(nothing yet)",
        "memory_max_chars": str(payload.memory_max_chars),
        "dream_max_chars": str(payload.dream_max_chars),
        "formative": ", ".join(str(t) for t in formative) or "(none)",
        "mood": humanize(mood) if mood else "(calm)",
        "tones": ", ".join(plain_id(t) for t in payload.tones),
        "events": "\n".join(events),
        "unnamed_person": unnamed,
        "things": "\n".join(things) or "- (none)",
        "knowledge": "\n".join(knowledge) or "- (nothing yet)",
        "ideas": "\n".join(own) or "- (none yet)",
        "needs": needs or "-",
        "traits": traits or "-",
        "actions": ", ".join(plain_id(a) for a in payload.actions),
        "max_new_ideas": str(payload.max_new_ideas),
        "max_intentions": str(payload.max_intentions),
    }


def output_schema(
    job: GenerationJob,
    moods: list[str],
    texts: TextCatalog | None = None,
    settings: dict[str, Any] | None = None,
) -> dict[str, Any]:
    payload = review_payload(job)
    formative = sorted({e.tick for e in payload.events if e.formative})
    roots = list(known(job, texts, settings)) + list(ideas(job))
    day = list(day_things(job, texts, settings))
    kept: dict[str, Any] = (
        {
            "type": "array",
            "items": {"type": "integer", "enum": formative},
            "minItems": len(formative),
            "maxItems": len(formative),
            "uniqueItems": True,
        }
        if formative
        else {"type": "array", "maxItems": 0}
    )

    def one_of(keys: list[str]) -> dict[str, Any]:
        return (
            {"anyOf": [{"type": "string", "enum": keys}, {"type": "null"}]}
            if keys
            else {"type": "null"}
        )

    root_items: dict[str, Any] = (
        {"type": "string", "enum": roots} if roots else {"type": "string", "enum": ["none"]}
    )
    by_service = _flag(settings, "kept_by_service", False)
    must_name = _flag(settings, "calling_names_required", False)
    unnamed = unnamed_callings(job) if _flag(settings, "calling_names", False) else []
    naming: dict[str, Any] = (
        {
            "calling_names": {
                "type": "array",
                "maxItems": len(unnamed),
                "items": {
                    "type": "object",
                    "additionalProperties": False,
                    "required": ["field", "name"],
                    "properties": {
                        "field": {"type": "string", "enum": unnamed},
                        "name": {"type": "string", "minLength": 1, "maxLength": 40},
                    },
                },
            }
        }
        if unnamed
        else {}
    )
    return {
        "type": "object",
        "additionalProperties": False,
        "required": [
            k
            for k in ["summary", "kept", "dream", "ideas", "intentions", "morning_mood"]
            if not (by_service and k == "kept")
        ]
        # A2836: with an unnamed calling the answer always carries the list (it may be empty).
        + (["calling_names"] if naming and must_name else []),
        "properties": {
            "summary": {
                "type": "string",
                "minLength": 1,
                "maxLength": int(payload.memory_max_chars),
            },
            **({} if by_service else {"kept": kept}),
            "dream": {
                "type": "object",
                "additionalProperties": False,
                "required": ["text", "tone", "about"],
                "properties": {
                    "text": {
                        "type": "string",
                        "minLength": 1,
                        "maxLength": int(payload.dream_max_chars),
                    },
                    "tone": {"type": "string", "enum": [plain_id(t) for t in payload.tones]},
                    "about": one_of(day),
                },
            },
            "ideas": {
                "type": "array",
                "maxItems": 3,
                "items": {
                    "type": "object",
                    "additionalProperties": False,
                    "required": ["grows", "text", "roots", "thought"],
                    "properties": {
                        "grows": one_of(list(ideas(job))),
                        "text": {"type": "string", "minLength": 1, "maxLength": 160},
                        "roots": {
                            "type": "array",
                            "minItems": 1,
                            "maxItems": 8,
                            "items": root_items,
                        },
                        "thought": {"type": "string", "minLength": 1, "maxLength": 160},
                    },
                },
            },
            "intentions": {
                "type": "array",
                "maxItems": int(payload.max_intentions),
                "items": {
                    "type": "object",
                    "additionalProperties": False,
                    "required": ["action", "about", "thought"],
                    "properties": {
                        "action": {
                            "type": "string",
                            "enum": [plain_id(a) for a in payload.actions],
                        },
                        "about": one_of(list(known(job, texts, settings))),
                        "thought": {"type": "string", "minLength": 1, "maxLength": 160},
                    },
                },
            },
            "morning_mood": {"anyOf": [{"type": "string", "enum": moods}, {"type": "null"}]}
            if moods
            else {"type": "null"},
            **naming,
        },
    }


class Shown:
    """The checks of a text the player reads: content guard, no raw id, and (German, A1613) no
    thing of this world the inhabitant does not know."""

    def __init__(
        self,
        job: GenerationJob,
        guard: TextGuard,
        texts: TextCatalog | None,
        settings: dict[str, Any],
    ) -> None:
        self._job, self._guard = job, guard
        self._plain = _flag(settings, "plain_texts", False)
        self._locale = plain_id(job.display_locale)
        self._ids = {s["id"] for s in known(job).values()} | {
            s["id"] for s in day_things(job).values()
        }
        self._words: set[str] | None = None
        self._world: set[str] | None = set()
        self._rules: WordRules | None = None
        # v10 (A3116): how a person without a name must NOT be said in this language (data).
        unnamed: object = settings.get("unnamed_person")
        wrong: object = (
            cast(dict[str, object], unnamed).get(f"wrong_{self._locale}")
            if isinstance(unnamed, dict)
            else None
        )
        self._unnamed_wrong = (
            [str(w) for w in cast(list[object], wrong)] if isinstance(wrong, list) else []
        )
        if checks_nouns(settings, self._locale):
            self._words = request_words(
                job.model_dump(mode="json"),
                texts,
                self._locale,
                general_words(settings, self._locale, texts),
                thing_aliases(settings, texts, self._locale),
                variant_roots(settings),
                renamed_texts(settings),
            ) | memory_words(settings, getattr(review_payload(job), "memory", None), texts)
            self._world = judged_things(settings, texts, self._locale)
            self._nouns = noun_list(texts, self._locale)
            self._rules = word_rules(settings, texts, self._locale)

    def problem(self, text: str) -> str | None:
        if not self._guard.check(text).allowed:
            return "content guard"
        if any(_ID_LIKE.fullmatch(i) and i in text.lower() for i in self._ids):
            return "raw id"
        if self._plain and (found := not_plain(text)) is not None:
            return f"a number or key ({found})"
        lowered = " ".join(text.lower().split())
        for phrase in self._unnamed_wrong:
            for found in re.finditer(rf"(?<!\w){re.escape(phrase.lower())}(?!\w)", lowered):
                # After a comma 'die/den/das jemand' is a relative clause ('die Tasse, die jemand
                # mir reicht'), correct German - only an article before the person counts.
                if not lowered[: found.start()].rstrip().endswith(","):
                    return f"a person without a name said as '{phrase}'"
        if self._words is not None:
            unknown = unknown_nouns(
                text,
                self._words,
                heads=True,
                only=self._world,
                nouns=self._nouns,
                rules=self._rules,
            )
            if unknown:
                return f"unknown: {', '.join(unknown[:3])}"
        return None


def parse_review(
    raw: str,
    job: GenerationJob,
    guard: TextGuard,
    moods: list[str],
    texts: TextCatalog | None = None,
    settings: dict[str, Any] | None = None,
) -> tuple[dict[str, Any], list[str]]:
    """The checked result and notes on what was left out (for the log)."""
    schema = output_schema(job, moods, texts, settings)
    try:
        data: Any = json.loads(raw)
    except json.JSONDecodeError as error:
        raise InvalidOutputError(f"not JSON: {error.msg}") from error
    if isinstance(data, dict) and isinstance(cast(dict[str, Any], data).get("kept"), list):
        values_in = cast(dict[str, Any], data)
        values_in["kept"] = list(dict.fromkeys(cast(list[Any], values_in["kept"])))
    errors = sorted(Draft202012Validator(schema).iter_errors(data), key=lambda e: list(e.path))
    if errors:
        first = errors[0]
        where = "/".join(str(p) for p in first.path) or "(root)"
        raise InvalidOutputError(f"{where}: {first.message}")
    values = cast(dict[str, Any], data)
    summary = " ".join(str(values["summary"]).split())
    if not summary:
        raise InvalidOutputError("summary is empty")
    payload = review_payload(job)
    formative = sorted({e.tick for e in payload.events if e.formative})
    if _flag(settings, "kept_by_service", False):
        kept = formative
    else:
        kept = sorted(int(t) for t in values["kept"])
        if kept != formative:
            raise InvalidOutputError(f"kept {kept} must name all formative events {formative}")
    if _flag(settings, "plain_texts", False) and (found := not_plain(summary)) is not None:
        raise InvalidOutputError(
            f"the summary names a tick, a number or a key ('{found}') - use names and words only"
        )
    if _flag(settings, "person_names", False) and (
        invented := made_up_name(summary, set(person_names(job).values()) | player_names(job))
    ):
        raise InvalidOutputError(
            f"the summary calls someone '{invented}', a name it never learned - say 'someone'"
        )
    locale = plain_id(job.display_locale)
    shown = Shown(job, guard, texts, settings or {})
    notes: list[str] = []

    def text(value: str, what: str) -> dict[str, str] | None:
        clean = " ".join(value.split())
        problem = shown.problem(clean)
        if problem is not None:
            notes.append(f"{what} left out ({problem}): {clean}")
            return None
        return {"locale": locale, "text": clean}

    dream_raw = cast(dict[str, Any], values["dream"])
    dream_text = text(str(dream_raw["text"]), "dream")
    things = day_things(job, texts, settings)
    dream = (
        {
            "text": dream_text,
            "tone": str(dream_raw["tone"]),
            "about": things.get(str(dream_raw["about"])) if dream_raw["about"] else None,
        }
        if dream_text is not None
        else None
    )
    keys, own = known(job, texts, settings), ideas(job)
    out_ideas: list[dict[str, Any]] = []
    new = 0
    for item in cast(list[dict[str, Any]], values["ideas"]):
        grows = item.get("grows")
        if grows is None:
            if new >= int(payload.max_new_ideas):
                notes.append(
                    f"idea left out (more than {payload.max_new_ideas} new): {item['text']}"
                )
                continue
            new += 1
        roots: list[dict[str, str]] = []
        for key in cast(list[str], item["roots"]):
            if key in keys:
                roots.append(keys[key])
            elif key in own:
                roots.append({"kind": "idea", "id": plain_id(own[key].id)})
        if not roots:
            notes.append(f"idea left out (no root of its own knowledge): {item['text']}")
            continue
        out_ideas.append(
            {
                "id": plain_id(own[grows].id) if isinstance(grows, str) and grows in own else None,
                "text": " ".join(str(item["text"]).split())[:160],
                "roots": roots,
                "thought": text(str(item["thought"]), "idea thought"),
            }
        )
    intentions = [
        {
            "action": str(item["action"]),
            "about": keys.get(str(item["about"])) if item.get("about") else None,
            "thought": text(str(item["thought"]), "intention thought"),
        }
        for item in cast(list[dict[str, Any]], values["intentions"])
    ]
    named: list[dict[str, Any]] = []
    locale = plain_id(job.display_locale)
    for item in cast(list[dict[str, Any]], values.get("calling_names") or []):
        field = str(item["field"])
        name = " ".join(str(item["name"]).split())
        if any(n["field"] == field for n in named):
            notes.append(f"calling name left out (a second one for {field}): {name}")
        elif (problem := calling_name_problem(name, guard)) is not None:
            notes.append(f"calling name left out ({problem}): {name}")
        else:
            named.append({"field": field, "name": {"locale": locale, "text": name}})
    result = {
        "summary": summary,
        "kept": kept,
        "dream": dream,
        "ideas": out_ideas,
        "intentions": intentions,
        "morning_mood": values["morning_mood"],
        **({"calling_names": named} if named else {}),
    }
    return result, notes


def _feedback(settings: dict[str, Any]) -> str | None:
    """The prompt's sentence for a refused answer (A1721), or None (v1: ask again, other seed)."""
    retry: object = settings.get("retry")
    if not isinstance(retry, dict):
        return None
    value: object = cast(dict[str, object], retry).get("feedback")
    return value if isinstance(value, str) else None


def _dream_feedback(settings: dict[str, Any]) -> str | None:
    """v12 (A3139, GWTL #52448 C): the sentence for a dream the checks left out, or None (before
    v12: no second try, the night stays without a dream)."""
    retry: object = settings.get("retry")
    if not isinstance(retry, dict):
        return None
    value: object = cast(dict[str, object], retry).get("dream_feedback")
    return value if isinstance(value, str) else None


def dream_left_out(notes: list[str]) -> str | None:
    """The reason the checks left the dream out ('unknown: Regal'), None if it was shown."""
    for note in notes:
        if note.startswith("dream left out ("):
            return note[len("dream left out (") :].split("): ", 1)[0]
    return None


class OllamaReviews:
    """The nightly look back with the language model (night kind, background priority)."""

    def __init__(
        self,
        *,
        client: OllamaClient,
        queue: ModelQueue,
        template: PromptTemplate,
        settings: ModelCallSettings,
        log: CallLog,
        guard: TextGuard,
        moods: list[str],
        texts: TextCatalog | None = None,
        quiet: frozenset[str] = frozenset(),
    ) -> None:
        self._client, self._queue, self._template = client, queue, template
        self._settings, self._log, self._guard = settings, log, guard
        self._moods, self._texts = moods, texts
        self._quiet = quiet  # A3149: Vocabulary.silent_when_false

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        rendered = self._template.render(
            build_values(job, self._template, self._texts, self._quiet)
        )
        settings = self._template.settings
        answer = await ask_model(
            role=ROLE,
            job=job,
            rendered=rendered,
            schema=output_schema(job, self._moods, self._texts, settings),
            parse=lambda raw: parse_review(
                raw, job, self._guard, self._moods, self._texts, settings
            ),
            client=self._client,
            queue=self._queue,
            settings=self._settings,
            log=self._log,
            feedback=_feedback(settings),
            # A3109: what the checks left out (a dream with an unknown noun, ...)
            # stays readable in the call log.
            detail_of=lambda value: "; ".join(value[1]) or None,
        )
        result, notes = answer.value
        attempts, latency_ms = answer.attempts, answer.latency_ms
        again = _dream_feedback(settings)
        problem = dream_left_out(notes)
        if again is not None and problem is not None:
            # A3139 C: one more answer with the reason; only its dream is taken, and only if it
            # passes the same checks - else the night stays without a dream (nothing in its place).
            retry = await ask_model(
                role=ROLE,
                job=job,
                rendered=replace(
                    rendered,
                    user=rendered.user + "\n\n" + Template(again).safe_substitute(problem=problem),
                ),
                schema=output_schema(job, self._moods, self._texts, settings),
                parse=lambda raw: parse_review(
                    raw, job, self._guard, self._moods, self._texts, settings
                ),
                client=self._client,
                queue=self._queue,
                settings=self._settings,
                log=self._log,
                feedback=_feedback(settings),
                detail_of=lambda value: "; ".join(["dream again", *value[1]]),
            )
            attempts += retry.attempts
            latency_ms += retry.latency_ms
            second, second_notes = retry.value
            if dream_left_out(second_notes) is None and second.get("dream") is not None:
                result = {**result, "dream": second["dream"]}
        return JobOutcome(
            result={"review": result},
            source="ollama",
            model=self._client.model[:128],
            prompt_version=rendered.version,
            latency_ms=latency_ms,
            attempts=attempts,
        )


class MockReviews:
    """Deterministic stand-in: the summary grows by the day's kinds, a calm dream, no idea, no
    intention (ideas and intentions are the model's; the mock never invents them). The dream and
    its tone come from content/ai/mock-jobs.json (A2843, shared cases with the core's
    MockJobPort)."""

    def __init__(self, words: MockWords) -> None:
        self._words = words

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        payload = review_payload(job)
        formative = sorted({e.tick for e in payload.events if e.formative})
        kinds = ", ".join(dict.fromkeys(humanize(plain_id(e.kind)) for e in payload.events))
        summary = (payload.memory.strip() + f" Today: {kinds}.").strip()[
            -int(payload.memory_max_chars) :
        ]
        locale = plain_id(job.display_locale)
        tones = [plain_id(t) for t in payload.tones]
        dream = {
            "text": {"locale": locale, "text": self._words.dream(locale)},
            "tone": tone if (tone := self._words.data.review.tone) in tones else tones[0],
            "about": None,
        }
        result = {
            "summary": summary,
            "kept": formative,
            "dream": dream,
            "ideas": [],
            "intentions": [],
            "morning_mood": None,
        }
        return JobOutcome({"review": result}, "mock", "mock", None, 0, 1)


class ReplayReviews:
    """Answers from the call log: the first valid model answer recorded for the job id."""

    def __init__(
        self,
        log: CallLog,
        guard: TextGuard,
        moods: list[str],
        texts: TextCatalog | None = None,
        settings: dict[str, Any] | None = None,
    ) -> None:
        self._log, self._guard, self._moods = log, guard, moods
        self._texts, self._settings = texts, settings
        self._answers: dict[str, dict[str, object]] | None = None

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        job_id = plain_id(job.request_id)
        if self._answers is None:
            self._answers = recorded_answers(self._log, ROLE)
        row = self._answers.get(job_id)
        if row is None:
            raise fail("model_unavailable", f"no recorded answer for job {job_id}")
        try:
            result, _ = parse_review(
                str(row["raw_output"]), job, self._guard, self._moods, self._texts, self._settings
            )
        except InvalidOutputError as error:
            raise fail("model_unavailable", f"recorded answer does not fit job {job_id}") from error
        attempts = row.get("attempt", 1)
        return JobOutcome(
            result={"review": result},
            source="replay",
            model=str(row.get("model", "replay"))[:128],
            prompt_version=str(row.get("prompt_version", "")) or None,
            latency_ms=0,
            attempts=attempts if isinstance(attempts, int) else 1,
        )
