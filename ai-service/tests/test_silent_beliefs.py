"""A3149 (GWTL #52673 after GW1 #52672): a property marked silent_when_false in the vocabulary
(portion) has its negative belief left out of every prompt list - after each drink the core knows
'spring water is not portion', which says nothing and took one of the few belief places. The
positive value stays, and so does the negative of any other property. The core is unchanged."""

from __future__ import annotations

import copy
import json
import tomllib
from pathlib import Path
from typing import Any

from glassworld_ai import conversation, dialogue, review
from glassworld_ai.decider.context import build_values as decide_values
from glassworld_ai.invention.flow import inventor_values
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.questions.context import build_values as question_values
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import worth_saying
from glassworld_contracts import ConversationRequest, DecisionRequest, GenerationJob
from glassworld_contracts.models.common_schema import KnowledgeEntry

ROOT = Path(__file__).resolve().parents[2]
VALID = ROOT / "contracts" / "examples" / "valid"
VOCAB = Vocabulary.load(ROOT / "content" / "vocabulary")
TEXTS = TextCatalog.load(ROOT / "content" / "i18n")
CONFIG: dict[str, Any] = tomllib.loads((ROOT / "ai-service" / "config.toml").read_text("utf-8"))


def _template(name: str, key: str) -> PromptTemplate:
    """The prompt version the service runs (config.toml), so the test follows each new version."""
    return load_prompt(ROOT / "prompts", name, int(CONFIG[f"{key}_prompt_version"]))


def _load(name: str) -> dict[str, Any]:
    return json.loads((VALID / name).read_text("utf-8"))


def _belief(subject: str, prop: str, value: bool, tick: int) -> dict[str, Any]:
    return {
        "subject": {"kind": "type", "id": subject},
        "property": prop,
        "value": value,
        "confidence": 1.0,
        "source": "experienced",
        "told_by": None,
        "tick": tick,
    }


def _with_negatives(knowledge: list[dict[str, Any]]) -> list[dict[str, Any]]:
    """The fixture's beliefs plus 'not portion' (silent) and 'not salty' (said) on its thing."""
    subject = knowledge[0]["subject"]["id"]
    return [
        *knowledge,
        _belief(subject, "portion", False, 99_000),
        _belief(subject, "salty", False, 99_001),
    ]


def test_the_vocabulary_marks_portion_and_nothing_else_yet() -> None:
    assert VOCAB.silent_when_false == frozenset({"portion"})


def test_only_the_negative_of_a_silent_property_is_left_out() -> None:
    entries = [
        _belief("spring_water", "portion", False, 1),
        _belief("water_skin", "portion", True, 2),
        _belief("sea_water", "salty", False, 3),
    ]
    beliefs = [KnowledgeEntry.model_validate(e) for e in entries]
    kept = worth_saying(beliefs, VOCAB.silent_when_false)
    assert [(e.property, e.value) for e in kept] == [("portion", True), ("salty", False)]


def test_the_decider_lists_no_silent_negative_and_it_takes_no_place() -> None:
    template = _template("decider/decide", "decider")
    raw = _load("decision-request.hungry-berries.json")
    limit = int(template.settings.get("max_knowledge", 12))
    # As many said beliefs as there are places, all older than the silent one.
    raw["inhabitant"]["knowledge"] = [
        _belief("apple_tree", "edible", True, 100 + i) for i in range(limit - 1)
    ] + [_belief("apple_tree", "salty", False, 50), _belief("spring_water", "portion", False, 900)]
    raw["perception"]["objects"][1]["known_properties"] = [
        {"property": "edible", "value": True, "confidence": 0.9},
        {"property": "portion", "value": False, "confidence": 1.0},
    ]
    values = decide_values(DecisionRequest.model_validate(raw), template, VOCAB, 6000, TEXTS)
    assert "not portion" not in values["knowledge"]
    assert "is not salty" in values["knowledge"]  # the last place is still there for it
    assert "not portion" not in values["objects"]
    assert "edible" in values["objects"]


def test_the_question_lists_no_silent_negative() -> None:
    raw = _load("generation-job.question-berries.json")
    inhabitant = raw["payload"]["question"]["inhabitant"]
    inhabitant["knowledge"] = _with_negatives(inhabitant["knowledge"])
    template = _template("question/ask", "question")
    values = question_values(GenerationJob.model_validate(raw), template, VOCAB, False, TEXTS)
    assert "not portion" not in values["knowledge"]
    assert "is not salty" in values["knowledge"]


def test_the_inventor_lists_no_silent_negative() -> None:
    raw = _load("generation-job.invention-water-vessel.json")
    inhabitant = raw["payload"]["invention"]["inhabitant"]
    inhabitant["knowledge"] = _with_negatives(inhabitant["knowledge"])
    template = _template("invention/invent", "invention")
    values = inventor_values(GenerationJob.model_validate(raw), template, VOCAB, "", TEXTS)
    assert "not portion" not in values["knowledge"]
    assert "is not salty" in values["knowledge"]


def test_the_conversation_lists_no_silent_negative() -> None:
    raw = _load("conversation-request.what-are-you-doing.json")
    raw["speaker"]["knowledge"] = _with_negatives(raw["speaker"]["knowledge"])
    template = _template("conversation/reply", "conversation")
    expressions = {e: VOCAB.describe("expression", e) or e for e in VOCAB.ids("expression")}
    request = ConversationRequest.model_validate(raw)
    said = conversation.values(request, template, expressions, TEXTS)["knowledge"]
    quiet = conversation.values(
        request, template, expressions, TEXTS, None, VOCAB.silent_when_false
    )["knowledge"]
    assert "not portion" in said  # without the vocabulary's mark nothing is left out
    assert "not portion" not in quiet
    assert "is not salty" in quiet


def test_the_dialogue_lists_no_silent_negative() -> None:
    raw = _load("generation-job.dialogue-elin-joro.json")
    for speaker in raw["payload"]["dialogue"]["speakers"]:
        speaker["inhabitant"]["knowledge"] = _with_negatives(speaker["inhabitant"]["knowledge"])
    template = _template("dialogue/talk", "dialogue")
    job = GenerationJob.model_validate(raw)
    text = "\n".join(dialogue.build_values(job, template, TEXTS, VOCAB.silent_when_false).values())
    assert "not portion" not in text
    assert "is not salty" in text


def test_the_night_review_lists_no_silent_negative() -> None:
    raw = _load("generation-job.review-flint.json")
    faded = copy.deepcopy(raw)
    faded["payload"]["review"]["knowledge"] = _with_negatives(raw["payload"]["review"]["knowledge"])
    template = _template("review/night", "review")
    job = GenerationJob.model_validate(faded)
    knowledge = review.build_values(job, template, TEXTS, VOCAB.silent_when_false)["knowledge"]
    assert "not portion" not in knowledge
    assert "is not salty" in knowledge
