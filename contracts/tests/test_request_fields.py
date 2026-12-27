"""A3316 (GWTL #57740): request fields the core never fills or the AI service never reads.

Since B2540 ``felt_temperature_c`` and ``worn`` were in the contract and in the prompt text, but the
core never filled them, so the AI could not notice that a fur helps against the cold (D4896). This
test only looks for the field's name in the sources: a common name (``label``, ``kind``) can hide a
gap. A gap that is known stands below with its reason; when it is closed, its line has to go.
"""

import json
import re
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[2]
SCHEMAS = ROOT / "contracts" / "schemas"

NOT_FILLED = {
    "InhabitantState.reputation": "comes with gossip (B9)",
    "InhabitantState.culture": "comes with the culture entries (A3103)",
    "SettlementContext.sayings": "comes with the culture entries (A3103)",
    "InhabitantState.recent_days": "not sent any more, older recordings and saves have it (A3317)",
    "DayRecord.fields": "only in recent_days, see there (A3317)",
}

NOT_READ = {
    "DecisionRequest.deadline_ms": "for the service around the prompt, not for the prompt",
    "InhabitantState.callings": "read by the look back, not by the decider",
    "InhabitantState.recent_days": "not sent any more, older recordings and saves have it (A3317)",
    "FeltCondition.since_tick": "how long it lasts is not told",
    "MemoryEvent.times": "how often is not told",
    "PerceivedAnimal.species": "left out on purpose: the inhabitants have no word for it (D763)",
    "Place.x_m": "a place is told by distance and direction",
    "Place.z_m": "a place is told by distance and direction",
    "EnvironmentState.light": "time of day and sight say it",
    "LevelEntry.floor": "only in the jobs of a talk and the look back, never here (A3308, #57608)",
    "PerceivedObject.above_m": "that a thing hangs high is not told",
}

# Not read yet either, but the test for it cannot see that: another field of the same name is read
# (CalledAs.sex, for a nickname's article). Whoever reads one of them takes its line out.
NOT_READ_BUT_HIDDEN = {
    "FamilyTie.sex": "the decide version after v39 reads it (A3367, A3369)",
    "PerceivedInhabitant.sex": "the decide version after v39 reads it (A3367, A3369)",
    "KnownDeparted.sex": "the decide version after v39 reads it (A3367, A3369)",
    "RememberedInhabitant.sex": "the decide version after v39 reads it (A3367, A3369)",
    "PerceivedObject.sex": "the decide version after v39 reads it (A3367, A3369)",
}


def _schema(name: str) -> dict[str, Any]:
    return json.loads((SCHEMAS / f"{name}.schema.json").read_text(encoding="utf-8"))


def _fields() -> set[str]:
    """``Type.field`` for every named type the decision request reaches."""
    docs = {name: _schema(name) for name in ("common", "decision-request")}
    found: set[str] = set()
    seen: set[str] = set()

    def walk(node: dict[str, Any], doc: str, kind: str) -> None:
        if ref := node.get("$ref"):
            file, _, where = str(ref).partition("#")
            doc = file.removesuffix(".schema.json") or doc
            kind = where.rsplit("/", 1)[-1]
            if kind in seen:
                return
            seen.add(kind)
            node = docs[doc]["$defs"][kind]
        for key in ("anyOf", "oneOf", "allOf"):
            for part in node.get(key, []):
                walk(part, doc, kind)
        if isinstance(node.get("items"), dict):
            walk(node["items"], doc, kind)
        for name, child in node.get("properties", {}).items():
            found.add(f"{kind}.{name}")
            walk(child, doc, kind)

    walk(docs["decision-request"], "decision-request", "DecisionRequest")
    return found


def _sources(folders: list[Path], pattern: str) -> str:
    return "\n".join(
        file.read_text(encoding="utf-8")
        for folder in folders
        for file in sorted(folder.rglob(pattern))
    )


def test_every_request_field_is_filled_by_the_core_or_a_known_gap() -> None:
    core = ROOT / "src" / "Simulation.Core"
    code = _sources([core / "Decisions", core / "Inhabitants", core / "Inventions"], "*.cs")
    gaps = {
        f
        for f in _fields()
        if not re.search(
            rf"\b{''.join(w.capitalize() for w in f.split('.')[1].split('_'))}\s*=[^=>]", code
        )
    }
    assert gaps == set(NOT_FILLED)


def test_every_request_field_is_read_by_the_decider_or_a_known_gap() -> None:
    code = _sources([ROOT / "ai-service" / "src" / "glassworld_ai" / "decider"], "*.py")
    gaps = {f for f in _fields() if not re.search(rf"\b{f.split('.')[1]}\b", code)}
    assert gaps == set(NOT_READ)


def test_the_hidden_gaps_are_fields_and_not_listed_twice() -> None:
    assert set(NOT_READ_BUT_HIDDEN) <= _fields()
    assert not set(NOT_READ_BUT_HIDDEN) & set(NOT_READ)
