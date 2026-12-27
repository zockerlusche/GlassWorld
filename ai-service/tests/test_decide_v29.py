"""A3215 (F5830 = B, D4694 no. 14, GWTL #54270): decide v29 names kinds of things by their display
names, never by their ids - 'healing_herb' told the model what the herb does. A changed thing is
named by its base kind. v28 and older read exactly as measured (ids as words)."""

from __future__ import annotations

import copy
import json
import re
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import humanize, naming_things, thing_names
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
BASE = json.loads(
    (REPO / "contracts/examples/valid/decision-request.hungry-berries.json").read_text("utf-8")
)
# GWTL list (B2649): the ids whose words gave away what the thing can do.
TELLING = ("healing_herb", "flint", "pyrite", "ore_chunk", "nettle", "wild_grain")
TELLING_WORDS = ("healing", "flint", "pyrite", "ore", "nettle", "grain", "heil", "feuer", "erz")
# The old words, ids read as words and the old display names (DE/EN).
OLD_WORDS = (
    "healing",
    "flint",
    "pyrite",
    "ore",
    "chunk",
    "nettle",
    "grain",
    "heilkraut",
    "feuerstein",
    "pyrit",
    "erzbrocken",
    "brennnessel",
    "wildgetreide",
    "lump",
)


def _request(types: list[str]) -> DecisionRequest:
    data: dict[str, Any] = copy.deepcopy(BASE)
    data["perception"]["objects"] = [
        {"id": f"obj-{n:04d}", "type": t, "distance_m": 3.0 + n, "known_properties": []}
        for n, t in enumerate(types, start=1)
    ]
    data["options"] = [
        {"option_id": f"o{n}", "action": "inspect", "target": f"obj-{n:04d}", "partners": []}
        for n in range(1, len(types) + 1)
    ]
    return DecisionRequest.model_validate(data)


def _rendered(version: int, types: list[str]) -> str:
    template = load_prompt(PROMPTS, "decider/decide", version)
    values = build_values(_request(types), template, VOCAB, 6000, TEXTS)
    rendered = template.render(values)
    return rendered.system + "\n" + rendered.user


def test_v29_is_v28_with_thing_names() -> None:
    """v29 = v28 + names for things (A3215) + people only as known (GWTL #54524/#54527)."""
    v28 = load_prompt(PROMPTS, "decider/decide", 28)
    v29 = load_prompt(PROMPTS, "decider/decide", 29)
    assert v29.system == v28.system and v29.user == v28.user
    assert v29.settings.pop("thing_words") == "names"
    assert v29.settings.pop("people_words") == "known"
    assert "thing_words" not in v28.settings and "people_words" not in v28.settings
    assert v29.settings == v28.settings


def test_v29_never_names_a_telling_kind_by_its_id() -> None:
    text = _rendered(29, [*TELLING, "flint_v85eec4a9eac3"]).lower()
    tokens = set(re.findall(r"[a-zäöüß]+", text))
    assert not tokens & set(OLD_WORDS), sorted(tokens & set(OLD_WORDS))
    assert "scentleaf" in text and "grey nodule stone" in text
    assert text.count("grey nodule stone") >= 2  # the changed flint by its base kind's name


def test_v28_reads_as_measured() -> None:
    assert "healing herb" in _rendered(28, ["healing_herb"]).lower()


def test_the_player_language_name_comes_from_the_new_texts() -> None:
    assert TEXTS.thing("de", "healing_herb") == "Duftkraut"
    assert TEXTS.thing("de", "waterhole") == "Wasserloch"
    assert TEXTS.thing("en", "flint") == "Grey nodule stone"


@pytest.mark.parametrize("type_id", TELLING)
def test_every_telling_kind_has_a_name_that_tells_nothing(type_id: str) -> None:
    for locale in ("de", "en"):
        name = (TEXTS.thing(locale, type_id) or "").lower()
        assert name and not any(w in name for w in TELLING_WORDS), (locale, name)


def test_naming_ends_with_the_prompt_and_leaves_other_ids_alone() -> None:
    with naming_things({"thing_words": "names"}, TEXTS):
        assert humanize("healing_herb") == "scentleaf"
        assert humanize("flint_v85eec4a9eac3") == "grey nodule stone"
        assert humanize("look_around") == "look around"  # an action is no kind of thing
    assert humanize("healing_herb") == "healing herb"
    with naming_things({}, TEXTS):
        assert humanize("healing_herb") == "healing herb"
    assert thing_names(None) == {}


CATALOG_IDS = [
    t["id"]
    for t in json.loads((REPO / "content/objects/start-catalog.json").read_text("utf-8"))["types"]
]


@pytest.mark.parametrize(
    "example",
    sorted((REPO / "contracts/examples/valid").glob("decision-request.*.json")),
    ids=lambda p: p.stem,
)
def test_no_decision_example_shows_a_telling_id_to_v29(example: Path) -> None:
    """GWTL #54270: the criterion is the rendered prompt AND the answer schema - none of the
    telling ids, neither as an id nor read as words, in whatever field the core sends a kind."""
    from glassworld_ai.decider.output import output_schema

    raw = example.read_text("utf-8")
    for n, type_id in enumerate(sorted(CATALOG_IDS, key=len, reverse=True)):
        telling = TELLING[n % len(TELLING)]  # every kind of the example becomes a telling one
        raw = re.sub(rf'"{type_id}(_v[0-9a-f]{{12}})?"(?!\s*:)', rf'"{telling}\1"', raw)
    request = DecisionRequest.model_validate_json(raw)
    template = load_prompt(PROMPTS, "decider/decide", 29)
    rendered = template.render(build_values(request, template, VOCAB, 6000, TEXTS))
    ids = [str(getattr(o.option_id, "root", o.option_id)) for o in request.options]
    schema = json.dumps(output_schema(ids, VOCAB.ids("expression"), b9=True, name=True))
    for type_id in TELLING:
        for text in (rendered.system, rendered.user, schema):
            assert type_id not in text and humanize(type_id) not in text.lower(), type_id
