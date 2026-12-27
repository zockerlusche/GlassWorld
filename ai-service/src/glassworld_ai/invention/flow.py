# jsonschema ships incomplete type information.
# pyright: reportUnknownMemberType=false, reportUnknownArgumentType=false
# pyright: reportUnknownVariableType=false, reportUnknownLambdaType=false
"""Invention job (D471 stage 2): the inventor proposes, the rule guard checks (own instruction).

Flow: invent -> guard. "approve"/"downsize" end it; "revise" sends the guard's note back to the
inventor (next round); "reject" ends it. At most `max_rounds` guard rounds (data, B4b: 2); a
revise in the last round becomes a reject. The guard also decides on sound (B2530) and rejects
living beings (B2531) and harmful things (B4b R16). Everything is a PROPOSAL: the core checks
deterministically afterwards and has the last word (ADR-0005).

Output schemas are built per request: materials only from what the inhabitant perceives,
purpose/processes/properties only from the vocabulary, tech level only up to the allowed one.
"""

from __future__ import annotations

import json
import re
from collections.abc import Awaitable, Callable, Collection, Iterable, Mapping
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Protocol, cast

from jsonschema import Draft202012Validator

from glassworld_ai.calllog import CallLog
from glassworld_ai.earlier import earlier_section
from glassworld_ai.jobs import JobOutcome
from glassworld_ai.llm.jobcall import (
    InvalidOutputError,
    ModelCallSettings,
    ask_model,
    fail,
)
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.mock_words import MockWords
from glassworld_ai.prompts import PromptTemplate, RenderedPrompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import (
    RUNTIME_TYPE,
    UNSURE,
    ContextError,
    ThingKeys,
    bands,
    display_name,
    given_names,
    humanize,
    inhabitant_text,
    named_values,
    names_things,
    own_names,
    plain_id,
    source_words,
    unsure,
    vocab_line,
    word,
    worth_saying,
)
from glassworld_contracts import GenerationJob

INVENT_ROLE = "invention"
GUARD_ROLE = "guard"
THOUGHT_MAX = 140

Parse = Callable[[str], Any]


class Asker(Protocol):
    """Asks the model (or a replay) once for a structured answer; returns (value, attempts)."""

    def __call__(
        self, role: str, rendered: RenderedPrompt, schema: dict[str, Any], parse: Parse
    ) -> Awaitable[tuple[Any, int]]: ...


def tech_levels(content_dir: Path) -> list[str]:
    """Tech levels in their order (vocabulary file order, lowest first)."""
    data = json.loads((content_dir / "vocabulary" / "tech_levels.json").read_text("utf-8"))
    return [str(entry["id"]) for entry in data["entries"]]


def level_list(settings: dict[str, Any]) -> bool:
    return settings.get("level_list") is True


def _levels_text(payload: Any, settings: dict[str, Any], vocab: Vocabulary) -> str:
    """The tech level the world allows; with level_list (inventor v17, guard v14, A3320) every level
    up to it in the vocabulary's order - one word alone was taken for the aim (D5036)."""
    top = plain_id(payload.tech_level)
    if not level_list(settings):
        return humanize(top)
    levels = list(vocab.entries.get("tech_level", {}))
    if top not in levels:
        raise ContextError(f"world tech level {top!r} is not a known tech level")
    return "\n".join(f"- {humanize(level)}" for level in levels[: levels.index(top) + 1])


def table(settings: dict[str, Any], key: str) -> dict[str, str]:
    raw: object = settings.get(key)
    if not isinstance(raw, dict):
        raise ContextError(f"prompt setting {key} missing")
    return {str(k): str(v) for k, v in cast(dict[object, object], raw).items()}


def _payload(job: GenerationJob) -> Any:
    payload = job.payload.invention
    if payload is None:
        raise ContextError("job has no invention payload")
    return payload


# --- schemas ---------------------------------------------------------------------------------


def _strings(values: list[str]) -> dict[str, Any]:
    return {"type": "string", "enum": values} if values else {"type": "string", "maxLength": 0}


