"""A3116 review/night v10: a person without a learned name in the player's language, from the data -
in German 'jemand' without an article (v9 dreams had 'Der jemand haelt meine Hand')."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.prompts import load_prompt
from glassworld_ai.review import Shown, build_values
from glassworld_ai.safety import TextGuard
from glassworld_ai.texts import TextCatalog
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
GUARD = TextGuard.from_file(REPO / "content" / "safety" / "rules.json")
V10 = load_prompt(REPO / "prompts", "review/night", 10)
CASES: list[dict[str, Any]] = json.loads(
    (REPO / "ai-service" / "testsets" / "review" / "cases.v1.json").read_text("utf-8")
)["cases"]


def _job(locale: str) -> GenerationJob:
    return GenerationJob.model_validate(
        next(c["job"] for c in CASES if c["job"]["display_locale"] == locale)
    )


def test_the_rule_names_the_languages_own_word_for_someone_without_a_name() -> None:
    german = V10.render(build_values(_job("de"), V10, TEXTS)).system
    english = V10.render(build_values(_job("en"), V10, TEXTS)).system
    assert 'In the dream and the thoughts that\nis "jemand" - always without an article' in german
    assert 'In the dream and the thoughts that\nis "someone".' in english


@pytest.mark.parametrize(
    ("text", "refused"),
    [
        ("Der jemand hält meine Hand.", True),
        ("Ich zeige es dem jemand.", True),
        ("Ich trage den jemanden durch die Nacht.", True),
        ("Someone lacht leise im Wind.", True),
        ("Jemand lacht leise.", False),
        ("Die Tasse, die jemand mir reicht, ist warm.", False),  # a relative clause
        ("Das Haus, das jemand baute.", False),
        # A pronoun before jemand, correct German without a comma (review GWTL #51850).
        ("Hat das jemand gesehen?", False),
        ("Ob die jemand findet?", False),
        ("Ich weiss nicht, ob den jemand kennt.", False),
    ],
)
def test_german_texts_with_an_article_before_jemand_are_refused(text: str, refused: bool) -> None:
    shown = Shown(_job("de"), GUARD, TEXTS, V10.settings)
    problem = shown.problem(text)
    assert (problem is not None and problem.startswith("a person without a name")) == refused, (
        problem
    )


def test_english_texts_keep_someone() -> None:
    shown = Shown(_job("en"), GUARD, TEXTS, V10.settings)
    assert shown.problem("Someone laughs softly in the wind.") is None


def test_v9_checks_nothing_of_it_so_the_switch_changes_nothing_before_it() -> None:
    v9 = load_prompt(REPO / "prompts", "review/night", 9)
    assert (
        Shown(_job("de"), GUARD, TEXTS, v9.settings).problem("Der jemand hält meine Hand.") is None
    )
