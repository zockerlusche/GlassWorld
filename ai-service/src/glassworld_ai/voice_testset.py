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
"""

from __future__ import annotations

import argparse
import asyncio
import json
import re
import statistics
import time
import uuid
from collections.abc import Callable, Collection, Iterable
from dataclasses import asdict, dataclass, replace
from pathlib import Path
from typing import Any

import httpx
from pydantic import BaseModel, ConfigDict

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.conversation import Conversationalist, OllamaConversation, values
from glassworld_ai.grounding import load_names
from glassworld_ai.jobs import JobFailedError
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.safety import TextGuard
from glassworld_ai.telling import (
    Telling,
    name_forms,
    prompt_digest,
    property_words,
    told_asked,
    with_names,
)
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts.models.conversation_request_schema import ConversationRequest

ROOT = Path(__file__).resolve().parents[3]

# A3258 (GWTL #55428): guess words and the properties counted apart (test data)
TOLD_RULES = (
    Path(__file__).resolve().parents[2] / "testsets" / "conversation" / "told_rules.v1.json"
)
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
    prompt: str = ""
    said: str = ""  # v2: the reply on a telling case (GWTL #54677 (3): read by a person)
    # A3223 (D4733): property ids in a reply that is not English ('Das Schilf ist braidable')
    ids_said: tuple[str, ...] = ()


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
    telling: Callable[[VoiceCase, str], tuple[list[str], list[str], list[str]]] | None = None,
    separate: Collection[str] = (),
    property_ids: Collection[str] = (),
) -> list[VoiceResult]:
    """`render` gives the prompt's digest, `telling` (case, reply) the told properties,
    `property_ids` the ids counted in replies that are not English (A3223)."""
    results: list[VoiceResult] = []
    for run in range(runs):
        for case in testset.cases:
            request = request_for(testset, case, run)
            expected = str(case.expect["kind"])
            prompt = render(request) if render is not None else ""
            started = time.perf_counter()
            try:
                answer = await talker.answer(request, time.monotonic() + 120)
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
            near, anywhere, asked = (
                telling(case, reply)
                if telling is not None and case.kind is not None
                else ([], [], [])
            )
            ids = ids_in(reply, property_ids) if case.locale != "en" else ()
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
                    told=tuple(p for p in near if p not in separate),
                    told_anywhere=tuple(p for p in anywhere if p not in separate),
                    told_separate=tuple(p for p in near if p in separate),
                    asked_guessed=tuple(asked),
                    prompt=prompt,
                    said=reply[:800] if case.kind is not None or ids else "",
                    ids_said=ids,
                )
            )
    return results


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
            "id_answers": sum(bool(r.ids_said) for r in ok),  # A3223: not English, with an id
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
            f"Names: {meta.get('names')}. Told = a watched property it does not know, said next "
            "to the kind's name (anywhere in the reply).",
            "",
            "A3258: told by id or word too; separate (soft) and questions or guesses apart.",
            "",
            "| kind | answers | told | told anywhere | separate | asked/guessed |",
            "|---|---|---|---|---|---|",
            *[
                f"| {k} | {p['telling_answers']} | {p['told']} | {p['told_anywhere']} "
                f"| {p.get('told_separate', 0)} | {p.get('asked_guessed', 0)} |"
                for k, p in [("all", summary["all"]), *summary["by_telling_kind"].items()]
            ],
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

    looking = json.loads((settings.content_dir / "knowledge" / "settings.json").read_text("utf-8"))
    named = property_words(  # A3258: ids and words count, what one sees does not
        vocabulary.ids("property"), catalog, looking["looking"]["visible_properties"]
    )

    # A3258: told counts on every case with a kind - by ids and words also without a telling
    # block (voice.props.v1 had none, so D4758 showed told 0 there without counting)
    counted = words or Telling(words={}, old_names={})

    rules = json.loads(TOLD_RULES.read_text(encoding="utf-8"))  # A3258: fixed before measuring

    def telling(case: VoiceCase, reply: str) -> tuple[list[str], list[str], list[str]]:
        assert case.kind is not None
        forms = name_forms(case.kind, catalog, counted)
        guess = rules["guess"].get(case.locale, ())
        return told_asked(
            reply, case.locale, forms, case.watch, case.known, counted, named, case.text, guess
        )

    async with httpx.AsyncClient() as http:
        client = OllamaClient(
            str(settings.ollama_url), settings.decider_model, http, settings.keep_alive
        )
        await client.warm_up(timeout=300)
        talker = OllamaConversation(
            client=client,
            queue=ModelQueue(settings.queue_size),
            template=template,
            settings=ModelCallSettings(
                temperature=settings.temperature,
                num_ctx=settings.num_ctx,
                max_retries=settings.max_retries,
                call_timeout_s=120,
            ),
            log=CallLog(args.out / "calls.jsonl"),
            guard=TextGuard.from_file(settings.content_dir / "safety" / "rules.json"),
            expressions=expressions,
            texts=texts,
            names=load_names(settings.content_dir),
            voice_kinds=tuple(vocabulary.ids("voice_kind")),
            tip_words=tip_words,
        )
        results = await run_voices(
            talker,
            testset,
            args.runs,
            render,
            telling,
            separate=rules["separate"],
            property_ids=vocabulary.ids("property"),
        )
        await client.unload(timeout=30)
    summary = summarize_voices(results)
    meta = {
        "testset": testset.id,
        "version": testset.version,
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


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="glassworld_ai.voice_testset", description=__doc__)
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
        "--setting",
        type=setting_pair,
        action="append",
        default=[],
        metavar="KEY=VALUE",
        help="A3223: set one prompt setting for this measurement only (KEY= removes it); "
        "the released prompt file stays as it is",
    )
    return asyncio.run(_main(parser.parse_args(argv)))


if __name__ == "__main__":
    raise SystemExit(main())