def invention_schema(
    vocab: Vocabulary, materials: list[str], levels: list[str], max_size: float
) -> dict[str, Any]:
    material = _strings(materials)
    axis = {"type": "number", "minimum": 0.01, "maximum": max_size}
    return {
        "type": "object",
        "additionalProperties": False,
        "required": [
            "name",
            "purpose",
            "category",
            "materials",
            "size_m",
            "steps",
            "introduces",
            "tech_level",
        ],
        "properties": {
            "name": {
                "type": "object",
                "additionalProperties": False,
                "required": ["de", "en"],
                "properties": {
                    "de": {"type": "string", "minLength": 1, "maxLength": 40},
                    "en": {"type": "string", "minLength": 1, "maxLength": 40},
                },
            },
            "purpose": _strings(vocab.purpose_ids("action")),
            "category": {"type": "string", "enum": ["object", "building"]},
            "materials": {
                "type": "array",
                "minItems": 1,
                "maxItems": 6,
                "items": material,
            },
            "size_m": {
                "type": "object",
                "additionalProperties": False,
                "required": ["x", "y", "z"],
                # A3072 (L10150): which axis is the height - the builder lays the thing out on the
                # ground by these axes (builder/plan: y is the height).
                "properties": {
                    "x": {**axis, "description": "width in metres"},
                    "y": {**axis, "description": "HEIGHT in metres (up from the ground)"},
                    "z": {**axis, "description": "depth in metres"},
                },
            },
            "steps": {
                "type": "array",
                "minItems": 2,
                "maxItems": 8,
                "items": {
                    "type": "object",
                    "additionalProperties": False,
                    "required": ["process", "materials"],
                    "properties": {
                        "process": _strings(vocab.ids("process")),
                        "materials": {
                            "type": "array",
                            "minItems": 1,
                            "maxItems": 6,
                            "items": material,
                        },
                    },
                },
            },
            "introduces": {
                "type": "array",
                "maxItems": 6,
                "items": _strings(vocab.ids("property")),
            },
            "tech_level": _strings(levels),
        },
    }


def inventor_schema(invention: dict[str, Any]) -> dict[str, Any]:
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["invention", "thought"],
        "properties": {
            "invention": invention,
            "thought": {
                "anyOf": [
                    {"type": "string", "minLength": 1, "maxLength": THOUGHT_MAX},
                    {"type": "null"},
                ]
            },
        },
    }


# A3252 (GWTL #55187): what a protection-only guard answers - the two codes it judges.
PROTECTION_CODES = ("living_being", "harmful")


def protects_only(settings: dict[str, Any]) -> bool:
    """v13 (A3252): the model answers only whether the idea is a living being or harmful; whether
    the thing works is a question to the world (the core computes it from shape, size and
    material since A3206). The service decides: none -> approve, one -> reject."""
    return settings.get("answer") == "protection"


def protection_schema() -> dict[str, Any]:
    """v13 (A3252): the note first, then the two questions, then the sound - no decision, no
    revise or downsize by the model; the contract and the reason codes stay."""
    sound = guard_schema({"type": "object"}, list(PROTECTION_CODES))["properties"]["sound"]
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["note", *PROTECTION_CODES, "sound"],
        "properties": {
            "note": {"type": "string", "minLength": 1, "maxLength": 280},
            **{code: {"type": "boolean"} for code in PROTECTION_CODES},
            "sound": sound,
        },
    }


def parse_protection(raw: str, schema: dict[str, Any]) -> dict[str, Any]:
    """v13 (A3252): the answer as the flow's verdict - reject with the codes that hold, else
    approve as proposed (with its sound). The two answers stay in `checks` for the log."""
    data = _validated(raw, schema)
    reasons = [code for code in PROTECTION_CODES if data[code] is True]
    return {
        "note": data["note"],
        "decision": "reject" if reasons else "approve",
        "reasons": reasons,
        "invention": None,
        "sound": None if reasons else data["sound"],
        "checks": {code: data[code] for code in PROTECTION_CODES},
    }


def guard_schema(invention: dict[str, Any], reasons: list[str]) -> dict[str, Any]:
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["note", "decision", "reasons", "invention", "sound"],
        "properties": {
            "note": {"type": "string", "minLength": 1, "maxLength": 280},
            "decision": {"type": "string", "enum": ["approve", "downsize", "revise", "reject"]},
            "reasons": {
                "type": "array",
                "maxItems": 6,
                "items": _strings(reasons),
            },
            "invention": {"anyOf": [invention, {"type": "null"}]},
            "sound": {
                "anyOf": [
                    {
                        "type": "object",
                        "additionalProperties": False,
                        "required": ["needed", "description", "kind", "part"],
                        "properties": {
                            "needed": {"type": "boolean"},
                            "description": {"type": "string", "maxLength": 120},
                            "kind": {"type": "string", "enum": ["one_shot", "loop"]},
                            "part": {
                                "anyOf": [
                                    {
                                        "type": "string",
                                        "pattern": "^[a-z][a-z0-9_.-]*$",
                                        "maxLength": 64,
                                    },
                                    {"type": "null"},
                                ]
                            },
                        },
                    },
                    {"type": "null"},
                ]
            },
        },
    }


