"""A3295 (GWTL #56989/#57250, B2543): decide v35 tells the signs others show in its own words - what
one sees and what one hears from beyond sight, never who it is, what is lacking or what to do. A
heard sign is never cut from a long prompt. Without signs v35 reads as v34."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.config import load_settings
from glassworld_ai.decider.context import build_values
from glassworld_ai.decider.window import TokenRatio, Window, fit
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
V34 = load_prompt(REPO / "prompts", "decider/decide", 34)
V35 = load_prompt(REPO / "prompts", "decider/decide", 35)
BASE = json.loads(
    (REPO / "contracts/examples/valid/decision-request.hungry-berries.json").read_text("utf-8")
)
CRYING = {"size": "small", "direction": "north", "distance_m": 40, "sign": "cries"}


def _user(template: PromptTemplate, data: dict[str, Any]) -> str:
    request = DecisionRequest.model_validate(data)
    return template.render(build_values(request, template, VOCAB, 6000, TEXTS)).user


def _with(
    signs: list[str] | None = None, outlines: list[dict[str, Any]] | None = None
) -> dict[str, Any]:
    data = copy.deepcopy(BASE)
    child: dict[str, Any] = {"id": "inh-0009", "distance_m": 2.0, "life_stage": "baby"}
    if signs:
        child["visible_conditions"] = signs
    data["perception"]["inhabitants"] = [child]
    if outlines is not None:
        data["perception"]["outlines"] = outlines
    return data


def _child(user: str) -> str:
    return next(row for row in user.splitlines() if "[inh-0009]" in row and row.startswith("- "))


def _heard_from(user: str) -> str:
    return next(row for row in user.splitlines() if "about 40 m" in row)


def _heard_signs() -> set[str]:
    """Every sign the data lets one hear (a level with heard_m)."""
    aging = json.loads((REPO / "content/life/aging.json").read_text("utf-8-sig"))
    return {
        level["sign"]
        for phase in aging["phases"]
        for group in phase.get("signs", [])
        for level in group["levels"]
        if "heard_m" in level
    }


@pytest.mark.parametrize("sign", VOCAB.ids("sign"))
def test_every_sign_of_the_vocabulary_has_words(sign: str) -> None:
    words = V35.settings["sign_words"][sign]
    assert _child(_user(V35, _with([sign]))).endswith(f"; you notice: {words}")


def test_every_sign_one_can_hear_has_words() -> None:
    assert _heard_signs() == set(V35.settings["sign_heard"])


def test_several_signs_are_all_told_and_a_gone_sign_leaves_nothing() -> None:
    words = V35.settings["sign_words"]
    row = _child(_user(V35, _with(["cries", "shivers"])))
    assert f"{words['cries']}, {words['shivers']}" in row
    assert "you notice" not in _child(_user(V35, _with()))


def test_crying_from_beyond_sight_is_heard_without_who_or_why() -> None:
    told = _heard_from(_user(V35, _with(outlines=[CRYING])))
    silent = _heard_from(
        _user(V35, _with(outlines=[{k: v for k, v in CRYING.items() if k != "sign"}]))
    )
    assert told == f"{silent}; {V35.settings['sign_heard']['cries']}"
    said = " ".join([*V35.settings["sign_heard"].values(), *V35.settings["sign_words"].values()])
    for never in ("child", "baby", "hungry", "thirst", "cold", "alone", "need", "help", "should"):
        assert never not in said


def test_the_prompt_before_reads_as_measured() -> None:
    assert _child(_user(V34, _with(["cries"]))).endswith("; you notice: cries")
    assert "crying" not in _user(V34, _with(outlines=[CRYING]))


def test_a_heard_sign_is_never_cut_from_a_long_prompt() -> None:
    near = [{"size": "large", "direction": "south", "distance_m": 10 + n} for n in range(6)]
    request = DecisionRequest.model_validate(_with(outlines=[*near, CRYING]))

    def render(asked: DecisionRequest) -> Any:
        return V35.render(build_values(asked, V35, VOCAB, 6000, TEXTS))

    tight = Window(300, 200, 64, 0.3, ("outlines",))  # nothing fits: every droppable outline goes
    fitted = fit(request, render, tight, TokenRatio(0.3))
    assert [o.sign is not None for o in fitted.request.perception.outlines or []] == [True]
    assert fitted.dropped["outlines"] == len(near)


def test_v35_is_v34_with_the_two_tables() -> None:
    assert (V35.system, V35.user) == (V34.system, V34.user)
    new = dict(V35.settings)
    assert new.pop("sign_words") and new.pop("sign_heard")
    assert new == dict(V34.settings)
    assert _user(V35, BASE) == _user(V34, BASE)


def test_v35_is_inactive_until_measured() -> None:
    assert load_settings().decider_prompt_version == 33
