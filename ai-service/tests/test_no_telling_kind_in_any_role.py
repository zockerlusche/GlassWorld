"""GWTL #54982 (A3215 follow-up): no active AI role shows the id of a renamed kind of thing - in
the rendered prompt or in the answer schema. Every valid contract example of each role (config.toml)
gets its kinds of things swapped for the renamed ones (healing_herb, flint, ...) and one belief, one
memory and one habit about a renamed kind more. Inventor v11 still wrote 'flint is edible' in its
knowledge after #872; the earlier guards built their own cases and did not see it.

The decider and the conversation answer with object keys ([obj-...]) and the names the speaker sees;
their schemas name no kind of thing, so only their prompts are checked."""

from __future__ import annotations

import copy
import json
import re
from collections.abc import Callable
from pathlib import Path
from typing import Any, cast

import pytest

from glassworld_ai.config import load_settings
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import humanize
from glassworld_contracts import ConversationRequest, DecisionRequest, GenerationJob

REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "contracts/examples/valid"
CONTENT = REPO / "content"
SETTINGS = load_settings(REPO / "ai-service/config.toml")
TEXTS = TextCatalog.load(CONTENT / "i18n")
VOCAB = Vocabulary.load(CONTENT / "vocabulary")
# The renamed kinds whose id tells what they do (waterhole was renamed in German only).
TELLING = ("healing_herb", "flint", "pyrite", "ore_chunk", "nettle", "wild_grain")
KINDS = {
    key.removeprefix("vocab.object.")
    for key in TEXTS.texts["en"]
    if key.startswith("vocab.object.")
}

Built = tuple[list[str], list[dict[str, Any]]]  # rendered texts, answer schemas


def _active(setting: str) -> PromptTemplate:
    return load_prompt(
        SETTINGS.prompts_dir,
        getattr(SETTINGS, f"{setting}_prompt"),
        getattr(SETTINGS, f"{setting}_prompt_version"),
    )


def _type(kind: str) -> dict[str, str]:
    return {"kind": "type", "id": kind}


# Where an example names a kind of thing that is not in the start catalog (clay_lump, apple_tree).
TYPE_KEYS = ("type", "type_id", "material")
TYPE_LISTS = ("sees", "materials")  # not "candidates": the judge's are processes (GWTL #55009)


def _kinds_in(node: Any) -> set[str]:
    """The kinds of things an example names by their place: a type field, a list of kinds, a
    subject or 'about' of kind type. Inventions (inv_...) keep their runtime ids."""
    found: set[str] = set()
    if isinstance(node, dict):
        item = cast(dict[str, Any], node)
        if item.get("kind") == "type" and isinstance(item.get("id"), str):
            found.add(item["id"])
        for key, value in item.items():
            if key in TYPE_KEYS and isinstance(value, str):
                found.add(value)
            if key in TYPE_LISTS and isinstance(value, list):
                found |= {v for v in cast(list[Any], value) if isinstance(v, str)}
            found |= _kinds_in(value)
    elif isinstance(node, list):
        for value in cast(list[Any], node):
            found |= _kinds_in(value)
    return {k for k in found if not k.startswith("inv_")}


# A field of a request that is called like a kind of thing (the known dead, the body): a key of this
# name is the field, not the kind.
FIELDS = {"departed"}


def swapped(raw: str) -> str:
    """Every kind of thing of the example becomes a renamed one (in the order they first appear);
    every belief list, memory and habit list gets one entry about a renamed kind more."""
    data: Any = json.loads(raw)
    mapping: dict[str, str] = {}
    kinds = set(KINDS) | _kinds_in(data)

    def kind(value: str) -> str:
        if value not in kinds or value in TELLING:
            return value
        return mapping.setdefault(value, TELLING[len(mapping) % len(TELLING)])

    def swap(node: Any) -> Any:
        if isinstance(node, dict):
            return {k if k in FIELDS else kind(k): swap(v) for k, v in node.items()}  # pyright: ignore[reportUnknownVariableType, reportUnknownArgumentType]
        if isinstance(node, list):
            return [swap(v) for v in node]  # pyright: ignore[reportUnknownVariableType]
        return kind(node) if isinstance(node, str) else node

    def add(node: Any) -> None:
        if isinstance(node, dict):
            for key, value in list(node.items()):  # pyright: ignore[reportUnknownArgumentType, reportUnknownVariableType]
                if key == "knowledge" and isinstance(value, list):
                    entries = cast(list[dict[str, Any]], value)
                    belief: dict[str, Any] = (
                        copy.deepcopy(entries[0])
                        if entries
                        else {
                            "property": "edible",
                            "value": True,
                            "confidence": 0.9,
                            "source": "experienced",
                            "told_by": None,
                            "tick": 1,
                        }
                    )
                    belief["subject"] = _type("healing_herb")
                    belief.pop("label", None)
                    value.append(belief)  # pyright: ignore[reportUnknownMemberType]
                elif key == "recent" and isinstance(value, list):
                    value.append({"tick": 1, "kind": "was_told", "about": _type("nettle")})  # pyright: ignore[reportUnknownMemberType]
                elif key == "habits" and isinstance(value, list):
                    value.append(  # pyright: ignore[reportUnknownMemberType]
                        {
                            "action": "drink",
                            "time_of_day": "day",
                            "about": _type("wild_grain"),
                            "strength": 0.3,
                        }
                    )
                add(value)
        elif isinstance(node, list):
            for value in node:  # pyright: ignore[reportUnknownVariableType]
                add(value)

    data = swap(data)
    add(data)
    return json.dumps(data, ensure_ascii=False)


