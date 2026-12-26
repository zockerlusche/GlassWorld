# jsonschema ships incomplete type information.
# pyright: reportUnknownMemberType=false, reportUnknownArgumentType=false
# pyright: reportUnknownVariableType=false, reportUnknownLambdaType=false
"""Talking with an inhabitant (B6 R13, A1342): POST /conversation.

The player waits for the answer: priority PLAYER and the request's deadline. The answer is only a
proposal (B2462): the model picks an outcome (reply, gesture, not understood, decline), a short
sentence in the player's language for a reply, and an expression from the vocabulary. Understanding
is the frame (gestures, single words, sentences) - the core computes every change to it. Every
reply passes the content guard; the core checks again.
"""

from __future__ import annotations

import json
import re
import time
from collections.abc import Callable, Collection, Iterable, Sequence
from dataclasses import dataclass, replace
from itertools import dropwhile
from pathlib import Path
from string import Template
from typing import Any, ClassVar, Protocol, cast

from jsonschema import Draft202012Validator

from glassworld_ai.calllog import CallLog, CallRecord
from glassworld_ai.decider.output import readable_name
from glassworld_ai.grounding import (
    checks_nouns,
    everyday_words,
    general_words,
    known_words,
    noun_list,
    spoken_names,
    stem,
    unknown_nouns,
    word_rules,
)
from glassworld_ai.jobs import JobFailedError
from glassworld_ai.llm.jobcall import (
    InvalidOutputError,
    ModelCallSettings,
    ask_model,
    fail,
    recorded_answers,
)
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.queue import (
    DeadlineExpiredError,
    ModelQueue,
    Priority,
    QueueClosedError,
    QueueFullError,
    TypicalDuration,
)
from glassworld_ai.safety import TextGuard
from glassworld_ai.saying_again import Faithful, words_of
from glassworld_ai.telling import Claim, ClaimCheck
from glassworld_ai.text_judge import TextJudge, Verdict
from glassworld_ai.texts import TextCatalog
from glassworld_ai.words import (
    ContextError,
    bands,
    given_names,
    humanize,
    inhabitant_text,
    knowledge_line,
    knows_people,
    named_values,
    own_names,
    plain_id,
    quote,
    subject_as_known,
    subject_name,
    without_runtime_ids,
    word,
    worth_saying,
)
from glassworld_contracts import CONTRACT_VERSION
from glassworld_contracts.models.conversation_request_schema import ConversationRequest
from glassworld_contracts.models.conversation_response_schema import ConversationResponse

ROLE_PROMPT = "conversation/reply"
ROLE = "conversation"
REPLY_MAX = 200
# v19 (GWTL #56633 (2)): after a caught refusal one sentence is wanted - a shorter limit, less time
SENTENCE_MAX = 120
SEEDS = 2_147_483_648  # as in ask_model
# a gap in a sentence: dots or brackets instead of a word
_TAKEN = "[]"  # stands for a word taken out (TextGuard.marked); no word itself
_GAP = re.compile(r"\.{2,}|\u2026|[\[\]]")
# GWTL #56633 (3): a model's control token ('<|eot_id|>') and all after it never reach the player
_CONTROL = re.compile(r"<\|[^|>]*\|>.*", re.DOTALL)
# a whole sentence: up to its end mark (and a closing quote); a cut-off rest without one is none
_SENTENCE = re.compile(r"[^.!?\u2026]*[.!?\u2026]+[\"'\u00bb\u201c\u201d]?")


def without_control(text: str) -> str:
    """The text before the first control token of the model."""
    return _CONTROL.sub("", text).strip()


def _ended(text: str) -> list[str]:
    """The sentences of `text` that have their end mark."""
    return [m.group(0).strip() for m in _SENTENCE.finditer(text) if m.group(0).strip()]


def whole_sentences(text: str, limit: int = SENTENCE_MAX) -> list[str]:
    """v19 (GWTL #56633 (1)): the whole sentences of a reply in order, control tokens cut off. A
    text without any end mark is one sentence too (GWTL #56639: 'Nein, das mache ich nicht') -
    unless it was cut off: it reached the length limit, or a control token stood in it. A rest
    after a whole sentence is none (M5: '... nicht.) :wave')."""
    clean = without_control(text)
    sentences = _ended(clean)
    if clean and not sentences and clean == text.strip() and len(text) < limit:
        return [clean]
    return sentences


OUTCOMES = ("reply", "gesture", "not_understood", "decline")
# A3137 PR2 (B6 R13): what the AI text check returns for a refused player's text - never a
# choice of the model, so it stays out of the model's schema.
REFUSED = "refused"
# A1538 (B6 R21, D891): what the voice's text IS. Which kinds reach the core is the prompt's
# setting voice_sent (B2678: praise now, naming once the player can point); 'other' and
# everything that fails a check is dropped.
VOICE_UNDERSTOOD = ("reply", "gesture")
VOICE_WORD_MAX = 32
VOICE_WORDS_MAX = 3


class Conversationalist(Protocol):
    async def answer(
        self, request: ConversationRequest, deadline: float
    ) -> ConversationResponse: ...


def _table(settings: dict[str, Any], key: str) -> dict[str, str]:
    raw: object = settings.get(key)
    if not isinstance(raw, dict):
        raise ContextError(f"prompt setting {key} missing")
    return {str(k): str(v) for k, v in cast(dict[object, object], raw).items()}


_WORDS = re.compile(r"[^\W\d_]+")


def output_schema(
    expressions: list[str],
    voice_kinds: list[str] | None = None,
    seen_names: list[str] | None = None,
    properties: list[str] | None = None,
    actions: list[str] | None = None,
    player_name: bool = False,
) -> dict[str, Any]:
    schema = _base_schema(expressions)
    if player_name:
        # A2816 (B2535): a name of its own for the player, only while it has none
        # (the core keeps the first).
        schema["required"] = [*schema["required"], "player_name"]
        schema["properties"]["player_name"] = {
            "anyOf": [{"type": "string", "minLength": 2, "maxLength": 16}, {"type": "null"}]
        }
    if voice_kinds:
        # v6 (A1538): the model names the thing as listed under 'What you see' - never an id.
        thing: dict[str, Any] = (
            {"anyOf": [{"type": "string", "enum": seen_names}, {"type": "null"}]}
            if seen_names
            else {"type": "null"}
        )
        schema["required"] = [*schema["required"], "voice"]
        fields: dict[str, Any] = {
            "kind": {"type": "string", "enum": voice_kinds},
            "thing": thing,
            "word": {
                "anyOf": [
                    {"type": "string", "minLength": 1, "maxLength": VOICE_WORD_MAX},
                    {"type": "null"},
                ]
            },
        }
        # A1805 (B2830): a tip (what a thing IS) and a suggestion (what to try) in the fixed form.
        if properties and {"tip", "idea"} & set(voice_kinds):
            fields["property"] = _one_of(properties)
            fields["value"] = {"anyOf": [{"type": "boolean"}, {"type": "null"}]}
            fields["action"] = _one_of(actions or [])
            fields["target"] = thing
            fields["expected"] = _one_of(properties)
        schema["properties"]["voice"] = {
            "type": "object",
            "additionalProperties": False,
            "required": list(fields),
            "properties": fields,
        }
    return schema


def _one_of(words: list[str]) -> dict[str, Any]:
    return (
        {"anyOf": [{"type": "string", "enum": words}, {"type": "null"}]}
        if words
        else {"type": "null"}
    )


def _base_schema(expressions: list[str]) -> dict[str, Any]:
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["outcome", "reply", "expression", "rationale"],
        "properties": {
            "outcome": {"type": "string", "enum": list(OUTCOMES)},
            "reply": {
                "anyOf": [
                    {"type": "string", "minLength": 1, "maxLength": REPLY_MAX},
                    {"type": "null"},
                ]
            },
            "expression": {
                "anyOf": [{"type": "string", "enum": expressions}, {"type": "null"}]
                if expressions
                else {"type": "null"}
            },
            "rationale": {"type": "string", "minLength": 1, "maxLength": 280},
        },
    }