def _validated(raw: str, schema: dict[str, Any]) -> dict[str, Any]:
    try:
        data: Any = json.loads(raw)
    except json.JSONDecodeError as error:
        raise InvalidOutputError(f"not JSON: {error.msg}") from error
    errors = sorted(Draft202012Validator(schema).iter_errors(data), key=lambda e: list(e.path))
    if errors:
        first = errors[0]
        where = "/".join(str(p) for p in first.path) or "(root)"
        raise InvalidOutputError(f"{where}: {first.message}")
    return cast(dict[str, Any], data)


def _dedupe(values: list[str]) -> list[str]:
    return list(dict.fromkeys(values))


def _check_invention(invention: dict[str, Any]) -> None:
    """Rules a schema cannot say: step materials must be among the invention's materials.

    Repeated entries are removed first: Ollama's structured output does not enforce uniqueItems
    (live run L701), and a repeated id adds nothing (normalisation, nothing invented).
    """
    invention["materials"] = _dedupe(invention["materials"])
    invention["introduces"] = _dedupe(invention["introduces"])
    for step in invention["steps"]:
        step["materials"] = _dedupe(step["materials"])
    used = set(invention["materials"])
    for step in invention["steps"]:
        extra = sorted(set(step["materials"]) - used)
        if extra:
            raise InvalidOutputError(f"step uses materials not in the invention: {extra}")


def parse_inventor(raw: str, schema: dict[str, Any]) -> dict[str, Any]:
    data = _validated(raw, schema)
    _check_invention(data["invention"])
    # The prompt shows materials by id (the answer names them so). The id must not come back in
    # what the player will read: the thought and the new thing's names (review GW1 #256).
    shown = [data.get("thought"), *dict(data["invention"].get("name") or {}).values()]
    if any(isinstance(text, str) and RUNTIME_TYPE.search(text) for text in shown):
        raise InvalidOutputError("a runtime type id in the thought or the name")
    return data


def parse_guard(
    raw: str,
    schema: dict[str, Any],
    settings: dict[str, Any] | None = None,
    listed: Collection[str] = (),
) -> dict[str, Any]:
    """v12 (A3241, GWTL #55189, `approve_keeps_no_reasons`): v9 listed reasons with approve and
    downsize as 'checked', not 'violated' (L11917: 42 of 59). The service then keeps them only in
    the log (dropped_reasons) and says no reason; an approve that marks a reason of `ask_again_on`
    (living_being, harmful) without listing every code is no answer and is asked again - never
    passed silently. Only the answer's form: the idea itself is not judged here."""
    data = _validated(raw, schema)
    data["reasons"] = _dedupe(data["reasons"])  # the contract wants unique codes
    rules = settings or {}
    if rules.get("approve_keeps_no_reasons") is True and data["decision"] in (
        "approve",
        "downsize",
    ):
        marked = list(data["reasons"])
        serious = [r for r in marked if r in rules.get("ask_again_on", [])]
        counted = [r for r in marked if r in rules.get("count_on", [])]
        # 'every code' = the full list the schema allows (maxItems 6 of 7 listed, L11792 'all six')
        room = int(schema["properties"]["reasons"].get("maxItems", len(listed)))
        every = set(listed) <= set(marked) or len(marked) >= min(room, len(listed))
        if serious and not every:
            raise InvalidOutputError(
                f"decision {data['decision']}, but {', '.join(serious)} is marked"
            )
        data["dropped_reasons"], data["reasons"] = marked, []
        # GWTL #55195 (L11965): with count_on such codes are only counted, never asked again
        data["counted_reasons"] = counted if counted and not every else []
    if data["decision"] == "downsize":
        if data["invention"] is None:
            raise InvalidOutputError("downsize needs the changed invention")
        _check_invention(data["invention"])
    if data["decision"] in ("revise", "reject"):
        data["sound"] = None  # sound only for things that are made
    return data


# --- prompt values ---------------------------------------------------------------------------


