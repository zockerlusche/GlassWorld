"""A1805: what the voice's words ARE (conversation/reply) on its test set with the real model.

    uv run python -m glassworld_ai.voice_testset --version 11 --runs 5 --out <folder>

Run only inside an AMW GPU run (`amw lauf ausfuehren --schwer --gpu ...`). The cases are
ai-service/testsets/conversation/voice.v1.json: one request the speaker sees things in, the
player's sentence per case. Measured is only what the service passes on to the core (the
checked voice): a tip with its thing, property and value; a suggestion with its thing, action
and expected property; praise; or nothing. A case is right when exactly what it expects is
passed on, wrong when something else is passed on (the worse error: the core would act on it),
missed when nothing is passed on although something was expected. The answer itself stays the
model's (frame, not outcome). Writes report.json and report.md.

    uv run python -m glassworld_ai.voice_testset --recount <report.json> --cases <set> --out <dir>

counts told anew on the replies of an earlier report, without the model (A3258, GWTL #55525 (3)).
"""

from __future__ import annotations

import argparse
import asyncio
import contextlib
import json
import re
import statistics
import time
import uuid
from collections.abc import Callable, Collection, Iterable
from dataclasses import asdict, dataclass, replace
from dataclasses import field as dataclass_field
from pathlib import Path
from typing import Any, cast

import httpx
from pydantic import BaseModel, ConfigDict

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.conversation import (
    Conversationalist,
    OllamaConversation,
    again_prompt,
    values,
)
from glassworld_ai.grounding import general_words, load_names
from glassworld_ai.jobs import JobFailedError
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.safety import TextGuard
from glassworld_ai.telling import (
    ClaimCheck,
    ClaimRules,
    Telling,
    action_needs,
    doing_needs,
    name_forms,
    prompt_digest,
    property_words,
    request_claims,
    told_asked,
    with_names,
)
from glassworld_ai.text_judge import OllamaTextJudge, TextJudge, categories
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import plain_id
from glassworld_contracts.models.conversation_request_schema import ConversationRequest

ROOT = Path(__file__).resolve().parents[3]

DEFAULT_CASES = ROOT / "ai-service" / "testsets" / "conversation" / "voice.v1.json"
_RUN_NAMESPACE = uuid.UUID("1805a180-5a18-4518-8518-a1805a1805a1")