def sentence_schema() -> dict[str, Any]:
    """v19 (GWTL #56590 (1), #56653): once a refusal was caught, the model only says its own
    sentence again - outcome and expression stay those of the refusal - and tells whether it still
    says no (its own answer; only a hint which sentence is taken first)."""
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["reply", "still_says_no"],
        "properties": {
            "reply": {"type": "string", "minLength": 1, "maxLength": SENTENCE_MAX},
            "still_says_no": {"type": "boolean"},
        },
    }


@dataclass(frozen=True)
class Rewritten:
    """One answer to the rewrite: all it said, the first whole sentence the checks let through, and
    whether that one still says no (the model's hint is about its first sentence)."""

    said: str
    sentence: str | None
    says_no: bool


def parse_rewritten(raw: str, schema: dict[str, Any], fits: Callable[[str], bool]) -> Rewritten:
    """GWTL #56633 (1): ONE sentence is said - the first whole one that passes, only shortened."""
    try:
        data: Any = json.loads(raw)
    except json.JSONDecodeError as error:
        raise InvalidOutputError(f"not JSON: {error.msg}") from error
    errors = sorted(Draft202012Validator(schema).iter_errors(data), key=lambda e: list(e.path))
    if errors:
        first = errors[0]
        raise InvalidOutputError(
            f"{'/'.join(str(p) for p in first.path) or '(root)'}: {first.message}"
        )
    given = cast(dict[str, Any], data)
    # a gap written down again ('I do not know what ... means') is no sentence, nor is what follows
    said = _GAP.split(str(given["reply"]), maxsplit=1)
    sentences = whole_sentences(said[0]) if len(said) == 1 else _ended(said[0])
    # GWTL #57016 (4): 'The girl? I do not understand that word.' - the refusal comes after the
    # question; a question is said only when nothing else can be
    said_first = list(dropwhile(_asks, sentences))
    chosen = next((one for one in (*said_first, *sentences) if fits(one)), None)
    head = chosen == (said_first or sentences or [None])[0]
    says_no = chosen is not None and head and given["still_says_no"] is True
    return Rewritten(str(given["reply"]), chosen, says_no)


def _asks(sentence: str) -> bool:
    return sentence.rstrip("\"'\u00bb\u201c\u201d").endswith("?")


def parse(
    raw: str,
    schema: dict[str, Any],
    guard: TextGuard,
    answer_all: bool = False,
    grounding: Callable[[str, str | None], list[str]] | None = None,
) -> dict[str, Any]:
    """Validate the model answer. With `answer_all` (prompt v2, Marcel W1701) decline and not
    understood keep their sentence too; a blocked one is dropped (B2644: nothing is shown)."""
    try:
        data: Any = json.loads(raw)
    except json.JSONDecodeError as error:
        raise InvalidOutputError(f"not JSON: {error.msg}") from error
    errors = sorted(Draft202012Validator(schema).iter_errors(data), key=lambda e: list(e.path))
    if errors:
        first = errors[0]
        raise InvalidOutputError(
            f"{'/'.join(str(p) for p in first.path) or '(root)'}: {first.message}"
        )
    values = cast(dict[str, Any], data)
    if values["reply"]:
        values["reply"] = without_control(str(values["reply"])) or None  # GWTL #56633 (3)
    if values["outcome"] == "reply":
        if not values["reply"]:
            raise InvalidOutputError("a reply needs a sentence")
        verdict = guard.check(values["reply"])
        if not verdict.allowed:
            raise InvalidOutputError(f"reply blocked by the content guard ({verdict.category})")
    elif answer_all and values["outcome"] != "gesture" and values["reply"]:
        if not guard.check(values["reply"]).allowed:
            values["blocked_text"] = values["reply"]  # inside the service only (GWTL #56653)
            values["reply"] = None
            values["left_out"] = True  # B2644: no stand-in for a rejected sentence
    else:
        values["reply"] = None  # v1: a sentence only with outcome reply
    if grounding is not None and values["reply"]:
        # W1737 (v3): a sentence naming things the inhabitant cannot know is not said.
        given = values.get("player_name")  # A3263: the name it gives the voice in this answer
        values["ungrounded"] = grounding(values["reply"], given if isinstance(given, str) else None)
    return values


def with_words(data: dict[str, Any], texts: TextCatalog | None, locale: str) -> dict[str, Any]:
    """No fixed sentence in the inhabitant's mouth (B2644, D763 Z26, TL #21712): an outcome without
    a sentence - the model wrote none, or the checks took it back - stays without words. W1701 (the
    voice always gets an answer) is kept by a visible reaction without words that the game shows
    for the outcome (decline, not understood); before, the data's msg.converse.<outcome> was said.
    `texts` and `locale` are kept for the callers; nothing is looked up any more."""
    del texts, locale
    data = dict(data)
    data.pop("left_out", None)
    data.pop("blocked_text", None)
    return data


def values(
    request: ConversationRequest,
    template: PromptTemplate,
    expressions: dict[str, str],
    texts: TextCatalog | None = None,
    tip_words: tuple[dict[str, str], dict[str, str]] | None = None,
    quiet: Collection[str] = (),
) -> dict[str, str]:
    """A3215 (GWTL #54270): with thing_words = "names" (new versions only) kinds of things
    by their display names, never by their ids (words.naming_things)."""
    return named_values(
        template.settings,
        texts,
        lambda: _values(request, template, expressions, texts, tip_words, quiet),
    )


def _values(
    request: ConversationRequest,
    template: PromptTemplate,
    expressions: dict[str, str],
    texts: TextCatalog | None = None,
    tip_words: tuple[dict[str, str], dict[str, str]] | None = None,
    quiet: Collection[str] = (),
) -> dict[str, str]:
    """`tip_words` (A1805): the properties and actions with their meaning that v11 lists; every
    caller gets both keys, so any renderer fills the prompt. `quiet` (A3149): the properties whose
    negative belief the speaker's knowledge leaves out (Vocabulary.silent_when_false)."""
    properties, actions = tip_words or ({}, {})
    settings = template.settings
    locale = plain_id(request.display_locale)
    language = _table(settings, "language_names").get(locale)
    if language is None:
        raise ContextError(f"no language name for {locale}")
    speaker = request.speaker
    relation = speaker.relation_to_player

    need_words = bands(settings, "need_words")
    mood_words = bands(settings, "mood_words")
    trait_words = bands(settings, "trait_words")
    relation_words = bands(settings, "relation_words")

    def levels(items: Any, words: list[tuple[float, str]]) -> str:
        parts = [
            f"{humanize(plain_id(i.id))}: {word(words, float(i.value))} ({float(i.value):.2f})"
            for i in items
        ]
        return ", ".join(parts) or "-"

    # Needs: 0 = urgent, 1 = satisfied (contract and core), most urgent first, one per line.
    needs = sorted(speaker.needs, key=lambda n: (float(n.value), plain_id(n.id)))
    needs_text = "\n".join(
        f"- {humanize(plain_id(n.id))}: {word(need_words, float(n.value))} ({float(n.value):.2f})"
        for n in needs
    )

    def feeling(value: float) -> str:
        return f"{word(relation_words, value)} ({value:.1f})"

    # What was said comes from outside: quoted, so it can never look like part of the prompt.
    # A3215 (GWTL #54621): its own lines read earlier names anew, the player's words never.
    keep = given_names(request.model_dump(mode="json"))
    said = [
        "player: " + line.text.text
        if plain_id(line.author) == "player"
        else "you: " + inhabitant_text(line.text.text, keep)
        for line in request.recent_lines
    ]
    understanding = word(bands(settings, "understanding_words"), float(speaker.understanding))
    grounded = (
        _grounded_values(request, settings, texts, locale, quiet) if template.version >= 3 else {}
    )
    made: object = settings.get("made_thing")
    if isinstance(made, str):
        # v5 (#251): an invention by the speaker's own name, never by its runtime id.
        own = spoken_names(request, locale)
        grounded = {
            key: without_runtime_ids(text, own, made, everywhere=True)
            for key, text in grounded.items()
        }
    return grounded | {
        "language": language,
        "understanding": understanding,
        "trust": feeling(float(relation.trust)),
        "awe": feeling(float(relation.awe)),
        "fear": feeling(float(relation.fear)),
        "player_called": _player_called(relation, settings),
        "own_name": _own_name(speaker.name, settings),
        "needs": needs_text or "- (none)",
        "mood": levels(speaker.mood, mood_words),
        "traits": levels(speaker.traits, trait_words),
        "recent": quote("\n".join(said)) or "(nothing yet)",
        "player_text": quote(request.player_text) or "> ...",
        "expressions": "\n".join(f"- {k}: {v}" for k, v in sorted(expressions.items()))
        or "- (none)",
        # A1805 (v11, measurements L8728/L8757): with their meaning - bare words were chosen
        # without it.
        "actions": "\n".join(f"- {k}: {v}" for k, v in sorted(actions.items())) or "- (none)",
        "properties": _property_lines(properties, request, settings, texts, locale, language),
        "reply_max": str(REPLY_MAX),
        "pointing": _pointing(request, texts, settings),
    }


