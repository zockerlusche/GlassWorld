"""A3320 (GWTL #57768, #57787): the inventor is not told to think small - v15 changes that one line of
v12, v16 the two places more that push the same way. Nothing else, and no word about shelter."""

from __future__ import annotations

from pathlib import Path

import pytest

from glassworld_ai.prompts import load_prompt

PROMPTS = Path(__file__).resolve().parents[2] / "prompts"
SIZE = (
    "- As big as it has to be for what it is for, at most $max_size metres in each direction.",
    "- Small and practical: at most $max_size metres in each direction.",
)
SIMPLE = (
    ("a THING or BUILDING", "a simple THING or BUILDING"),
    ("- At the given tech level;", "- Keep it simple and at the given tech level;"),
)


@pytest.mark.parametrize(("version", "changes"), [(15, (SIZE,)), (16, (SIZE, *SIMPLE))])
def test_only_the_words_that_push_towards_small_are_gone(
    version: int, changes: tuple[tuple[str, str], ...]
) -> None:
    old = load_prompt(PROMPTS, "invention/invent", 12)
    new = load_prompt(PROMPTS, "invention/invent", version)
    text = new.system
    for now, before in changes:
        assert text.count(now) == 1
        text = text.replace(now, before)
    assert text == old.system
    assert new.user == old.user
    assert new.settings == old.settings
