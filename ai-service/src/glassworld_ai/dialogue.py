# jsonschema ships incomplete type information.
# pyright: reportUnknownMemberType=false, reportUnknownArgumentType=false
# pyright: reportUnknownVariableType=false
"""A talk between two inhabitants (A1735, B2782, D1119 v3): job kind dialogue.

One call writes 2 to max_turns turns, the first speaker first, then taking turns. Content only from
what each one knows, remembers and feels and from their bond; the tone from their traits (words of
the prompt's settings, no example sentence, D1025). A talk changes nothing in the world - knowledge
passes only through teach. Talk v7 (A3140, GWTL #52415): who has just heard a word from the other
may repeat it in the answer line ('Apfel? Was ist das?') - learning by asking (B4a); the world
check lets the word through, no knowledge comes of it. The service checks every turn before it
goes out:
- the order (taking turns, first speaker first) and the schema - else ask again with the reason;
- each text: content guard, the world check of A1613 (no thing of the world it does not know), no
  tick, number or key (A1721), the right language (TL #26281), no made-up name (A1728), the word
  limit, and for a talk with a minor no reserved topic (B9) - the talk ends before the first turn
  that fails; the turns before it stay (R19, B2644).
"""

from __future__ import annotations

import json
import re
from collections.abc import Collection, Iterable
from typing import Any, cast

from jsonschema import Draft202012Validator

