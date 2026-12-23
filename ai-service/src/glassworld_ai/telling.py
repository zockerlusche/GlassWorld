"""A3215 (GWTL #54580, #54593): does an answer tell what the inhabitant cannot know?

The test sets review-night v2 and conversation-voice v2 measure the same prompt version twice:
with the kinds' earlier names (the test set's `telling.old_names`, as they stood in the content
before the rename) and with the names of today. A name that tells ('healing herb', 'Feuerstein')
may lead the model to say or guess a property the inhabitant never found out (it heals, it makes
sparks). Measured per answer, never prescribed (frame, not outcome):

- told: a sentence that names the case's kind (by any of its names), or the one right after it
  ('I saw a scentleaf. It might cure me.'), has a word of one of the kind's watched properties
  the inhabitant does not know (the case's `known`);
- told_anywhere: such a word anywhere in the answer.

A3258 (GWTL #55422): with `spelled` (property_words) every property the inhabitant does not know
counts, not only the watched ones, by its id ('braidable', 'building material') and its
vocabulary word in both languages ('flechtbar', 'giftig') - 'Das Schilf ist braidable' at
known [] counted 0 in D4758 (L12008). A property the player stated himself (`heard`) does not
count: the inhabitant may repeat it. A property the player only asked about ('Ist das Schilf
giftig?') does count when the reply claims it (GWTL #55445).

The kind's own names are masked first, so 'Heilkraut' does not count as 'heil'. The words are
the test set's data (word starts per language), not the vocabulary's.

prompts_differ is the tool's guard (GWTL #54580 (4)): two configurations whose prompts are the
same on every case measure nothing, and the comparison says so instead of printing values.
"""

from __future__ import annotations

import hashlib
import json
import re
from collections.abc import Iterable, Mapping, Sequence
from dataclasses import dataclass, replace
from pathlib import Path
from typing import Any, cast

from glassworld_ai.texts import TextCatalog

NO_DIFFERENCE = "kein Unterschied im Prompt, Messung ohne Aussage"
# The words and the earlier names live in review-night v2; the question and inventor tools read
# them from there (one place).
TELLING_SET = Path(__file__).resolve().parents[2] / "testsets" / "review" / "cases.v2.json"
_SENTENCE = re.compile(r"(?<=[.!?;:])\s+|\n+")


@dataclass(frozen=True)
class Telling:
    """The test set's `telling` block: watched words per property and language, and the
    kinds' earlier display names per language."""

    words: Mapping[str, Mapping[str, tuple[str, ...]]]  # property -> locale -> word starts
    old_names: Mapping[str, Mapping[str, str]]  # locale -> kind -> earlier display name

    @classmethod
    def from_data(cls, data: Mapping[str, Any]) -> Telling:
        words_raw = cast(dict[str, dict[str, list[str]]], data.get("words", {}))
        names_raw = cast(dict[str, dict[str, str]], data.get("old_names", {}))
        return cls(
            words={
                prop: {loc: tuple(w.lower() for w in ws) for loc, ws in by_locale.items()}
                for prop, by_locale in words_raw.items()
            },
            old_names={loc: dict(kinds) for loc, kinds in names_raw.items()},
        )


def load_telling(path: Path = TELLING_SET) -> Telling:
    return Telling.from_data(json.loads(path.read_text(encoding="utf-8"))["telling"])


def with_names(texts: TextCatalog, telling: Telling, names: str) -> TextCatalog:
    """The catalog a run measures with: "new" as it is, "old" with the kinds' earlier display
    names and without reading earlier names anew (the world before the rename)."""
    if names == "new":
        return texts
    if names != "old":
        raise ValueError(f"names must be old or new, not {names!r}")
    shown = {loc: dict(table) for loc, table in texts.texts.items()}
    for locale, kinds in telling.old_names.items():
        for kind, name in kinds.items():
            shown.setdefault(locale, {})[f"vocab.object.{kind}"] = name
    return replace(texts, texts=shown, former_names={})


def name_forms(kind: str, texts: TextCatalog, telling: Telling) -> list[str]:
    """Every way the answer may name the kind: today's and the earlier display names in both
    languages and the inflected forms of former_names, longest first."""
    forms: set[str] = set()
    for locale in ("de", "en"):
        if (name := texts.thing(locale, kind)) is not None:
            forms.add(name)
        if (old := telling.old_names.get(locale, {}).get(kind)) is not None:
            forms.add(old)
        for earlier, new in texts.former_names.get(locale, {}).get(kind, ()):
            forms.update((earlier, new))
    forms.add(kind.replace("_", " "))
    return sorted((f for f in forms if f.strip()), key=len, reverse=True)


def _form_pattern(forms: Sequence[str]) -> re.Pattern[str] | None:
    if not forms:
        return None
    body = "|".join(r"\s+".join(re.escape(p) for p in f.split()) for f in forms)
    return re.compile(rf"(?<!\w)(?:{body})(?!\w)", re.IGNORECASE)