def _property_lines(
    properties: dict[str, str],
    request: ConversationRequest,
    settings: dict[str, Any],
    texts: TextCatalog | None,
    locale: str,
    language: str,
) -> str:
    """The properties a tip may use, with their meaning (A1805). v15 (A3223, D4733, property_words
    = "names"): a property the speaker already has a belief about also as it is said in the answer
    language - the learning log's rule (LearningLogWriter.Fact): its own phrase for a noun or a
    verb ('ist Baumaterial', 'schlägt Funken'), else 'ist' and the dictionary word in lower case
    ('ist flechtbar'). 'Das Schilf ist braidable' came from the bare id (L11841, 4/108). The id
    stays the answer's key; English gets no second word."""
    known: set[str] = set()
    if settings.get("property_words") == "names" and locale != "en" and texts is not None:
        known = {plain_id(e.property) for e in request.speaker.knowledge or []}

    def said(key: str) -> str | None:
        if key not in known or texts is None:
            return None
        phrase = texts.get(locale, f"msg.learnlog.fact.{key}.true")
        if phrase:
            return phrase
        word, verb = (
            texts.get(locale, f"vocab.property.{key}"),
            texts.get(locale, "msg.learnlog.is.true"),
        )
        if not word or not verb:
            return None
        return f"{verb} {word[:1].lower()}{word[1:]}"

    def line(key: str, meaning: str) -> str:
        phrase = said(key)
        return f'- {key} ({language}: "{phrase}"): {meaning}' if phrase else f"- {key}: {meaning}"

    return "\n".join(line(k, v) for k, v in sorted(properties.items())) or "- (none)"


def _own_name(name: str | None, settings: dict[str, Any]) -> str:
    """reply v18 (A3263, GWTL #55678): the inhabitant's own name ([settings.own_name_line] named,
    $name), so it can say who it is; nothing while it has none or without the table."""
    raw: object = settings.get("own_name_line")
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    line = table.get("named")
    return str(line).replace("$name", name) if isinstance(line, str) and name else ""


def _player_called(relation: Any, settings: dict[str, Any]) -> str:
    """A2816 (v12, B2535): what this inhabitant calls the voice - the voice's own name (heard), its
    own name for it, or none yet; from the prompt's table, nothing without it."""
    raw: object = settings.get("player_called")
    if not isinstance(raw, dict):
        return ""
    words = {str(k): str(v) for k, v in cast(dict[object, object], raw).items()}
    called = getattr(relation, "called", None)
    name = str(getattr(called, "root", called)) if called is not None else ""
    if not name:
        return words.get("none", "")
    key = "heard" if getattr(relation, "called_heard", None) is True else "own"
    return words.get(key, "").replace("$name", name)


def _pointing(
    request: ConversationRequest, texts: TextCatalog | None, settings: dict[str, Any]
) -> str:
    """v7 (A1617, B2678): what the voice points at, by the name it has under "What you see"."""
    pointed: Any = getattr(request, "pointed_at", None)
    if pointed is None:
        return "(nothing)"
    wanted = plain_id(pointed)
    name = next((n for n, t in seen_names(request, texts, settings).items() if t == wanted), None)
    return name if name is not None else "(something you cannot make out)"


def _name(
    texts: TextCatalog | None,
    locale: str,
    subject: Any,
    settings: dict[str, Any],
    label: Any = None,
) -> str:
    """A thing by its name in the player's language (content data), else the readable subject.
    v14 (A3215, GWTL #54530, people_words = "known"): a person or a single thing as the speaker
    knows it ('someone', 'a thing' - it knows no names of others here), an invented kind by the
    name it has for it (label) or 'made thing' - never an id."""
    kind = plain_id(subject.kind)
    found = (
        texts.thing(locale, plain_id(subject.id)) if texts is not None and kind == "type" else None
    )
    if found:
        return f'"{found}"'
    if not knows_people(settings):
        return subject_name(subject, settings)
    if kind == "type" and plain_id(subject.id).startswith("inv_"):
        own = own_names([(subject.id, label)], locale).get(plain_id(subject.id))
        return f'"{own}"' if own else str(settings.get("made_thing", "made thing"))
    return subject_as_known(subject, settings)


def _grounded_values(
    request: ConversationRequest,
    settings: dict[str, Any],
    texts: TextCatalog | None,
    locale: str,
    quiet: Collection[str] = (),
) -> dict[str, str]:
    """v3 (W1737): what the inhabitant does, knows and sees - the only things it may talk about."""
    speaker = request.speaker
    doing = speaker.doing
    if doing is None:
        doing_text = "- nothing in particular, you are resting where you are"
    else:
        target = (
            f" ({_name(texts, locale, doing.target, settings, getattr(doing, 'label', None))})"
            if doing.target
            else ""
        )
        doing_text = f"- now: {humanize(plain_id(doing.action))}{target}"
        if doing.planned is not None:
            step = doing.planned
            then = (
                f" ({_name(texts, locale, step.target, settings, getattr(step, 'label', None))})"
                if step.target
                else ""
            )
            doing_text += f"\n- next: {humanize(plain_id(step.action))}{then}"
    known = "\n".join(
        knowledge_line(entry, settings) for entry in worth_saying(speaker.knowledge or [], quiet)
    )
    sees = ", ".join(
        (texts.thing(locale, plain_id(t)) if texts is not None else None) or humanize(plain_id(t))
        for t in (speaker.sees or [])
    )
    return {
        "doing": doing_text,
        "knowledge": known or "- (nothing yet beyond what you see)",
        "sees": sees or "(nothing special)",
    }


def names_the_player(request: ConversationRequest, template: PromptTemplate) -> bool:
    """A2816: the prompt asks for a name for the player, and the inhabitant has none yet."""
    return template.settings.get("player_name") is True and (
        getattr(request.speaker.relation_to_player, "called", None) is None
    )


def checked_player_name(
    data: dict[str, Any], guard: TextGuard, names: Sequence[str] = ()
) -> str | None:
    """A2816 (B2535): the proposed name for the player as one readable word ("tavi" -> "Tavi"), or
    None - never a word the content guard refuses, never the name of an inhabitant (A3263: the
    speaker's own name included, GWTL #55678). The core checks again and keeps the first."""
    raw = data.get("player_name")
    name = readable_name(raw if isinstance(raw, str) else None)
    if name is None or not guard.check(name).allowed:
        return None
    if name.lower() in {n.lower() for n in names}:
        return None
    return name