def _knowledge_text(
    payload: Any,
    settings: dict[str, Any],
    locale: str = "en",
    quiet: Collection[str] = (),
    keys: ThingKeys | None = None,
) -> str:
    """v6 (A1582, R8): what the inhabitant believes about the things it sees - its own beliefs
    with where they come from, never the truth (GW1 #372). Empty without the setting.
    A3215 (GWTL #54982, with keys = thing_words "names"): a kind as the materials name it - its
    display name, with its key when it is one of the materials; an invention by the inhabitant's
    name for it ('made thing' without one); never its id."""
    if not isinstance(settings.get("source_words"), dict):
        return ""
    sources = source_words(settings)
    lines = []
    for entry in worth_saying(getattr(payload.inhabitant, "knowledge", None) or [], quiet):
        if plain_id(entry.subject.kind) != "type":
            continue
        verb = "is" if entry.value else "is not"
        how = sources.get(plain_id(entry.source), plain_id(entry.source))
        # An invention by the inhabitant's name for it, like the materials (#251, review GW1 #374);
        # never its runtime id alone.
        type_id = plain_id(entry.subject.id)
        name = own_names([(type_id, getattr(entry, "label", None))], locale).get(type_id)
        said = (
            _known_word(type_id, name, keys)
            if keys is not None
            else (f'{type_id} (you call it "{name}")' if name else type_id)
        )
        fading = f"{UNSURE}; " if unsure(entry) else ""
        lines.append(f"- {said} {verb} {humanize(plain_id(entry.property))} ({fading}{how})")
    return "\n".join(lines) or "- (nothing yet)"


def _known_word(type_id: str, name: str | None, keys: ThingKeys) -> str:
    """A3215 (GWTL #54982): a kind in the knowledge as the materials show it (_material_word)."""
    key = keys.key(type_id) if type_id in keys.to_id.values() else None
    if name:
        said = f'the thing you call "{name}"'
    else:
        said = humanize(type_id)
        if RUNTIME_TYPE.search(said):
            said = "a made thing"
    return f"{said} ({key})" if key else said


def _material_word(
    type_id: str, names: dict[str, str], keys: ThingKeys, also: Mapping[str, str] | None = None
) -> str:
    """A3215: a material by its key and what it is - its display name, or for an invention the
    inhabitant's own name ('made thing' without one); never its id. `also`: its display names in
    the other languages the answer is written in ('German: Schilf', GWTL #54735)."""
    if type_id in names:
        return f'{keys.key(type_id)} (you call it "{names[type_id]}")'
    said = humanize(type_id)
    if RUNTIME_TYPE.search(said):
        return f"{keys.key(type_id)}: made thing"
    other = (also or {}).get(type_id)
    return f"{keys.key(type_id)}: {said}" + (f" ({other})" if other else "")


def other_names(
    texts: TextCatalog | None, settings: dict[str, Any], type_ids: Iterable[str]
) -> dict[str, str]:
    """A3215 (GWTL #54735, L11792 'Reed-Mantel'): the prompt names a material by its English
    display name, but the answer's name is also written in German - without the German display
    name the model put the English word into it. Every other language of language_names whose
    display name differs, from the texts ('German: Schilf'); nothing for an invention."""
    languages = {k: v for k, v in table(settings, "language_names").items() if k != "en"}
    found: dict[str, str] = {}
    for type_id in type_ids:
        english = (display_name(texts, "en", type_id) or "").casefold()
        said = [
            f"{language}: {name}"
            for locale, language in sorted(languages.items())
            if (name := display_name(texts, locale, type_id)) and name.casefold() != english
        ]
        if said:
            found[type_id] = ", ".join(said)
    return found


def _materials_text(
    payload: Any,
    names: dict[str, str] | None = None,
    keys: ThingKeys | None = None,
    also: Mapping[str, str] | None = None,
) -> str:
    """The materials by their ids (the answer must name them so); from v3 with the name the
    inhabitant has for a material that is itself an invention. A3215 (thing_words = "names"):
    by neutral keys in their mixed order, the answer names the keys."""
    names = names or {}
    materials = list(payload.materials)
    if keys is not None:
        materials.sort(key=lambda m: int(keys.key(plain_id(m.type))[1:]))
    return "\n".join(
        (
            f"- {_material_word(plain_id(m.type), names, keys, also)}"
            if keys is not None
            else f"- {plain_id(m.type)}"
            + (f' (you call it "{names[plain_id(m.type)]}")' if plain_id(m.type) in names else "")
        )
        + (
            f" (you notice: {', '.join(humanize(plain_id(p)) for p in m.observed)})"
            if m.observed
            else ""
        )
        for m in materials
    )


def material_keys(job: GenerationJob, template: PromptTemplate) -> ThingKeys | None:
    """A3215: neutral keys for the materials when the prompt names things (else None)."""
    if not names_things(template.settings):
        return None
    return ThingKeys.of((plain_id(m.type) for m in _payload(job).materials), int(job.seed))


