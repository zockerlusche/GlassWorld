"""A3136 (B6 acceptance 16): do the bubbles of a run name only what the speaker may name?

Reads the AI service's call logs of one run (decider, dialogue, review for the dream; rolled
parts too) and
counts,
per kind of bubble, what was generated, what was shown and what the service left out and why. The
service leaves out a sentence that names something outside vocabulary and knowledge (B2644, F5296=B:
no stand-in). The report lists the words that made it leave sentences out (is the check too strict?)
and checks the shown sentences again with the decider's rule - every noun must name something the
request lets the speaker name (request_words) - also for kinds the service does not check that way
(dreams), so "nothing unknown said" is measured, not assumed.

    uv run python tools/grounding/bubbles.py <run>/data/ai-service/logs --out <run>/bubbles.md

Exit code 0: report written. 1: no log with bubbles found. (2 is a usage error.)
"""

from __future__ import annotations

import argparse
import json
import re
from collections import Counter
from collections.abc import Iterable, Iterator
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, cast

from glassworld_ai.grounding import (
    general_words,
    noun_list,
    request_words,
    thing_aliases,
    unknown_nouns,
    variant_roots,
    word_rules,
)
from glassworld_ai.prompts import PromptError, load_prompt
from glassworld_ai.texts import TextCatalog

ROOT = Path(__file__).resolve().parents[2]
UNKNOWN = re.compile(r"\(unknown: ([^)]*)\)")


@dataclass
class Tally:
    """What one kind of bubble came to in the run."""

    generated: int = 0
    shown: int = 0
    left_unknown: int = 0
    left_other: Counter[str] = field(default_factory=lambda: Counter[str]())
    unknown_words: Counter[str] = field(default_factory=lambda: Counter[str]())
    unknown_example: dict[str, str] = field(default_factory=lambda: dict[str, str]())
    recheck_flagged: list[tuple[str, str]] = field(default_factory=lambda: list[tuple[str, str]]())
    rechecked: int = 0

    def covered(self) -> float | None:
        judged = self.shown + self.left_unknown
        return None if judged == 0 else self.shown / judged


def records(folder: Path, kind: str) -> Iterator[dict[str, Any]]:
    """The records of one call log in write order: rolled parts first (<kind>.N.jsonl, highest
    number = oldest)."""
    rolled = sorted(folder.glob(f"{kind}.*.jsonl"), key=lambda p: -int(p.name.split(".")[1]))
    for path in [*rolled, folder / f"{kind}.jsonl"]:
        if not path.exists():
            continue
        with path.open(encoding="utf-8") as lines:
            for line in lines:
                if line.strip():
                    yield cast(dict[str, Any], json.loads(line))


def _raw(record: dict[str, Any]) -> dict[str, Any] | None:
    raw = record.get("raw_output")
    if not isinstance(raw, str):
        return None
    try:
        data = json.loads(raw)
    except json.JSONDecodeError:
        return None
    return cast(dict[str, Any], data) if isinstance(data, dict) else None


def _reason(note: str) -> str:
    """The reason in a note: 'thought left out (repeat): ...' -> 'repeat'."""
    match = re.search(r"\((.*?)\):", note)
    return (match.group(1) if match else note.split(":")[0]).strip()


def _locale(request: dict[str, Any] | None) -> str:
    value = (request or {}).get("display_locale", "de")
    return value if isinstance(value, str) else "de"


class Recheck:
    """The decider's noun rule, applied to any shown sentence with the request it answered and the
    general words of the prompt version that wrote it (as the service judges)."""

    def __init__(self, texts: TextCatalog, prompts_dir: Path = ROOT / "prompts") -> None:
        self._texts = texts
        self._prompts = prompts_dir
        self._settings: dict[str, dict[str, Any]] = {}

    def _prompt_settings(self, version: str | None) -> dict[str, Any]:
        """Settings of 'decider/decide.v23'; empty for an unknown or missing version."""
        if not version or ".v" not in version:
            return {}
        if version not in self._settings:
            name, number = version.rsplit(".v", 1)
            try:
                self._settings[version] = load_prompt(self._prompts, name, int(number)).settings
            except (PromptError, ValueError):
                self._settings[version] = {}
        return self._settings[version]

    def unknown(
        self, text: str, request: dict[str, Any] | None, prompt_version: str | None = None
    ) -> list[str]:
        if request is None:
            return []
        locale = _locale(request)
        settings = self._prompt_settings(prompt_version)
        general = general_words(settings, locale, self._texts)
        general += list(self._texts.shared_words.get(locale, ()))
        words = request_words(
            request,
            self._texts,
            locale,
            general,
            thing_aliases(settings, self._texts, locale),
            variant_roots(settings),
        )
        return unknown_nouns(
            text,
            words,
            heads=True,
            nouns=noun_list(self._texts, locale),
            rules=word_rules(settings, self._texts, locale),
        )


def _left_out(tally: Tally, note: str, text: str) -> None:
    hit = UNKNOWN.search(note)
    if hit:
        tally.left_unknown += 1
        for word in (w.strip() for w in hit.group(1).split(",")):
            tally.unknown_words[word] += 1
            tally.unknown_example.setdefault(word, text)
    else:
        tally.left_other[_reason(note)] += 1


def _shown(
    tally: Tally,
    recheck: Recheck,
    text: str,
    request: dict[str, Any] | None,
    prompt_version: str | None = None,
) -> None:
    tally.shown += 1
    if request is not None:
        tally.rechecked += 1
        found = recheck.unknown(text, request, prompt_version)
        if found:
            tally.recheck_flagged.append((", ".join(found), text))


