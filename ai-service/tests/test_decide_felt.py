"""A3295 (GWTL #57748): decide v38 says how warm it feels in the core's own step, which knows each
inhabitant's own zone; the felt temperature only makes cold freezing. A worn thing is told with the
inhabitant's own name for it. Without the fields the text is v36's."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.config import load_settings
from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
V33 = load_prompt(REPO / "prompts", "decider/decide", 33)
V36 = load_prompt(REPO / "prompts", "decider/decide", 36)
V38 = load_prompt(REPO / "prompts", "decider/decide", 38)
BASE = json.loads(
    (REPO / "contracts/examples/valid/decision-request.hungry-berries.json").read_text("utf-8")
)


def _values(
    template: PromptTemplate,
    felt: float | None = None,
    comfort: str | None = None,
    worn: list[dict[str, Any]] | None = None,
    label: dict[str, str] | None = None,
) -> dict[str, str]:
    data: dict[str, Any] = copy.deepcopy(BASE)
    for key in ("felt_temperature_c", "worn"):
        data["inhabitant"].pop(key, None)
    data["environment"].pop("comfort", None)
    if felt is not None:
        data["inhabitant"]["felt_temperature_c"] = felt
    if comfort is not None:
        data["environment"]["comfort"] = comfort
    if worn is not None:
        data["inhabitant"]["worn"] = worn
    if label is not None:
        data["perception"]["objects"][0]["label"] = label
    return build_values(DecisionRequest.model_validate(data), template, VOCAB, 6000, TEXTS)


@pytest.mark.parametrize(
    ("felt", "comfort", "word"),
    [
        (1.0, "cold", "cold"),
        (-0.1, "cold", "freezing"),
        (0.0, "cold", "cold"),
        (7.0, "cool", "cool"),  # the same air with a fur on
        (9.0, "cool", "cool"),  # own zone begins at 10: the step counts, not the limit
        (6.5, "comfortable", "comfortable"),  # own zone begins at 6
        (27.0, "warm", "warm"),
        (31.0, "hot", "hot"),
    ],
)
def test_the_word_is_the_core_s_step(felt: float, comfort: str, word: str) -> None:
    assert f"- You feel {word}." in _values(V38, felt, comfort)["body"].splitlines()


@pytest.mark.parametrize(
    ("felt", "word"),
    [
        (-1.0, "freezing"),
        (1.0, "cold"),
        (5.0, "cool"),
        (10.0, "comfortable"),
        (27.0, "warm"),
        (30.0, "hot"),
    ],
)
def test_without_the_step_the_limits_count(felt: float, word: str) -> None:
    assert f"- You feel {word}." in _values(V38, felt)["body"].splitlines()


def test_the_limits_are_the_core_s_comfort_zone() -> None:
    model = json.loads((REPO / "content/inhabitants/model.json").read_text("utf-8"))
    zone = model["comfort_zone"]
    low, high, band = (zone[k] / 10 for k in ("min_tenth_c", "max_tenth_c", "band_tenth_c"))
    limits = {word: bound for bound, word in V38.settings["felt_words"]["bands"]}
    assert (limits["cold"], limits["cool"]) == (low - band, low)
    assert (limits["comfortable"], limits["warm"]) == (high, high + band)
    assert limits["freezing"] == V38.settings["comfort_stronger"]["cold"]["below"]


def test_every_step_of_the_vocabulary_has_its_word() -> None:
    assert set(V38.settings["comfort_words"]) == set(VOCAB.ids("comfort_level"))


@pytest.mark.parametrize("comfort", [None, "cold"])
def test_without_felt_temperature_no_word_and_the_text_of_v36(comfort: str | None) -> None:
    """GW1's switch counts here too: the step alone says nothing."""
    now = _values(V38, comfort=comfort)
    assert "You feel" not in now["body"]
    assert now == _values(V36, comfort=comfort)


def test_released_prompts_keep_their_limits() -> None:
    assert "- You feel cold." in _values(V33, 10.0, "comfortable")["body"].splitlines()


def test_a_worn_thing_is_told_by_the_own_name() -> None:
    kind = BASE["perception"]["objects"][0]["type"]
    worn = [{"slot": "body", "type_id": kind, "properties": ["warming"]}]
    label = {"de": "Zottel", "en": "shaggy"}
    language = "de" if BASE.get("display_locale", "de").startswith("de") else "en"
    line = next(row for row in _values(V38, worn=worn, label=label)["body"].splitlines())
    assert line.startswith("- You wear ")
    assert f'("{label[language]}") on the body (you think it is warming)' in line
    before = _values(V33, worn=worn, label=label)["body"]
    assert label[language] not in before


INVENTION = "inv_0123456789ab"


@pytest.mark.parametrize("version", [33, 38])
@pytest.mark.parametrize("named", [True, False])
def test_a_worn_invention_is_never_told_by_its_id(version: int, named: bool) -> None:
    """A3316: the core sends what the inhabitant calls it; without a name it is a made thing."""
    worn: dict[str, Any] = {"slot": "body", "type_id": INVENTION, "properties": []}
    if named:
        worn["label"] = {"de": "Zottelhaut", "en": "Shagskin"}
    values = _values(load_prompt(REPO / "prompts", "decider/decide", version), worn=[worn])
    assert INVENTION not in "\n".join(values.values())
    line = next(row for row in values["body"].splitlines() if row.startswith("- You wear "))
    assert line.startswith("- You wear made thing")
    if version == 38:
        assert ("Zottelhaut" in line or "Shagskin" in line) == named


def test_no_worn_field_says_nothing_about_clothes() -> None:
    assert "wear" not in _values(V38, 1.0, "cold")["body"]


def test_v38_is_active_with_the_switches_it_was_measured_with() -> None:
    """A3295 (GWTL #58890, D5031): the version and the three switches were measured together. A
    field the core sends needs its words in the active prompt."""
    assert load_settings().decider_prompt_version == 38
    core = json.loads((REPO / "content/decider/settings.json").read_text("utf-8"))
    assert core["signs_in_request"] and core["body_in_request"]["enabled"]
    assert core["need_options"]["enabled"]
    assert {"sign_words", "sign_heard", "comfort_words"} <= V38.settings.keys()