def with_ids(invention: dict[str, Any], keys: ThingKeys | None) -> dict[str, Any]:
    """A3215: the answer named the keys; the core gets the ids back (the contract stays)."""
    if keys is None:
        return invention
    done = dict(invention)
    done["materials"] = keys.ids(invention["materials"])
    done["steps"] = [{**s, "materials": keys.ids(s["materials"])} for s in invention["steps"]]
    return done


def _material_names(job: GenerationJob, template: PromptTemplate) -> dict[str, str]:
    """v3 (#251): the inhabitant's own name of a material that is itself an invention."""
    if template.settings.get("material_names") is not True:
        return {}
    materials: list[Any] = list(_payload(job).materials)
    return own_names(
        ((m.type, getattr(m, "label", None)) for m in materials), plain_id(job.display_locale)
    )


def inventor_values(
    job: GenerationJob,
    template: PromptTemplate,
    vocab: Vocabulary,
    feedback: str,
    texts: TextCatalog | None = None,
) -> dict[str, str]:
    """A3215: with thing_words = "names" kinds of things by their display names, materials by
    neutral keys (material_keys)."""
    return named_values(
        template.settings,
        texts,
        lambda: _inventor_values(
            job, template, vocab, feedback, material_keys(job, template), texts
        ),
    )


def _inventor_values(
    job: GenerationJob,
    template: PromptTemplate,
    vocab: Vocabulary,
    feedback: str,
    keys: ThingKeys | None,
    texts: TextCatalog | None = None,
) -> dict[str, str]:
    payload = _payload(job)
    settings = template.settings
    trigger = plain_id(payload.trigger)
    want = plain_id(payload.want)
    # v4 (B2668): a need is said with what it is about, so the idea can answer it.
    about = vocab.describe("need", want) if settings.get("want_about") is True else None
    idea: Any = getattr(payload, "idea", None)
    # v5 (B2687, R28): a ripe idea of its own - its English text is what it wants to make real.
    own_idea = str(idea.text) if idea is not None and settings.get("idea_words") is True else ""
    own_idea = inhabitant_text(own_idea, given_names(job.model_dump(mode="json")))  # A3215
    why = (
        table(settings, "trigger_words")
        .get(trigger, "$want")
        .replace("$idea", own_idea)
        .replace("$want", humanize(want) + (f" ({about.rstrip('.')})" if about else ""))
    )
    language = table(settings, "language_names").get(plain_id(job.display_locale))
    if language is None:
        raise ContextError(f"no language name for {plain_id(job.display_locale)}")
    inhabitant = payload.inhabitant
    traits = sorted(inhabitant.traits, key=lambda t: plain_id(t.id))
    trait_words = bands(settings, "trait_words") if "trait_words" in settings else [(1.01, "")]
    character = (
        "\n".join(
            f"- {humanize(plain_id(t.id))}: {word(trait_words, t.value)} ({t.value:.2f})"
            for t in traits
        )
        or "- (nothing special)"
    )
    return {
        "why": why,
        "earlier": earlier_section(payload, settings, plain_id(job.display_locale)),  # A3269
        "character": character,
        "materials": _materials_text(
            payload,
            _material_names(job, template),
            keys,
            # A3215 (GWTL #54735): only where materials go by keys and display names (v11 on)
            other_names(texts, settings, (plain_id(m.type) for m in payload.materials))
            if keys is not None
            else None,
        ),
        "knowledge": _knowledge_text(
            payload, settings, plain_id(job.display_locale), vocab.silent_when_false, keys
        ),
        "tech_level": _levels_text(payload, settings, vocab),
        "processes": "\n".join(
            f"- {vocab_line(vocab, 'process', p)}" for p in vocab.ids("process")
        ),
        "properties": ", ".join(vocab.ids("property")),
        "actions": _actions_text(vocab, settings),
        "max_size": f"{payload.limits.max_size_m:g}",
        "thought_language": language,
        "feedback": feedback,
    }


def _actions_text(vocab: Vocabulary, settings: dict[str, Any]) -> str:
    """The actions a thing may be for: bare ids, or (v10, A3101) one line each with what the
    action means - the ids alone let the model pick one that fits neither the thing nor its name
    (D4556)."""
    ids = vocab.purpose_ids("action")
    if settings.get("action_meanings") is not True:
        return ", ".join(ids)
    return "\n".join(f"- {i}: {vocab.describe('action', i) or humanize(i)}" for i in ids)


