"""A3215 PR C (GWTL #54502 no. 4): a small test set for the talk between two inhabitants
(dialogue/talk) and for the judge of unknown tries (process/judge), which had none.

    uv run python -m glassworld_ai.talk_testset dialogue --version 9 --runs 3 --out <folder>
    uv run python -m glassworld_ai.talk_testset process --version 5 --runs 3 --out <folder>

Run only inside an AMW GPU run (`amw lauf ausfuehren --schwer --gpu ...`). The cases are fixed:
each valid contract example of the kind, once per kind of thing of KINDS (the telling ones of
A3215 and some plain ones) in place of every kind it names, in German and English - 12 talks,
12 tries. Measured per answer: valid (a result at all), an id in what the model wrote (a kind of
thing as its id or read as words, obj-/inh- keys, inv_ runtime ids), a talk the word check ended
early (an unknown word), turns, retries and latency. Never prescribes what is said.
"""

from __future__ import annotations

import argparse
import asyncio
import json
import re
import statistics
import time
import uuid
from pathlib import Path
from typing import Any, cast

import httpx

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.jobs import Handler, JobFailedError
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.texts import TextCatalog
from glassworld_contracts import GenerationJob

ROOT = Path(__file__).resolve().parents[3]
EXAMPLES = ROOT / "contracts" / "examples" / "valid"
SOURCES = {
    "dialogue": ["generation-job.dialogue-elin-joro.json"],
    "process": [
        "generation-job.process-char-wood.json",
        "generation-job.process-combine-trial.json",
    ],
}
# The telling kinds of A3215 and plain ones; each case puts one of them in place of every kind.
KINDS = ["healing_herb", "flint", "pyrite", "ore_chunk", "nettle", "wild_grain"]
PLAIN = ["red_berry", "dry_wood", "clay", "reed", "shell", "hazel_bush"]
_RUN_NAMESPACE = uuid.UUID("a3215a32-15a3-415a-8215-a3215a3215a3")
KEYS = re.compile(r"\b(?:obj|inh)-\d+\b|\binv_[0-9a-f]{6,}\b")


def catalog_ids() -> list[str]:
    data = json.loads((ROOT / "content/objects/start-catalog.json").read_text("utf-8"))
    return sorted((str(t["id"]) for t in data["types"]), key=len, reverse=True)


# GWTL #54595 (1): an English case must be English throughout - the example's German thought
# made the model answer in German. Every generated text of a source in the case's language.
IN_ENGLISH = {"Die Haselnüsse schmecken heute süß.": "The hazelnuts taste sweet today."}


def _in_locale(node: Any, locale: str) -> Any:
    """Every generated text ({"locale", "text"}) of a job in `locale`; an unknown text in
    another language stops the test set, so no case is silently mixed."""
    if isinstance(node, dict):
        table = cast(dict[str, Any], node)
        if set(table) == {"locale", "text"} and table["locale"] != locale:
            if locale == "en" and table["text"] in IN_ENGLISH:
                return {"locale": "en", "text": IN_ENGLISH[table["text"]]}
            if locale == "de" and table["text"] in IN_ENGLISH.values():
                german = next(k for k, v in IN_ENGLISH.items() if v == table["text"])
                return {"locale": "de", "text": german}
            raise ValueError(f"no {locale} text for {table['text']!r}")
        return {k: _in_locale(v, locale) for k, v in table.items()}
    if isinstance(node, list):
        return [_in_locale(v, locale) for v in cast(list[Any], node)]
    return node


def cases(kind: str) -> list[dict[str, Any]]:
    """The fixed cases: per example, per kind of PLAIN + KINDS, alternating German and English;
    12 per test set."""
    ids = catalog_ids()
    sources = SOURCES[kind]
    chosen = [k for pair in zip(KINDS, PLAIN, strict=True) for k in pair]
    per = 12 // len(sources)
    found: list[dict[str, Any]] = []
    for source in sources:
        raw = (EXAMPLES / source).read_text("utf-8")
        for n, thing in enumerate(chosen[:per]):
            text = raw
            for type_id in ids:
                text = re.sub(rf'"{type_id}(_v[0-9a-f]{{12}})?"', rf'"{thing}\1"', text)
            locale = "de" if n % 2 == 0 else "en"
            job = _in_locale(json.loads(text), locale)
            job["display_locale"] = locale
            found.append(
                {
                    "id": f"{source.split('.')[1]}-{thing}-{job['display_locale']}",
                    "thing": thing,
                    "job": job,
                }
            )
    return found