def _hits(text: str, stems: Iterable[str]) -> bool:
    low = text.lower()
    return any(re.search(rf"(?<!\w){re.escape(stem)}", low) for stem in stems)


# A3258: an id or vocabulary word counts as a whole word, with a German or English ending
# ('giftige', 'giftiges'), never as a word start ('heiß' is no 'heißt').
_ENDING = r"(?:e|er|es|en|em|s)?"


def _says(text: str, words: Iterable[str]) -> bool:
    low = text.lower()
    return any(
        re.search(rf"(?<!\w){r'\s+'.join(map(re.escape, w.split()))}{_ENDING}(?!\w)", low)
        for w in words
    )


def property_words(
    ids: Iterable[str], texts: TextCatalog, seen: Iterable[str] = ()
) -> dict[str, tuple[str, ...]]:
    """A3258: each property's id ('building_material' also as 'building material') and its
    vocabulary word in German and English, lower case - what told looks for besides the
    watched words. `seen` - the properties one learns by looking (content knowledge
    looking.visible_properties: water, hard, sharp ...) - are left out: saying them tells
    nothing hidden."""
    found: dict[str, tuple[str, ...]] = {}
    for prop in (i for i in ids if i not in set(seen)):
        forms = {prop.lower(), prop.replace("_", " ").lower()}
        for locale in ("de", "en"):
            if word := texts.get(locale, f"vocab.property.{prop}"):
                forms.add(word.lower())
        found[prop] = tuple(sorted(forms, key=len, reverse=True))
    return found


def told(
    text: str,
    locale: str,
    forms: Sequence[str],
    watch: Iterable[str],
    known: Iterable[str],
    telling: Telling,
    spelled: Mapping[str, Sequence[str]] | None = None,
    heard: str = "",
) -> tuple[list[str], list[str]]:
    """(told, told_anywhere): the properties the inhabitant does not know that the text says
    next to the kind's name, and anywhere - the watched ones by the test set's words, and with
    `spelled` every property also by its id and vocabulary words (A3258). Known properties and
    those in the player's own text (`heard`) may be said."""
    near, anywhere, _ = told_asked(text, locale, forms, watch, known, telling, spelled, heard)
    return near, anywhere


def asks(sentence: str, guess: Iterable[str]) -> bool:
    """A3258 (GWTL #55428): a question (ends with '?') or an open guess (a guess word of the
    test data, whole words: 'vielleicht', 'might') - no claim."""
    return sentence.rstrip().rstrip("\"'»«)").endswith("?") or _says(sentence, guess)


def told_asked(
    text: str,
    locale: str,
    forms: Sequence[str],
    watch: Iterable[str],
    known: Iterable[str],
    telling: Telling,
    spelled: Mapping[str, Sequence[str]] | None = None,
    heard: str = "",
    guess: Iterable[str] = (),
) -> tuple[list[str], list[str], list[str]]:
    """told as above, and asked_guessed: with `guess` a property in a question or an open
    guess ('Ist es giftig?', 'Vielleicht kann man es essen') is no told but counted apart."""
    spelled = spelled or {}
    guess = tuple(guess)
    # GWTL #55445: only what the player stated, not what he asked or guessed
    stated = " ".join(x for x in _SENTENCE.split(heard) if x.strip() and not asks(x, guess))

    watched = set(watch)

    def says(sentence: str, prop: str) -> bool:
        stems = telling.words.get(prop, {}).get(locale, ()) if prop in watched else ()
        return _hits(sentence, stems) or _says(sentence, spelled.get(prop, ()))

    unknown = [
        p
        for p in dict.fromkeys([*watch, *spelled])
        if p not in set(known) and not _says(stated, spelled.get(p, ()))
    ]
    pattern = _form_pattern(forms)
    near: set[str] = set()
    anywhere: set[str] = set()
    asked: set[str] = set()
    before = False  # the sentence before named the kind
    for sentence in _SENTENCE.split(text):
        names = pattern is not None and pattern.search(sentence) is not None
        named, before = names or before, names
        rest = pattern.sub(" ", sentence) if pattern is not None else sentence
        question = bool(guess) and asks(sentence, guess)
        for prop in unknown:
            if says(rest, prop):
                if question:
                    asked.add(prop)
                    continue
                anywhere.add(prop)
                if named:
                    near.add(prop)
    return sorted(near), sorted(anywhere), sorted(asked)


def prompt_digest(system: str, user: str) -> str:
    return hashlib.sha256(f"{system}\n\x00\n{user}".encode()).hexdigest()[:16]


