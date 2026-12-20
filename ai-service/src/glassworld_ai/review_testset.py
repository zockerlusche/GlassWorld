"""A2834: the nightly look back (review/night) on its test set with the real model.

    uv run python -m glassworld_ai.review_testset --version 6 --runs 5 --out <folder>

Run only inside an AMW GPU run (`amw lauf ausfuehren --schwer --gpu ...`). The cases are
ai-service/testsets/review/cases.v1.json (built from a saved world by
tools/testsets/build_review_cases.py). Each case gets callings and a short life record (A1651) -
the same for every version, so a version that does not render them (v3) ignores them and one that
does (v4+) may name a calling. Measured per answer: valid (a result at all), the dream shown, ideas
and intentions with their shown thoughts, a calling name, retries and latency - by display
language. Writes report.json and report.md. Never prescribes an idea or a name (frame, not
outcome).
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
from typing import Any, cast

import httpx
from pydantic import BaseModel, ConfigDict

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.jobs import Handler, JobFailedError
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.review import OllamaReviews
from glassworld_ai.safety import TextGuard
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import GenerationJob

DEFAULT_CASES = Path(__file__).resolve().parents[2] / "testsets" / "review" / "cases.v1.json"
_RUN_NAMESPACE = uuid.UUID("2834a283-4a28-4342-8834-a2834a2834a2")

# A1651: what every case carries besides the saved night - a calling without a name and a short
# record, so the measurement sees whether a version names it. The field is one of the data's
# (content/skills/fields.json).
CALLINGS = [{"field": "gathering", "name": None}]
RECENT_DAYS = [
    {"day": 4, "fields": ["gathering", "exploring"]},
    {"day": 5, "fields": ["gathering"]},
]


class ReviewCase(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: str
    job: dict[str, Any]


class ReviewSet(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: str
    version: int
    purpose: str
    cases: list[ReviewCase]


@dataclass(frozen=True)
class ReviewResult:
    case_id: str
    locale: str
    run: int
    outcome: str  # "ok" or a ServiceError code
    latency_ms: int
    attempts: int
    dream: bool = False
    ideas: int = 0
    intentions: int = 0
    thoughts: int = 0  # ideas and intentions with a shown thought
    calling_named: bool = False


def load_reviews(path: Path) -> ReviewSet:
    return ReviewSet.model_validate(json.loads(path.read_text(encoding="utf-8")))


def job_for_run(case: ReviewCase, run: int, callings: bool = True) -> GenerationJob:
    """The case's job for one run: its own request id and seed, and (A1651) a calling to name."""
    data = json.loads(json.dumps(case.job))
    data["request_id"] = str(uuid.uuid5(_RUN_NAMESPACE, f"{case.id}/{run}"))
    data["seed"] = (int(data["seed"]) + run * 1000) % 2_147_483_648
    if callings:
        data["payload"]["review"]["callings"] = CALLINGS
        data["payload"]["review"]["recent_days"] = RECENT_DAYS
    return GenerationJob.model_validate(data)


async def run_reviews(
    reviews: Handler, testset: ReviewSet, runs: int, callings: bool = True
) -> list[ReviewResult]:
    results: list[ReviewResult] = []
    for run in range(runs):
        for case in testset.cases:
            job = job_for_run(case, run, callings)
            locale = str(getattr(job.display_locale, "value", job.display_locale))
            started = time.perf_counter()
            try:
                outcome = await reviews(job)
            except JobFailedError as error:
                results.append(
                    ReviewResult(
                        case.id,
                        locale,
                        run,
                        error.code,
                        int((time.perf_counter() - started) * 1000),
                        0,
                    )
                )
                continue
            raw: Any = outcome.result.get("review") or {}
            review: dict[str, Any] = dict(raw)
            ideas: list[Any] = list(review.get("ideas") or [])
            intentions: list[Any] = list(review.get("intentions") or [])
            shown: list[Any] = [x for x in [*ideas, *intentions] if isinstance(x, dict)]
            results.append(
                ReviewResult(
                    case_id=case.id,
                    locale=locale,
                    run=run,
                    outcome="ok",
                    latency_ms=outcome.latency_ms,
                    attempts=outcome.attempts,
                    dream=review.get("dream") is not None,
                    ideas=len(ideas),
                    intentions=len(intentions),
                    thoughts=sum(1 for x in cast(list[dict[str, Any]], shown) if x.get("thought")),
                    calling_named=bool(review.get("calling_names")),
                )
            )
    return results