def leaked(text: str, ids: list[str]) -> list[str]:
    """Ids in what the model wrote: any id with an underscore as it is, a telling kind (KINDS)
    also read as words ('healing herb'), and obj-/inh-/inv_ keys. A plain kind read as words
    is its display name ('red berry') and no leak."""
    low = text.lower()
    raw = [t for t in ids if "_" in t and re.search(rf"\b{t}\b", low)]
    told = [t for t in KINDS if re.search(rf"\b{t.replace('_', '[ _]')}\b", low)]
    return sorted(set(raw) | set(told) | set(KEYS.findall(text)))


def _texts_of(result: dict[str, Any]) -> str:
    """Everything the model wrote that a result carries (turn texts, a rationale, notes)."""
    found: list[str] = []

    def walk(value: Any, key: str = "") -> None:
        if isinstance(value, dict):
            for k, v in cast(dict[str, Any], value).items():
                walk(v, k)
        elif isinstance(value, list):
            for v in cast(list[Any], value):
                walk(v, key)
        elif isinstance(value, str) and key in ("text", "rationale", "note", "thought", "said"):
            found.append(value)

    walk(result)
    return "\n".join(found)


def _handler(kind: str, version: int, client: OllamaClient, log: CallLog) -> Handler:
    settings = load_settings()
    texts = TextCatalog.load(settings.content_dir / "i18n")
    call = ModelCallSettings(
        temperature=settings.temperature,
        num_ctx=settings.num_ctx,
        max_retries=settings.max_retries,
        call_timeout_s=settings.question_call_timeout_s,
    )
    queue = ModelQueue(settings.queue_size)
    if kind == "dialogue":
        from glassworld_ai.dialogue import OllamaDialogues
        from glassworld_ai.safety import TextGuard
        from glassworld_ai.vocabulary import Vocabulary

        return OllamaDialogues(
            client=client,
            queue=queue,
            template=load_prompt(settings.prompts_dir, settings.dialogue_prompt, version),
            settings=call,
            log=log,
            guard=TextGuard.from_file(settings.content_dir / "safety" / "rules.json"),
            texts=texts,
            quiet=Vocabulary.load(settings.content_dir / "vocabulary").silent_when_false,
        )
    from glassworld_ai.process.judge import JudgeContext, OllamaProcesses, guard_settings
    from glassworld_ai.vocabulary import Vocabulary

    template = load_prompt(settings.prompts_dir, settings.process_prompt, version)
    context = JudgeContext(
        settings.content_dir,
        Vocabulary.load(settings.content_dir / "vocabulary"),
        guard_settings(template),
        combine=template.settings.get("combine") is True,
        physics_from_data=template.settings.get("physics_from_data") is True,
        neutral_order=template.settings.get("neutral_order") is True,
        prompt_settings=template.settings,
        texts=texts,
    )
    return OllamaProcesses(
        client=client, queue=queue, template=template, context=context, settings=call, log=log
    )


