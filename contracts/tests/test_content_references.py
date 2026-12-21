"""Cross-checks between data files and the vocabulary (B2-1, Bogen 26 S1, Python side).

The schemas check each file on its own. These tests check what the schemas cannot:
- every vocabulary id has a display text in every language (``vocab.<kind>.<id>``), and no
  display text names an unknown id (same rule as the C# catalog tests, for the AI service);
- ids that data files use for biomes, epochs, weather, day phases and properties exist in the
  vocabulary;
- the tables that *define* something per vocabulary id (biomes, epochs, weather states, day
  phases) cover every id of their kind exactly once.
"""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any, cast

import pytest

CONTENT = Path(__file__).resolve().parents[2] / "content"


def _load(relative: str) -> Any:
    return json.loads((CONTENT / relative).read_text(encoding="utf-8"))


def _vocabulary() -> dict[str, list[str]]:
    kinds: dict[str, list[str]] = {}
    for path in sorted((CONTENT / "vocabulary").glob("*.json")):
        data = json.loads(path.read_text(encoding="utf-8"))
        kinds.setdefault(data["kind"], []).extend(entry["id"] for entry in data["entries"])
    return kinds


VOCABULARY = _vocabulary()
LOCALES = sorted(p.stem for p in (CONTENT / "i18n").glob("*.json"))


def _values(node: Any, path: str) -> list[Any]:
    """Values at a simple path: ``a.b[].c`` (``[]`` = every list element)."""
    current: list[Any] = [node]
    for part in path.split("."):
        each = part.endswith("[]")
        key = part.removesuffix("[]")
        found: list[Any] = []
        for item in current:
            if isinstance(item, dict) and key in item:
                found.append(cast(dict[str, Any], item)[key])
        if each:
            found = [element for item in found for element in cast(list[Any], item)]
        current = found
    return current


# (data file under content/, path to the ids, vocabulary kind)
REFERENCES = [
    # A1579: oven, furnace by properties
    ("processes/rules.json", "heat_raise[].properties_near[]", "property"),
    ("processes/rules.json", "heat_raise[].raises_to", "heat_level"),
    ("look/figures.json", "mood_faces[].mood", "mood"),  # A1802: the resting face by mood
    ("look/objects.json", "focus.mark_events[]", "event"),  # A1796: a calm mark after these events
    ("invention/base_functions.json", "functions[].grants_properties[]", "property"),
    ("world/biomes.json", "biomes[].id", "biome"),
    ("world/biomes.json", "fallback_biome", "biome"),
    ("world/biomes.json", "rules[].biome", "biome"),
    ("world/spawns.json", "spawns[].biome", "biome"),
    ("world/spawns.json", "mandatory[].properties_all[]", "property"),
    ("world/spawns.json", "mandatory[].properties_none[]", "property"),
    ("climate/temperate.json", "weather.states[].weather", "weather"),
    ("climate/temperate.json", "weather.seasons[].transitions[].from_weather", "weather"),
    ("climate/temperate.json", "weather.seasons[].transitions[].to[].weather", "weather"),
    ("look/epochs.json", "epochs[].id", "epoch"),
    ("look/daylight.json", "phases[].phase", "time_of_day"),
    ("music/music.json", "rules[].times_of_day[]", "time_of_day"),
    ("look/figures.json", "greeting.wave_expressions[]", "expression"),
    ("look/figures.json", "greeting.decline_expression", "expression"),
    ("look/figures.json", "greeting.not_understood_expression", "expression"),
    ("sound/sound_map.json", "ambience[].biome", "biome"),
    ("sound/sound_map.json", "animals[].biomes[]", "biome"),
    ("sound/sound_map.json", "animals[].times_of_day[]", "time_of_day"),
    ("writing/media.json", "media[].id", "writing_medium"),
    ("writing/media.json", "media[].weather_loss[].weather", "weather"),
    ("writing/media.json", "media[].tool_properties[]", "property"),
    ("writing/media.json", "read.curiosity_trait", "trait"),
    ("inhabitants/model.json", "skills[].id", "skill"),
    ("skills/practice.json", "practice[].skill", "skill"),
    ("skills/practice.json", "practice[].action", "action"),
    ("effects/basic-actions.json", "rules[].marks", "mark"),
]

# Tables that define one entry per vocabulary id of their kind.
DEFINITIONS = [
    ("world/biomes.json", "biomes[].id", "biome"),
    ("look/epochs.json", "epochs[].id", "epoch"),
    ("climate/temperate.json", "weather.states[].weather", "weather"),
    ("look/daylight.json", "phases[].phase", "time_of_day"),
    ("writing/media.json", "media[].id", "writing_medium"),
    ("inhabitants/model.json", "skills[].id", "skill"),
]


@pytest.mark.parametrize("locale", LOCALES)
def test_every_vocabulary_id_has_a_display_text(locale: str) -> None:
    keys = {entry["key"] for entry in _load(f"i18n/{locale}.json")["entries"]}
    expected = {f"vocab.{kind}.{i}" for kind, ids in VOCABULARY.items() for i in ids}
    # Object types are named too (help window, A1340); same rule as the C# CatalogTests.
    expected |= {
        f"vocab.object.{t['id']}"
        for path in sorted((CONTENT / "objects").glob("*.json"))
        for t in json.loads(path.read_text(encoding="utf-8"))["types"]
    }
    # Base functions are named too (D827 R31); their English descriptions stay in the data.
    expected |= {
        f"vocab.base_function.{f['id']}"
        for f in _load("invention/base_functions.json")["functions"]
    }
    assert sorted(expected - keys) == [], f"{locale}: vocabulary ids without display text"
    stale = {k for k in keys if k.startswith("vocab.")} - expected
    assert sorted(stale) == [], f"{locale}: display texts for unknown vocabulary ids"


@pytest.mark.parametrize(("file", "path", "kind"), REFERENCES)
def test_data_uses_known_vocabulary_ids(file: str, path: str, kind: str) -> None:
    used = _values(_load(file), path)
    assert used, f"{file} {path}: path finds nothing (data layout changed?)"
    unknown = sorted({str(v) for v in used} - set(VOCABULARY[kind]))
    assert unknown == [], f"{file} {path}: not in vocabulary '{kind}'"


@pytest.mark.parametrize(("file", "path", "kind"), DEFINITIONS)
def test_definition_tables_cover_their_vocabulary_once(file: str, path: str, kind: str) -> None:
    defined = [str(v) for v in _values(_load(file), path)]
    duplicates = sorted({v for v in defined if defined.count(v) > 1})
    assert duplicates == [], f"{file}: defined twice"
    missing = sorted(set(VOCABULARY[kind]) - set(defined))
    assert missing == [], f"{file}: no entry for these '{kind}' ids"