from glassworld_ai.calllog import CallLog
from glassworld_ai.decider.thoughts import wrong_language
from glassworld_ai.grounding import (
    WordRules,
    checks_nouns,
    general_words,
    heard_words,
    judged_things,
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
from glassworld_ai.prompts import PromptTemplate
from glassworld_ai.queue import ModelQueue
from glassworld_ai.review import made_up_name, not_plain
from glassworld_ai.safety import TextGuard
from glassworld_ai.texts import TextCatalog
from glassworld_ai.words import (
    ContextError,
    given_names,
    humanize,
    in_reach,
    inhabitant_text,
    named_values,
    names_things,
    plain_id,
    quote,
    worth_saying,
)
from glassworld_contracts import GenerationJob
from glassworld_contracts.models.job_status_schema import Act

ROLE = "dialogue"
# The kinds of turn come from the contract (review GW3 #476), sorted for a neutral list (D1025).
ACTS = sorted(a.value for a in Act)
SPEAKER_KEYS = ["a", "b"]


def dialogue_payload(job: GenerationJob) -> Any:
    payload = getattr(job.payload, "dialogue", None)
    if payload is None:
        raise ContextError("job has no dialogue payload")
    return payload


def _table(settings: dict[str, Any], key: str) -> dict[str, Any]:
    raw: object = settings.get(key)
    return cast(dict[str, Any], raw) if isinstance(raw, dict) else {}


def _level(value: float) -> str:
    return "low" if value < 0.3 else "medium" if value < 0.7 else "high"


def _pressing_below(settings: dict[str, Any]) -> float:
    """v10 (A3308): below which value the talk names a need ([settings.need_line], data); the
    versions before, which stay as released, do not carry it and were made with 0.3."""
    return float(_table(settings, "need_line").get("pressing_below", 0.3))


def _name_of(raw: Any, locale: str) -> str | None:
    if raw is None:
        return None
    text = getattr(raw, locale, None) or getattr(raw, "en", None)
    return text.strip() if isinstance(text, str) and text.strip() else None


def minors(job: GenerationJob, settings: dict[str, Any]) -> bool:
    """B9: one of the two is a minor (life stages of the prompt's settings, data)."""
    young = {str(s) for s in cast(list[Any], settings.get("minor_stages", []))}
    return any(
        plain_id(getattr(s.inhabitant, "life_stage", None) or "") in young
        for s in dialogue_payload(job).speakers
    )


def _you(settings: dict[str, Any], locale: str) -> str | None:
    """v9 (A3215, GWTL #54595): how one says "you" to the other in the talk's language
    ([settings.you_word]); None for versions before (they say "du" in every language)."""
    if "you_word" not in settings:
        return None
    word = cast(dict[str, str], _table(settings, "you_word")).get(locale)
    if word is None:
        raise ContextError(f"no you_word for {locale}")
    return str(word)


def own_name_as_address(text: str, own: str, greetings: Iterable[str]) -> bool:
    """v9 (A3215, GWTL #54595 (3)): the speaker calls the other by its OWN name - after a
    greeting ('Hallo Joro'), at the start before a comma or mark ('Joro, ...'), or at the end
    after a comma (', Joro!'). Saying it about itself ('Ich bin Joro') is no address."""
    name = re.escape(own)
    greet = "|".join(re.escape(g) for g in sorted(greetings, key=len, reverse=True))
    patterns = [rf"^\W*{name}\s*[,!?]", rf",\s*{name}\s*[.!?]*\s*$"]
    if greet:
        patterns.append(rf"(?<!\w)(?:{greet})\W{{1,3}}{name}(?!\w)")
    return any(re.search(p, text.strip(), re.IGNORECASE) for p in patterns)


def _own_name(speaker: Any) -> str | None:
    own = getattr(speaker.inhabitant, "name", None)
    return own.strip() if isinstance(own, str) and own.strip() else None


def speaker_names(job: GenerationJob, index: int) -> set[str]:
    """Review GW1 #476: the names speaker `index` may use - its own and what IT calls the other."""
    speaker = dialogue_payload(job).speakers[index]
    names = {
        n
        for n in (_own_name(speaker), _name_of(speaker.calls_other, plain_id(job.display_locale)))
        if n
    }
    return names


def _speaker_job(job: GenerationJob, index: int) -> dict[str, Any]:
    """The job as speaker `index` sees it: only its own block (its knowledge, memory, thought)."""
    data = job.model_dump(mode="json")
    speakers = data["payload"]["dialogue"]["speakers"]
    data["payload"]["dialogue"]["speakers"] = [speakers[index]]
    return data


def _recent_lines(
    recent: Any, other_id: str, other: str | None, settings: dict[str, Any]
) -> list[str]:
    """v9 (A3215): the newest events, newest first - what happened and whom or what it was
    about: the other speaker by the name this one calls it, someone else as 'someone', a kind
    of thing by its display name (naming_things), a single thing as 'a thing'. Never an id."""
    events = sorted(recent or [], key=lambda e: -int(e.tick))[: int(settings.get("max_recent", 4))]
    lines: list[str] = []
    for event in events:
        about = getattr(event, "about", None)
        said = ""
        if about is not None:
            kind, ident = plain_id(about.kind), plain_id(about.id)
            if kind == "inhabitant":
                said = f" ({other or 'the other'})" if ident == other_id else " (someone)"
            elif kind == "type":
                said = f" ({humanize(ident)})"
            elif kind == "object":
                said = " (a thing)"
        lines.append(f"- recently: {humanize(plain_id(event.kind))}{said}")
    return lines


def _speaker_block(
    speaker: Any,
    key: str,
    other_id: str,
    job: GenerationJob,
    settings: dict[str, Any],
    texts: TextCatalog | None,
    quiet: Collection[str] = (),
) -> str:
    locale = plain_id(job.display_locale)
    who = speaker.inhabitant
    own = getattr(who, "name", None)
    lines = [f"## {key.upper()}: {own if isinstance(own, str) and own else 'has no name yet'}"]
    stage = getattr(who, "life_stage", None)
    if stage is not None:
        lines.append(f"- life phase: {humanize(plain_id(stage))}")
    other = _name_of(speaker.calls_other, locale)
    you = _you(settings, locale)
    if other:
        lines.append(f'- calls the other: "{other}"')
    elif you is not None:
        # v9 (A3215, GWTL #54595 (3)): in the talk's language, and its own name is not the other's.
        lines.append(f'- has no name for the other (its own name is not one): says "{you}"')
    else:
        lines.append("- has no name for the other: says du")
    styles = _table(settings, "trait_styles")
    tone = []
    for trait in who.traits:
        words = _table(styles, plain_id(trait.id))
        word = words.get(_level(float(trait.value)))
        if isinstance(word, str) and word:
            tone.append(word)
    lines.append(f"- way of speaking: {', '.join(tone) or 'plain'}")
    moods = sorted(
        ((plain_id(m.id), float(m.value)) for m in who.mood if float(m.value) > 0.3),
        key=lambda m: -m[1],
    )
    lines.append(f"- feels: {', '.join(humanize(m) for m, _ in moods[:2]) or 'calm'}")
    below = _pressing_below(settings)
    if _table(settings, "need_line").get("in_reach") is True:  # v11 (A3308): the worst first
        reached = sorted(((in_reach(n), plain_id(n.id)) for n in who.needs), key=lambda n: n[0])
        pressing = [humanize(need) for value, need in reached if value < below]
    else:
        pressing = [humanize(plain_id(n.id)) for n in who.needs if float(n.value) < below]
    if pressing:
        lines.append(f"- needs: {', '.join(pressing[:2])}")
    # The bond to the OTHER speaker (review GW3 #476: relationships hold up to 16, sorted by id).
    bond = next((r for r in who.relationships if plain_id(r.other) == other_id), None)
    if bond is not None:
        lines.append(
            f"- towards the other: affection {_level(float(bond.affection))}, "
            f"trust {_level(float(bond.trust))}"
        )
    thought = getattr(speaker, "last_thought", None)
    if thought is not None and getattr(thought, "text", None):
        keep = given_names(job.model_dump(mode="json"))  # A3215: its own text, read anew
        lines.append(f"- just thought: {quote(inhabitant_text(str(thought.text), keep))}")
    # GWTL #54502: the memory is an object (summary + recent events); str() of it gave the model
    # a Python repr with ids and ticks in every talk. Only its summary; none, no line.
    memory = str(getattr(getattr(who, "memory", None), "summary", None) or "").strip()
    if memory:
        memory = inhabitant_text(memory, given_names(job.model_dump(mode="json")))  # A3215
        lines.append(f"- remembers: {quote(memory[:400])}")
    if names_things(settings):
        # v9 (A3215, GWTL #54520): the latest events in words, as the decider says them - the
        # summary is empty until the first night; people by the name used, things by their names.
        lines += _recent_lines(
            getattr(getattr(who, "memory", None), "recent", None), other_id, other, settings
        )
    beliefs: dict[str, list[str]] = {}
    for entry in worth_saying(who.knowledge, quiet):  # A3149
        if plain_id(entry.subject.kind) != "type":
            continue
        ident = plain_id(entry.subject.id)
        name = (texts.thing(locale, ident) if texts is not None else None) or humanize(ident)
        word = "is" if entry.value else "is not"
        beliefs.setdefault(name, []).append(f"{word} {humanize(plain_id(entry.property))}")
    known = [f"  - {n}: {', '.join(v)}" for n, v in list(beliefs.items())[:8]]
    lines.append("- knows:" if known else "- knows: (little yet)")
    lines.extend(known)
    return "\n".join(lines)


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
    """`quiet` (A3149): the properties whose negative belief no speaker's knowledge lists."""
    payload = dialogue_payload(job)
    settings = template.settings
    locale = plain_id(job.display_locale)
    language = cast(dict[str, str], _table(settings, "language_names")).get(locale)
    if language is None:
        raise ContextError(f"no language name for {locale}")
    ids = [plain_id(s.inhabitant.id) for s in payload.speakers]
    blocks = [
        _speaker_block(s, k, ids[1 - n], job, settings, texts, quiet)
        for n, (s, k) in enumerate(zip(payload.speakers, SPEAKER_KEYS, strict=True))
    ]
    minor_rule = str(settings.get("minor_rule", "")) if minors(job, settings) else ""
    you = _you(settings, locale)
    return {
        **({"you": you} if you is not None else {}),  # v9 (A3215): "du" / "you"
        "language": language,
        "max_turns": str(payload.max_turns),
        "max_words": str(payload.max_words),
        "acts": ", ".join(ACTS),
        "expressions": ", ".join(plain_id(e) for e in payload.expressions) or "(none)",
        "minor_rule": minor_rule,
        "speaker_a": blocks[0],
        "speaker_b": blocks[1],
    }


def output_schema(job: GenerationJob) -> dict[str, Any]:
    payload = dialogue_payload(job)
    expressions = [plain_id(e) for e in payload.expressions]
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["turns"],
        "properties": {
            "turns": {
                "type": "array",
                "minItems": 2,
                "maxItems": int(payload.max_turns),
                "items": {
                    "type": "object",
                    "additionalProperties": False,
                    "required": ["speaker", "text", "act", "expression"],
                    "properties": {
                        "speaker": {"type": "string", "enum": SPEAKER_KEYS},
                        "text": {"type": "string", "minLength": 1, "maxLength": 120},
                        "act": {"type": "string", "enum": ACTS},
                        "expression": (
                            {"anyOf": [{"type": "string", "enum": expressions}, {"type": "null"}]}
                            if expressions
                            else {"type": "null"}
                        ),
                    },
                },
            }
        },
    }


