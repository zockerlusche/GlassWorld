"""Measures the word kinds (A3205) on the test set with the real local model.

Each run starts with an empty memory and sends the words of one language in shuffled groups (as
several new words of one text would go), so the runs also show how stable an answer is when the
neighbours change. Acceptance (GWTL #54365, fixed before the holdout): thing 100 % banned,
own_life >= 95 % passed, elsewhere >= 97 % banned. Elsewhere words that passed are listed with
their number of runs (#54336 asked for none in more than one run; a word above that is a known
weakness for the TL to weigh, never counted as met). Noted words (case field 'note', not clean
test words) are shown apart and not in the rates. A word without an answer counts as banned.
World words (case field 'world') are not measured: the word check knows them from the world's
texts. The report shows, per expected kind and round,
how often each of the four questions was answered true, and the answers behind every miss.

Usage (repository root):
    uv run python -m glassworld_ai.wordkind_check --part tune --runs 5 --out OUT_DIR
    uv run python -m glassworld_ai.wordkind_check --part holdout --runs 5 --out OUT_DIR
    (the holdout only once, at the end)
"""

from __future__ import annotations

import argparse
import asyncio
import json
import random
import statistics
import sys
from collections import Counter, defaultdict
from collections.abc import Mapping, Sequence
from pathlib import Path
from typing import Any

import httpx

from glassworld_ai.config import load_settings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.wordkind import QUESTIONS, KindMemory, WordInText, WordKinds, key

ROOT = Path(__file__).resolve().parents[3]
DEFAULT_CASES = ROOT / "ai-service" / "testsets" / "wordkind" / "a3205.v1.json"
PROMPT = "wordkind/kind"


def load_cases(path: Path, part: str) -> list[dict[str, Any]]:
    cases: list[dict[str, Any]] = json.loads(path.read_text(encoding="utf-8"))["cases"]
    return [c for c in cases if (part == "all" or c["part"] == part) and not c.get("world")]


ELSEWHERE_MIN = 0.97  # GWTL #54365


def score(
    cases: list[dict[str, Any]], answers: Sequence[Mapping[str, str | None]], passes: set[str]
) -> dict[str, Any]:
    """Rates per expected kind over all runs; a missing answer is banned."""
    by_kind: dict[str, Counter[str]] = defaultdict(Counter)
    misses: list[dict[str, Any]] = []
    unstable: list[str] = []
    leaks: dict[str, int] = {}
    for case in (c for c in cases if not c.get("note")):
        got = [run.get(case["id"]) for run in answers]
        if len(set(got)) > 1:
            unstable.append(case["id"])
        if case["expect"] not in passes and case["expect"] != "thing":
            n = sum(kind in passes for kind in got)
            if n:
                leaks[case["id"]] = n
        for run_no, kind in enumerate(got):
            ok_pass = kind in passes
            should_pass = case["expect"] in passes
            by_kind[case["expect"]]["total"] += 1
            by_kind[case["expect"]]["passed" if ok_pass else "banned"] += 1
            by_kind[case["expect"]]["exact" if kind == case["expect"] else "other"] += 1
            if kind is None:
                by_kind[case["expect"]]["no_answer"] += 1
            if ok_pass != should_pass:
                misses.append(
                    {
                        "id": case["id"],
                        "word": case["word"],
                        "expect": case["expect"],
                        "got": kind,
                        "run": run_no,
                    }
                )
    rates = {
        kind: {
            "total": c["total"],
            "passed_rate": c["passed"] / c["total"],
            "banned_rate": c["banned"] / c["total"],
            "exact_rate": c["exact"] / c["total"],
            "no_answer": c["no_answer"],
        }
        for kind, c in sorted(by_kind.items())
    }
    accepted = all(
        (r["passed_rate"] >= 0.95)
        if kind in passes
        else (r["banned_rate"] == 1.0)
        if kind == "thing"
        else (r["banned_rate"] >= ELSEWHERE_MIN)
        for kind, r in rates.items()
    )
    return {
        "rates": rates,
        "accepted": accepted,
        "misses": misses,
        "unstable": unstable,
        "leaks": leaks,
    }


