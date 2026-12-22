"""A3097: the mock invention's name carries the material in the job's languages, not its id."""

from __future__ import annotations

import json
from pathlib import Path

from glassworld_ai.mock_words import MockWords

REPO = Path(__file__).resolve().parents[2]
CONTENT = REPO / "content"
WORDS = MockWords.load(CONTENT)


def _catalog_types() -> list[str]:
    catalog = json.loads((CONTENT / "objects" / "start-catalog.json").read_text(encoding="utf-8"))
    return [str(t["id"]) for t in catalog["types"]]


def test_every_kind_of_the_catalog_is_named_in_each_language() -> None:
    for type_id in _catalog_types():
        names = WORDS.names(type_id)
        assert set(names) == {"de", "en"}
        for locale, name in names.items():
            assert WORDS.things[locale][type_id] in name, (type_id, locale, name)
            assert type_id not in name or WORDS.things[locale][type_id] == type_id, (type_id, name)


def test_flint_is_named_by_its_display_name() -> None:
    # A3215: the display name tells nothing about what flint can do (was "Feuerstein").
    assert WORDS.names("flint") == {
        "de": "Ding aus Grauer Knollenstein",
        "en": "Thing of Grey nodule stone",
    }


def test_an_invented_material_keeps_its_own_label() -> None:
    names = WORDS.names("inv_3fa2c19b7e04", {"de": "Wasserschale", "en": "water bowl"})
    assert names == {"de": "Ding aus Wasserschale", "en": "Thing of water bowl"}


def test_without_any_name_the_id_in_words() -> None:
    assert WORDS.names("zz_unknown_kind")["de"] == "Ding aus zz unknown kind"