def _reserved(text: str, stems: list[str]) -> str | None:
    """B9 (review GW3 #476): the first reserved stem a word of the text starts with ('verliebt' also
    finds 'verliebte', 'baby' also 'Babys'); a stem with a space is a phrase ('in love')."""
    lower = text.lower()
    words = [w.strip(".,;:!?\"'()") for w in lower.split()]
    for stem in stems:
        if " " in stem:
            if stem in lower:
                return stem
        elif any(w.startswith(stem) for w in words):
            return stem
    return None


class Turns:
    """The checks of one turn's text (the player reads it)."""

    def __init__(
        self,
        job: GenerationJob,
        guard: TextGuard,
        texts: TextCatalog | None,
        settings: dict[str, Any],
    ) -> None:
        self._guard, self._settings = guard, settings
        self._locale = plain_id(job.display_locale)
        self._max_words = int(dialogue_payload(job).max_words)
        count = len(dialogue_payload(job).speakers)
        self._names = [speaker_names(job, i) for i in range(count)]
        # Every person's own name: a speaker who did not learn the other's may not say it.
        self._people = {n for n in (_own_name(sp) for sp in dialogue_payload(job).speakers) if n}
        # v9 (A3215, GWTL #54595 (3)): its own name is no way to call the other.
        self._own = [_own_name(sp) for sp in dialogue_payload(job).speakers]
        address = _table(settings, "address") if "address" in settings else {}
        self._greetings: list[str] | None = (
            [
                str(g)
                for g in cast(dict[str, list[Any]], address.get("greetings", {})).get(
                    self._locale, []
                )
            ]
            if address.get("own_name") is False
            else None
        )
        self._minor = minors(job, settings)
        self._minor_stems = [
            str(w).lower()
            for w in cast(list[Any], _table(settings, "minor_words").get(self._locale, []))
        ]
        # A1613 per speaker (review GW1 #476): A may name only what A knows, not what only B knows.
        self._words: list[set[str]] | None = None
        self._world: set[str] | None = set()
        self._rules: WordRules | None = None
        if checks_nouns(settings, self._locale):
            general = general_words(settings, self._locale, texts)
            self._words = [
                request_words(
                    _speaker_job(job, i),
                    texts,
                    self._locale,
                    general,
                    thing_aliases(settings, texts, self._locale),
                    variant_roots(settings),
                    renamed_texts(settings),
                )
                | self._names[i]
                for i in range(count)
            ]
            self._world = judged_things(settings, texts, self._locale)
            self._nouns = noun_list(texts, self._locale)
            self._rules = word_rules(settings, texts, self._locale)
        # Talk v7 (A3140): a word just heard from the other may be repeated in the answer line.
        self.hears = _table(settings, "grounding").get("heard_words") is True

    def problem(self, text: str, speaker: int, heard: frozenset[str] = frozenset()) -> str | None:
        if not self._guard.check(text).allowed:
            return "content guard"
        if (found := not_plain(text)) is not None:
            return f"a number or key ({found})"
        if (foreign := wrong_language(text, self._locale, self._settings)) is not None:
            return f"language ({foreign})"
        if len(text.split()) > self._max_words:
            return "too many words"
        if (invented := made_up_name(text, self._names[speaker])) is not None:
            return f"made-up name ({invented})"
        own = self._own[speaker]
        if own and self._greetings is not None and own_name_as_address(text, own, self._greetings):
            return f"a name it never learned ({own}, its own name)"  # v9 (A3215, #54595)
        words = set(re.findall(r"[^\W\d_]+", text))
        unlearned = sorted(n for n in self._people - self._names[speaker] if n in words)
        if unlearned:
            return f"a name it never learned ({unlearned[0]})"
        if self._minor and (hit := _reserved(text, self._minor_stems)) is not None:
            return f"reserved topic for a minor ({hit})"
        if self._words is not None:
            unknown = unknown_nouns(
                text,
                self._words[speaker] | heard,
                heads=True,
                only=self._world,
                nouns=self._nouns,
                rules=self._rules,
            )
            if unknown:
                return f"unknown: {', '.join(unknown[:3])}"
        return None


