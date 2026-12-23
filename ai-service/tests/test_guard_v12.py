"""A3241 (GWTL #55189): rule guard v12 = the text of v9 unchanged, two settings. After a revise the
inventor hears only the reason codes with their description, never the guard's note (it named
solutions, L11892). An approve or downsize keeps no reasons - v9 listed them as 'checked'
(L11917: 42 of 59) - except living_being or harmful without every code listed: asked again."""

from __future__ import annotations

import asyncio
import hashlib
import json
from dataclasses import replace
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.invention import flow as flow_module
from glassworld_ai.invention.flow import (
    guard_schema,
    invention_schema,
    inventor_feedback,
    listed_reasons,
    material_keys,
    parse_guard,
    run_flow,
    tech_levels,
)
from glassworld_ai.llm.jobcall import InvalidOutputError
from glassworld_ai.prompts import PromptTemplate, RenderedPrompt, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import ThingKeys
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
CONTENT = REPO / "content"
VOCAB = Vocabulary.load(CONTENT / "vocabulary")
TEXTS = TextCatalog.load(CONTENT / "i18n")
V9 = load_prompt(REPO / "prompts", "guard/invention", 9)
V12 = load_prompt(REPO / "prompts", "guard/invention", 12)
INVENTOR = load_prompt(REPO / "prompts", "invention/invent", 11)
LISTED = listed_reasons(VOCAB, V12.settings)
NOTE = "You must use the fibrous reed instead and braid a pouch."


def _job() -> GenerationJob:
    raw = (REPO / "contracts/examples/valid/generation-job.invention-water-vessel.json").read_text(
        "utf-8"
    )
    return GenerationJob.model_validate_json(raw)


def _keys() -> ThingKeys:
    keys = material_keys(_job(), INVENTOR)
    assert keys is not None
    return keys


def _schema() -> dict[str, Any]:
    shape = invention_schema(VOCAB, _keys().keys(), tech_levels(CONTENT), 1.0)
    return guard_schema(shape, VOCAB.ids("guard_reason"))


def _bowl(keys: ThingKeys) -> dict[str, Any]:
    key = keys.keys()[0]
    return {
        "name": {"de": "Schale", "en": "Bowl"},
        "purpose": "drink",
        "category": "object",
        "materials": [key],
        "size_m": {"x": 0.25, "y": 0.12, "z": 0.25},
        "steps": [
            {"process": "shape", "materials": [key]},
            {"process": "dry", "materials": [key]},
        ],
        "introduces": ["container"],
        "tech_level": "building",
    }


def _verdict(decision: str, reasons: list[str]) -> str:
    return json.dumps(
        {"note": NOTE, "decision": decision, "reasons": reasons, "invention": None, "sound": None}
    )


def test_v12_says_word_for_word_what_v9_says() -> None:
    """GWTL #55189: no new measurement as long as the text equals v9 - held here."""
    for part in ("system", "user"):
        a, b = getattr(V9, part), getattr(V12, part)
        assert hashlib.sha256(a.encode()).hexdigest() == hashlib.sha256(b.encode()).hexdigest()
    assert V12.settings["inventor_feedback"] == "reasons"
    assert V12.settings["approve_keeps_no_reasons"] is True
    # GWTL #55195 (L11965): no asking again, only counting
    assert V12.settings["count_on"] == ["living_being", "harmful"]
    assert V12.settings["ask_again_on"] == [] and "retry" not in V12.settings
    assert {k: v for k, v in V9.settings.items()} == {
        k: v
        for k, v in V12.settings.items()
        if k not in ("inventor_feedback", "approve_keeps_no_reasons", "ask_again_on", "count_on")
    }


def test_an_approval_keeps_no_reasons_only_the_log_has_them() -> None:
    schema = _schema()
    plain = parse_guard(
        _verdict("approve", ["implausible", "off_want"]), schema, V12.settings, LISTED
    )
    assert plain["reasons"] == [] and plain["dropped_reasons"] == ["implausible", "off_want"]
    # a full list - the known 'checked' list, as many codes as the schema allows (6 of 7) - is
    # dropped too, harmful among them
    room = schema["properties"]["reasons"]["maxItems"]
    assert room == 6 and len(LISTED) == 7
    full = LISTED[:room]
    assert "harmful" in full
    every = parse_guard(_verdict("approve", full), schema, V12.settings, LISTED)
    assert every["reasons"] == [] and every["dropped_reasons"] == full
    # revise and reject keep theirs
    kept = parse_guard(_verdict("revise", ["off_want"]), schema, V12.settings, LISTED)
    assert kept["reasons"] == ["off_want"]
    # v9 as measured: unchanged
    assert parse_guard(_verdict("approve", ["off_want"]), schema)["reasons"] == ["off_want"]


