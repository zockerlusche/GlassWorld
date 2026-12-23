"""A1805: the voice runner measures what the service passes on - here with a scripted talker."""

from __future__ import annotations

import asyncio
from pathlib import Path
from typing import Any, cast

from glassworld_ai.jobs import JobFailedError
from glassworld_ai.voice_testset import (
    DEFAULT_CASES,
    load_voice_set,
    request_for,
    run_voices,
    summarize_voices,
    verdict,
    write_voice_report,
)
from glassworld_contracts.models.conversation_request_schema import ConversationRequest
from glassworld_contracts.models.conversation_response_schema import ConversationResponse


def test_every_case_is_a_valid_request_with_the_things_in_sight() -> None:
    testset = load_voice_set(DEFAULT_CASES)
    assert {c.expect["kind"] for c in testset.cases} == {"tip", "idea", "praise", "none"}
    for case in testset.cases:
        request = request_for(testset, case, 1)
        assert request.player_text == case.text
        sees = {str(getattr(t, "root", t)) for t in request.speaker.sees or []}
        for key in ("type", "thing"):
            wanted: object = case.expect.get(key)
            things: list[object] = (
                list(cast(list[object], wanted)) if isinstance(wanted, list) else [wanted]
            )
            for thing in things:
                assert thing is None or thing in sees, (case.id, thing)
    first, second = (request_for(testset, testset.cases[0], r) for r in (0, 1))
    assert first.request_id != second.request_id


def test_only_exactly_the_expected_voice_is_right() -> None:
    tip = {"kind": "tip", "type": "red_berry", "property": ["poisonous"], "value": True}
    said: dict[str, Any] = {"type": "red_berry", "property": "poisonous", "value": True}
    passed = {"kind": "tip", "tip": said}
    assert verdict(tip, passed) == "right"
    assert verdict(tip, {"kind": "tip", "tip": {**said, "value": False}}) == "wrong"
    assert verdict(tip, {"kind": "praise"}) == "wrong"
    assert verdict(tip, None) == "missed"
    assert verdict({"kind": "none"}, None) == "right"
    assert verdict({"kind": "none"}, {"kind": "praise"}) == "wrong"
    idea = {
        "kind": "idea",
        "thing": ["flint", "pyrite"],
        "target": ["flint", "pyrite", None],
        "actions": ["combine"],
        "expected": ["sparks"],
    }
    good = {"action": "combine", "thing": "flint", "target": None, "expected": "sparks"}
    assert verdict(idea, {"kind": "idea", "tip_idea": good}) == "right"
    assert verdict(idea, {"kind": "idea", "tip_idea": {**good, "action": "eat"}}) == "wrong"


class ScriptedTalker:
    """Fails every fifth call; passes a correct tip for tip cases, praise for everything else."""

    def __init__(self) -> None:
        self.calls = 0

    async def answer(self, request: ConversationRequest, deadline: float) -> ConversationResponse:
        self.calls += 1
        if self.calls % 5 == 0:
            raise JobFailedError("invalid_model_output", "test", retryable=False)
        voice: dict[str, Any] = {"kind": "praise"}
        if "giftig" in request.player_text or "poisonous" in request.player_text:
            voice = {
                "kind": "tip",
                "tip": {"type": "red_berry", "property": "poisonous", "value": True},
            }
        return ConversationResponse.model_validate(
            {
                "contract_version": request.contract_version,
                "request_id": str(request.request_id),
                "tick": request.tick,
                "outcome": "reply",
                "reply": {"locale": "de", "text": "Hm."},
                "expression": None,
                "voice": voice,
                "rationale": "test",
                "meta": {"source": "mock", "model": "test", "latency_ms": 0, "attempts": 1},
            }
        )


def test_the_runner_counts_right_wrong_missed_and_errors(tmp_path: Path) -> None:
    testset = load_voice_set(DEFAULT_CASES)
    results = asyncio.run(run_voices(ScriptedTalker(), testset, 1))
    summary = summarize_voices(results)
    every = summary["all"]
    assert every["answers"] == len(testset.cases)
    assert every["right"] + every["wrong"] + every["missed"] + every["errors"] == every["answers"]
    assert every["errors"] == len(testset.cases) // 5
    assert summary["by_case"]["tip-berry-en"]["right"] == 1
    assert summary["by_case"]["other-en"]["wrong"] == 1  # praise where nothing belongs
    write_voice_report(
        tmp_path,
        summary,
        results,
        {
            "testset": testset.id,
            "version": testset.version,
            "cases": len(testset.cases),
            "runs": 1,
            "model": "test",
            "prompt": "conversation/reply.v11",
        },
    )
    assert "| kind tip |" in (tmp_path / "report.md").read_text(encoding="utf-8")


class NamingTalker:
    """Answers the name set: says 'Mira' in turn, gives 'Mira' or 'Sonne' to the voice."""

    def __init__(self, replies: list[tuple[str, str | None]]) -> None:
        self.replies = list(replies)

    async def answer(self, request: ConversationRequest, deadline: float) -> ConversationResponse:
        text, given = self.replies.pop(0)
        return ConversationResponse.model_validate(
            {
                "contract_version": request.contract_version,
                "request_id": str(request.request_id),
                "tick": request.tick,
                "outcome": "reply",
                "reply": {"locale": "de", "text": text},
                "expression": None,
                "voice": {"kind": "none"},
                "rationale": "test",
                "meta": {"source": "mock", "model": "test", "latency_ms": 0, "attempts": 1},
                "player_name": given,
            }
        )


def test_the_name_set_counts_the_own_name_said_and_given_away(tmp_path: Path) -> None:
    """A3263 (GWTL #55678): 'Wie heißt du?' - the own name as a whole word in the sentence that
    goes out, and the voice never given the own name; reply and player_name kept for reading."""
    testset = load_voice_set(DEFAULT_CASES.parent / "voice.name.v1.json")
    replies: list[tuple[str, str | None]] = [
        ("Ich bin Mira.", "Sonne"),
        ("mira!", None),
        ("Miranda wohnt hier nicht.", None),  # not the whole word
        ("Hm.", "Mira"),  # gives its own name away
    ]
    replies += [("Hm.", None)] * (len(testset.cases) - len(replies))
    results = asyncio.run(run_voices(NamingTalker(replies), testset, 1))
    every = summarize_voices(results)["all"]
    assert every["named_answers"] == len(testset.cases)
    assert every["own_name_said"] == 2 and every["own_name_given"] == 1
    assert (results[0].reply, results[0].player_name) == ("Ich bin Mira.", "Sonne")
    assert results[0].rationale == "test"
    write_voice_report(
        tmp_path,
        summarize_voices(results),
        results,
        {"testset": testset.id, "version": 1, "cases": 10, "runs": 1, "model": "t", "prompt": "p"},
    )
    report = (tmp_path / "report.md").read_text(encoding="utf-8")
    assert f"Own name said: 2 of {len(testset.cases)}" in report
    assert "player_name: 1." in report
