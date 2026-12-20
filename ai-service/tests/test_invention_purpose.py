"""A3101 (D4556): the inventor and the rule guard see what an action means. With the bare ids the
model picked purposes that fit neither the thing nor its name (a stone to add fuel, a glove to
write); the guard saw only the id and judged by the name. Nothing says which purpose belongs to
which thing (PR2)."""

from __future__ import annotations

import copy

from test_inventions import BOWL, JOB

from glassworld_ai.config import Settings
from glassworld_ai.invention.flow import guard_values, inventor_values, safety_categories
from glassworld_ai.prompts import load_prompt
from glassworld_ai.vocabulary import Vocabulary


def _vocabulary(settings: Settings) -> Vocabulary:
    return Vocabulary.load(settings.content_dir / "vocabulary")


def test_v10_lists_every_action_with_what_it_means_and_says_what_purpose_is(
    settings: Settings,
) -> None:
    vocab = _vocabulary(settings)
    v10 = load_prompt(settings.prompts_dir, "invention/invent", 10)
    rendered = v10.render(inventor_values(JOB, v10, vocab, ""))
    for action in vocab.purpose_ids("action"):
        meaning = vocab.describe("action", action)
        assert f"- {action}: {meaning}" in rendered.user, action
    assert "purpose: what this person will do with the thing" in rendered.system


def test_v9_reads_as_measured_bare_ids(settings: Settings) -> None:
    vocab = _vocabulary(settings)
    v9 = load_prompt(settings.prompts_dir, "invention/invent", 9)
    rendered = v9.render(inventor_values(JOB, v9, vocab, ""))
    assert ", ".join(vocab.purpose_ids("action")) in rendered.user
    assert "purpose: what this person will do" not in rendered.system


def test_guard_v7_sees_the_purpose_with_its_meaning_and_v6_does_not(settings: Settings) -> None:
    vocab = _vocabulary(settings)
    safety = safety_categories(settings.content_dir)
    odd = copy.deepcopy(BOWL) | {"purpose": "add_fuel"}
    meaning = vocab.describe("action", "add_fuel")
    g7 = load_prompt(settings.prompts_dir, "guard/invention", 7)
    guard = g7.render(guard_values(JOB, odd, 1, vocab, safety, g7.settings))
    assert f"## What it is for\nadd_fuel: {meaning}" in guard.user
    assert "reason implausible" in guard.system  # an existing reason, no new one
    g6 = load_prompt(settings.prompts_dir, "guard/invention", 6)
    old = g6.render(guard_values(JOB, odd, 1, vocab, safety, g6.settings))
    assert "What it is for" not in old.user


def test_the_service_uses_v10_and_guard_v7(settings: Settings) -> None:
    assert (settings.invention_prompt_version, settings.guard_prompt_version) == (10, 7)