def safety_categories(content_dir: Path, examples: int = 6) -> str:
    """Youth-protection categories of content/safety/rules.json (same file as the core, B4b R9)."""
    data = json.loads((content_dir / "safety" / "rules.json").read_text("utf-8"))
    lines: list[str] = []
    for category in data["categories"]:
        terms = ", ".join(category.get("terms_en", [])[:examples])
        lines.append(f"- {category['id']}" + (f" (e.g. {terms})" if terms else ""))
    return "\n".join(lines)


def _purpose_text(vocab: Vocabulary, invention: dict[str, Any]) -> str:
    purpose = str(invention.get("purpose") or "")
    meaning = vocab.describe("action", purpose)
    return f"{purpose}: {meaning}" if meaning else purpose


def listed_reasons(vocab: Vocabulary, settings: dict[str, Any]) -> list[str]:
    """v3 (B2668): reasons bound to an occasion are listed only by a prompt that names it."""
    occasions = set(settings.get("reason_occasions", []))
    bound = vocab.occasions.get("guard_reason", {})
    return [r for r in vocab.ids("guard_reason") if r not in bound or bound[r] in occasions]


DECISION_REF = re.compile(r"\s*\((?:A|B|D|F)\d+[^)]*\)")


def inventor_feedback(verdict: dict[str, Any], vocab: Vocabulary, mode: str) -> str:
    """What the inventor hears after a revise. "note" (up to v9): the guard's free note, which
    named solutions ('you must use the fibrous reed (m3) to braid a pouch', L11892). "reasons" (v12,
    A3241, GWTL #55066 d/#55189): only the reason codes with their vocabulary description - no
    material, no process, no counter-proposal; the note stays in the log (rounds[].note)."""
    reasons = [str(r) for r in verdict["reasons"]]
    if mode == "reasons":
        lines = [
            f"- {r}: {DECISION_REF.sub('', vocab.describe('guard_reason', r) or r).strip()}"
            for r in reasons
        ] or ["- (no reason given)"]
        body = "\n".join(lines)
        return f"## The rule guard sent the idea back\n{body}\nChange the idea accordingly.\n"
    joined = ", ".join(reasons) or "none"
    return (
        f"## The rule guard says\n> {verdict['note']}\n(reasons: {joined}). "
        "Change the idea accordingly.\n"
    )


def guard_values(
    job: GenerationJob,
    invention: dict[str, Any],
    round_no: int,
    vocab: Vocabulary,
    safety: str,
    settings: dict[str, Any] | None = None,
    texts: TextCatalog | None = None,
    keys: ThingKeys | None = None,
) -> dict[str, str]:
    """A3215: with keys the invention and the materials are shown by the same neutral keys the
    inventor answered with, kinds of things by their display names."""
    return named_values(
        settings or {},
        texts,
        lambda: _guard_values(job, invention, round_no, vocab, safety, settings, keys),
    )


def _guard_values(
    job: GenerationJob,
    invention: dict[str, Any],
    round_no: int,
    vocab: Vocabulary,
    safety: str,
    settings: dict[str, Any] | None,
    keys: ThingKeys | None,
) -> dict[str, str]:
    payload = _payload(job)
    data = json.dumps(invention, ensure_ascii=False, indent=1)
    reasons = listed_reasons(vocab, settings or {})
    want = plain_id(payload.want)
    about = vocab.describe("need", want)
    idea: Any = getattr(payload, "idea", None)
    wanted = humanize(want) + (f" ({about.rstrip('.')})" if about else "")
    if idea is not None and (settings or {}).get("idea_words") is True:
        # v4 (B2687): a ripe idea is the want; the thing must make that idea real.
        own = inhabitant_text(str(idea.text), given_names(job.model_dump(mode="json")))
        wanted = f"its own idea: {own}"  # A3215: its own text, earlier names read anew
    return {
        "want": wanted,
        "reasons": "\n".join(f"- {r}: {vocab.describe('guard_reason', r)}" for r in reasons),
        "safety": safety,
        "invention": "\n".join("> " + line for line in data.splitlines()),
        # v7 (A3101): the purpose with what it means, so the guard judges it, not only the name.
        "purpose": _purpose_text(vocab, invention),
        "materials": _materials_text(payload, None, keys),
        "tech_level": _levels_text(payload, settings or {}, vocab),
        "max_size": f"{payload.limits.max_size_m:g}",
        "round": str(round_no),
        "max_rounds": str(payload.limits.max_rounds),
    }


# --- the flow --------------------------------------------------------------------------------


@dataclass(frozen=True)
class FlowResult:
    """attempts = number of guard rounds (1..max_rounds); every single model call with its retries
    is in the call log (review GW1 R4)."""

    result: dict[str, object]
    attempts: int
    prompt_version: str