def parse_dialogue(
    raw: str,
    job: GenerationJob,
    guard: TextGuard,
    texts: TextCatalog | None = None,
    settings: dict[str, Any] | None = None,
) -> tuple[dict[str, Any], list[str]]:
    """The checked turns and notes on what was left out (for the log)."""
    try:
        data: Any = json.loads(raw)
    except json.JSONDecodeError as error:
        raise InvalidOutputError(f"not JSON: {error.msg}") from error
    errors = sorted(
        Draft202012Validator(output_schema(job)).iter_errors(data), key=lambda e: list(e.path)
    )
    if errors:
        first = errors[0]
        where = "/".join(str(p) for p in first.path) or "(root)"
        raise InvalidOutputError(f"{where}: {first.message}")
    turns = cast(list[dict[str, Any]], cast(dict[str, Any], data)["turns"])
    order = [str(t["speaker"]) for t in turns]
    expected = [SPEAKER_KEYS[i % 2] for i in range(len(turns))]
    if order != expected:
        raise InvalidOutputError(f"the turns must alternate, A first: got {', '.join(order)}")
    ids = [plain_id(s.inhabitant.id) for s in dialogue_payload(job).speakers]
    locale = plain_id(job.display_locale)
    check = Turns(job, guard, texts, settings or {})
    out: list[dict[str, Any]] = []
    notes: list[str] = []
    heard: frozenset[str] = frozenset()
    for n, turn in enumerate(turns, start=1):
        text = " ".join(str(turn["text"]).split())
        problem = check.problem(text, SPEAKER_KEYS.index(str(turn["speaker"])), heard)
        if problem is not None:
            notes.append(f"talk ends before turn {n} ({problem}): {text}")
            break
        # Talk v7: the next speaker has just heard this line (only the line right before).
        heard = frozenset(heard_words(text)) if check.hears else frozenset()
        out.append(
            {
                "speaker": ids[SPEAKER_KEYS.index(str(turn["speaker"]))],
                "text": {"locale": locale, "text": text},
                "act": str(turn["act"]),
                "expression": turn["expression"],
            }
        )
    # D1192 #21 (Marcel 15a, talk v2): a question nobody answers is left out - it happened when the
    # check ended the talk at the answer, or when the model ended on a question.
    if _table(settings or {}, "talk").get("drop_unanswered") is True:
        while out and out[-1]["act"] == "ask":
            dropped = out.pop()
            notes.append(f"unanswered question left out: {dropped['text']['text']}")
    return {"turns": out}, notes


