"""Reachability check of the content data (A1464, D643).

Builds a graph from the things that can occur on an island through the combination rules and the
processing rules to heat levels, tech levels and basic goals, and names everything that cannot be
reached ("gaps"). It reads data only and decides nothing in the game: it says what is possible,
never how. The test ``contracts/tests/test_reachability.py`` compares the gaps with the accepted
ones in ``content/world/reachability.json``.

What the graph assumes (it is a check of the data, not a simulation):

- A thing is its set of true properties. Quantities, distances and regrowth are not counted:
  what the spawn table, the drink spots or the caves of a preset name can occur.
- A combination rule can fire when every input slot is filled by a reachable thing; it makes its
  ``creates`` types reachable.
- A processing rule can fire when every input and its tool are filled by reachable things and its
  ``heat_min`` is a reachable heat level. Its result is the first input with the added and
  removed properties. The tech level of a rule is not a gate here: a tech level counts as
  reachable when a rule of that level can fire and all levels before it are reachable.
- Heat levels come from the data as the core reads them (A1533): a reachable type with a
  ``heat_level`` param burns at that level, its embers give ``fire/settings.json``
  ``course.embers_heat_level``, and a ``processes/rules.json`` ``heat_raise`` lifts it when
  its ``properties_near`` are reachable. ``Sources.heat_levels`` adds levels an island offers
  without any burning thing.

Run ``python -m glassworld_contracts.reachability [content directory]`` for a Markdown report.
"""

from __future__ import annotations

import json
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import Any, cast

Thing = frozenset[str]

# Upper bound of derived things (property sets); far above what the data can produce today.
MAX_THINGS = 20_000


@dataclass(frozen=True)
class Sources:
    """What an island offers before any rule fires."""

    preset: str
    types: frozenset[str]
    heat_levels: frozenset[str]
    soils: frozenset[str] = frozenset()


@dataclass(frozen=True)
class Reach:
    """Everything reachable for one preset, and the gaps."""

    preset: str
    types: frozenset[str]
    things: frozenset[Thing]
    combinations: frozenset[str]
    processes: frozenset[str]
    properties: frozenset[str]
    heat_levels: frozenset[str]
    tech_levels: tuple[str, ...]
    goals: frozenset[str]
    gaps: tuple[str, ...]


def _load(content: Path, relative: str) -> dict[str, Any]:
    return cast(dict[str, Any], json.loads((content / relative).read_text(encoding="utf-8")))


def _ids(content: Path, vocabulary: str) -> list[str]:
    entries = _load(content, f"vocabulary/{vocabulary}.json")["entries"]
    return [str(entry["id"]) for entry in entries]


def _fits(thing: Thing, condition: dict[str, Any] | None) -> bool:
    if condition is None:
        return True
    return set(condition["properties_all"]) <= thing and not (
        set(condition.get("properties_none", [])) & thing
    )


def sources(content: Path, preset_file: Path) -> Sources:
    """The object types a preset can place: spawn table, drink spots and caves."""
    preset = cast(dict[str, Any], json.loads(preset_file.read_text(encoding="utf-8")))
    types = {str(s["object_type"]) for s in _load(content, "world/spawns.json")["spawns"]}
    types |= {str(d["object_type"]) for d in preset["water"]["drink_spots"]}
    if int(preset["caves"]["max"]) > 0:
        types.add(str(preset["caves"]["object_type"]))
    # A1578: the soils the preset's underground can have (soil rules and the fallback);
    # digging brings them up.
    underground = cast(dict[str, Any], preset.get("underground") or {})
    soils = {str(r["soil"]) for r in cast(list[dict[str, Any]], underground.get("soil_rules", []))}
    if underground.get("fallback_soil") is not None:
        soils.add(str(underground["fallback_soil"]))
    return Sources(str(preset["id"]), frozenset(types), frozenset(), frozenset(soils))