async def run_flow(
    job: GenerationJob,
    inventor: PromptTemplate,
    guard: PromptTemplate,
    vocab: Vocabulary,
    levels: list[str],
    ask: Asker,
    safety: str,
    texts: TextCatalog | None = None,
) -> FlowResult:
    payload = _payload(job)
    # A3215: inventor and guard answer with the same neutral keys; both prompts must name things.
    keys = material_keys(job, inventor)
    if (keys is None) != (material_keys(job, guard) is None):
        raise ContextError("inventor and guard prompts must both name things or neither")
    if level_list(inventor.settings) != level_list(guard.settings) and not protects_only(
        guard.settings
    ):
        raise ContextError("inventor and guard prompts must both list the tech levels or neither")
    world_level = plain_id(payload.tech_level)
    if world_level not in levels:
        # A3241 (GWTL #55070): an unknown world level allowed every level here before, and the
        # guard judged against a level that does not exist (test sets v1-v6: 'hut', 'tool').
        raise ContextError(f"world tech level {world_level!r} is not a known tech level")
    allowed = levels[: levels.index(world_level) + 1]
    materials = keys.keys() if keys is not None else [plain_id(m.type) for m in payload.materials]
    shape = invention_schema(vocab, materials, allowed, float(payload.limits.max_size_m))
    protection = protects_only(guard.settings)  # v13 (A3252)
    i_schema = inventor_schema(shape)
    g_schema = protection_schema() if protection else guard_schema(shape, vocab.ids("guard_reason"))
    listed = listed_reasons(vocab, guard.settings)
    mode = str(guard.settings.get("inventor_feedback", "note"))
    max_rounds = int(payload.limits.max_rounds)
    locale = plain_id(job.display_locale)
    rounds: list[dict[str, object]] = []
    feedback = ""
    thought: str | None = None
    for round_no in range(1, max_rounds + 1):
        rendered = inventor.render(inventor_values(job, inventor, vocab, feedback, texts))
        proposal, _ = await ask(
            INVENT_ROLE, rendered, i_schema, lambda raw: parse_inventor(raw, i_schema)
        )
        invention = proposal["invention"]
        thought = proposal["thought"] or thought
        g_rendered = guard.render(
            guard_values(job, invention, round_no, vocab, safety, guard.settings, texts, keys)
        )
        verdict, _ = await ask(
            GUARD_ROLE,
            g_rendered,
            g_schema,
            (lambda raw: parse_protection(raw, g_schema))
            if protection
            else (lambda raw: parse_guard(raw, g_schema, guard.settings, listed)),
        )
        decision = verdict["decision"]
        if decision == "revise" and round_no == max_rounds:
            decision = "reject"  # no round left (B4b: at most max_rounds)
        rounds.append(
            {
                "round": round_no,
                "decision": decision,
                "reasons": verdict["reasons"],
                "note": verdict["note"],
            }
        )
        if decision in ("approve", "downsize"):
            final = with_ids(verdict["invention"] if decision == "downsize" else invention, keys)
            return FlowResult(
                {
                    "invention": {
                        "decision": decision,
                        "invention": final,
                        "rounds": rounds,
                        "sound": verdict["sound"],
                        "thought": {"locale": locale, "text": thought} if thought else None,
                    }
                },
                len(rounds),
                f"{inventor.version_id}+{guard.version_id}",
            )
        if decision == "reject":
            break
        feedback = inventor_feedback(verdict, vocab, mode)
    return FlowResult(
        {
            "invention": {
                "decision": "reject",
                "invention": None,
                "rounds": rounds,
                "sound": None,
                "thought": None,
            }
        },
        max(1, len(rounds)),
        f"{inventor.version_id}+{guard.version_id}",
    )


# --- handlers --------------------------------------------------------------------------------