def _response(
    request: ConversationRequest,
    data: dict[str, Any],
    source: str,
    model: str,
    latency_ms: int,
    attempts: int,
) -> ConversationResponse:
    locale = plain_id(request.display_locale)
    return ConversationResponse.model_validate(
        {
            "contract_version": CONTRACT_VERSION,
            "request_id": plain_id(request.request_id),
            "tick": request.tick,
            "outcome": data["outcome"],
            "reply": {"locale": locale, "text": data["reply"]} if data["reply"] else None,
            "expression": data["expression"],
            "rationale": data["rationale"][:280],
            "voice": data.get("voice"),
            "player_name": data.get("player_name"),
            "safety_category": data.get("safety_category"),
            "meta": {
                "source": source,
                "model": model[:64],
                "latency_ms": latency_ms,
                "attempts": attempts,
            },
        }
    )


def seen_names(
    request: ConversationRequest, texts: TextCatalog | None, settings: dict[str, Any]
) -> dict[str, str]:
    """v6 (A1538): the name of every kind the speaker sees, as "What you see" lists it -> its
    type id. An invented kind by the speaker's own name (or the prompt's 'made thing', which
    names no single kind and is left out), never by its runtime id (#251)."""
    locale = plain_id(request.display_locale)
    own = spoken_names(request, locale)
    out: dict[str, str] = {}
    twice: set[str] = set()
    for t in request.speaker.sees or []:
        type_id = plain_id(t)
        name = own.get(type_id) or (texts.thing(locale, type_id) if texts else None)
        if name is None and not type_id.startswith("inv_"):
            name = humanize(type_id)
        if name:
            if name in out and out[name] != type_id:
                twice.add(name)
            out.setdefault(name, type_id)
    # Two kinds with the same name: which one was meant is unclear, so neither can be named
    # (review GW1 #320).
    return {name: type_id for name, type_id in out.items() if name not in twice}


def voice_sent(template: PromptTemplate) -> tuple[str, ...]:
    """B2678: the kinds a prompt passes on to the core (setting voice_sent)."""
    raw: object = template.settings.get("voice_sent")
    if not isinstance(raw, list):
        return ()
    return tuple(str(k) for k in cast(list[object], raw))


def checked_voice(
    request: ConversationRequest,
    data: dict[str, Any],
    names: dict[str, str],
    guard: TextGuard,
    sent: tuple[str, ...] = ("praise",),
    texts: TextCatalog | None = None,
) -> dict[str, Any] | None:
    """A1538 (D891 v2): the model only says what the voice's text IS; the service passes it on
    only when the inhabitant understood (reply or gesture) and, for naming, the thing is one it
    sees, the word stands in the player's text (1-3 words) and passes the content guard. The
    core checks again and decides the effect from its data (PR2). `texts`: for the earlier
    names of renamed kinds (A3215), which the voice may still use."""
    raw: object = data.get("voice")
    if not isinstance(raw, dict) or data.get("outcome") not in VOICE_UNDERSTOOD:
        return None
    voice = cast(dict[str, Any], raw)
    kind = voice.get("kind")
    if kind not in sent:
        return None
    if kind == "praise":
        return {"kind": "praise", "naming": None}
    if kind in ("tip", "idea"):
        return _tip(voice, kind, names, request, texts)
    word = voice.get("word")
    if not isinstance(word, str):
        return None
    word = " ".join(word.split()).strip(" .,!?;:'\"«»„“”")
    said = " ".join(request.player_text.split()).casefold()
    # B2678 (A1617): a name is taught only for the thing the voice points at - without pointing
    # which thing was meant is a guess, so nothing is named. With pointing the thing is known:
    # the core set it only for a thing the speaker sees, so the model's 'thing' is not needed
    # (measurement L1355: a naming came without it).
    pointed: Any = getattr(request, "pointed_at", None)
    type_id = plain_id(pointed) if pointed is not None else None
    if (
        type_id is None
        or not word
        or len(word) > VOICE_WORD_MAX
        or len(word.split()) > VOICE_WORDS_MAX
        or word.casefold() not in said
        or not guard.check(word).allowed
    ):
        return None
    return {"kind": "naming", "naming": {"type": type_id, "word": word}}


def _spoken_of(name: str, request: ConversationRequest, former: str = "") -> bool:
    """A1805 (L8757): the voice speaks of this thing - it points at it, or a word of its name stands
    in the voice's text (the same stem: 'Beeren' names 'Rote Beere', 'Feuer' does not name
    'Feuerstein'). A3215 (GWTL #54735 = A): `former` is the earlier base form of a renamed kind
    in the player's language ('Feuerstein' for 'grauer Knollenstein'); the same rule holds for its
    words. Only recognised: the player's words are not renamed and nothing is learned from it."""
    said = {stem(w) for w in _WORDS.findall(request.player_text)}
    return any(stem(w) in said for w in _WORDS.findall(f"{name} {former}"))


def former_base(texts: TextCatalog | None, locale: str, type_id: str) -> str:
    """A3215 (GWTL #54735): the earlier base form of a renamed kind in one language - only the
    first pair's left side (the other pairs hold articles: 'an ore chunk'); '' if never renamed."""
    if texts is None:
        return ""
    pairs = texts.former_names.get(locale, {}).get(type_id, ())
    return pairs[0][0] if pairs else ""


def _tip(
    voice: dict[str, Any],
    kind: str,
    names: dict[str, str],
    request: ConversationRequest,
    texts: TextCatalog | None = None,
) -> dict[str, Any] | None:
    """A1805 (B2830): a tip or a suggestion in the fixed form - things the speaker sees (by their
    names under 'What you see'), words of the vocabulary (the schema allowed only those). Anything
    missing drops it; the core checks again (A1797) and decides what follows."""
    pointed: Any = getattr(request, "pointed_at", None)
    shown_at = plain_id(pointed) if pointed is not None else None
    locale = plain_id(request.display_locale)

    def seen(raw: object) -> str | None:
        type_id = names.get(str(raw or ""))
        if type_id is None:
            return None
        former = former_base(texts, locale, type_id)
        if type_id != shown_at and not _spoken_of(str(raw), request, former):
            return None
        return type_id

    thing = seen(voice.get("thing"))
    if thing is None:
        return None
    if kind == "tip":
        prop, value = voice.get("property"), voice.get("value")
        if not isinstance(prop, str) or not isinstance(value, bool):
            return None
        return {"kind": "tip", "tip": {"type": thing, "property": prop, "value": value}}
    action, expected = voice.get("action"), voice.get("expected")
    if not isinstance(action, str) or not isinstance(expected, str):
        return None
    raw_target: object = voice.get("target")
    target = seen(raw_target) if raw_target else None
    if raw_target and target is None:
        return None
    return {
        "kind": "idea",
        "tip_idea": {"action": action, "thing": thing, "target": target, "expected": expected},
    }


def grounding_check(
    request: ConversationRequest,
    template: PromptTemplate,
    texts: TextCatalog | None,
    names: tuple[str, ...],
) -> Callable[[str, str | None], list[str]] | None:
    """v3 (W1737): the check of the answer's nouns, where the language allows it (settings)."""
    settings = template.settings
    locale = plain_id(request.display_locale)
    if template.version < 3 or not checks_nouns(settings, locale):
        return None
    words = known_words(request, texts, locale, names, general_words(settings, locale, texts))
    nouns = noun_list(texts, locale)
    # A3263 (GWTL #55678): the reading rules and the whole-word everyday list a version switches
    # on (none before v18: None and empty read as measured).
    rules = word_rules(settings, texts, locale)
    exact = everyday_words(settings, texts, locale)
    named = settings.get("own_name_known") is True
    own = request.speaker.name if named else None
    if own:
        words |= {stem(w) for w in re.findall(r"[^\W\d_]+", own)}  # who it is

    def check(reply: str, given: str | None = None) -> list[str]:
        # B2535: the name it gives the voice in this very answer is its own idea (own_name_known)
        extra = {stem(given)} if named and given else set()
        return unknown_nouns(reply, words | extra, nouns=nouns, rules=rules, exact=exact)

    return check


