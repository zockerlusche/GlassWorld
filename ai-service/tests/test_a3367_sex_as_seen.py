"""A3367 (GWTL #59062, D5035): a request may say of others whether they are female or male. No
prompt up to v39 has a word for it, so every one of them reads as measured."""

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
SEEN: dict[str, Any] = json.loads(
    (REPO / "contracts/examples/valid/decision-request.sex-as-seen.json").read_text("utf-8")
)


@pytest.mark.parametrize("version", [33, 34, 35, 36, 38, 39])
def test_no_prompt_so_far_changes_its_text_for_it(version: int) -> None:
    template = load_prompt(REPO / "prompts", "decider/decide", version)
    before = copy.deepcopy(SEEN)
    perception = before["perception"]
    told = [
        other.pop("sex", None)
        for other in [
            *before["inhabitant"]["family"],
            *before["departed"],
            *perception["inhabitants"],
            *perception["remembered_inhabitants"],
            *perception["objects"],
        ]
    ]
    assert sum(sex is not None for sex in told) == 7

    def text(data: dict[str, Any]) -> str:
        request = DecisionRequest.model_validate(data)
        return template.render(build_values(request, template, VOCAB, 6000, TEXTS)).user

    assert text(SEEN) == text(before)
