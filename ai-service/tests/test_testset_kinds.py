"""A3235 (GWTL #56146): every kind of thing a test set names is a kind of the data - a name in
DE and EN (vocab.object.<kind>) - or a thing made in the world (inv_<hex>, shown by the name the
inhabitants gave it). Five kinds that occur nowhere in content/ (red_berry_bush, apple_tree, ...)
were shown without a name as 'das komische Ding' and made the thoughts of L11769 look monotonous.
Old versions of a set stay unchanged for comparability and are named below."""

from __future__ import annotations

import json
from collections.abc import Iterator
from pathlib import Path
from typing import Any, cast

import pytest

from glassworld_ai.texts import TextCatalog

REPO = Path(__file__).resolve().parents[2]
SETS = REPO / "ai-service" / "testsets"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")

# old versions, kept as they were measured (GWTL #56146) - their newer version has real kinds
OLD_VERSIONS: dict[str, set[str]] = {
    "decider/cases.v1.json": {
        "red_berry_bush",
        "apple_tree",
        "blue_berry_bush",
        "blue_mushroom",
        "pond_water",
    },
    "decider/a3088.v1.json": {"red_berry_bush"},
    "decider/a3118.v1.json": {"red_berry_bush"},
    "decider/a3121.v1.json": {"red_berry_bush"},
    "decider/a3204.v1.json": {"red_berry_bush", "apple_tree"},
    "b4b/build_stuck.v1.json": {"red_berry_bush", "apple_tree"},
    "b9/a14.v1.json": {"red_berry_bush", "apple_tree"},
    "b9/a15.v1.json": {"red_berry_bush", "apple_tree"},
}


# requests copied unchanged from a real run: what the core sent stays as it was (A3278)
REAL_REQUESTS: dict[str, set[str]] = {
    # L12349 (#912 06e048b5) tick 2164: a memory about the kind 'sheep' (memory.recent.about,
    # kind 'type') - an animal species, which has no word by design (D763); reported to GWTL
    "decider/a3278-crowded.v1.json": {"sheep"},
}


def _kinds(value: object, key: str | None = None) -> Iterator[str]:
    """The kinds a set names: a thing seen (type beside distance_m), a subject or topic of the
    kind 'type', an invention's materials ([kind, properties]) and a voice case's kind."""
    if isinstance(value, dict):
        data = cast(dict[str, Any], value)
        if data.get("kind") == "type" and isinstance(data.get("id"), str):
            yield data["id"]
        if "distance_m" in data and isinstance(data.get("type"), str):
            yield data["type"]
        for k, v in data.items():
            yield from _kinds(v, k)
    elif isinstance(value, list):
        items = cast(list[Any], value)
        if key == "materials":
            for item in items:
                if isinstance(item, list) and item and isinstance(item[0], str):
                    yield item[0]
        for item in items:
            yield from _kinds(item)  # the key holds for this list only


def _voice_kinds(data: dict[str, Any]) -> Iterator[str]:
    for case in cast(list[dict[str, Any]], data.get("cases", [])):
        if isinstance(case.get("kind"), str):
            yield case["kind"]


def _named(kind: str) -> bool:
    return kind.startswith("inv_") or all(TEXTS.thing(locale, kind) for locale in ("de", "en"))


SET_FILES = sorted(p.relative_to(SETS).as_posix() for p in SETS.rglob("*.json"))


@pytest.mark.parametrize("name", SET_FILES)
def test_every_kind_in_a_test_set_is_a_kind_of_the_data(name: str) -> None:
    data = json.loads((SETS / name).read_text(encoding="utf-8"))
    kinds = set(_kinds(data))
    if name.startswith("conversation/voice"):
        kinds |= set(_voice_kinds(data))
    unknown = {k for k in kinds if not _named(k)}
    assert unknown == OLD_VERSIONS.get(name, set()) | REAL_REQUESTS.get(name, set()), (
        f"{name}: kinds without a name in content/i18n (vocab.object.<kind> DE and EN) - "
        "use a kind of the data or mark a made thing as inv_<hex>"
    )


def test_the_old_versions_have_a_newer_one() -> None:
    for name in OLD_VERSIONS:
        stem, version, _ = name.rsplit(".", 2)
        newer = SETS / f"{stem}.v{int(version[1:]) + 1}.json"
        assert newer.exists(), name


def test_the_check_finds_a_kind_without_a_name() -> None:
    seen = {"perception": {"objects": [{"id": "o", "type": "red_berry_bush", "distance_m": 1.0}]}}
    told = {"subject": {"kind": "type", "id": "apple_tree"}}
    made: dict[str, object] = {
        "materials": [["clay", ["malleable"]], ["inv_3fa2c19b7e04", ["hard"]]]
    }
    assert {k for k in _kinds([seen, told, made]) if not _named(k)} == {
        "red_berry_bush",
        "apple_tree",
    }


def test_the_new_versions_are_built_from_the_old_ones() -> None:
    """The v2 sets come from tools/testsets/build_real_kinds_v2.py - only the kinds swapped."""
    import importlib.util

    path = REPO / "tools" / "testsets" / "build_real_kinds_v2.py"
    spec = importlib.util.spec_from_file_location("build_real_kinds_v2", path)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    assert module.main(["--check"]) == 0
