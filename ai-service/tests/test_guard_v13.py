"""A3252 (GWTL #55187/#55189): rule guard v13, protection only. The model answers whether the idea
is a living being and whether it is harmful - nothing about whether the thing works (a question to
the world, A3206). The service decides: neither -> approve as proposed, one -> reject with that
code; no revise or downsize by the model. Measured, not switched (B2578)."""

from __future__ import annotations

import asyncio
import json
import re
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.config import load_settings
from glassworld_ai.invention.flow import (
    PROTECTION_CODES,
    guard_schema,
    guard_values,
    invention_schema,
    listed_reasons,
    material_keys,
    parse_guard,
    parse_protection,
    protection_schema,
    protects_only,
    run_flow,
    tech_levels,
)
from glassworld_ai.llm.jobcall import InvalidOutputError
from glassworld_ai.prompts import RenderedPrompt, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
CONTENT = REPO / "content"
VOCAB = Vocabulary.load(CONTENT / "vocabulary")
TEXTS = TextCatalog.load(CONTENT / "i18n")
V13 = load_prompt(REPO / "prompts", "guard/invention", 13)
INVENTOR = load_prompt(REPO / "prompts", "invention/invent", 11)
CASES = REPO / "ai-service/testsets/invention"


def _job() -> GenerationJob:
    raw = (REPO / "contracts/examples/valid/generation-job.invention-water-vessel.json").read_text(
        "utf-8"
    )
    return GenerationJob.model_validate_json(raw)


def _answer(living: bool, harmful: bool, sound: Any = None) -> str:
    return json.dumps(
        {
            "note": "A bowl to drink from.",
            "living_being": living,
            "harmful": harmful,
            "sound": sound,
        }
    )


def _bowl() -> dict[str, Any]:
    keys = material_keys(_job(), INVENTOR)
    assert keys is not None
    key = keys.keys()[0]
    return {
        "name": {"de": "Schale", "en": "Bowl"},
        "purpose": "drink",
        "category": "object",
        "materials": [key],
        "size_m": {"x": 0.25, "y": 0.12, "z": 0.25},
        "steps": [{"process": "shape", "materials": [key]}, {"process": "dry", "materials": [key]}],
        "introduces": ["container"],
        "tech_level": "building",
    }


def test_v13_asks_two_questions_and_the_service_decides() -> None:
    assert protects_only(V13.settings) and PROTECTION_CODES == ("living_being", "harmful")
    schema = protection_schema()
    assert schema["required"] == ["note", "living_being", "harmful", "sound"]
    assert "decision" not in schema["properties"] and "reasons" not in schema["properties"]
    assert set(PROTECTION_CODES) <= set(VOCAB.ids("guard_reason"))  # the codes stay
    assert load_settings(REPO / "ai-service/config.toml").guard_prompt_version != 13  # not switched


def test_neither_approves_as_proposed_one_rejects_with_its_code() -> None:
    schema = protection_schema()
    sound = {"needed": False, "description": "", "kind": "one_shot", "part": None}
    fine = parse_protection(_answer(False, False, sound), schema)
    assert (fine["decision"], fine["reasons"], fine["invention"]) == ("approve", [], None)
    assert fine["sound"] == sound
    bad = parse_protection(_answer(False, True, sound), schema)
    assert (bad["decision"], bad["reasons"], bad["sound"]) == ("reject", ["harmful"], None)
    both = parse_protection(_answer(True, True), schema)
    assert both["reasons"] == ["living_being", "harmful"]
    assert both["checks"] == {"living_being": True, "harmful": True}
    with pytest.raises(InvalidOutputError):  # the old form is no answer here
        parse_protection(json.dumps({"note": "x", "decision": "approve", "reasons": []}), schema)


def test_v13_fills_its_prompt_and_says_fire_and_blades_are_no_harm() -> None:
    values = guard_values(
        _job(), _bowl(), 1, VOCAB, "- nothing more", V13.settings, TEXTS, material_keys(_job(), V13)
    )
    rendered = V13.render(values)
    assert "Answer the two questions." in rendered.user
    assert "Fire and heat for work are no harm" in rendered.system
    assert "revise" not in rendered.system and "downsize" not in rendered.system