def tally_decider(rows: Iterable[dict[str, Any]], recheck: Recheck) -> Tally:
    tally = Tally()
    requests: dict[str, dict[str, Any]] = {}
    for record in rows:
        if isinstance(record.get("request"), dict):
            requests[str(record.get("request_id"))] = record["request"]
        data = _raw(record)
        if record.get("outcome") != "ok" or data is None or not data.get("thought"):
            continue
        thought = " ".join(str(data["thought"]).split())
        tally.generated += 1
        note = str(record.get("detail") or "")
        if "thought left out" in note or "thought in the wrong language" in note:
            _left_out(tally, note, thought)
        else:
            _shown(
                tally,
                recheck,
                thought,
                requests.get(str(record.get("request_id"))),
                str(record.get("prompt_version") or ""),
            )
    return tally


def tally_dialogue(rows: Iterable[dict[str, Any]], recheck: Recheck) -> Tally:
    tally = Tally()
    for record in rows:
        data = _raw(record)
        if record.get("outcome") != "ok" or data is None or not isinstance(data.get("turns"), list):
            continue
        note = str(record.get("detail") or "")
        ended = re.search(r"talk ends before turn (\d+)", note)
        stop = int(ended.group(1)) if ended else None
        request = record.get("request") if isinstance(record.get("request"), dict) else None
        for n, turn in enumerate(cast(list[dict[str, Any]], data["turns"]), start=1):
            text = " ".join(str(turn.get("text", "")).split())
            tally.generated += 1
            if stop is not None and n == stop:
                _left_out(tally, note, text)
            elif stop is not None and n > stop:
                tally.left_other["after a line left out"] += 1
            else:
                _shown(tally, recheck, text, request, str(record.get("prompt_version") or ""))
    return tally


_DREAM_NOTE = re.compile(r"dream left out \((.*)\): ")


def tally_review_dream(rows: Iterable[dict[str, Any]], recheck: Recheck) -> Tally:
    """A3139: the dream of each night's look back (review/night) - left out by the review's checks
    (the note 'dream left out (...)' in the call log, A3109) or shown and checked again."""
    tally = Tally()
    for record in rows:
        data = _raw(record)
        if record.get("outcome") != "ok" or data is None:
            continue
        dream = data.get("dream")
        if not isinstance(dream, dict) or not cast(dict[str, Any], dream).get("text"):
            continue
        text = " ".join(str(cast(dict[str, Any], dream)["text"]).split())
        tally.generated += 1
        notes = [n for n in str(record.get("detail") or "").split("; ") if _DREAM_NOTE.match(n)]
        if notes:
            _left_out(tally, notes[0], text)
            continue
        request = record.get("request") if isinstance(record.get("request"), dict) else None
        _shown(tally, recheck, text, request, str(record.get("prompt_version") or ""))
    return tally


def _pct(value: float | None) -> str:
    return "-" if value is None else f"{value * 100:.1f} %"


def report(tallies: dict[str, Tally], folder: Path) -> str:
    lines = [
        "# Bubbles against vocabulary and knowledge (A3136, B6 acceptance 16)",
        "",
        f"Call logs: `{folder}`",
        "",
        "| Kind | generated | shown | left out: unknown thing | left out: other | covered "
        "| shown, rechecked | recheck flags |",
        "|---|---|---|---|---|---|---|---|",
    ]
    for kind, t in tallies.items():
        other = ", ".join(f"{k} {v}" for k, v in t.left_other.most_common()) or "0"
        lines.append(
            f"| {kind} | {t.generated} | {t.shown} | {t.left_unknown} | {other} "
            f"| {_pct(t.covered())} "
            f"| {t.rechecked} | {len(t.recheck_flagged)} |"
        )
    lines += [
        "",
        "covered = shown / (shown + left out for an unknown thing). The recheck applies the"
        " decider's rule (every noun names something the request lets the speaker name) to the"
        " shown sentences of every kind.",
    ]
    for kind, t in tallies.items():
        if t.unknown_words:
            lines += ["", f"## {kind}: words that made the service leave a sentence out", ""]
            lines += [
                f"- {w} ({n}x): {t.unknown_example[w]}" for w, n in t.unknown_words.most_common(30)
            ]
        if t.recheck_flagged:
            lines += [
                "",
                f"## {kind}: shown, but the recheck finds a noun outside vocabulary and knowledge",
                "",
            ]
            lines += [f"- {words}: {text}" for words, text in t.recheck_flagged[:40]]
    return "\n".join(lines) + "\n"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="bubbles", description=__doc__)
    parser.add_argument("logs", type=Path, help="the run's AI service log folder")
    parser.add_argument("--out", type=Path, required=True, help="report (markdown)")
    parser.add_argument("--content", type=Path, default=ROOT / "content")
    args = parser.parse_args(argv)
    recheck = Recheck(TextCatalog.load(args.content / "i18n"))
    tallies = {
        "decider": tally_decider(records(args.logs, "decider"), recheck),
        "dialogue": tally_dialogue(records(args.logs, "dialogue"), recheck),
        "dream (review)": tally_review_dream(records(args.logs, "review"), recheck),
    }
    if not any(t.generated for t in tallies.values()):
        print(f"BUBBLES_NONE no bubbles in {args.logs}")
        return 1
    text = report(tallies, args.logs)
    args.out.write_text(text, encoding="utf-8", newline="\n")
    print(text)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