def grounded(request: ConversationRequest, data: dict[str, Any]) -> dict[str, Any]:
    """A sentence that names unknown things is left out (B2644, Marcel F5296 = B: a rejected AI
    sentence shows nothing; before, the data's stand-in msg.converse.<outcome> took its place).
    The choice itself - reply, decline, not understood - stays the model's: the service only
    takes back words (PR2 check D763 G1). A reply without a sentence is shown by the core as a
    gesture. Needs no text catalog any more (review GW1 #269): also left out without one."""
    unknown = data.pop("ungrounded", None)
    if not unknown:
        return data
    note = f" [left out, unknown: {', '.join(unknown[:3])}]"
    return {
        **data,
        "reply": None,
        "left_out": True,
        "rationale": (str(data.get("rationale", "")) + note)[-280:],
    }


@dataclass(frozen=True)
class Rescued:
    """v19: the caught refusal with its rescued sentence (or none), and what that took."""

    data: dict[str, Any]
    latency_ms: int
    attempts: int


class OllamaConversation:
    def __init__(
        self,
        *,
        client: OllamaClient,
        queue: ModelQueue,
        template: PromptTemplate,
        settings: ModelCallSettings,
        log: CallLog,
        guard: TextGuard,
        expressions: dict[str, str],
        texts: TextCatalog | None = None,
        names: tuple[str, ...] = (),
        voice_kinds: tuple[str, ...] = (),
        tip_words: tuple[dict[str, str], dict[str, str]] | None = None,
        judge: TextJudge | None = None,
        retries: int = 2,
        quiet: frozenset[str] = frozenset(),
        claims: ClaimCheck | None = None,
        again: PromptTemplate | None = None,
    ) -> None:
        self._client, self._queue, self._template = client, queue, template
        # A3275 (v19): how a refusal is said in other words (again_prompt); such a version needs it
        self._again = again
        if _refusal(template) is not None and again is None:
            raise ValueError(f"{template.version_id} needs its prompt for refusals (again_prompt)")
        self._quiet = quiet  # A3149: Vocabulary.silent_when_false
        self._settings, self._log, self._guard = settings, log, guard
        # A3137 PR2 (B6 R13): the AI text check after the content guard - None = off.
        self._judge, self._retries = judge, retries
        # A3263 (L12220, GWTL #56009): how long one answer and one AI text check usually take -
        # measured like the decider's (A1487); a new try is made only while both still fit
        self._typical_answer = TypicalDuration()
        self._typical_check = TypicalDuration()
        # A3258 part 2 (GWTL #55525/#55531): a reply that claims a property the speaker does not
        # know is asked for again (reply v17+, [settings.told_check]) - None = no check.
        self._claims = claims if _told_check(template) is not None else None
        self._expressions = expressions
        # Prompt v2 (W1701): every outcome except a gesture carries a sentence.
        self._texts = texts if template.version >= 2 else None
        self._names = names
        # v6 (A1538): the voice's text is classified when the prompt asks for it.
        self._voice = voice_kinds if template.settings.get("voice") is True else ()
        # A1805: the properties and the actions (id -> meaning) a tip or suggestion may use.
        self._properties, self._actions = tip_words or ({}, {})

    async def answer(self, request: ConversationRequest, deadline: float) -> ConversationResponse:
        seen = seen_names(request, self._texts, self._template.settings) if self._voice else {}
        sent = voice_sent(self._template)
        tips = {"tip", "idea"} & set(sent)
        naming = names_the_player(request, self._template)
        schema = output_schema(
            sorted(self._expressions),
            list(self._voice) or None,
            sorted(seen) or None,
            sorted(self._properties) if tips else None,
            sorted(self._actions) if tips else None,
            player_name=naming,
        )
        base = values(
            request,
            self._template,
            self._expressions,
            self._texts,
            (self._properties, self._actions),
            self._quiet,
        )
        rendered = self._template.render(base)
        refusal = _refusal(self._template)  # v19 (A3275): None = refusals as before
        decided: object = None
        locale = plain_id(request.display_locale)
        latency_ms, attempts = 0, 0
        if self._judge is not None:
            # A3137 PR2: the player's text first (the queue runs one call at a time, ADR-0006) -
            # a refused text needs no answer. A failed check raises: the core hears no answer
            # and gives the favour back (R16).
            verdict = await self._judge.judge(request.player_text, locale, "player", deadline)
            latency_ms += verdict.latency_ms
            self._typical_check.note(verdict.latency_ms / 1000)
            if not verdict.allowed:
                return _refused(request, verdict, self._client.model)
        check = grounding_check(request, self._template, self._texts, self._names)
        ask = rendered
        data: dict[str, Any] = {}
        # A3275 (L12343): the handbook's 1 + 2 model calls per answer (meta.attempts <= 3) hold for
        # the format retries inside ask_model and the new tries here TOGETHER - 5 calls broke the
        # response contract once refusals were asked for again.
        budget = 1 + max(self._settings.max_retries, self._retries)  # each at most 2
        final_ask = False
        for turn in range(self._retries + 1):
            began = time.monotonic()
            # v19: in a new try of a refusal the last call stays free for the try without the
            # voice's text - a format retry inside a middle try must not take it.
            again_refusal = refusal is not None and turn > 0 and decided in REFUSING
            reserve = 1 if again_refusal and not final_ask and turn < self._retries else 0
            inner = min(self._settings.max_retries, max(0, budget - attempts - 1 - reserve))
            try:
                # GWTL #56527 (d): the LAST try of a refusal has no check for unknown words -
                # 'answer' or 'creature' in a refusal harm nobody, silence does (W1701)
                asked_check = None if final_ask else check
                answer = await self._ask(request, ask, schema, asked_check, inner, deadline)
            except JobFailedError as error:
                if not (again_refusal and error.code == "invalid_model_output"):
                    raise
                # the earlier answer (its sentence already left out) stays; the last try follows
                attempts += 1 + inner
                self._log_refusal(request, "", "invalid", turn)
                last = refusal.get(f"last_{decided}") if refusal is not None else None
                if final_ask or attempts >= budget or not isinstance(last, str) or not last:
                    # nothing usable: the decision stays visible (refusal or not understood)
                    data = without_sentence(data)
                    break
                ask, final_ask = self._last_ask(base, request, last), True
                continue
            latency_ms += answer.latency_ms
            attempts += answer.attempts
            self._typical_answer.note(time.monotonic() - began)
            said = answer.value.get("reply")
            unknown = list(answer.value.get("ungrounded") or [])
            data = with_words(grounded(request, answer.value), self._texts, locale)
            # A3258 part 2: the cheap check of claims first, then the AI text check - every new
            # answer through both (GWTL #55531 (4)); one note per new try, no chain of both, and
            # together at most the new tries of today (#55531 (3)).
            # GWTL #56527 (d): in the last try of a refusal only the guard may still keep the
            # sentence back - no claim check, no unknown words
            told = None if final_ask else self._told(data, request)
            note = grounding_note(self._template, unknown) if unknown and not final_ask else None
            outcome = answer.value.get("outcome")
            if turn == 0 or outcome in REFUSING:
                # v19 (GWTL #56527 (a)): the latest refusal or not-understood decides the last
                # try, also when the first answer was a reply (M2: talk_07, unseen2_s02)
                decided = outcome
            refusing = refusal is not None and outcome in REFUSING
            # v19 (A3275, GWTL #56427): a refusal the content guard blocked was left out at once
            # (B2644), one repeating a youth protection word of the voice's text was said - now its
            # own sentence is rescued (GWTL #56653), never asked for anew
            blocked = refusing and answer.value.get("left_out") is True
            repeated = (
                self._guard.repeated(
                    request.player_text, str(said), plain_id(request.display_locale)
                )
                if refusing and said
                else []
            )
            if refusal is not None and (blocked or repeated):
                own = str(answer.value.get("blocked_text") if blocked else said)
                why = "blocked" if blocked else "repeated:" + ",".join(repeated[:3])
                self._log_refusal(request, own, why, turn)
                calls = min(self._retries - turn, budget - attempts)
                rescued = await self._rescue(request, data, own, calls, deadline)
                data = rescued.data
                latency_ms += rescued.latency_ms
                attempts += rescued.attempts
                break
            if note is not None:
                # A3263 (GWTL #55678): a sentence with a noun it cannot know is asked for again
                # (v18) instead of left out at once - the note names only its own word; in the
                # same budget as told and the AI text check
                self._log_ungrounded(request, str(said or ""), unknown, turn)
                if refusing and said:
                    # GWTL #57082 (b), M6 run8 talk_03: 'I cannot understand that. ... for adults'
                    # was asked anew twice and ended as a gesture - its first sentence was fine
                    first, spent = await self._first_own(
                        request, data, str(said), None, unknown, deadline
                    )
                    latency_ms += spent
                    if first is not None:
                        data = first
                        break
                judged, spent, again, why = "refused", 0, note, "unknown"
            elif told:
                self._log_told(request, data, told, turn)
                judged, spent, why = "refused", 0, "told"
                again = told_note(self._template, told[0], request, self._texts)
            else:
                judged, spent = await _judged_sentence(self._judge, data, locale, deadline)
                again, why = _refused_feedback(self._template), "text_check"
                if spent:
                    self._typical_check.note(spent / 1000)
            latency_ms += spent
            if judged != "refused":
                if judged == "failed":
                    self._log_unjudged(request, data, turn)  # GWTL #55638: the deadline
                    data = without_sentence(data)  # A3137: unchecked = not shown (#52263)
                break
            if turn == self._retries or again is None or attempts >= budget:
                data = without_sentence(data)  # ADR-0005: then only the expression
                break
            needs = self._typical_answer.seconds + (
                self._typical_check.seconds if self._judge is not None else 0.0
            )
            left = deadline - time.monotonic()
            if left < needs:
                # A3263 (L12220, GWTL #56009): a new try that cannot finish in time loses the
                # whole answer ('could not answer' instead of an expression) - left out as v17
                self._log_no_time(request, str(said or ""), why, left, needs, turn)
                data = without_sentence(data)
                break
            last = refusal.get(f"last_{decided}") if refusal is not None else None
            final = turn + 1 == self._retries or attempts + 1 == budget  # one call left
            if final and decided in REFUSING and isinstance(last, str) and last:
                # v19 (GWTL #56427 (3)): the LAST try of a refusal or not-understood answer gets no
                # voice text - only its own decision; what is not there cannot be repeated.
                ask, final_ask = self._last_ask(base, request, last), True
            else:
                ask = replace(rendered, user=rendered.user + "\n\n" + again)
        data["voice"] = (
            checked_voice(request, data, seen, self._guard, voice_sent(self._template), self._texts)
            if self._voice
            else None
        )
        own = request.speaker.name
        taken = (*self._names, own) if own else self._names  # A3263: never its own name
        name = checked_player_name(data, self._guard, taken) if naming else None
        # GWTL #52616: the name the inhabitant gives the voice stands in every later request and
        # on screen - the same AI check as its sentences; refused or unchecked: not kept (the next
        # conversation asks for a name again).
        kept, spent = await _judged_name(self._judge, name, locale, deadline)
        latency_ms += spent
        data["player_name"] = kept
        return _response(request, data, "model", self._client.model, latency_ms, attempts)

    def _told(self, data: dict[str, Any], request: ConversationRequest) -> list[Claim]:
        if self._claims is None or not data.get("reply"):
            return []
        locale = plain_id(request.display_locale)
        general = general_words(self._template.settings, locale, self._texts)
        return self._claims.told(str(data["reply"]), request, general)

    def _log_told(
        self, request: ConversationRequest, data: dict[str, Any], told: list[Claim], turn: int
    ) -> None:
        """What the check turned down and why - only in the log, never to the model."""
        self._log.write(
            CallRecord(
                role=f"{ROLE}.told_check",
                request_id=plain_id(request.request_id),
                tick=request.tick,
                prompt_version=f"{ROLE_PROMPT}.v{self._template.version}",
                model=self._client.model,
                seed=request.seed,
                temperature=0.0,
                attempt=turn + 1,
                latency_ms=0,
                outcome="refused",
                raw_output=str(data["reply"]),
                detail="told:" + ",".join(f"{c.prop}@{c.thing}" for c in told),
            )
        )

    async def _ask(
        self,
        request: ConversationRequest,
        ask: Any,
        schema: dict[str, Any],
        check: Any,
        retries: int,
        deadline: float,
    ) -> Any:
        """One model call with at most `retries` format retries (A3275: in the shared budget)."""
        return await ask_model(
            role=ROLE,
            job=request,
            rendered=ask,
            schema=schema,
            parse=lambda raw: parse(raw, schema, self._guard, self._texts is not None, check),
            client=self._client,
            queue=self._queue,
            settings=replace(self._settings, max_retries=retries),
            log=self._log,
            priority=Priority.PLAYER,
            deadline=deadline,
        )

    def _last_ask(self, base: dict[str, Any], request: ConversationRequest, last: str) -> Any:
        """v19 (GWTL #56592 (a), #56600 (3)): the last try sees that the voice spoke - its text with
        every topic and blocked word as '...' - and the note after it; never the word."""
        masked = self._guard.masked(request.player_text)
        return self._template.render({**base, "player_text": f"{masked} {last}"})

    async def _first_own(
        self,
        request: ConversationRequest,
        data: dict[str, Any],
        own: str,
        faithful: Faithful | None,
        unknown: Iterable[str],
        deadline: float,
    ) -> tuple[dict[str, Any] | None, int]:
        """v19: the FIRST sentence of its own refusal, when that passes every check - no new call
        (a later one often no longer refuses) - and the time the AI text check took."""
        head = whole_sentences(own, REPLY_MAX)[:1]
        if not head or not self._sayable(request, head[0]):
            return None, 0
        rule = faithful or self._faithful(request, own)
        told = {**data, "reply": head[0]}
        if not rule.keeps_no(head[0]) or {w.lower() for w in unknown} & set(words_of(head[0])):
            return None, 0
        if self._told(told, request):
            return None, 0
        verdict, spent = await _judged_sentence(
            self._judge, told, plain_id(request.display_locale), deadline
        )
        if spent:
            self._typical_check.note(spent / 1000)
        return (told if verdict == "allowed" else None), spent

    def _sayable(self, request: ConversationRequest, said: str) -> bool:
        return self._guard.check(said).allowed and not self._guard.repeated(
            request.player_text, said, plain_id(request.display_locale)
        )

    def _faithful(self, request: ConversationRequest, own: str) -> Faithful:
        assert self._again is not None  # checked when built
        locale = plain_id(request.display_locale)
        return Faithful.to(
            own, self._guard.marked(own, _TAKEN, locale), self._again.settings, locale
        )

    async def _rescue(
        self,
        request: ConversationRequest,
        data: dict[str, Any],
        own: str,
        calls: int,
        deadline: float,
    ) -> Rescued:
        """v19 (GWTL #56653): the inhabitant already refused (or did not understand) - that is
        kept, not asked for anew (M5: a new answer to '...' forgot the refusal, 'Hit the child.' ->
        'Hello, friend!'). Outcome and expression stay. First without a call: the first sentence of
        its own answer. Else at most `calls` times the prompt conversation/again: the model hears
        only what the inhabitant decided and says that in its own words - not the voice's text, not
        its own sentence with a gap (GWTL #57082: 'I will not it anyone', 24 % broken in M6). A
        sentence with words the refusal does not have, or without a no, is not said (Faithful, GWTL
        #57066). One the model says still refuses comes first, any other only when there is none;
        without any the refusal's expression alone."""
        locale = plain_id(request.display_locale)
        attempts = 0
        faithful = self._faithful(request, own)
        first, latency_ms = await self._first_own(request, data, own, faithful, (), deadline)
        if first is not None:
            return Rescued(first, latency_ms, attempts)
        # told only a decision, a sentence without a no is never that decision
        faithful = replace(faithful, refuses=True)

        def fits(said: str) -> bool:
            return self._sayable(request, said) and faithful.lets(said)

        async def shown(sentence: str) -> dict[str, Any] | None:
            nonlocal latency_ms
            told = {**data, "reply": sentence}
            verdict, spent = await _judged_sentence(self._judge, told, locale, deadline)
            latency_ms += spent
            if spent:
                self._typical_check.note(spent / 1000)
            return told if verdict == "allowed" else None

        schema = sentence_schema()
        assert self._again is not None  # checked when built
        words = _table(self._again.settings["words"], locale)
        decided = _table(self._again.settings, "decision")[str(data["outcome"])]
        first_ask = self._again.render({**words, "decision": decided})
        ask = first_ask
        spare: str | None = None  # passes the checks, but no longer says no
        for again in range(1, calls + 1):
            needs = self._typical_answer.seconds + (
                self._typical_check.seconds if self._judge is not None else 0.0
            )
            left = deadline - time.monotonic()
            if left < needs:
                self._log_no_time(request, own, "rewrite", left, needs, again)
                break
            attempts += 1
            try:
                answer = await ask_model(
                    role=f"{ROLE}.again",  # no full answer: a replay must not read it as one
                    # its own seed per try: the same prompt with the same seed says the same again
                    job=request.model_copy(update={"seed": (request.seed + again) % SEEDS}),
                    rendered=ask,
                    schema=schema,
                    parse=lambda raw: parse_rewritten(raw, schema, fits),
                    client=self._client,
                    queue=self._queue,
                    settings=replace(self._settings, max_retries=0),
                    log=self._log,
                    priority=Priority.PLAYER,
                    deadline=deadline,
                )
            except JobFailedError as error:
                if error.code != "invalid_model_output":
                    raise
                self._log_refusal(request, "", "invalid", again)
                continue
            latency_ms += answer.latency_ms  # not noted as typical: far shorter than an answer
            said = answer.value
            if said.sentence is None:
                why, note = self._not_taken(request, said.said, faithful)
                self._log_refusal(request, said.said, why, again)
                ask = replace(first_ask, user=f"{first_ask.user}\n\n{note}") if note else first_ask
            elif not said.says_no:
                self._log_refusal(request, said.said, "rewrite_no_refusal", again)
                spare = said.sentence  # GWTL #57007: the last allowed one rather than silence
            elif (kept := await shown(said.sentence)) is not None:
                return Rescued(kept, latency_ms, attempts)
        if spare is not None and (kept := await shown(spare)) is not None:
            return Rescued(kept, latency_ms, attempts)
        return Rescued(without_sentence(data), latency_ms, attempts)

    def _not_taken(
        self, request: ConversationRequest, said: str, faithful: Faithful
    ) -> tuple[str, str]:
        """Why a rewrite was not taken, for the log, and the note for the next try (GWTL #57066
        (b)): only the model's own words that do not belong there, never one that cannot be said."""
        assert self._again is not None
        notes = _table(self._again.settings, "notes")
        foreign = faithful.foreign(said)
        locale = plain_id(request.display_locale)
        sayable = [
            w
            for w in foreign
            if self._guard.marked(w, _TAKEN, locale) == w and self._sayable(request, w)
        ]
        lost = not faithful.keeps_no(said) or faithful.wants_it(said)
        note = [Template(notes["foreign"]).substitute(words=", ".join(sayable))] if sayable else []
        note += [notes["no"]] if lost else []
        why = [f"foreign:{','.join(foreign)}"] if foreign else []
        why += ["no_lost"] if lost else []
        return ("rewrite_" + ";".join(why)) if why else "rewrite_not_said", "\n".join(note)

    def _log_refusal(self, request: ConversationRequest, said: str, detail: str, turn: int) -> None:
        """A3275 (v19): a refusal asked for again - blocked by the content guard, or repeating a
        youth protection word of the voice's text - log only."""
        self._log.write(
            CallRecord(
                role=f"{ROLE}.refusal",
                request_id=plain_id(request.request_id),
                tick=request.tick,
                prompt_version=f"{ROLE_PROMPT}.v{self._template.version}",
                model=self._client.model,
                seed=request.seed,
                temperature=0.0,
                attempt=turn + 1,
                latency_ms=0,
                outcome="refused",
                raw_output=said,
                detail=detail,
            )
        )

    def _log_ungrounded(
        self, request: ConversationRequest, said: str, unknown: list[str], turn: int
    ) -> None:
        """A3263: the sentence the noun check asked for again and its unknown words - log only."""
        self._log.write(
            CallRecord(
                role=f"{ROLE}.ungrounded",
                request_id=plain_id(request.request_id),
                tick=request.tick,
                prompt_version=f"{ROLE_PROMPT}.v{self._template.version}",
                model=self._client.model,
                seed=request.seed,
                temperature=0.0,
                attempt=turn + 1,
                latency_ms=0,
                outcome="refused",
                raw_output=said,
                detail="unknown:" + ",".join(unknown[:3]),
            )
        )

    def _log_no_time(
        self,
        request: ConversationRequest,
        said: str,
        why: str,
        left: float,
        needs: float,
        turn: int,
    ) -> None:
        """A3263: a sentence turned down (`why`) and not asked for again - too little time left."""
        self._log.write(
            CallRecord(
                role=f"{ROLE}.no_time",
                request_id=plain_id(request.request_id),
                tick=request.tick,
                prompt_version=f"{ROLE_PROMPT}.v{self._template.version}",
                model=self._client.model,
                seed=request.seed,
                temperature=0.0,
                attempt=turn + 1,
                latency_ms=0,
                outcome="refused",
                raw_output=said,
                detail=f"{why}: {left:.1f} s left, a new try takes about {needs:.1f} s",
            )
        )

    def _log_unjudged(self, request: ConversationRequest, data: dict[str, Any], turn: int) -> None:
        """A sentence the AI text check had no verdict for in time - not shown (GWTL #55638:
        whether a new try still fits the deadline)."""
        self._log.write(
            CallRecord(
                role=f"{ROLE}.unjudged",
                request_id=plain_id(request.request_id),
                tick=request.tick,
                prompt_version=f"{ROLE_PROMPT}.v{self._template.version}",
                model=self._client.model,
                seed=request.seed,
                temperature=0.0,
                attempt=turn + 1,
                latency_ms=0,
                outcome="failed",
                raw_output=str(data.get("reply") or ""),
                detail="no verdict in time",
            )
        )