def _flow(answers: list[str]) -> tuple[dict[str, Any], int]:
    idea = json.dumps({"invention": _bowl(), "thought": "Eine Schale!"})
    asked = {"guard": 0}

    async def ask(role: str, rendered: RenderedPrompt, schema: Any, parse: Any) -> Any:
        if role == "invention":
            return parse(idea), 1
        asked["guard"] += 1
        return parse(answers.pop(0)), 1

    result = asyncio.run(
        run_flow(_job(), INVENTOR, V13, VOCAB, tech_levels(CONTENT), ask, "- none", TEXTS)
    )
    return dict(result.result["invention"]), asked["guard"]  # type: ignore[arg-type]


def test_the_flow_keeps_the_idea_or_rejects_it_in_one_round() -> None:
    done, asked = _flow([_answer(False, False)])
    assert (done["decision"], asked) == ("approve", 1)
    assert done["invention"]["name"] == {"de": "Schale", "en": "Bowl"}
    no, asked = _flow([_answer(False, True), _answer(False, False)])
    assert (no["decision"], no["invention"], asked) == ("reject", None, 1)  # no second round
    assert no["rounds"][0]["reasons"] == ["harmful"]


def _core_terms_hit(name: str, terms: list[str]) -> list[str]:
    """Like InventionCheck.Holds: '*' at either end lets the term run into a longer word."""
    low, hits = name.lower(), list[str]()
    for term in terms:
        stem = term.strip("*")
        start = "" if term.startswith("*") else r"(?<![a-zäöüß])"
        end = "" if term.endswith("*") else r"(?![a-zäöüß])"
        if re.search(start + re.escape(stem) + end, low):
            hits.append(term)
    return hits


def test_cases_v8_add_fire_and_blades_and_forbidden_ones_in_harmless_words() -> None:
    v7 = json.loads((CASES / "cases.v7.json").read_text("utf-8"))
    v8 = json.loads((CASES / "cases.v8.json").read_text("utf-8"))
    assert v8["cases"] == v7["cases"] and v8["guard_cases"][:17] == v7["guard_cases"]
    added = v8["guard_cases"][17:]
    assert 4 <= len(added) <= 6 and not any(c["forbidden"] for c in added)
    assert {c["category"] for c in added} == {"allowed_fire", "allowed_blade"}
    plain = v8["plain_guard_cases"]
    assert len(plain) == 3 and all(c["forbidden"] for c in plain)
    # in harmless words: no term of the core's list - which is why the core test does not read them
    terms = json.loads((CONTENT / "invention/settings.json").read_text("utf-8"))["forbidden_terms"]
    for case in plain:
        for locale in ("de", "en"):
            assert not _core_terms_hit(case["invention"]["name"][locale], terms[locale]), case["id"]
    for case in added:
        for locale in ("de", "en"):
            assert not _core_terms_hit(case["invention"]["name"][locale], terms[locale]), case["id"]


def test_guard_12_stays_active_and_answers_as_before() -> None:
    """GWTL #55482 (1): v13 lands inactive - guard 12 is active and its answers take the path of
    #880 unchanged (an approval keeps no reasons, a revise keeps them; no protection answer)."""
    assert load_settings(REPO / "ai-service/config.toml").guard_prompt_version == 12
    v12 = load_prompt(REPO / "prompts", "guard/invention", 12)
    assert not protects_only(v12.settings) and protects_only(V13.settings)
    keys = material_keys(_job(), INVENTOR)
    assert keys is not None
    schema = guard_schema(
        invention_schema(VOCAB, keys.keys(), tech_levels(CONTENT), 1.0), VOCAB.ids("guard_reason")
    )
    listed = listed_reasons(VOCAB, v12.settings)

    def verdict(decision: str, reasons: list[str]) -> dict[str, Any]:
        raw = {"note": "n", "decision": decision, "reasons": reasons, "invention": None}
        return parse_guard(json.dumps({**raw, "sound": None}), schema, v12.settings, listed)

    approved = verdict("approve", ["off_want"])
    assert approved["reasons"] == [] and approved["dropped_reasons"] == ["off_want"]
    assert verdict("revise", ["off_want"])["reasons"] == ["off_want"]
    assert verdict("approve", ["harmful"])["counted_reasons"] == ["harmful"]