def _job(raw: str) -> GenerationJob:
    return GenerationJob.model_validate_json(raw)


def _decider(raw: str) -> Built:
    from glassworld_ai.decider.context import build_values

    template = _active("decider")
    request = DecisionRequest.model_validate_json(raw)
    values = build_values(request, template, VOCAB, SETTINGS.prompt_char_budget, TEXTS)
    rendered = template.render(values)
    return [rendered.system, rendered.user], []


def _conversation(raw: str) -> Built:
    from glassworld_ai.conversation import values

    template = _active("conversation")
    request = ConversationRequest.model_validate_json(raw)
    expressions = {e: VOCAB.describe("expression", e) or e for e in VOCAB.ids("expression")}
    rendered = template.render(values(request, template, expressions, TEXTS))
    return [rendered.system, rendered.user], []


def _dialogue(raw: str) -> Built:
    from glassworld_ai.dialogue import build_values, output_schema

    template, job = _active("dialogue"), _job(raw)
    rendered = template.render(build_values(job, template, TEXTS))
    return [rendered.system, rendered.user], [output_schema(job)]


def _review(raw: str) -> Built:
    from glassworld_ai.review import build_values, output_schema

    template, job = _active("review"), _job(raw)
    rendered = template.render(build_values(job, template, TEXTS))
    schema = output_schema(job, VOCAB.ids("mood"), TEXTS, template.settings)
    return [rendered.system, rendered.user], [schema]


def _question(raw: str) -> Built:
    from glassworld_ai.questions.context import build_values
    from glassworld_ai.questions.handlers import _schema  # pyright: ignore[reportPrivateUsage]

    template, job = _active("question"), _job(raw)
    texts: list[str] = []
    for night in (False, True):
        rendered = template.render(build_values(job, template, VOCAB, night, TEXTS))
        texts += [rendered.system, rendered.user]
    return texts, [dict(_schema(template, VOCAB, job))]


def _invention(raw: str) -> Built:
    from glassworld_ai.invention.flow import (
        guard_schema,
        guard_values,
        invention_schema,
        inventor_schema,
        inventor_values,
        material_keys,
        safety_categories,
        tech_levels,
    )

    inventor, guard, job = _active("invention"), _active("guard"), _job(raw)
    payload: Any = job.payload.invention
    assert payload is not None
    keys = material_keys(job, inventor)
    materials = [str(getattr(m.type, "root", m.type)) for m in payload.materials]
    shown = keys.keys() if keys is not None else materials
    shape = invention_schema(VOCAB, shown, tech_levels(CONTENT), float(payload.limits.max_size_m))
    idea = {
        "name": {"de": "Schale", "en": "Bowl"},
        "purpose": "drink",
        "category": "object",
        "materials": shown[:1],
        "size_m": {"x": 0.25, "y": 0.12, "z": 0.25},
        "steps": [],
        "introduces": ["container"],
        "tech_level": "shaping",
    }
    a = inventor.render(inventor_values(job, inventor, VOCAB, "", TEXTS))
    b = guard.render(
        guard_values(job, idea, 1, VOCAB, safety_categories(CONTENT), guard.settings, TEXTS, keys)
    )
    schemas = [inventor_schema(shape), guard_schema(shape, VOCAB.ids("guard_reason"))]
    return [a.system, a.user, b.system, b.user], schemas


def _judge(raw: str) -> Built:
    # GWTL #54993: the context the service builds (app._judge_context), with the prompt settings.
    from glassworld_ai.app import _judge_context  # pyright: ignore[reportPrivateUsage]
    from glassworld_ai.process.judge import build_values, output_schema

    template, job, ctx = _active("process"), _job(raw), _judge_context(SETTINGS)
    rendered = template.render(build_values(job, ctx))
    return [rendered.system, rendered.user], [output_schema(job, ctx)]


def _builder(raw: str) -> Built:
    from glassworld_ai.builder.plan import material_keys, plan_schema, plan_values

    template, job = _active("builder"), _job(raw)
    rendered = template.render(plan_values(job, template, TEXTS))
    schema = plan_schema(job.payload.build_plan, material_keys(job, template))
    return [rendered.system, rendered.user], [schema]


