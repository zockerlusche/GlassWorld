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
import statistics
import time
import uuid
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

import httpx
from pydantic import BaseModel, ConfigDict

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.conversation import Conversationalist, OllamaConversation
from glassworld_ai.grounding import load_names
from glassworld_ai.jobs import JobFailedError
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.safety import TextGuard
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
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


class VoiceSet(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: str
    version: int
    purpose: str
    base: str
    speaker: dict[str, Any]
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


def load_voice_set(path: Path) -> VoiceSet:
    return VoiceSet.model_validate(json.loads(path.read_text(encoding="utf-8")))


def request_for(testset: VoiceSet, case: VoiceCase, run: int) -> ConversationRequest:
    data: dict[str, Any] = json.loads((ROOT / testset.base).read_text(encoding="utf-8"))
    data["request_id"] = str(uuid.uuid5(_RUN_NAMESPACE, f"{case.id}/{run}"))
    data["seed"] = int(data["seed"]) + run
    data["display_locale"] = case.locale
    data["player_text"] = case.text
    data["speaker"] = {**data["speaker"], **testset.speaker}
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


async def run_voices(talker: Conversationalist, testset: VoiceSet, runs: int) -> list[VoiceResult]:
    results: list[VoiceResult] = []
    for run in range(runs):
        for case in testset.cases:
            request = request_for(testset, case, run)
            expected = str(case.expect["kind"])
            started = time.perf_counter()
            try:
                answer = await talker.answer(request, time.monotonic() + 120)
            except JobFailedError as error:
                ms = int((time.perf_counter() - started) * 1000)
                results.append(
                    VoiceResult(case.id, case.locale, expected, run, error.code, latency_ms=ms)
                )
                continue
            raw = (
                answer.voice.model_dump(mode="json", by_alias=True, exclude_none=True)
                if answer.voice
                else None
            )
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
        }

    kinds = sorted({r.expected for r in results})
    locales = sorted({r.locale for r in results})
    cases = sorted({r.case_id for r in results})
    return {
        "all": part(results),
        "by_kind": {k: part([r for r in results if r.expected == k]) for k in kinds},
        "by_locale": {loc: part([r for r in results if r.locale == loc]) for loc in locales},
        "by_case": {c: part([r for r in results if r.case_id == c]) for c in cases},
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
    (out / "report.md").write_text("\n".join(lines), encoding="utf-8", newline="\n")


async def _main(args: argparse.Namespace) -> int:
    settings = load_settings()
    testset = load_voice_set(args.cases)
    vocabulary = Vocabulary.load(settings.content_dir / "vocabulary")
    version = args.version or settings.conversation_prompt_version
    async with httpx.AsyncClient() as http:
        client = OllamaClient(
            str(settings.ollama_url), settings.decider_model, http, settings.keep_alive
        )
        await client.warm_up(timeout=300)
        talker = OllamaConversation(
            client=client,
            queue=ModelQueue(settings.queue_size),
            template=load_prompt(settings.prompts_dir, settings.conversation_prompt, version),
            settings=ModelCallSettings(
                temperature=settings.temperature,
                num_ctx=settings.num_ctx,
                max_retries=settings.max_retries,
                call_timeout_s=120,
            ),
            log=CallLog(args.out / "calls.jsonl"),
            guard=TextGuard.from_file(settings.content_dir / "safety" / "rules.json"),
            expressions={
                e: vocabulary.describe("expression", e) or e for e in vocabulary.ids("expression")
            },
            texts=TextCatalog.load(settings.content_dir / "i18n"),
            names=load_names(settings.content_dir),
            voice_kinds=tuple(vocabulary.ids("voice_kind")),
            tip_words=(
                {p: vocabulary.describe("property", p) or p for p in vocabulary.ids("property")},
                {
                    a: vocabulary.describe("action", a) or a
                    for a in vocabulary.general_ids("action")
                },
            ),
        )
        results = await run_voices(talker, testset, args.runs)
        await client.unload(timeout=30)
    summary = summarize_voices(results)
    meta = {
        "testset": testset.id,
        "version": testset.version,
        "cases": len(testset.cases),
        "runs": args.runs,
        "model": settings.decider_model,
        "prompt": f"{settings.conversation_prompt}.v{version}",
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
    return asyncio.run(_main(parser.parse_args(argv)))


if __name__ == "__main__":
    raise SystemExit(main())