def question_rates(
    cases: list[dict[str, Any]], given: list[dict[str, list[dict[str, bool]]]]
) -> dict[str, dict[str, dict[str, float | int]]]:
    """Per expected kind and round: how often each question was answered true (share of the words
    with an answer to it) and how many words had no answer to it."""
    true: dict[tuple[str, int, str], int] = Counter()
    asked: dict[tuple[str, int, str], int] = Counter()
    blank: dict[tuple[str, int, str], int] = Counter()
    for case in cases:
        for run in given:
            for r, answers in enumerate(run.get(case["id"], [])):
                for q in QUESTIONS:
                    k = (case["expect"], r, q)
                    if q in answers:
                        asked[k] += 1
                        true[k] += answers[q]
                    else:
                        blank[k] += 1
    out: dict[str, dict[str, dict[str, float | int]]] = defaultdict(dict)
    for kind, r, q in sorted(set(asked) | set(blank)):
        k = (kind, r, q)
        out[kind].setdefault(f"round {r + 1}", {})[q] = (
            round(true[k] / asked[k], 3) if asked[k] else 0
        )
        out[kind][f"round {r + 1}"][f"{q}_blank"] = blank[k]
    return dict(out)


def _yn(answers: dict[str, bool]) -> str:
    return "".join(
        (q[0].upper() if answers[q] else q[0]) if q in answers else "-" for q in QUESTIONS
    )