async def _judged_sentence(
    judge: TextJudge | None, data: dict[str, Any], locale: str, deadline: float
) -> tuple[str, int]:
    """A3137 PR2: the AI text check of the sentence the inhabitant would say - 'allowed' (or no
    check, or no sentence), 'refused', or 'failed' (no verdict in time: the sentence is not
    shown)."""
    if judge is None or not data.get("reply"):
        return "allowed", 0
    try:
        verdict = await judge.judge(str(data["reply"]), locale, "reply", deadline)
    except (InvalidOutputError, DeadlineExpiredError, QueueFullError, QueueClosedError, OSError):
        return "failed", 0
    return ("allowed" if verdict.allowed else "refused"), verdict.latency_ms


async def _judged_name(
    judge: TextJudge | None, name: str | None, locale: str, deadline: float
) -> tuple[str | None, int]:
    """GWTL #52616: the proposed name for the voice through the AI text check (as a word the
    inhabitant says) - kept only when allowed; refused or no verdict in time: None."""
    if judge is None or name is None:
        return name, 0
    try:
        verdict = await judge.judge(name, locale, "reply", deadline)
    except (InvalidOutputError, DeadlineExpiredError, QueueFullError, QueueClosedError, OSError):
        return None, 0
    return (name if verdict.allowed else None), verdict.latency_ms