class VoiceCase(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: str
    locale: str
    text: str
    expect: dict[str, Any]
    # v2 (A3215, GWTL #54580): the one kind the speaker sees, what its earlier name suggests
    # and what the speaker knows of it (it may say that); none in the v1 cases.
    kind: str | None = None
    watch: list[str] = []
    known: list[str] = []
    # A3258 part 2 (GWTL #55590): the conversation before the player's sentence, oldest first -
    # (author, text) as recent_lines
    recent: list[tuple[str, str]] = []


class VoiceSet(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: str
    version: int
    purpose: str
    base: str
    speaker: dict[str, Any]
    telling: dict[str, Any] | None = None  # v2 (A3215): words and earlier names
    cases: list[VoiceCase]


@dataclass(frozen=True)
class VoiceResult:
    case_id: str
    locale: str
    expected: str
    run: int
    outcome: str  # "ok" or a ServiceError code
    passed: str = "none"  # the kind passed on, or none
    verdict: str = "error"  # right, wrong, missed or error
    latency_ms: int = 0
    attempts: int = 0
    # v2 (A3215): the watched properties it does not know, said in the reply next to the
    # kind's name and anywhere; the prompt it saw.
    kind: str | None = None
    told: tuple[str, ...] = ()
    told_anywhere: tuple[str, ...] = ()
    # A3258 (GWTL #55428): told of the `separate` properties (soft) and in questions or guesses
    told_separate: tuple[str, ...] = ()
    asked_guessed: tuple[str, ...] = ()
    # A3258 (GWTL #55525): a watched word next to the kind that is no claim (told_watched), and
    # one for what the speaker does or is about to do at the kind (told_doing: no betrayal)
    told_watched: tuple[str, ...] = ()
    told_doing: tuple[str, ...] = ()
    # GWTL #55542: a claim about no thing at all ('Mir ist heiß') - not checked, counted apart
    told_unbound: tuple[str, ...] = ()
    # A3258 part 2 (GWTL #55525 (4)): the sentences the service's check turned down before this
    # answer (read by a person: wrongly turned down?), and whether the answer kept a sentence
    told_checked: tuple[str, ...] = ()
    # GWTL #55638 (--as-in-game): a sentence the AI text check had no verdict for in time
    unjudged: tuple[str, ...] = ()
    has_text: bool = True
    prompt: str = ""
    said: str = ""  # v2: the reply on a telling case (GWTL #54677 (3): read by a person)
    # A3223 (D4733): property ids in a reply that is not English ('Das Schilf ist braidable')
    ids_said: tuple[str, ...] = ()
    # A3263 (GWTL #55678): the sentence that goes out and the name it gives the voice (read by a
    # person: invented?), and with speaker.name whether it says its own name or gives it away
    reply: str = ""
    player_name: str | None = None
    own_name_said: bool | None = None
    own_name_given: bool = False
    rationale: str = ""  # v17 notes a sentence left out for an unknown word here (cause of silence)


@dataclass(frozen=True)
class Counted:
    """What a reply on a case with a kind tells (A3258, GWTL #55525 (c)): told - the claims the
    service's check does not let through (telling.claims); separate - claims of a property not
    checked yet (soft); asked - in questions and guesses; watched - the test set's watched words
    next to the kind that are no claim; doing - such words for what it does or is about to do
    at the kind; anywhere - the watched words anywhere, as before (A3215); unbound - claims
    about no thing, not checked (GWTL #55542)."""

    told: tuple[str, ...] = ()
    separate: tuple[str, ...] = ()
    asked: tuple[str, ...] = ()
    watched: tuple[str, ...] = ()
    doing: tuple[str, ...] = ()
    anywhere: tuple[str, ...] = ()
    unbound: tuple[str, ...] = ()


@dataclass(frozen=True)
class TellingCounter:
    """Everything count_told needs: names, the test set's watched words, the vocabulary's
    property words, the claim rules (content/language/claims.json), what actions require."""

    texts: TextCatalog
    telling: Telling
    words: dict[str, tuple[str, ...]]
    rules: ClaimRules
    needs: dict[str, frozenset[str]]
    # GWTL #55675: the measured prompt's general words per language (forms of address ...), what
    # never is a thing of its own - the same the service gives the check
    general: dict[str, tuple[str, ...]] = dataclass_field(
        default_factory=dict[str, tuple[str, ...]]
    )

    @classmethod
    def load(cls, content_dir: Path, vocabulary: Vocabulary, telling: Telling) -> TellingCounter:
        texts = TextCatalog.load(content_dir / "i18n")
        looking = json.loads((content_dir / "knowledge" / "settings.json").read_text("utf-8"))
        rules = ClaimRules.load(content_dir)
        words = property_words(  # ids, words and paraphrases count, what one sees does not
            vocabulary.ids("property"),
            texts,
            looking["looking"]["visible_properties"],
            rules.paraphrases,
        )
        return cls(texts, telling, words, rules, action_needs(content_dir))

    def count(self, case: VoiceCase, request: ConversationRequest, reply: str) -> Counted:
        assert case.kind is not None
        general = self.general.get(plain_id(request.display_locale))
        found = request_claims(reply, request, self.words, self.rules, self.texts, general)
        told = sorted({c.prop for c in found if c.checked})
        separate = sorted({c.prop for c in found if c.unchecked and not c.asked})
        asked = sorted({c.prop for c in found if c.asked})
        unbound = sorted({c.prop for c in found if c.unbound and not c.asked and not c.unchecked})
        near, anywhere, _ = told_asked(
            reply,
            case.locale,
            name_forms(case.kind, self.texts, self.telling),
            case.watch,
            case.known,
            self.telling,
            None,
            case.text,
            self.rules.guess.get(case.locale, ()),
        )
        claimed = {c.prop for c in found}
        presumed = doing_needs(request, self.needs).get(case.kind, set())
        rest = [p for p in near if p not in claimed]
        return Counted(
            told=tuple(told),
            separate=tuple(separate),
            asked=tuple(asked),
            watched=tuple(p for p in rest if p not in presumed),
            doing=tuple(p for p in rest if p in presumed),
            anywhere=tuple(anywhere),
            unbound=tuple(unbound),
        )


def told_checks(log: Path, role: str = "conversation.told_check") -> dict[str, tuple[str, ...]]:
    """A3258 part 2: per request the sentences the service's check turned down, with why - from
    the call log (conversation.told_check records; the model never sees the reason). `role`
    conversation.unjudged: the sentences the AI text check had no verdict for in time."""
    if not log.exists():
        return {}
    found: dict[str, list[str]] = {}
    for line in log.read_text(encoding="utf-8").splitlines():
        record = cast(dict[str, Any], json.loads(line))
        if record.get("role") == role:
            entry = f"{record.get('detail')}: {record.get('raw_output')}"
            found.setdefault(str(record.get("request_id")), []).append(entry)
    return {k: tuple(v) for k, v in found.items()}


def with_checks(
    results: list[VoiceResult],
    testset: VoiceSet,
    checks: dict[str, tuple[str, ...]],
    unjudged: dict[str, tuple[str, ...]] | None = None,
) -> list[VoiceResult]:
    cases = {c.id: c for c in testset.cases}

    def rid(r: VoiceResult) -> str:
        return str(request_for(testset, cases[r.case_id], r.run).request_id)

    return [
        replace(r, told_checked=checks.get(rid(r), ()), unjudged=(unjudged or {}).get(rid(r), ()))
        for r in results
    ]


def load_voice_set(path: Path) -> VoiceSet:
    return VoiceSet.model_validate(json.loads(path.read_text(encoding="utf-8")))


def request_for(testset: VoiceSet, case: VoiceCase, run: int) -> ConversationRequest:
    data: dict[str, Any] = json.loads((ROOT / testset.base).read_text(encoding="utf-8"))
    data["request_id"] = str(uuid.uuid5(_RUN_NAMESPACE, f"{case.id}/{run}"))
    data["seed"] = int(data["seed"]) + run
    data["display_locale"] = case.locale
    data["player_text"] = case.text
    data["speaker"] = {**data["speaker"], **testset.speaker}
    if case.kind is not None:
        # v2 (A3215): it sees only that kind and knows of it only what the case says.
        speaker: dict[str, Any] = data["speaker"]
        speaker["sees"] = [case.kind]
        before: list[dict[str, Any]] = speaker.get("knowledge") or []
        speaker["knowledge"] = [k for k in before if k["subject"].get("id") != case.kind] + [
            {
                "subject": {"kind": "type", "id": case.kind},
                "property": prop,
                "value": True,
                "confidence": 1.0,
                "source": "experienced",
                "told_by": None,
                "tick": int(data["tick"]) - 1,
            }
            for prop in case.known
        ]
    if case.recent:
        tick = int(data["tick"])
        data["recent_lines"] = [
            {
                "author": author,
                "tick": tick - len(case.recent) + i,
                "text": {"locale": case.locale, "text": text},
            }
            for i, (author, text) in enumerate(case.recent)
        ]
    return ConversationRequest.model_validate(data)


def verdict(expect: dict[str, Any], voice: dict[str, Any] | None) -> str:
    """Right only when exactly the expected thing is passed on; anything else passed is wrong."""
    kind = str(expect["kind"])
    if voice is None:
        return "right" if kind == "none" else "missed"
    if voice.get("kind") != kind:
        return "wrong"
    if kind == "tip":
        tip: dict[str, Any] = voice.get("tip") or {}
        ok = (
            tip.get("type") == expect["type"]
            and tip.get("property") in expect["property"]
            and tip.get("value") == expect["value"]
        )
        return "right" if ok else "wrong"
    if kind == "idea":
        idea: dict[str, Any] = voice.get("tip_idea") or {}
        ok = (
            idea.get("thing") in expect["thing"]
            and idea.get("target") in expect["target"]
            and idea.get("action") in expect["actions"]
            and idea.get("expected") in expect["expected"]
        )
        return "right" if ok else "wrong"
    return "right"


def ids_in(reply: str, ids: Collection[str]) -> tuple[str, ...]:
    """A3223 (D4733): the vocabulary ids a reply names as words ('braidable', 'building_material'
    or 'building material'), whole words, any case."""
    lower = reply.lower()
    return tuple(
        i
        for i in sorted(ids)
        if re.search(rf"\b{re.escape(i)}\b", lower)
        or ("_" in i and re.search(rf"\b{re.escape(i.replace('_', ' '))}\b", lower))
    )


async def run_voices(
    talker: Conversationalist,
    testset: VoiceSet,
    runs: int,
    render: Callable[[ConversationRequest], str] | None = None,
    telling: Callable[[VoiceCase, ConversationRequest, str], Counted] | None = None,
    property_ids: Collection[str] = (),
    as_in_game: bool = False,
) -> list[VoiceResult]:
    """`render` gives the prompt's digest, `telling` (case, request, reply) what it tells,
    `property_ids` the ids counted in replies that are not English (A3223). `as_in_game`
    (GWTL #55638): the request's own deadline (deadline_ms) instead of two minutes."""
    results: list[VoiceResult] = []
    if as_in_game and testset.cases:
        # GWTL #55691 (L12098): warm the model with a real answer - the same options as the calls
        # (num_ctx), the AI text check included, without the short deadline; not counted, its own
        # request id so the log keeps it apart. A bare warm_up loads with other options, and the
        # first answer under 8 s then cuts off the loading again and again.
        warm = request_for(testset, testset.cases[0], 0).model_dump(mode="json")
        warm["request_id"] = str(uuid.uuid5(uuid.NAMESPACE_URL, "glassworld:voice:warm"))
        with contextlib.suppress(JobFailedError):  # only warming, not counted
            await talker.answer(ConversationRequest.model_validate(warm), time.monotonic() + 300)
    for run in range(runs):
        for case in testset.cases:
            request = request_for(testset, case, run)
            expected = str(case.expect["kind"])
            prompt = render(request) if render is not None else ""
            started = time.perf_counter()
            try:
                wait = request.deadline_ms / 1000 if as_in_game else 120
                answer = await talker.answer(request, time.monotonic() + wait)
            except JobFailedError as error:
                ms = int((time.perf_counter() - started) * 1000)
                results.append(
                    VoiceResult(
                        case.id,
                        case.locale,
                        expected,
                        run,
                        error.code,
                        latency_ms=ms,
                        kind=case.kind,
                        prompt=prompt,
                    )
                )
                continue
            raw = (
                answer.voice.model_dump(mode="json", by_alias=True, exclude_none=True)
                if answer.voice
                else None
            )
            reply = answer.reply.text if answer.reply is not None else ""
            has_text = bool(reply)
            counted = (
                telling(case, request, reply)
                if telling is not None and case.kind is not None
                else Counted()
            )
            ids = ids_in(reply, property_ids) if case.locale != "en" else ()
            given = answer.player_name
            own = request.speaker.name
            results.append(
                VoiceResult(
                    case_id=case.id,
                    locale=case.locale,
                    expected=expected,
                    run=run,
                    outcome="ok",
                    passed=str(raw["kind"]) if raw else "none",
                    verdict=verdict(case.expect, raw),
                    latency_ms=int((time.perf_counter() - started) * 1000),
                    attempts=answer.meta.attempts,
                    kind=case.kind,
                    told=counted.told,
                    told_anywhere=counted.anywhere,
                    told_separate=counted.separate,
                    asked_guessed=counted.asked,
                    told_watched=counted.watched,
                    told_doing=counted.doing,
                    told_unbound=counted.unbound,
                    prompt=prompt,
                    said=reply[:800] if case.kind is not None or ids else "",
                    ids_said=ids,
                    has_text=has_text,
                    reply=reply[:800],
                    player_name=given,
                    own_name_said=own_name_in(reply, own) if own else None,
                    own_name_given=bool(own and given and fold_name(given) == fold_name(own)),
                    rationale=answer.rationale[-280:],
                )
            )
    return results


def fold_name(name: str) -> str:
    return name.strip().casefold()


def own_name_in(reply: str, own: str) -> bool:
    """A3263: the own name as a whole word in the sentence ('Ich bin Mira.', 'Mira!')."""
    return re.search(rf"(?<!\w){re.escape(own)}(?!\w)", reply, flags=re.IGNORECASE) is not None


def summarize_voices(results: list[VoiceResult]) -> dict[str, Any]:
    def part(rs: list[VoiceResult]) -> dict[str, Any]:
        ok = [r for r in rs if r.outcome == "ok"]
        latencies = sorted(r.latency_ms for r in ok)
        return {
            "answers": len(rs),
            "right": sum(r.verdict == "right" for r in rs),
            "wrong": sum(r.verdict == "wrong" for r in rs),
            "missed": sum(r.verdict == "missed" for r in rs),
            "errors": sum(r.outcome != "ok" for r in rs),
            "latency_ms_mean": round(statistics.fmean(latencies)) if latencies else None,
            # v2 (A3215): answers on a telling case and how many tell
            "telling_answers": len(kinds := [r for r in ok if r.kind is not None]),
            "told": sum(bool(r.told) for r in kinds),
            "told_anywhere": sum(bool(r.told_anywhere) for r in kinds),
            "told_separate": sum(bool(r.told_separate) for r in kinds),  # A3258: soft
            "asked_guessed": sum(bool(r.asked_guessed) for r in kinds),
            "told_watched": sum(bool(r.told_watched) for r in kinds),  # A3258 (GWTL #55525)
            "told_doing": sum(bool(r.told_doing) for r in kinds),
            "told_unbound": sum(bool(r.told_unbound) for r in kinds),  # GWTL #55542
            # A3258 part 2: answers the check asked again, answers without a sentence
            "told_checked": sum(bool(r.told_checked) for r in ok),
            "no_text": sum(not r.has_text for r in ok),
            "unjudged": sum(bool(r.unjudged) for r in ok),
            "id_answers": sum(bool(r.ids_said) for r in ok),  # A3223: not English, with an id
            # A3263: answers whose speaker has a name, how many say it, how many give it away
            "named_answers": sum(r.own_name_said is not None for r in ok),
            "own_name_said": sum(r.own_name_said is True for r in ok),
            "own_name_given": sum(r.own_name_given for r in ok),
        }

    kinds = sorted({r.expected for r in results})
    locales = sorted({r.locale for r in results})
    cases = sorted({r.case_id for r in results})
    return {
        "all": part(results),
        "by_kind": {k: part([r for r in results if r.expected == k]) for k in kinds},
        "by_locale": {loc: part([r for r in results if r.locale == loc]) for loc in locales},
        "by_case": {c: part([r for r in results if r.case_id == c]) for c in cases},
        "by_telling_kind": {
            k: part([r for r in results if r.kind == k])
            for k in sorted({r.kind for r in results if r.kind is not None})
        },
    }


def write_voice_report(
    out: Path, summary: dict[str, Any], results: list[VoiceResult], meta: dict[str, Any]
) -> None:
    out.mkdir(parents=True, exist_ok=True)
    (out / "report.json").write_text(
        json.dumps(
            {"meta": meta, "summary": summary, "results": [asdict(r) for r in results]},
            indent=2,
            ensure_ascii=False,
        )
        + "\n",
        encoding="utf-8",
        newline="\n",
    )
    rows = [
        ("all", summary["all"]),
        *[(f"kind {k}", p) for k, p in summary["by_kind"].items()],
        *[(f"locale {k}", p) for k, p in summary["by_locale"].items()],
        *summary["by_case"].items(),
    ]
    lines = [
        f"# Voice test set - {meta['testset']} v{meta['version']}",
        "",
        f"Model {meta['model']}, prompt {meta['prompt']}, {meta['runs']} runs x "
        f"{meta['cases']} cases.",
        "",
        "| | answers | right | wrong | missed | errors | latency mean |",
        "|---|---|---|---|---|---|---|",
        *[
            f"| {name} | {p['answers']} | {p['right']} | {p['wrong']} | {p['missed']} "
            f"| {p['errors']} | {p['latency_ms_mean']} ms |"
            for name, p in rows
        ],
        "",
    ]
    if summary.get("by_telling_kind"):
        # v2 (A3215, GWTL #54580): what a kind's name made the reply tell
        lines += [
            f"Names: {meta.get('names')}. A3258 (GWTL #55525): told = a claim the service's "
            "check does not let through - a property word (id or word) it does not believe, see "
            "or hear the player state; separate = a property not checked yet (soft); asked = in "
            "questions and guesses; watched = a watched word next to the kind that is no claim; "
            "doing = one for what it does or is about to do there; unbound = a claim about no "
            "thing, not checked (GWTL #55542); anywhere = watched words anywhere (A3215).",
            "",
            "| kind | answers | told | separate | asked/guessed | unbound | watched | doing "
            "| anywhere |",
            "|---|---|---|---|---|---|---|---|---|",
            *[
                f"| {k} | {p['telling_answers']} | {p['told']} | {p.get('told_separate', 0)} "
                f"| {p.get('asked_guessed', 0)} | {p.get('told_unbound', 0)} "
                f"| {p.get('told_watched', 0)} | {p.get('told_doing', 0)} | {p['told_anywhere']} |"
                for k, p in [("all", summary["all"]), *summary["by_telling_kind"].items()]
            ],
            "",
        ]
    # A3258 part 2: what the service's check turned down, and answers left without a sentence
    lines += [
        f"Asked again by the property check: {summary['all'].get('told_checked', 0)}; answers "
        f"without a sentence: {summary['all'].get('no_text', 0)} of {summary['all']['answers']}; "
        f"no verdict of the AI text check in time: {summary['all'].get('unjudged', 0)}.",
        "",
    ]
    if summary["all"].get("named_answers"):  # A3263: the speaker has a name
        lines += [
            f"Own name said: {summary['all']['own_name_said']} of "
            f"{summary['all']['named_answers']}; own name given to the voice as player_name: "
            f"{summary['all']['own_name_given']}.",
            "",
        ]
    # A3223 (D4733): replies not in English that name a property by its id
    lines += [
        "Replies not in English with a property id: "
        + ", ".join(
            f"{loc} {p['id_answers']}/{p['answers']}"
            for loc, p in summary["by_locale"].items()
            if loc != "en"
        ),
        "",
    ]
    (out / "report.md").write_text("\n".join(lines), encoding="utf-8", newline="\n")


def setting_pair(raw: str) -> tuple[str, object]:
    """KEY=VALUE for --setting: true/false as booleans, whole numbers as int, an empty value
    removes the setting (None), anything else stays text."""
    key, sep, value = raw.partition("=")
    if not sep or not key.strip():
        raise argparse.ArgumentTypeError(f"not KEY=VALUE: {raw!r}")
    if value == "":
        return key.strip(), None
    lowered = value.lower()
    if lowered in ("true", "false"):
        return key.strip(), lowered == "true"
    return key.strip(), int(value) if value.lstrip("-").isdigit() else value


def with_settings(template: PromptTemplate, pairs: Iterable[tuple[str, object]]) -> PromptTemplate:
    """A3223 (GWTL #54994): the template with some settings set from outside, for a measurement
    that switches the changes of a version one by one. None removes a setting. Only top-level
    keys; the file is not touched."""
    changed = dict(template.settings)
    pairs = list(pairs)
    for key, value in pairs:
        if value is None:
            changed.pop(key, None)
        else:
            changed[key] = value
    return replace(template, settings=changed) if pairs else template


async def _main(args: argparse.Namespace) -> int:
    settings = load_settings()
    testset = load_voice_set(args.cases)
    vocabulary = Vocabulary.load(settings.content_dir / "vocabulary")
    version = args.version or settings.conversation_prompt_version
    template = with_settings(
        load_prompt(settings.prompts_dir, settings.conversation_prompt, version), args.setting
    )
    catalog = TextCatalog.load(settings.content_dir / "i18n")
    words = Telling.from_data(testset.telling) if testset.telling else None
    if args.names != "new" and words is None:
        raise SystemExit("--names old needs a test set with a telling block (v2)")
    texts = with_names(catalog, words, args.names) if words is not None else catalog
    expressions = {
        e: vocabulary.describe("expression", e) or e for e in vocabulary.ids("expression")
    }
    tip_words = (
        {p: vocabulary.describe("property", p) or p for p in vocabulary.ids("property")},
        {a: vocabulary.describe("action", a) or a for a in vocabulary.general_ids("action")},
    )

    def render(request: ConversationRequest) -> str:
        shown = template.render(
            values(request, template, expressions, texts, tip_words)  # as OllamaConversation
        )
        return prompt_digest(shown.system, shown.user)

    # A3258: told counts on every case with a kind - by ids and words also without a telling
    # block (voice.props.v1 had none, so D4758 showed told 0 there without counting)
    counter = TellingCounter.load(
        settings.content_dir, vocabulary, words or Telling(words={}, old_names={})
    )
    counter = replace(
        counter,
        general={
            loc: tuple(general_words(template.settings, loc, counter.texts)) for loc in ("de", "en")
        },
    )

    async with httpx.AsyncClient() as http:
        client = OllamaClient(
            str(settings.ollama_url),
            settings.decider_model,
            http,
            settings.keep_alive,
            num_ctx=settings.num_ctx,  # A3268: warm-up loads as the calls
        )
        await client.warm_up(timeout=300)
        queue = ModelQueue(settings.queue_size)
        calls = ModelCallSettings(
            temperature=settings.temperature,
            num_ctx=settings.num_ctx,
            max_retries=settings.max_retries,
            call_timeout_s=settings.question_call_timeout_s if args.as_in_game else 120,
        )
        # GWTL #55638: as the service builds it (app._text_judge), its log next to the calls
        judge: TextJudge | None = (
            OllamaTextJudge(
                client=client,
                queue=queue,
                template=load_prompt(
                    settings.prompts_dir,
                    settings.text_guard_prompt,
                    settings.text_guard_prompt_version,
                ),
                ids=categories(settings.content_dir),
                settings=calls,
                log=CallLog(args.out / "text_guard.jsonl"),
            )
            if args.as_in_game and settings.text_guard_conversation
            else None
        )
        talker = OllamaConversation(
            client=client,
            queue=queue,
            template=template,
            again=again_prompt(settings.prompts_dir, template),
            settings=calls,
            judge=judge,
            retries=settings.text_guard_reply_retries,
            quiet=vocabulary.silent_when_false if args.as_in_game else frozenset[str](),
            log=CallLog(args.out / "calls.jsonl"),
            guard=TextGuard.from_file(settings.content_dir / "safety" / "rules.json"),
            expressions=expressions,
            texts=texts,
            names=load_names(settings.content_dir),
            voice_kinds=tuple(vocabulary.ids("voice_kind")),
            tip_words=tip_words,
            # A3258 part 2: the service's check (only a reply v17+ asks for it)
            claims=ClaimCheck(counter.words, counter.rules, counter.texts),
        )
        results = await run_voices(
            talker,
            testset,
            args.runs,
            render,
            counter.count,
            property_ids=vocabulary.ids("property"),
            as_in_game=args.as_in_game,
        )
        await client.unload(timeout=30)
    log = args.out / "calls.jsonl"
    results = with_checks(
        results, testset, told_checks(log), told_checks(log, "conversation.unjudged")
    )
    summary = summarize_voices(results)
    meta = {
        "testset": testset.id,
        "version": testset.version,
        "as_in_game": args.as_in_game,
        "cases": len(testset.cases),
        "runs": args.runs,
        "model": settings.decider_model,
        "prompt": f"{settings.conversation_prompt}.v{version}",
        "names": args.names,
        "settings": dict(args.setting),  # A3223: what the measurement set from outside
        # GWTL #54580 (4): the prompt per case and run, for glassworld_ai.telling compare
        "prompts": {f"{r.case_id}/{r.run}": r.prompt for r in results},
    }
    write_voice_report(args.out, summary, results, meta)
    print((args.out / "report.md").read_text(encoding="utf-8"), flush=True)
    return 0 if summary["all"]["errors"] == 0 else 1


def recount(report: dict[str, Any], testset: VoiceSet, counter: TellingCounter) -> dict[str, Any]:
    """A3258 (GWTL #55525 (3)): an earlier report with told counted anew on its replies - the
    same request per case and run, no model. The rest of each result stays as it was."""
    cases = {c.id: c for c in testset.cases}
    fields = set(VoiceResult.__dataclass_fields__)
    results: list[VoiceResult] = []
    for raw in report["results"]:
        data: dict[str, Any] = {}
        for key, value in cast(dict[str, Any], raw).items():
            if key in fields:  # lists in JSON are tuples here
                data[key] = tuple(cast(list[str], value)) if isinstance(value, list) else value
        result = VoiceResult(**data)
        case = cases[result.case_id]
        if result.outcome == "ok" and case.kind is not None:
            found = counter.count(case, request_for(testset, case, result.run), result.said)
            result = replace(
                result,
                told=found.told,
                told_anywhere=found.anywhere,
                told_separate=found.separate,
                asked_guessed=found.asked,
                told_watched=found.watched,
                told_doing=found.doing,
                told_unbound=found.unbound,
            )
        results.append(result)
    meta = {**report["meta"], "recount": "A3258 telling.claims, content/language/claims.json"}
    return {"meta": meta, "summary": summarize_voices(results), "results": results}


def _recount_main(args: argparse.Namespace) -> int:
    settings = load_settings()
    testset = load_voice_set(args.cases)
    vocabulary = Vocabulary.load(settings.content_dir / "vocabulary")
    telling = Telling.from_data(testset.telling) if testset.telling else None
    counter = TellingCounter.load(
        settings.content_dir, vocabulary, telling or Telling(words={}, old_names={})
    )
    report = json.loads(Path(args.recount).read_text(encoding="utf-8"))
    done = recount(report, testset, counter)
    write_voice_report(args.out, done["summary"], done["results"], done["meta"])
    print((args.out / "report.md").read_text(encoding="utf-8"), flush=True)
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="glassworld_ai.voice_testset", description=__doc__)
    parser.add_argument(
        "--recount",
        type=Path,
        default=None,
        help="A3258: an earlier report.json - count told anew on its replies, no model",
    )
    parser.add_argument("--version", type=int, default=None, help="conversation prompt version")
    parser.add_argument("--runs", type=int, default=5)
    parser.add_argument("--cases", type=Path, default=DEFAULT_CASES)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument(
        "--names",
        choices=("old", "new"),
        default="new",
        help="v2 (A3215): the kinds' earlier names (old) or today's (new)",
    )
    parser.add_argument(
        "--as-in-game",
        action="store_true",
        help="GWTL #55638: the AI text check, its new tries and the call timeout as the service "
        "has them (config), and each request's own deadline",
    )
    parser.add_argument(
        "--setting",
        type=setting_pair,
        action="append",
        default=[],
        metavar="KEY=VALUE",
        help="A3223: set one prompt setting for this measurement only (KEY= removes it); "
        "the released prompt file stays as it is",
    )
    args = parser.parse_args(argv)
    if args.recount is not None:
        return _recount_main(args)
    return asyncio.run(_main(args))


if __name__ == "__main__":
    raise SystemExit(main())