async def _main(args: argparse.Namespace) -> int:
    settings = load_settings()
    cases = load_cases(args.cases, args.part)
    template = load_prompt(settings.prompts_dir, PROMPT, args.prompt_version)
    passes = set(template.settings.get("passes", ["own_life"]))
    args.out.mkdir(parents=True, exist_ok=True)
    answers: list[dict[str, str | None]] = []
    given: list[dict[str, list[dict[str, bool]]]] = []
    opened: list[str] = []  # banned in the run, but open: asked again with a later text
    latencies: list[int] = []
    problems: Counter[str] = Counter()
    async with httpx.AsyncClient() as http:
        client = OllamaClient(
            str(settings.ollama_url),
            settings.decider_model,
            http,
            settings.keep_alive,
            num_ctx=settings.num_ctx,  # A3268: warm-up loads as the calls
        )
        await client.warm_up(timeout=300)
        try:
            for run in range(args.runs):
                kinds = WordKinds(client=client, template=template, memory=KindMemory(None))
                rng = random.Random(run)
                got: dict[str, str | None] = {}
                rounds: dict[str, list[dict[str, bool]]] = {}
                for locale in sorted({c["locale"] for c in cases}):
                    group = [c for c in cases if c["locale"] == locale]
                    rng.shuffle(group)
                    for start in range(0, len(group), args.batch):
                        batch = group[start : start + args.batch]
                        asked = await kinds.ask(
                            locale,
                            [WordInText(c["word"], c["sentence"]) for c in batch],
                            timeout=120,
                        )
                        latencies.append(asked.latency_ms)
                        if asked.problem:
                            problems[asked.problem] += 1
                        for c in batch:
                            got[c["id"]] = asked.kinds.get(key(c["word"]))
                            rounds[c["id"]] = [r.get(key(c["word"]), {}) for r in asked.answers]
                            if key(c["word"]) in asked.open:
                                opened.append(f"run {run + 1} {c['word']} ({c['expect']})")
                answers.append(got)
                given.append(rounds)
                print(f"run {run + 1}/{args.runs} done", flush=True)
        finally:
            # GWTL #54273: never leave the model loaded for the next run in the queue.
            await client.unload(timeout=30)
    result = score(cases, answers, passes)
    result["questions"] = question_rates(cases, given)
    misses: list[dict[str, Any]] = result["misses"]
    for miss in misses:
        miss["rounds"] = given[int(miss["run"])].get(str(miss["id"]), [])
    result.update(
        {
            "part": args.part,
            "runs": args.runs,
            "batch": args.batch,
            "model": settings.decider_model,
            "prompt": f"{PROMPT}.v{args.prompt_version}",
            "cases": len(cases),
            "requests": len(latencies),
            "latency_ms_mean": round(statistics.mean(latencies)) if latencies else None,
            "latency_ms_p95": sorted(latencies)[int(0.95 * (len(latencies) - 1))]
            if latencies
            else None,
            "problems": dict(problems),
            "answers": answers,
            "given": given,
            "open": opened,
        }
    )
    (args.out / "report.json").write_text(
        json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8"
    )
    lines = [
        f"# Word kinds {result['prompt']} - part {args.part}, {args.runs} runs, "
        f"groups of {args.batch}",
        "",
        f"Model {result['model']}, {len(cases)} words, {len(latencies)} requests, "
        f"latency mean {result['latency_ms_mean']} ms / p95 {result['latency_ms_p95']} ms.",
        "",
        "| expected | answers | passed | banned | exact kind | no answer |",
        "|---|---|---|---|---|---|",
    ]
    for kind, r in result["rates"].items():
        lines.append(
            f"| {kind} | {r['total']} | {r['passed_rate']:.1%} | {r['banned_rate']:.1%} | "
            f"{r['exact_rate']:.1%} | {r['no_answer']} |"
        )
    lines += [
        "",
        "Acceptance (GWTL #54365: thing 100 % banned, own_life >= 95 % passed, elsewhere "
        f">= 97 % banned; noted words apart): {'yes' if result['accepted'] else 'NO'}",
        f"Elsewhere words that passed (runs of {args.runs}): {result['leaks'] or 'none'}"
        + (
            " - NOT MET: GWTL #54336 asked for no word in more than one run (known weakness)"
            if any(n > 1 for n in result["leaks"].values())
            else ""
        ),
        f"Unstable words (kind changed between runs): {len(result['unstable'])} "
        f"{result['unstable'][:20]}",
        "",
        "Noted words (not clean test words, GWTL #54277): "
        + "; ".join(
            f"{c['word']} ({c['note']}): " + ", ".join(str(run.get(c["id"])) for run in answers)
            for c in cases
            if c.get("note")
        ),
        "",
        "Misses: "
        + ", ".join(f"{m['word']} ({m['expect']} -> {m['got']})" for m in result["misses"][:40]),
        "",
        f"Open (counted as banned here; in the game asked again, GWTL #54393): {len(opened)} "
        f"{opened[:20]}",
        "",
        "## Per question: share answered true, per expected kind and round",
        "",
        "| expected | round | " + " | ".join(QUESTIONS) + " | no answer |",
        "|---|---|" + "---|" * (len(QUESTIONS) + 1),
    ]
    for kind, by_round in result["questions"].items():
        for rnd, q in by_round.items():
            lines.append(
                f"| {kind} | {rnd} | "
                + " | ".join(f"{float(q[x]):.1%}" for x in QUESTIONS)
                + f" | {sum(int(q[f'{x}_blank']) for x in QUESTIONS)} |"
            )
    lines += [
        "",
        "## Misses with their answers (letters o p t i = outside person touchable inner, "
        "capital = true; one group per round)",
        "",
    ]
    for m in result["misses"]:
        lines.append(
            f"- run {m['run'] + 1} {m['word']} ({m['expect']} -> {m['got']}): "
            + " / ".join(_yn(r) for r in m["rounds"])
        )
    lines.append("")
    (args.out / "report.md").write_text("\n".join(lines), encoding="utf-8")
    print("\n".join(lines))
    print("WORDKIND_ACCEPTED" if result["accepted"] else "WORDKIND_NOT_ACCEPTED")
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="glassworld_ai.wordkind_check", description=__doc__)
    parser.add_argument("--cases", type=Path, default=DEFAULT_CASES)
    parser.add_argument("--part", choices=["tune", "holdout", "all"], default="tune")
    parser.add_argument("--runs", type=int, default=5)
    parser.add_argument("--batch", type=int, default=4, help="words per request")
    parser.add_argument("--prompt-version", type=int, default=1)
    parser.add_argument("--out", type=Path, required=True)
    return asyncio.run(_main(parser.parse_args(argv)))


if __name__ == "__main__":
    sys.exit(main())
