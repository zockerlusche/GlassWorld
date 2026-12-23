"""Builds the next version of every test set that named kinds the game does not have (A3235,
GWTL #56146): red_berry_bush, apple_tree, blue_berry_bush, blue_mushroom and pond_water occur
nowhere in content/, so the services showed them without a name ('das komische Ding'). The new
version keeps every situation and swaps only the kind for the one that is really there - the
thing the options act on (eat, pick up, drink, inspect) - and the old version stays unchanged for
comparability.

    uv run python tools/testsets/build_real_kinds_v2.py [--check]
"""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path
from typing import Any, cast

ROOT = Path(__file__).resolve().parents[2]
SETS = ROOT / "ai-service" / "testsets"

# old kind -> real kind and why (biome, what the options do with it)
KINDS: dict[str, tuple[str, str]] = {
    "red_berry_bush": (
        "red_berry",
        "eaten and inspected: the red berry (meadow, grows on the berry bush)",
    ),
    "apple_tree": (
        "apple",
        "known as edible, gone to and eaten: the apple (forest, on the fruit tree)",
    ),
    "blue_berry_bush": (
        "blue_berry",
        "eaten and picked up: the blueberry (forest, grows on the berry bush)",
    ),
    "blue_mushroom": (
        "red_mushroom",
        "an unknown mushroom one fears, inspected or eaten: the red mushroom",
    ),
    "pond_water": ("waterhole", "unknown water to drink or inspect: the waterhole"),
}

# old file -> new file (same folder)
FILES = {
    "decider/cases.v1.json": "decider/cases.v2.json",
    "decider/a3088.v1.json": "decider/a3088.v2.json",
    "decider/a3118.v1.json": "decider/a3118.v2.json",
    "decider/a3121.v1.json": "decider/a3121.v2.json",
    "decider/a3204.v1.json": "decider/a3204.v2.json",
    "b4b/build_stuck.v1.json": "b4b/build_stuck.v2.json",
    "b9/a14.v1.json": "b9/a14.v2.json",
    "b9/a15.v1.json": "b9/a15.v2.json",
}

NOTE = (
    " v{version} (A3235, GWTL #56146): the situations of v{old} with kinds the game has - "
    "{swaps}; v{old} named kinds that occur nowhere in content/ and stays unchanged for "
    "comparability."
)
# GWTL #56214: the B9 acceptance runs on v2 from A3235 on; v1 stays for comparisons.
ACCEPTANCE = " B9 acceptance set since A3235 (GWTL #56214); v{old} stays only for comparisons."


def swap(value: object, used: set[str]) -> object:
    """Every string that is exactly an old kind becomes the real one; nothing else changes."""
    if isinstance(value, dict):
        return {str(k): swap(v, used) for k, v in cast(dict[Any, Any], value).items()}
    if isinstance(value, list):
        return [swap(v, used) for v in cast(list[Any], value)]
    if isinstance(value, str) and value in KINDS:
        used.add(value)
        return KINDS[value][0]
    return value


def build(old: Path) -> tuple[str, list[str]]:
    data = json.loads(old.read_text(encoding="utf-8"))
    used: set[str] = set()
    cases = swap(data["cases"], used)
    version = int(data["version"]) + 1
    swaps = ", ".join(f"{k} -> {KINDS[k][0]}" for k in sorted(used))
    new = dict(data)
    new["version"] = version
    new["purpose"] = str(data["purpose"]) + NOTE.format(
        version=version, old=data["version"], swaps=swaps
    )
    if old.parent.name == "b9":
        new["purpose"] += ACCEPTANCE.format(old=data["version"])
    new["cases"] = cases
    return json.dumps(new, ensure_ascii=False, indent=2) + "\n", sorted(used)


def table(old: Path) -> list[str]:
    """Per case the kinds swapped - for the pull request."""
    data = json.loads(old.read_text(encoding="utf-8"))
    rows: list[str] = []
    for case in data["cases"]:
        used: set[str] = set()
        swap(case, used)
        if used:
            rows.append(
                f"| {case['id']} | "
                + ", ".join(f"{k} -> {KINDS[k][0]}" for k in sorted(used))
                + " |"
            )
    return rows


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--check", action="store_true", help="fail if a new version is not up to date"
    )
    parser.add_argument("--table", action="store_true", help="print the swaps per case (markdown)")
    args = parser.parse_args(argv)
    stale: list[str] = []
    for old_name, new_name in FILES.items():
        old, new = SETS / old_name, SETS / new_name
        if args.table:
            print(f"\n**{old_name} -> {new_name}**\n\n| case | kinds |\n|---|---|")
            print("\n".join(table(old)))
            continue
        text, used = build(old)
        if not used:
            raise SystemExit(f"{old_name}: no old kind in it - nothing to build")
        if args.check:
            if not new.exists() or new.read_text(encoding="utf-8") != text:
                stale.append(new_name)
        else:
            new.write_bytes(text.encode("utf-8"))
            print(f"{new_name}: {', '.join(used)}")
    if stale:
        print("not up to date, run tools/testsets/build_real_kinds_v2.py: " + ", ".join(stale))
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
