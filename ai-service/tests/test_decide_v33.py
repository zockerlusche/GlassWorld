"""A3251 (GWTL #56244/#56450): decide v33 = v29 plus, under 'Your life' after the family, those
the inhabitant was close to and knows have died (request.departed) - at most departed_prompt_max
(3), the closest first; a name only if it knew one, never an id, never how. Without departed the
prompt is v29 character for character. Inactive until measured (config stays at 29)."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.config import load_settings
from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
FAMILY = json.loads(
    (REPO / "ai-service/testsets/decider/a3204.v2.json").read_text(encoding="utf-8")
)
CASES = [c["id"] for c in FAMILY["cases"]]


def _request(case_id: str, departed: list[dict[str, Any]] | None = None) -> DecisionRequest:
    case = next(c for c in FAMILY["cases"] if c["id"] == case_id)
    data = copy.deepcopy(case["request"])
    if departed is not None:
        data["departed"] = departed
    return DecisionRequest.model_validate(data)


def _rendered(version: int, request: DecisionRequest) -> str:
    template = load_prompt(PROMPTS, "decider/decide", version)
    rendered = template.render(build_values(request, template, VOCAB, 6000, TEXTS))
    return rendered.system + "\n" + rendered.user


@pytest.mark.parametrize("case_id", CASES)
def test_without_departed_v33_is_v29_character_for_character(case_id: str) -> None:
    request = _request(case_id)
    assert _rendered(33, request) == _rendered(29, request)


def test_the_closest_three_are_said_with_the_name_it_knew_and_never_an_id() -> None:
    departed = [
        {"id": "inh-000041", "called": {"name": "Mara", "label": None}},
        {"id": "inh-000042"},
        {"id": "inh-000043", "called": {"name": "Tilo", "label": None}},
        {"id": "inh-000044", "called": {"name": "Ronja", "label": None}},  # the fourth: left out
    ]
    text = _rendered(33, _request(CASES[0], departed))
    assert '- someone you were close to: "Mara" - has died' in text
    assert "- someone you were close to, whose name you never knew - has died" in text
    assert '- someone you were close to: "Tilo" - has died' in text
    assert "Ronja" not in text
    assert not any(f"inh-00004{n}" in text for n in range(1, 5))
    life = text[text.index("## Your life") :]
    assert life.index("Mara") < life.index("never knew") < life.index("Tilo")


def test_no_name_but_its_own_label_is_said_as_the_nickname() -> None:
    """GWTL #56614 (1), L12374: the dead one had no name the survivors knew, but both had a label
    ('tall', 'elder') - said as the nickname (the nickname prompts' words, by sex), never 'whose
    name you never knew'; that only when both are missing."""
    departed = [
        {"id": "inh-000041", "called": {"name": None, "label": "tall", "sex": "male"}},
        {"id": "inh-000042"},
    ]
    text = _rendered(33, _request(CASES[0], departed))
    life = text[text.index("## Your life") :]
    assert '- someone you were close to, whom you called "' in life
    assert '"der Große" (a nickname) - has died' in life  # the case speaks German
    assert life.count("whose name you never knew") == 1  # only the one with neither
    assert "inh-000041" not in text


def test_v29_says_nothing_of_departed() -> None:
    departed = [{"id": "inh-000041", "called": {"name": "Quirin", "label": None}}]
    text = _rendered(29, _request(CASES[0], departed))
    assert "Quirin" not in text and "someone you were close to" not in text


def test_v29_stays_active_until_measured() -> None:
    assert load_settings().decider_prompt_version == 29