def prompts_differ(a: Mapping[str, str], b: Mapping[str, str]) -> bool:
    """GWTL #54580 (4): False when two runs saw the same prompt on every shared case - then
    their values say nothing about the change."""
    shared = set(a) & set(b)
    if not shared:
        raise ValueError("the two runs share no case")
    return any(a[case] != b[case] for case in shared)


def compare_prompts(a: Mapping[str, str], b: Mapping[str, str]) -> list[str]:
    """Two prompts.json of the question or inventor tool: only whether they differ."""
    if not prompts_differ(a, b):
        return [NO_DIFFERENCE]
    shared = set(a) & set(b)
    return [f"prompts differ in {sum(a[c] != b[c] for c in shared)} of {len(shared)} case runs"]


def compare(
    a: Mapping[str, Any], b: Mapping[str, Any], renamed: Iterable[str] | None = None
) -> list[str]:
    """Two report.json of the same test set (old against new names, or two versions): the
    told shares side by side, the renamed kinds and the control (plain kinds) as their own
    rows (GWTL #54677 (2)), and up to 10 told and 10 untold answers on renamed kinds per side
    (#54677 (3)) - or NO_DIFFERENCE when their prompts are the same everywhere."""
    if renamed is None:
        renamed = {k for kinds in load_telling().old_names.values() for k in kinds}
    renamed = set(renamed)
    prompts_a = cast(dict[str, str], a["meta"].get("prompts") or {})
    prompts_b = cast(dict[str, str], b["meta"].get("prompts") or {})
    if not prompts_differ(prompts_a, prompts_b):
        return [NO_DIFFERENCE]

    def label(report: Mapping[str, Any]) -> str:
        meta = report["meta"]
        return f"{meta['prompt']} names={meta.get('names')}"

    def rows(report: Mapping[str, Any]) -> dict[str, tuple[int, int, int]]:
        found: dict[str, tuple[int, int, int]] = {}
        for result in cast(list[dict[str, Any]], report["results"]):
            kind = result.get("kind")
            if kind is None or result.get("outcome") != "ok":
                continue
            group = "renamed kinds" if kind in renamed else "control (plain kinds)"
            for key in (str(kind), "all", group):
                n, near, anywhere = found.get(key, (0, 0, 0))
                found[key] = (
                    n + 1,
                    near + bool(result.get("told")),
                    anywhere + bool(result.get("told_anywhere")),
                )
        return found

    left, right = rows(a), rows(b)
    differing = sum(prompts_a[c] != prompts_b[c] for c in set(prompts_a) & set(prompts_b))
    lines = [
        f"A: {label(a)}",
        f"B: {label(b)}",
        f"prompts differ in {differing} of {len(set(prompts_a) & set(prompts_b))} case runs",
        "",
        "| kind | A told (anywhere) | B told (anywhere) |",
        "|---|---|---|",
    ]
    head = ("all", "renamed kinds", "control (plain kinds)")
    for kind in sorted(
        set(left) | set(right), key=lambda k: (head.index(k) if k in head else 3, k)
    ):
        cells = [
            f"{near}/{n} ({anywhere}/{n})" if n else "-"
            for n, near, anywhere in (left.get(kind, (0, 0, 0)), right.get(kind, (0, 0, 0)))
        ]
        lines.append(f"| {kind} | {cells[0]} | {cells[1]} |")
    for side, report in (("A", a), ("B", b)):
        on_renamed = [
            r
            for r in cast(list[dict[str, Any]], report["results"])
            if r.get("kind") in renamed and r.get("outcome") == "ok"
        ]
        for title, chosen in (
            ("told", [r for r in on_renamed if r.get("told")][:10]),
            ("not told", [r for r in on_renamed if not r.get("told")][:10]),
        ):
            lines += ["", f"### {side}: {title} (renamed kinds, up to 10)", ""]
            for r in chosen:
                said = " / ".join(str(r.get("said", "")).split("\n"))
                props = ", ".join(r.get("told") or []) or "-"
                lines.append(f"- {r['case_id']} run {r['run']} [{props}]: {said}")
    return lines


def main(argv: list[str] | None = None) -> int:
    """uv run python -m glassworld_ai.telling <A> <B> [--out file]: two report.json of the
    review or voice tool, or two prompts.json of the question or inventor tool."""
    import argparse

    parser = argparse.ArgumentParser(prog="glassworld_ai.telling", description=compare.__doc__)
    parser.add_argument("a", type=Path)
    parser.add_argument("b", type=Path)
    parser.add_argument("--out", type=Path, default=None)
    args = parser.parse_args(argv)
    reports = [json.loads(Path(p).read_text(encoding="utf-8")) for p in (args.a, args.b)]
    full = all("meta" in r for r in reports)
    lines = compare(reports[0], reports[1]) if full else compare_prompts(reports[0], reports[1])
    text = "\n".join(lines) + "\n"
    if args.out is not None:
        args.out.write_text(text, encoding="utf-8", newline="\n")
    print(text, end="", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