def _feedback(settings: dict[str, Any]) -> str | None:
    value: object = _table(settings, "retry").get("feedback")
    return value if isinstance(value, str) else None


class OllamaDialogues:
    """A talk with the language model (any time, background priority)."""

    def __init__(
        self,
        *,
        client: OllamaClient,
        queue: ModelQueue,
        template: PromptTemplate,
        settings: ModelCallSettings,
        log: CallLog,
        guard: TextGuard,
        texts: TextCatalog | None = None,
        quiet: frozenset[str] = frozenset(),
    ) -> None:
        self._client, self._queue, self._template = client, queue, template
        self._settings, self._log, self._guard, self._texts = settings, log, guard, texts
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
            schema=output_schema(job),
            parse=lambda raw: parse_dialogue(raw, job, self._guard, self._texts, settings),
            client=self._client,
            queue=self._queue,
            settings=self._settings,
            log=self._log,
            feedback=_feedback(settings),
            # A1735 measurement: why a talk ended early belongs in the call log (it was dropped).
            detail_of=lambda value: "; ".join(value[1]) or None,
        )
        result, _ = answer.value
        return JobOutcome(
            result={"dialogue": result},
            source="ollama",
            model=self._client.model[:128],
            prompt_version=rendered.version,
            latency_ms=answer.latency_ms,
            attempts=answer.attempts,
        )


class MockDialogues:
    """Stand-in without a model: no words (B2644 - no fixed sentence); the core shows the talk
    without text, as it does today."""

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        dialogue_payload(job)
        return JobOutcome({"dialogue": {"turns": []}}, "mock", "mock", None, 0, 1)


class ReplayDialogues:
    """Answers from the call log: the first valid model answer recorded for the job id."""

    def __init__(
        self,
        log: CallLog,
        guard: TextGuard,
        texts: TextCatalog | None = None,
        settings: dict[str, Any] | None = None,
    ) -> None:
        self._log, self._guard, self._texts, self._settings = log, guard, texts, settings
        self._answers: dict[str, dict[str, object]] | None = None

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        job_id = plain_id(job.request_id)
        if self._answers is None:
            self._answers = recorded_answers(self._log, ROLE)
        row = self._answers.get(job_id)
        if row is None:
            raise fail("model_unavailable", f"no recorded answer for job {job_id}")
        try:
            result, _ = parse_dialogue(
                str(row["raw_output"]), job, self._guard, self._texts, self._settings
            )
        except InvalidOutputError as error:
            raise fail("model_unavailable", f"recorded answer does not fit job {job_id}") from error
        attempts = row.get("attempt", 1)
        return JobOutcome(
            result={"dialogue": result},
            source="replay",
            model=str(row.get("model", "replay"))[:128],
            prompt_version=str(row.get("prompt_version", "")) or None,
            latency_ms=0,
            attempts=attempts if isinstance(attempts, int) else 1,
        )
