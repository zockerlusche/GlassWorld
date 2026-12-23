"""A3258 (GWTL #55422/#55423): reply v16 is v15's text with the two word lists named as what they
are - 'Properties you know' and 'Actions you know' listed the whole vocabulary, and the model
took it as its knowledge ('Das Schilf ist braidable' at known [], L12008, D4758)."""

from __future__ import annotations

import re
from pathlib import Path

from glassworld_ai.config import load_settings
from glassworld_ai.prompts import load_prompt

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
PROPS = "Property words for the voice's tips (not what you know)"
ACTS = "Action words for the voice's ideas (not what you know)"


def _flat(text: str) -> str:
    return re.sub(r"\s+", " ", text).strip()


def test_v16_says_what_v15_says_only_the_two_lists_named_honestly() -> None:
    v13 = load_prompt(PROMPTS, "conversation/reply", 13)
    v15 = load_prompt(PROMPTS, "conversation/reply", 15)
    v16 = load_prompt(PROMPTS, "conversation/reply", 16)
    back = {PROPS: "Properties you know", ACTS: "Actions you know"}
    for part in ("system", "user"):
        text = _flat(getattr(v16, part))  # the new names wrap across lines in the rules
        for new, old in back.items():
            text = text.replace(new, old)
        assert _flat(text) == _flat(getattr(v15, part))
    # all three switches off: against v13 only the headings differ (GWTL #55423 (3))
    assert v16.settings == v13.settings
    # v16 stays off (GWTL #55525); active is v17, the text of v13 with the check (A3258)
    assert load_settings(REPO / "ai-service/config.toml").conversation_prompt_version == 17


def test_every_rule_names_the_lists_by_their_headings() -> None:
    v16 = load_prompt(PROMPTS, "conversation/reply", 16)
    system, user = _flat(v16.system), v16.user
    assert f"## {PROPS}\n$properties" in user and f"## {ACTS}\n$actions" in user
    assert system.count(f'"{PROPS}"') == 2 and system.count(f'"{ACTS}"') == 1
    assert "you know" not in system.replace("(not what you know)", "").replace(
        '"What you know"', ""
    )
    assert "Properties you know" not in user and "Actions you know" not in user
