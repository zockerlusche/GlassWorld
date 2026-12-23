"""A3259 (GWTL #55461, D4760): inventor v12 is v11's text with the process list named as what it
is - 'Basic processes you know' listed every process of the vocabulary, not what the inhabitant
knows (the same fault as reply v13's 'Properties you know', A3258)."""

from __future__ import annotations

import re
from pathlib import Path

from glassworld_ai.config import load_settings
from glassworld_ai.prompts import load_prompt

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
NAME = "Process words a step may use (not what you know)"


def _flat(text: str) -> str:
    return re.sub(r"\s+", " ", text).strip()


def test_v12_says_what_v11_says_only_the_process_list_named_honestly() -> None:
    v11 = load_prompt(PROMPTS, "invention/invent", 11)
    v12 = load_prompt(PROMPTS, "invention/invent", 12)
    back = {
        f'each step one process from "{NAME}".': "each step one basic process from the list.",
        f"## {NAME}": "## Basic processes you know",
    }
    for part in ("system", "user"):
        text = getattr(v12, part)
        for new, old in back.items():
            text = text.replace(new, old)
        assert _flat(text) == _flat(getattr(v11, part))
    assert v12.settings == v11.settings
    assert f"## {NAME}\n$processes" in v12.user and f'"{NAME}"' in v12.system
    # switched on after the measurement (GWTL #55461/#55574, L12069 D4765)
    assert load_settings(REPO / "ai-service/config.toml").invention_prompt_version == 12