def _help(raw: str) -> Built:
    from glassworld_ai.help import gift_keys, output_schema, values
    from glassworld_contracts.models.help_suggestions_request_schema import (
        HelpSuggestionsRequest,
    )

    template = _active("help")
    request = HelpSuggestionsRequest.model_validate_json(raw)
    rendered = template.render(values(request, template, TEXTS))
    return [rendered.system, rendered.user], [output_schema(request, gift_keys(request, template))]


BUILDERS: list[tuple[str, Callable[[str], Built]]] = [
    ("decision-request.", _decider),
    ("conversation-request.", _conversation),
    ("generation-job.dialogue", _dialogue),
    ("generation-job.review", _review),
    ("generation-job.question", _question),
    ("generation-job.invention", _invention),
    ("generation-job.process", _judge),
    ("generation-job.build-plan", _builder),
    ("help-suggestions-request.", _help),
]
# GWTL #54994: reply v13 (and v17, its text, A3258) still shows 'thing healing herb' and
# 'someone told you (inh-000002)' in
# its knowledge - a known gap; it stays active until reply v15 (A3223). strict: when v15 is active
# these cases pass and the exception must go.
KNOWN_GAP_CASES = {  # with a belief or a teller the inhabitant knows by id (greeting has none)
    "conversation-request.own-invention",
    "conversation-request.what-are-you-doing",
    "conversation-request.young-speaker",
}
KNOWN_GAP = pytest.mark.xfail(
    strict=True, reason="reply v13 still names kinds and people by id in its knowledge (A3223)"
)  # both checks: the renamed kinds and the teller's id
CASES = [
    pytest.param(path, build, id=path.stem, marks=KNOWN_GAP)
    if path.stem in KNOWN_GAP_CASES and SETTINGS.conversation_prompt_version in (13, 17, 18, 19)
    else pytest.param(path, build, id=path.stem)
    for prefix, build in BUILDERS
    for path in sorted(EXAMPLES.glob(f"{prefix}*.json"))
]


def _telling(text: str) -> list[str]:
    lower = text.lower()
    return [t for t in TELLING if t in text or humanize(t) in lower]


@pytest.mark.parametrize(("path", "build"), CASES)
def test_no_active_role_shows_a_renamed_kind(path: Path, build: Callable[[str], Built]) -> None:
    texts, schemas = build(swapped(path.read_text("utf-8")))
    for text in texts + [json.dumps(s, ensure_ascii=False) for s in schemas]:
        found = _telling(text)
        lines = [line for line in text.splitlines() if _telling(line)]
        assert not found, (found, lines[:4])


# A3223 (D4740): an inhabitant's id only as the answer's key in square brackets - never as a
# teller ('someone told you (inh-000002)') or in a sentence. Ids the instruction quotes as an
# example of what not to write ("inh-0002") are no data.
INHABITANT_ID = re.compile(r"inh-[0-9A-Za-z]+")


def bare_inhabitant_ids(text: str) -> list[str]:
    """The lines that show an inhabitant id neither in [..] nor quoted in ".."."""
    lines: list[str] = []
    for found in INHABITANT_ID.finditer(text):
        around = text[found.start() - 1 : found.start()] + text[found.end() : found.end() + 1]
        if around not in ("[]", '""'):
            start = text.rfind("\n", 0, found.start()) + 1
            end = text.find("\n", found.end())
            lines.append(text[start : end if end >= 0 else None].strip())
    return lines


@pytest.mark.parametrize(("path", "build"), CASES)
def test_no_active_role_shows_an_inhabitant_id_outside_a_key(
    path: Path, build: Callable[[str], Built]
) -> None:
    texts, _ = build(path.read_text("utf-8"))
    found = [line for text in texts for line in bare_inhabitant_ids(text)]
    assert not found, found[:4]


def test_the_id_check_sees_a_teller_and_spares_keys_and_examples() -> None:
    assert bare_inhabitant_ids("- x (sure 0.6; someone told you (inh-000002))") == [
        "- x (sure 0.6; someone told you (inh-000002))"
    ]
    assert not bare_inhabitant_ids('- someone you call "Mara" [inh-0002]\nno ids like "inh-0002"')


def test_every_role_has_examples_and_the_swap_reaches_them() -> None:
    for prefix, _ in BUILDERS:
        assert list(EXAMPLES.glob(f"{prefix}*.json")), prefix
    raw = (EXAMPLES / "generation-job.invention-water-vessel.json").read_text("utf-8")
    done = swapped(raw)
    assert all(t in done for t in ("healing_herb", "nettle", "wild_grain"))
    assert "clay_lump" not in done and "clay_lump" in raw