def analyse(content: Path, start: Sources) -> Reach:
    """The closure of the rules over what the preset offers, and what stays out of reach."""
    catalog_types = [
        cast(dict[str, Any], t)
        for path in sorted((content / "objects").glob("*.json"))
        for t in json.loads(path.read_text(encoding="utf-8"))["types"]
    ]
    catalog = {str(t["id"]): frozenset(cast(list[str], t["properties"])) for t in catalog_types}
    # A1533: what burns at which heat level (the fire type's heat_level param, B2700).
    burns_at = {
        str(t["id"]): str(t["params"]["heat_level"])
        for t in catalog_types
        if isinstance(t.get("params"), dict) and t["params"].get("heat_level") is not None
    }
    combinations = [
        cast(dict[str, Any], rule)
        for path in sorted((content / "rules").glob("*.json"))
        for rule in json.loads(path.read_text(encoding="utf-8"))["rules"]
    ]
    # B5-10: a fire that burns down leaves its remains (content/fire/settings.json).
    fire_path = content / "fire/settings.json"
    fire_data = (
        cast(dict[str, Any], json.loads(fire_path.read_text(encoding="utf-8")))
        if fire_path.exists()
        else {}
    )
    remains = cast(list[dict[str, str]], fire_data.get("remains", []))
    # B2736: a fire burning down gives the embers' heat level.
    course = cast(dict[str, Any], fire_data.get("course") or {})
    embers = course.get("embers_heat_level")
    process_data = _load(content, "processes/rules.json")
    # A1579: an enclosing hollow near a fire makes it an oven, air drawn through it a furnace.
    raises = cast(list[dict[str, Any]], process_data.get("heat_raise") or [])
    implied = set(cast(list[str], _load(content, "invention/settings.json")["implied_properties"]))
    processes = cast(list[dict[str, Any]], process_data["rules"])
    heat_order = [str(h) for h in process_data["heat_levels"]]
    tech_order = _ids(content, "tech_levels")
    settings = _load(content, "world/reachability.json")

    digging_path = content / "world/digging.json"
    digging = (
        cast(dict[str, Any], json.loads(digging_path.read_text(encoding="utf-8")))
        if digging_path.exists()
        else None
    )
    # A3146: a held container with the scoop property scoops a portion at a source.
    containers_path = content / "world/containers.json"
    containers = (
        cast(dict[str, Any], json.loads(containers_path.read_text(encoding="utf-8")))
        if containers_path.exists()
        else None
    )
    soils = start.soils
    types = set(start.types & catalog.keys())
    things: set[Thing] = {catalog[t] for t in types}
    fired_combinations: set[str] = set()
    fired_processes: set[str] = set()
    heat: set[str] = set(start.heat_levels)
    changed = True
    while changed:
        changed = False
        # A1533: the heat of what can burn now, its embers and the raises (as the core reads them).
        burning = {burns_at[t] for t in types if t in burns_at}
        offered = set(burning)
        if burning and embers is not None:
            offered.add(str(embers))
        if burning:
            have = {p for thing in things for p in thing} | implied
            offered |= {
                str(r["raises_to"])
                for r in raises
                if set(cast(list[str], r["properties_near"])) <= have
            }
        if not offered <= heat:
            heat |= offered
            changed = True
        for rule in combinations:
            slots = cast(list[dict[str, Any]], rule["inputs"])
            if all(any(set(slot["properties"]) <= thing for thing in things) for slot in slots):
                fired_combinations.add(str(rule["id"]))
                for created in cast(list[str], rule["creates"]):
                    if created in catalog and created not in types:
                        types.add(created)
                        things.add(catalog[created])
                        changed = True
        for rule in processes:
            needs = rule["heat_min"]
            if needs is not None and not _heat_reached(str(needs), frozenset(heat), heat_order):
                continue
            inputs = cast(list[dict[str, Any]], rule["inputs"])
            if not all(any(_fits(thing, slot) for thing in things) for slot in inputs):
                continue
            if rule["tool"] is not None and not any(_fits(thing, rule["tool"]) for thing in things):
                continue
            fired_processes.add(str(rule["id"]))
            result = cast(dict[str, Any], rule["result"])
            produced = result["produces"]
            if produced is not None and str(produced) in catalog and str(produced) not in types:
                types.add(str(produced))
                things.add(catalog[str(produced)])
                changed = True
            added = set(cast(list[str], result["add_properties"]))
            removed = set(cast(list[str], result["remove_properties"]))
            for thing in [t for t in things if _fits(t, inputs[0])]:
                made = frozenset((thing | added) - removed)
                if made not in things:
                    if len(things) >= MAX_THINGS:
                        raise RuntimeError("The processing rules produce too many things.")
                    things.add(made)
                    changed = True

        # A1578 (K5, R34): digging - bare hands bring up the top layer's materials and make
        # a pit; a reachable thing
        # with the tool property reaches the deeper layers, the ore and the well.
        for dug in _dug_types(
            digging,
            soils,
            any(digging is not None and str(digging["tool_property"]) in t for t in things),
        ):
            if dug in catalog and dug not in types:
                types.add(dug)
                things.add(catalog[dug])
                changed = True

        if containers is not None and any(
            str(containers["property"]) in t and str(containers["scoop"]["needs_property"]) in t
            for t in things
        ):
            for scoop in cast(list[dict[str, str]], containers["scoop"]["portions"]):
                portion = scoop["portion"]
                if scoop["source"] in types and portion in catalog and portion not in types:
                    types.add(portion)
                    things.add(catalog[portion])
                    changed = True

        for left in remains:
            if left["burnt"] in types and left["left"] in catalog and left["left"] not in types:
                types.add(left["left"])
                things.add(catalog[left["left"]])
                changed = True

    properties: set[str] = {p for thing in things for p in thing}
    # Properties an invention carries by the data count as reachable
    # (content/invention/settings.json, implied_properties).
    properties |= implied

    tech: list[str] = []
    for level in tech_order:
        rules_of_level = [r for r in processes if r["tech_level"] == level]
        if rules_of_level and not any(str(r["id"]) in fired_processes for r in rules_of_level):
            break
        tech.append(level)

    goals = {
        str(goal["id"])
        for goal in cast(list[dict[str, Any]], settings["goals"])
        if any(_fits(thing, cond) for cond in goal["any_of"] for thing in things)
    }

    gaps = [f"type:{t}" for t in catalog if t not in types]
    gaps += [f"combination:{r['id']}" for r in combinations if r["id"] not in fired_combinations]
    gaps += [f"process:{r['id']}" for r in processes if r["id"] not in fired_processes]
    gaps += [f"property:{p}" for p in _ids(content, "properties") if p not in properties]
    gaps += [f"heat:{h}" for h in heat_order if not _heat_reached(h, frozenset(heat), heat_order)]
    gaps += [f"tech:{level}" for level in tech_order if level not in tech]
    gaps += [f"goal:{g['id']}" for g in settings["goals"] if g["id"] not in goals]
    return Reach(
        preset=start.preset,
        types=frozenset(types),
        things=frozenset(things),
        combinations=frozenset(fired_combinations),
        processes=frozenset(fired_processes),
        properties=frozenset(properties),
        heat_levels=frozenset(
            h for h in heat_order if _heat_reached(h, frozenset(heat), heat_order)
        ),
        tech_levels=tuple(tech),
        goals=frozenset(goals),
        gaps=tuple(sorted(gaps)),
    )