class OllamaInventions:
    def __init__(
        self,
        *,
        client: OllamaClient,
        queue: ModelQueue,
        inventor: PromptTemplate,
        guard: PromptTemplate,
        vocab: Vocabulary,
        levels: list[str],
        settings: ModelCallSettings,
        log: CallLog,
        safety: str,
        texts: TextCatalog | None = None,
    ) -> None:
        self._texts = texts  # A3215: display names of kinds of things
        self._client, self._queue, self._log = client, queue, log
        self._inventor, self._guard, self._vocab, self._levels = inventor, guard, vocab, levels
        self._settings = settings
        self._safety = safety

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        async def ask(
            role: str, rendered: RenderedPrompt, schema: dict[str, Any], parse: Parse
        ) -> tuple[Any, int]:
            template = self._guard if role == GUARD_ROLE else self._inventor
            retry = template.settings.get("retry")
            answer = await ask_model(
                role=role,
                job=job,
                rendered=rendered,
                schema=schema,
                parse=parse,
                client=self._client,
                queue=self._queue,
                settings=self._settings,
                log=self._log,
                # v12 (A3241): why the answer is asked again, from the role's prompt settings
                feedback=retry.get("feedback") if isinstance(retry, dict) else None,
            )
            return answer.value, answer.attempts

        import time

        started = time.monotonic()
        flow = await run_flow(
            job,
            self._inventor,
            self._guard,
            self._vocab,
            self._levels,
            ask,
            self._safety,
            self._texts,
        )
        return JobOutcome(
            flow.result,
            "ollama",
            self._client.model[:128],
            flow.prompt_version,
            int((time.monotonic() - started) * 1000),
            flow.attempts,
        )


class ReplayInventions:
    """Replays the recorded inventor/guard answers of a job in their order (from the call log)."""

    def __init__(
        self,
        log: CallLog,
        inventor: PromptTemplate,
        guard: PromptTemplate,
        vocab: Vocabulary,
        levels: list[str],
        safety: str,
        texts: TextCatalog | None = None,
    ) -> None:
        self._safety, self._texts = safety, texts
        self._log, self._inventor, self._guard, self._vocab, self._levels = (
            log,
            inventor,
            guard,
            vocab,
            levels,
        )

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        job_id = plain_id(job.request_id)
        queues: dict[str, list[str]] = {INVENT_ROLE: [], GUARD_ROLE: []}
        model = "replay"
        for row in self._log.read():
            role = row.get("role")
            if row.get("request_id") == job_id and row.get("outcome") == "ok" and role in queues:
                queues[str(role)].append(str(row["raw_output"]))
                model = str(row.get("model", model))
        if not queues[INVENT_ROLE]:
            raise fail("model_unavailable", f"no recorded answer for job {job_id}")

        async def ask(
            role: str, rendered: RenderedPrompt, schema: dict[str, Any], parse: Parse
        ) -> tuple[Any, int]:
            if not queues[role]:
                raise fail("model_unavailable", f"recording of job {job_id} ends early ({role})")
            try:
                return parse(queues[role].pop(0)), 1
            except InvalidOutputError as error:
                raise fail(
                    "model_unavailable", f"recorded answer does not fit job {job_id}"
                ) from error

        flow = await run_flow(
            job,
            self._inventor,
            self._guard,
            self._vocab,
            self._levels,
            ask,
            self._safety,
            self._texts,
        )
        return JobOutcome(
            flow.result,
            "replay",
            model[:128],
            flow.prompt_version,
            0,
            flow.attempts,
        )


def _labels(label: Any) -> dict[str, str] | None:
    """A3097: an invented material's own name per language (de/en), else None."""
    if label is None:
        return None
    return {k: str(v) for k, v in cast(dict[str, object], label.model_dump()).items() if v}


class MockInventions:
    """Deterministic stand-in for CI and core tests: a small object from the first material,
    approved in round 1, no sound. Not a real idea; only for wiring. Steps, size and name come
    from content/ai/mock-jobs.json (A2843, shared cases with the core's MockJobPort)."""

    def __init__(self, vocab: Vocabulary, words: MockWords) -> None:
        self._vocab = vocab
        self._words = words

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        payload = _payload(job)
        first = plain_id(payload.materials[0].type)
        rule = self._words.data.invention
        processes = [p for p in rule.steps if p in self._vocab.ids("process")] or self._vocab.ids(
            "process"
        )[:2]
        size = min(rule.max_size_m, float(payload.limits.max_size_m))
        invention = {
            "name": self._words.names(first, _labels(payload.materials[0].label)),
            "purpose": plain_id(payload.want)
            if plain_id(payload.want) in self._vocab.ids("action")
            else self._vocab.purpose_ids("action")[0],
            "category": "object",
            "materials": [first],
            "size_m": {"x": size, "y": size, "z": size},
            "steps": [{"process": p, "materials": [first]} for p in (processes * 2)[:2]],
            "introduces": [],
            "tech_level": plain_id(payload.tech_level),
        }
        result: dict[str, object] = {
            "invention": {
                "decision": "approve",
                "invention": invention,
                "rounds": [
                    {"round": 1, "decision": "approve", "reasons": [], "note": "Mock: approved."}
                ],
                "sound": None,
                "thought": None,
            }
        }
        return JobOutcome(result, "mock", "mock", None, 0, 1)