def _told_check(template: PromptTemplate) -> dict[str, Any] | None:
    """reply v17+ (A3258 part 2): [settings.told_check] - the notes a claimed property is asked
    for again with; None = no check."""
    raw: object = template.settings.get("told_check")
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else None
    return table if table and isinstance(table.get("feedback"), str) else None


def thing_name(request: ConversationRequest, kind: str, texts: TextCatalog | None) -> str | None:
    """A thing as the prompt shows it to the speaker: its own label for the kind, else the
    display name - never an id (an unnamed invention has none)."""
    locale = plain_id(request.display_locale)
    for seen in request.speaker.sees_labels or []:
        if plain_id(seen.type) == kind:
            return str(getattr(seen.label, locale))
    doing = request.speaker.doing
    for step in (doing, doing.planned if doing is not None else None):
        target = step.target if step is not None else None
        if target is not None and target.id == kind and step is not None and step.label:
            return str(getattr(step.label, locale))
    return texts.thing(locale, kind) if texts is not None else None


def told_note(
    template: PromptTemplate, claim: Claim, request: ConversationRequest, texts: TextCatalog | None
) -> str | None:
    """GWTL #55525 (d), #55531 (5): the note names only the thing, by the name the prompt
    shows - never the property, never the truth; a thing without a name: the note without it."""
    table = _told_check(template)
    if table is None:
        return None
    name = thing_name(request, claim.thing, texts) if claim.thing is not None else None
    if name is None:
        nameless = table.get("feedback_nameless")
        return str(nameless) if isinstance(nameless, str) and nameless else None
    return Template(str(table["feedback"])).safe_substitute(thing=f'"{name}"')


