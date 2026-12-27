"""Builds ai-service/testsets/b9/a14.v3.json from v2 (A3351, GWTL #58755): the same situations with
two mistakes of the requests put right. v1 and v2 stay unchanged for comparability.

    uv run python tools/testsets/build_a14_v3.py [--check]

- name_the_newborn (DE and EN): the newborn in sight (inh-0009) was not among the family ties, so
  the asker was offered to name a child that was not its own. The core sends every own child there.
- grief_visits_grave: the grave the options aim at was not in sight, so the prompt could only show
  its id. The core offers visiting a grave only for one it perceives.
"""

from __future__ import annotations

import argparse
import copy
import json
import sys
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[2]
SETS = ROOT / "ai-service" / "testsets" / "b9"

NEWBORN = {"other": "inh-0009", "relation": "child", "deceased": False}
GRAVE = {"id": "obj-0099", "type": "grave", "distance_m": 6.0, "known_properties": []}
NOTE = (
    " v3 (A3351, GWTL #58755): v2 with two requests put right - the newborn to name is the "
    "asker's own child in its family ties (name_the_newborn, name_the_newborn_en), and the grave "
    "to visit is in sight (grief_visits_grave)."
)


def build() -> str:
    data: dict[str, Any] = json.loads((SETS / "a14.v2.json").read_text(encoding="utf-8"))
    new = copy.deepcopy(data)
    new["version"] = 3
    new["purpose"] = str(data["purpose"]) + NOTE
    cases = {case["id"]: case["request"] for case in new["cases"]}
    for name in ("name_the_newborn", "name_the_newborn_en"):
        cases[name]["inhabitant"]["family"].append(NEWBORN)
    cases["grief_visits_grave"]["perception"]["objects"].append(GRAVE)
    return json.dumps(new, ensure_ascii=False, indent=2) + "\n"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="fail if the file is not up to date")
    args = parser.parse_args(argv)
    target, text = SETS / "a14.v3.json", build()
    if args.check:
        same = target.exists() and target.read_text(encoding="utf-8") == text
        print("A14_V3_OK" if same else "A14_V3_DIFFERS")
        return 0 if same else 1
    target.write_text(text, encoding="utf-8", newline="\n")
    print(f"written {target.relative_to(ROOT)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