def summarize_reviews(results: list[ReviewResult], wall_seconds: float) -> dict[str, Any]:
    def part(rs: list[ReviewResult]) -> dict[str, Any]:
        ok = [r for r in rs if r.outcome == "ok"]
        latencies = sorted(r.latency_ms for r in ok)
        return {
            "answers": len(rs),
            "valid_rate": len(ok) / len(rs) if rs else 0.0,
            "dream_rate": sum(r.dream for r in ok) / len(ok) if ok else 0.0,
            "ideas_mean": statistics.fmean(r.ideas for r in ok) if ok else 0.0,
            "intentions_mean": statistics.fmean(r.intentions for r in ok) if ok else 0.0,
            "thoughts_mean": statistics.fmean(r.thoughts for r in ok) if ok else 0.0,
            "calling_named_rate": sum(r.calling_named for r in ok) / len(ok) if ok else 0.0,
            "retry_rate": sum(r.attempts > 1 for r in ok) / len(ok) if ok else 0.0,
            "latency_ms_mean": statistics.fmean(latencies) if latencies else None,
            "latency_ms_p95": latencies[max(0, round(0.95 * len(latencies)) - 1)]
            if latencies
            else None,
            "errors": {
                code: sum(r.outcome == code for r in rs)
                for code in sorted({r.outcome for r in rs} - {"ok"})
            },
        }

    locales = sorted({r.locale for r in results})
    return {
        "all": part(results),
        "by_locale": {loc: part([r for r in results if r.locale == loc]) for loc in locales},
        "wall_seconds": round(wall_seconds, 1),
    }


def write_review_report(
    out: Path, summary: dict[str, Any], results: list[ReviewResult], meta: dict[str, Any]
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
    rows = [("all", summary["all"]), *summary["by_locale"].items()]
    lines = [
        f"# Review test set - {meta['testset']} v{meta['version']}",
        "",
        f"Model {meta['model']}, prompt {meta['prompt']}, {meta['runs']} runs x "
        f"{meta['cases']} cases; callings given: {meta['callings']}.",
        "",
        "| | answers | valid | dream | ideas | intentions | thoughts | calling named | retries "
        "| latency mean / p95 | errors |",
        "|---|---|---|---|---|---|---|---|---|---|---|",
        *[
            f"| {name} | {p['answers']} | {p['valid_rate']:.1%} | {p['dream_rate']:.1%} "
            f"| {p['ideas_mean']:.2f} | {p['intentions_mean']:.2f} | {p['thoughts_mean']:.2f} "
            f"| {p['calling_named_rate']:.1%} | {p['retry_rate']:.1%} "
            f"| {p['latency_ms_mean']} / {p['latency_ms_p95']} ms | {p['errors'] or 'none'} |"
            for name, p in rows
        ],
        "",
    ]
    (out / "report.md").write_text("\n".join(lines), encoding="utf-8", newline="\n")


async def _main(args: argparse.Namespace) -> int:
    settings = load_settings()
    testset = load_reviews(args.cases)
    async with httpx.AsyncClient() as http:
        client = OllamaClient(
            str(settings.ollama_url), settings.decider_model, http, settings.keep_alive
        )
        await client.warm_up(timeout=300)
        version = args.version or settings.review_prompt_version
        reviews = OllamaReviews(
            client=client,
            queue=ModelQueue(settings.queue_size),
            template=load_prompt(settings.prompts_dir, settings.review_prompt, version),
            settings=ModelCallSettings(
                temperature=settings.temperature,
                num_ctx=settings.num_ctx,
                max_retries=settings.max_retries,
                call_timeout_s=120,
            ),
            log=CallLog(args.out / "calls.jsonl"),
            guard=TextGuard.from_file(settings.content_dir / "safety" / "rules.json"),
            moods=Vocabulary.load(settings.content_dir / "vocabulary").ids("mood"),
            texts=TextCatalog.load(settings.content_dir / "i18n"),
            quiet=Vocabulary.load(settings.content_dir / "vocabulary").silent_when_false,
        )
        started = time.perf_counter()
        results = await run_reviews(reviews, testset, args.runs, not args.no_callings)
        wall = time.perf_counter() - started
        await client.unload(timeout=30)
    summary = summarize_reviews(results, wall)
    meta = {
        "testset": testset.id,
        "version": testset.version,
        "cases": len(testset.cases),
        "runs": args.runs,
        "model": settings.decider_model,
        "prompt": f"{settings.review_prompt}.v{version}",
        "callings": not args.no_callings,
    }
    write_review_report(args.out, summary, results, meta)
    print((args.out / "report.md").read_text(encoding="utf-8"), flush=True)
    return 0 if summary["all"]["valid_rate"] >= args.min_valid else 1


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="glassworld_ai.review_testset", description=__doc__)
    parser.add_argument("--version", type=int, default=None, help="review/night prompt version")
    parser.add_argument("--runs", type=int, default=5)
    parser.add_argument("--cases", type=Path, default=DEFAULT_CASES)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--min-valid", type=float, default=0.95)
    parser.add_argument(
        "--no-callings", action="store_true", help="the cases as saved, without a calling"
    )
    return asyncio.run(_main(parser.parse_args(argv)))


if __name__ == "__main__":
    raise SystemExit(main())