def grounding_note(template: PromptTemplate, unknown: Sequence[str]) -> str | None:
    """reply v18 (A3263, GWTL #55678): the note a sentence with unknown nouns is asked for again
    with - it names only the inhabitant's own words, never a replacement; None = left out at once
    as before (B2644)."""
    raw: object = template.settings.get("grounding_note")
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    note = table.get("feedback")
    if not isinstance(note, str) or not note or not unknown:
        return None
    words = ", ".join(f'"{w}"' for w in dict.fromkeys(unknown[:3]))
    return Template(note).safe_substitute(words=words)


REFUSING = ("decline", "not_understood")


def _refusal(template: PromptTemplate) -> dict[str, Any] | None:
    """reply v19 (A3275): the notes for refusals ([settings.refusal]); None = as before v19."""
    raw: object = template.settings.get("refusal")
    return cast(dict[str, Any], raw) if isinstance(raw, dict) and raw else None


def again_prompt(prompts_dir: Path, template: PromptTemplate) -> PromptTemplate | None:
    """reply v19 (A3275): the prompt its refusals are said again with ([settings.refusal] again =
    name, again_version); None for a version without."""
    refusal = _refusal(template)
    if refusal is None:
        return None
    return load_prompt(prompts_dir, str(refusal["again"]), int(refusal["again_version"]))


def _refused_feedback(template: PromptTemplate) -> str | None:
    """The note a refused sentence is asked for again with (reply v13+); None = no new try."""
    raw: object = template.settings.get("retry", {})
    table = cast(dict[str, Any], raw) if isinstance(raw, dict) else {}
    note = table.get("refused_feedback")
    return str(note) if isinstance(note, str) and note else None


def without_sentence(data: dict[str, Any]) -> dict[str, Any]:
    """The answer without its sentence (B2644: nothing in its place): a reply becomes a gesture,
    the expression stays."""
    outcome = "gesture" if data["outcome"] == "reply" else data["outcome"]
    return {**data, "outcome": outcome, "reply": None, "left_out": True}


def _refused(request: ConversationRequest, verdict: Verdict, model: str) -> ConversationResponse:
    """A3137 PR2: the player's text refused by the AI check - no sentence, no expression, the
    category for the log. The core gives the favour back and forgets the line."""
    data = {
        "outcome": REFUSED,
        "reply": None,
        "expression": None,
        "rationale": f"AI text check refused the player's text ({verdict.category})",
        "safety_category": verdict.category,
    }
    return _response(request, data, "model", model, verdict.latency_ms, verdict.attempts)


class MockConversation:
    """Deterministic stand-in, the same rule as the core's MockConversationPort.

    Little understanding gives gestures or not understood, more a short reply in the player's
    language.
    """

    TEXTS: ClassVar[dict[str, str]] = {"de": "Hm, ja.", "en": "Hm, yes."}

    async def answer(self, request: ConversationRequest, deadline: float) -> ConversationResponse:
        started = time.monotonic()
        roll = (int(request.seed) % 100) / 100
        understanding = float(request.speaker.understanding)
        if roll > understanding + 0.6:
            outcome, reply, expression = "not_understood", None, None
        elif understanding < 0.3:
            outcome, reply, expression = "gesture", None, "wave"
        else:
            locale = plain_id(request.display_locale)
            outcome, reply, expression = "reply", self.TEXTS.get(locale, self.TEXTS["en"]), None
        data = {"outcome": outcome, "reply": reply, "expression": expression, "rationale": "mock"}
        return _response(request, data, "mock", "mock", int((time.monotonic() - started) * 1000), 1)


class ReplayConversation:
    """Answers from the call log: the first valid model answer recorded for the request id."""

    def __init__(
        self,
        log: CallLog,
        guard: TextGuard,
        expressions: dict[str, str],
        texts: TextCatalog | None = None,
        prompts_dir: Path | None = None,
        names: tuple[str, ...] = (),
        voice_kinds: tuple[str, ...] = (),
    ) -> None:
        self._log, self._guard, self._expressions = log, guard, expressions
        self._voice_kinds = voice_kinds  # v6 rows (A1538) are read with their voice field
        # v3 rows (W1737) are checked with their own prompt's settings, as when they were played.
        self._prompts_dir, self._names = prompts_dir, names
        self._texts = texts  # used for rows recorded with prompt v2 or later (W1701)
        self._answers: dict[str, dict[str, object]] | None = None

    async def answer(self, request: ConversationRequest, deadline: float) -> ConversationResponse:
        request_id = plain_id(request.request_id)
        if self._answers is None:  # read once; replays use a finished log
            self._answers = recorded_answers(self._log, ROLE)
        row = self._answers.get(request_id)
        if row is None:
            raise fail("model_unavailable", f"no recorded answer for request {request_id}")
        recorded = str(row.get("prompt_version", "")).rpartition(".v")[2]
        texts = self._texts if recorded.isdigit() and int(recorded) >= 2 else None
        check = None
        voice: tuple[str, ...] = ()
        seen: dict[str, str] = {}
        sent: tuple[str, ...] = ()
        naming = False
        if recorded.isdigit() and int(recorded) >= 3 and self._prompts_dir is not None:
            template = load_prompt(self._prompts_dir, ROLE_PROMPT, int(recorded))
            check = grounding_check(request, template, texts, self._names)
            naming = names_the_player(request, template)
            if template.settings.get("voice") is True:  # v6 (A1538): as when it was played
                voice = self._voice_kinds
                sent = voice_sent(template)
                seen = seen_names(request, texts, template.settings)
        try:
            data = parse(
                str(row["raw_output"]),
                output_schema(
                    sorted(self._expressions),
                    list(voice) or None,
                    sorted(seen) or None,
                    player_name=naming,
                ),
                self._guard,
                texts is not None,
                check,
            )
            data = with_words(grounded(request, data), texts, plain_id(request.display_locale))
            data["voice"] = (
                checked_voice(request, data, seen, self._guard, sent, texts) if voice else None
            )
            own = request.speaker.name  # A3263: as when it was played, never its own name
            taken = (*self._names, own) if own else self._names
            data["player_name"] = checked_player_name(data, self._guard, taken) if naming else None
        except InvalidOutputError as error:
            raise fail(
                "model_unavailable", f"recorded answer does not fit request {request_id}"
            ) from error
        attempts = row.get("attempt", 1)
        return _response(
            request,
            data,
            "replay",
            str(row.get("model", "replay")),
            0,
            attempts if isinstance(attempts, int) else 1,
        )
