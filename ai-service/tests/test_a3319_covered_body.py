"""A3319 (D4952): a request may say of a body that it lies still, is covered and who it is.
No released prompt has a word for it yet, so every one of them reads as measured."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
BODY: dict[str, Any] = json.loads(
    (REPO / "contracts/examples/valid/decision-request.covered-body.json").read_text("utf-8")
)


@pytest.mark.parametrize("version", [33, 34, 35, 36, 38])
def test_no_released_prompt_changes_its_text_for_a_covered_body(version: int) -> None:
    template = load_prompt(REPO / "prompts", "decider/decide", version)
    before = copy.deepcopy(BODY)
    told = [
        o.pop(field, None)
        for o in before["perception"]["objects"]
        for field in ("lying_still", "covered", "who", "called")
    ]
    assert any(told)

    def text(data: dict[str, Any]) -> str:
        request = DecisionRequest.model_validate(data)
        return template.render(build_values(request, template, VOCAB, 6000, TEXTS)).user

    assert text(BODY) == text(before)
