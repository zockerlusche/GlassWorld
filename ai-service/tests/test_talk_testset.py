"""A3215 PR C (GWTL #54502 no. 4): the fixed cases of the talk and judge test set."""

from __future__ import annotations

import json
import re
from typing import Any

from glassworld_ai import talk_testset
from glassworld_ai.talk_testset import KINDS, PLAIN, cases, catalog_ids, leaked
from glassworld_contracts import GenerationJob


def test_twelve_valid_cases_each_in_german_and_english() -> None:
    assert set(KINDS + PLAIN) <= set(catalog_ids())
    for kind in ("dialogue", "process"):
        found = cases(kind)
        assert len(found) == 12
        assert {c["job"]["display_locale"] for c in found} == {"de", "en"}
        for case in found:
            GenerationJob.model_validate(case["job"])
        assert any(c["thing"] in KINDS for c in found)


def test_a_leak_is_an_id_a_telling_kind_or_a_key_not_a_display_name() -> None:
    ids = catalog_ids()
    assert leaked("Ich sehe eine red berry und ash.", ids) == []
    assert leaked("healing herb, dry_wood, inh-0002, inv_3fa2b1c9", ids) == [
        "dry_wood",
        "healing_herb",
        "inh-0002",
        "inv_3fa2b1c9",
    ]


def test_an_english_case_is_english_throughout() -> None:
    """GWTL #54595 (1): the example's German thought made English talks German."""
    for kind in ("dialogue", "process"):
        for case in talk_testset.cases(kind):
            locales = set(re.findall(r'"locale": "(\w+)"', json.dumps(case["job"])))
            assert locales <= {case["job"]["display_locale"]}, case["id"]


def test_the_summary_counts_empty_talks_and_lines_apart() -> None:
    rows: list[dict[str, Any]] = [
        {"case": "a", "run": 0, "valid": True, "turns": 0, "leaked": [], "latency_ms": 1,
         "locale": "de"},
        {"case": "a", "run": 1, "valid": True, "turns": 4, "leaked": [], "latency_ms": 1,
         "locale": "de"},
        {"case": "b", "run": 0, "valid": True, "turns": 2, "leaked": [], "latency_ms": 1,
         "locale": "en"},
    ]  # fmt: skip
    summary = talk_testset.summarize(rows, "dialogue", 9)
    assert summary["empty"] == 1 and summary["lines_per_talk"] == 3.0