async def run(kind: str, version: int, runs: int, out: Path) -> list[dict[str, Any]]:
    settings = load_settings()
    ids = catalog_ids()
    rows: list[dict[str, Any]] = []
    log = CallLog(out / "calls.jsonl")
    async with httpx.AsyncClient() as http:
        client = OllamaClient(
            str(settings.ollama_url),
            settings.decider_model,
            http,
            settings.keep_alive,
            num_ctx=settings.num_ctx,  # A3268: warm-up loads as the calls
        )
        try:
            await client.warm_up(timeout=300)
            handler = _handler(kind, version, client, log)
            for run_no in range(runs):
                for case in cases(kind):
                    data = dict(case["job"])
                    data["seed"] = (int(data.get("seed", 0)) + run_no * 7919) % 2_147_483_648
                    data["request_id"] = str(uuid.uuid5(_RUN_NAMESPACE, f"{case['id']}/{run_no}"))
                    job = GenerationJob.model_validate(data)
                    started = time.monotonic()
                    row: dict[str, Any] = {
                        "case": case["id"],
                        "run": run_no,
                        "locale": data["display_locale"],
                    }
                    try:
                        outcome = await handler(job)
                        written = _texts_of(dict(outcome.result))
                        dialogue = cast(dict[str, Any], dict(outcome.result).get("dialogue") or {})
                        row |= {
                            "valid": True,
                            "attempts": outcome.attempts,
                            "leaked": leaked(written, ids),
                            "turns": len(dialogue.get("turns") or [])
                            if kind == "dialogue"
                            else None,
                            "written": written[:600],
                        }
                    except JobFailedError as error:
                        row |= {
                            "valid": False,
                            "error": f"{error.code}: {error}"[:300],
                            "leaked": [],
                        }
                    row["latency_ms"] = int((time.monotonic() - started) * 1000)
                    rows.append(row)
                    print(kind, case["id"], run_no, row["valid"], row["leaked"], flush=True)
        finally:
            await client.unload(timeout=30)
    # why a talk ended early is in the call log's detail (A1735); 'unknown:' is the word check
    ended = [r for r in log.read() if "unknown:" in str(r.get("detail") or "")]
    by_id = {str(r.get("request_id")): r for r in ended}
    for row in rows:
        rid = str(uuid.uuid5(_RUN_NAMESPACE, f"{row['case']}/{row['run']}"))
        row["word_check_ended"] = rid in by_id
    return rows


def summarize(rows: list[dict[str, Any]], kind: str, version: int) -> dict[str, Any]:
    total = len(rows)
    valid = sum(1 for r in rows if r["valid"])
    latencies = [r["latency_ms"] for r in rows if r["valid"]]
    return {
        "kind": kind,
        "version": version,
        "answers": total,
        # GWTL #54520: every case with several seeds - one run per seed
        "cases": len({r["case"] for r in rows}),
        "runs_per_case": len({r["run"] for r in rows}),
        "valid": valid,
        "valid_rate": round(valid / total, 3) if total else 0.0,
        "with_id": sum(1 for r in rows if r["leaked"]),
        "ids_seen": sorted({i for r in rows for i in r["leaked"]}),
        "word_check_ended": sum(1 for r in rows if r.get("word_check_ended")),
        # GWTL #54595 (1): 'valid' counts an empty talk too - empty ones and lines per talk apart.
        "empty": sum(1 for r in rows if r["valid"] and r.get("turns") == 0)
        if kind == "dialogue"
        else None,
        "lines_per_talk": round(statistics.mean(r["turns"] for r in rows if r.get("turns")), 2)
        if kind == "dialogue" and any(r.get("turns") for r in rows)
        else None,
        "mean_turns": round(
            statistics.mean(r["turns"] for r in rows if r.get("turns") is not None), 2
        )
        if kind == "dialogue" and any(r.get("turns") is not None for r in rows)
        else None,
        "latency_p50_ms": int(statistics.median(latencies)) if latencies else None,
        "by_locale": {
            loc: f"{sum(1 for r in rows if r['locale'] == loc and r['valid'])}/"
            f"{sum(1 for r in rows if r['locale'] == loc)}"
            for loc in ("de", "en")
        },
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0] if __doc__ else None)
    parser.add_argument("kind", choices=sorted(SOURCES))
    parser.add_argument("--version", type=int, required=True)
    parser.add_argument("--runs", type=int, default=3, help="seeds per case (at least 3)")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args(argv)
    out: Path = args.out
    out.mkdir(parents=True, exist_ok=True)
    rows = asyncio.run(run(args.kind, args.version, args.runs, out))
    summary = summarize(rows, args.kind, args.version)
    (out / "report.json").write_text(
        json.dumps({"summary": summary, "rows": rows}, ensure_ascii=False, indent=1), "utf-8"
    )
    lines = [f"# {args.kind} v{args.version}: {summary['valid']}/{summary['answers']} valid", ""]
    lines += [f"- {k}: {v}" for k, v in summary.items()]
    (out / "report.md").write_text("\n".join(lines) + "\n", "utf-8")
    print("\n".join(lines), flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
