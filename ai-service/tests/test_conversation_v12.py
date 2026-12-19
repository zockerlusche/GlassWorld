"""A2816 PR2 (B2535): the conversation knows what the inhabitant calls the player (reply v12)
and may give it a name while it has none; the look back shows the memories about the voice
(review v11)."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.conversation import checked_player_name, names_the_player, output_schema, values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.review import build_values, made_up_name, person_names, player_names
from glassworld_ai.safety import TextGuard
from glassworld_ai.texts import TextCatalog
from glassworld_contracts import GenerationJob
from glassworld_contracts.models.conversation_request_schema import ConversationRequest

REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "contracts" / "examples" / "valid"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
GUARD = TextGuard.from_file(REPO / "content" / "safety" / "rules.json")
V12 = load_prompt(REPO / "prompts", "conversation/reply", 12)


def _request(called: str | None = None, heard: bool | None = None) -> ConversationRequest:
    data: dict[str, Any] = json.loads(
        (EXAMPLES / "conversation-request.greeting.json").read_text("utf-8")
    )
    relation = data["speaker"]["relation_to_player"]
    if called is not None:
        relation["called"] = called
    if heard is not None:
        relation["called_heard"] = heard
    return ConversationRequest.model_validate(data)


def _line(request: ConversationRequest) -> str:
    return values(request, V12, {}, TEXTS, ({}, {}))["player_called"]


def test_v12_says_what_the_inhabitant_calls_the_voice() -> None:
    assert (
        _line(_request("Marcel", True))
        == 'You call the voice "Marcel" - its own name, you heard it.'
    )
    assert (
        _line(_request("Klopfer", False)) == 'You call the voice "Klopfer" - your own name for it.'
    )
    assert _line(_request()).startswith("You have no name for the voice yet - give it one now")


def test_a_name_is_asked_for_only_while_there_is_none() -> None:
    assert names_the_player(_request(), V12)
    assert not names_the_player(_request("Klopfer", False), V12)
    v11 = load_prompt(REPO / "prompts", "conversation/reply", 11)
    assert not names_the_player(_request(), v11)
    assert "player_name" in output_schema([], player_name=True)["required"]
    assert "player_name" not in output_schema([])["properties"]


@pytest.mark.parametrize(
    ("proposed", "kept"),
    [
        ("tavi", "Tavi"),
        ("Klopfer", "Klopfer"),
        ("Waffe", None),  # the content guard refuses it (B3096)
        ("x1", None),  # no readable word
        ("Elin", None),  # the name of an inhabitant
        (None, None),
    ],
)
def test_the_proposed_name_is_checked(proposed: str | None, kept: str | None) -> None:
    assert checked_player_name({"player_name": proposed}, GUARD, ["Elin", "Joro"]) == kept


def test_the_look_back_shows_the_memories_about_the_voice() -> None:
    job = json.loads(
        (REPO / "ai-service" / "testsets" / "review" / "cases.v1.json").read_text("utf-8")
    )["cases"][0]["job"]
    events = job["payload"]["review"]["events"]
    last = max(e["tick"] for e in events)
    events += [
        {
            "tick": last + 1,
            "kind": "player_noticed",
            "about": None,
            "formative": True,
            "said": "Was ist das?",
        },
        {
            "tick": last + 2,
            "kind": "player_named",
            "about": None,
            "formative": True,
            "said": "Klopfer",
        },
    ]
    template = load_prompt(REPO / "prompts", "review/night", 11)
    text = build_values(GenerationJob.model_validate(job), template, TEXTS)["events"]
    assert '- player noticed: you wondered about the voice: "Was ist das?"' in text
    assert '- player named: you gave the voice a name: "Klopfer"' in text


def test_a_summary_may_call_the_voice_by_a_name_from_its_memories() -> None:
    # Measurement L10647: the made-up-name check refused 'Klopfer' and 'Mara' in every summary.
    job = json.loads(
        (REPO / "ai-service" / "testsets" / "review" / "player.v1.json").read_text("utf-8")
    )["cases"][0]["job"]
    parsed = GenerationJob.model_validate(job)
    known = set(person_names(parsed).values()) | player_names(parsed)
    assert "Klopfer" in known
    assert made_up_name("I heard the voice I call Klopfer.", known) is None