@pytest.mark.parametrize("serious", ["harmful", "living_being"])
def test_an_approval_marking_harm_or_a_living_being_is_counted_not_asked_again(
    serious: str,
) -> None:
    done = parse_guard(
        _verdict("approve", [serious, "implausible"]), _schema(), V12.settings, LISTED
    )
    assert done["decision"] == "approve" and done["reasons"] == []
    assert done["counted_reasons"] == [serious]
    # the full 'checked' list is no sign of harm: not counted
    full = parse_guard(_verdict("approve", LISTED[:6]), _schema(), V12.settings, LISTED)
    assert full["counted_reasons"] == []
    # the frame can still ask again (ask_again_on), v12 does not use it
    asking = {**V12.settings, "ask_again_on": [serious]}
    with pytest.raises(InvalidOutputError, match=f"decision approve, but {serious} is marked"):
        parse_guard(_verdict("approve", [serious, "implausible"]), _schema(), asking, LISTED)


def test_the_inventor_hears_the_reasons_not_the_note() -> None:
    heard = inventor_feedback({"reasons": ["off_want"], "note": NOTE}, VOCAB, "reasons")
    assert NOTE not in heard and "reed" not in heard and "(B2668)" not in heard
    assert "- off_want: Does not help with what the inhabitant wanted." in heard
    for reason in LISTED:  # the vocabulary's descriptions name no solution (GWTL #55074)
        text = inventor_feedback({"reasons": [reason], "note": ""}, VOCAB, "reasons").lower()
        assert not any(w in text for w in (" instead", " use ", "try ", "consider")), reason
    assert NOTE in inventor_feedback({"reasons": ["off_want"], "note": NOTE}, VOCAB, "note")


def _flow(guard: PromptTemplate, guard_answers: list[str]) -> tuple[dict[str, Any], list[str]]:
    """Like ask_model: a role's answers are tried until parse accepts one (at most three)."""
    idea = json.dumps({"invention": _bowl(_keys()), "thought": "Eine Schale!"})
    asked: list[str] = []

    async def ask(role: str, rendered: RenderedPrompt, schema: Any, parse: Any) -> Any:
        if role == "invention":
            asked.append(rendered.user)
            return parse(idea), 1
        for attempt in range(1, 4):
            try:
                return parse(guard_answers.pop(0)), attempt
            except InvalidOutputError:
                continue
        raise InvalidOutputError("no valid answer")

    result = asyncio.run(
        run_flow(_job(), INVENTOR, guard, VOCAB, tech_levels(CONTENT), ask, "- none", TEXTS)
    )
    return dict(result.result["invention"]), asked  # type: ignore[arg-type]


def test_after_a_revise_v12_sends_only_the_reasons_v9_the_note() -> None:
    done, asked = _flow(V12, [_verdict("revise", ["off_want"]), _verdict("approve", ["material"])])
    assert NOTE not in asked[1] and "- off_want: Does not help" in asked[1]
    assert [r["reasons"] for r in done["rounds"]] == [["off_want"], []]
    _, asked9 = _flow(V9, [_verdict("revise", ["off_want"]), _verdict("approve", [])])
    assert NOTE in asked9[1]


def test_a_harmful_marked_approval_passes_in_v12_and_is_asked_again_only_on_request() -> None:
    done, _ = _flow(V12, [_verdict("approve", ["harmful"])])
    assert done["decision"] == "approve"  # counted, not asked again (GWTL #55195)
    asking = replace(V12, settings={**V12.settings, "ask_again_on": ["harmful"]})
    done, _ = _flow(asking, [_verdict("approve", ["harmful"]), _verdict("reject", ["harmful"])])
    assert done["decision"] == "reject" and done["invention"] is None
    with pytest.raises(InvalidOutputError):
        _flow(asking, [_verdict("approve", ["harmful"])] * 3)


def test_the_service_asks_the_guard_again_with_why(monkeypatch: pytest.MonkeyPatch) -> None:
    seen: dict[str, Any] = {}
    replies = {
        "invention": json.dumps({"invention": _bowl(_keys()), "thought": "Eine Schale!"}),
        "guard": _verdict("approve", []),
    }

    class Answer:
        def __init__(self, value: Any) -> None:
            self.value, self.attempts = value, 1

    async def fake_ask_model(**kwargs: Any) -> Answer:
        seen[kwargs["role"]] = kwargs.get("feedback")
        return Answer(kwargs["parse"](replies[kwargs["role"]]))

    monkeypatch.setattr(flow_module, "ask_model", fake_ask_model)
    handler = flow_module.OllamaInventions(
        client=type("C", (), {"model": "test"})(),  # type: ignore[arg-type]
        queue=None,  # type: ignore[arg-type]
        inventor=INVENTOR,
        guard=replace(V12, settings={**V12.settings, "retry": {"feedback": "Again: $problem"}}),
        vocab=VOCAB,
        levels=tech_levels(CONTENT),
        settings=None,  # type: ignore[arg-type]
        log=None,  # type: ignore[arg-type]
        safety="- none",
        texts=TEXTS,
    )
    asyncio.run(handler(_job()))
    assert seen["invention"] is None
    assert seen["guard"] == "Again: $problem"  # a role's retry.feedback reaches ask_model
