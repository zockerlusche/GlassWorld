"""A3215 PR C (GWTL #54502 no. 4): the fixed cases of the talk and judge test set."""

from __future__ import annotations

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