def _dug_types(digging: dict[str, Any] | None, soils: frozenset[str], tool: bool) -> set[str]:
    """What digging can bring up: by hand the layers marked by_hand (their soil materials
    and the pit), with a tool
    every layer, the ore and the well (A1578)."""
    if digging is None or not soils:
        return set()
    found = {str(digging["pit_type"])}
    for layer in cast(list[dict[str, Any]], digging["layers"]):
        if not tool and not layer.get("by_hand", False):
            continue
        by_soil = cast(dict[str, str], layer.get("by_soil") or {})
        hard: set[str] = set() if tool else set(cast(list[str], layer.get("not_by_hand_on") or []))
        open_soils = {s for s in soils if s not in hard}
        found |= {by_soil[s] for s in open_soils if s in by_soil}
        if layer.get("material") is not None and any(s not in by_soil for s in open_soils):
            found.add(str(layer["material"]))
    if tool:
        found.add(str(digging["well_type"]))
        if digging.get("ore") is not None:
            found.add(str(digging["ore"]["type"]))
    return found


def _heat_reached(level: str, reached: frozenset[str], order: list[str]) -> bool:
    """A heat level is there when it or a hotter one is reachable."""
    return any(h in reached and order.index(h) >= order.index(level) for h in order)


def known_gaps(content: Path) -> dict[str, str]:
    """The accepted gaps of content/world/reachability.json with their reasons."""
    entries = cast(list[dict[str, str]], _load(content, "world/reachability.json")["known_gaps"])
    return {entry["gap"]: entry["reason"] for entry in entries}


def presets(content: Path) -> list[Path]:
    """The preset files the check runs over."""
    return sorted((content / "world" / "presets").glob("*.json"))


def report(content: Path) -> str:
    """A Markdown report for people: what is reachable and which gaps are open."""
    known = known_gaps(content)
    lines = ["# Reachability of the content data", ""]
    for preset_file in presets(content):
        reach = analyse(content, sources(content, preset_file))
        lines += [
            f"## Preset `{reach.preset}`",
            "",
            f"- Object types reachable: {len(reach.types)}",
            f"- Different things (property sets) reachable: {len(reach.things)}",
            f"- Combination rules that can fire: {', '.join(sorted(reach.combinations)) or 'none'}",
            f"- Processing rules that can fire: {len(reach.processes)}",
            f"- Heat levels: {', '.join(sorted(reach.heat_levels)) or 'none'}",
            f"- Tech levels: {', '.join(reach.tech_levels) or 'none'}",
            f"- Goals met: {', '.join(sorted(reach.goals)) or 'none'}",
            "",
            "| Gap | Accepted | Reason |",
            "| --- | --- | --- |",
        ]
        lines += [
            f"| `{gap}` | {'yes' if gap in known else 'NO'} | {known.get(gap, 'not listed')} |"
            for gap in reach.gaps
        ]
        lines.append("")
    return "\n".join(lines)


if __name__ == "__main__":
    default = Path(__file__).resolve().parents[4] / "content"
    sys.stdout.write(report(Path(sys.argv[1]) if len(sys.argv) > 1 else default) + "\n")
