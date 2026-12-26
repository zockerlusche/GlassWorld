"""A3300 (GWTL #57412): decide v36 words the form of a thought in the language of the thought - an
English request showed German sentences as the form and got German thoughts back (L12682) - and the
check for the other language knows the words it missed. A German request reads as v35."""

from __future__ import annotations

import copy
import json
import re
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.decider.context import build_values
from glassworld_ai.decider.thoughts import thought_problem, wrong_language
from glassworld_ai.prompts import PromptTemplate, RenderedPrompt, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
V35 = load_prompt(REPO / "prompts", "decider/decide", 35)
V36 = load_prompt(REPO / "prompts", "decider/decide", 36)
BASE = json.loads(
    (REPO / "contracts/examples/valid/decision-request.hungry-berries.json").read_text("utf-8")
)
GERMAN = re.compile(r"\b(du|ich|dich|dir|mein|die|der|das|den|und|nicht|auf|schau)\b|[äöüß]", re.I)


def _render(template: PromptTemplate, locale: str, budget: int = 6000) -> RenderedPrompt:
    data: dict[str, Any] = copy.deepcopy(BASE)
    data["display_locale"] = locale
    request = DecisionRequest.model_validate(data)
    return template.render(build_values(request, template, VOCAB, budget, TEXTS))


def test_a_german_request_reads_as_before() -> None:
    now, before = _render(V36, "de"), _render(V35, "de")
    assert (now.system, now.user) == (before.system, before.user)


def test_an_english_request_holds_no_german_form() -> None:
    system = _render(V36, "en").system
    assert GERMAN.search(_render(V35, "en").system), "v35 showed the German form"
    assert not GERMAN.search(system)
    assert 'in direct speech with "you"' in system


# every detail of the core's events action_cancelled, out_of_reach and dig_failed that asks the AI
# (InhabitantsSystem, LifeEndSystem, StoresSystem, DiggingSystem, CrossingSystem, SettlementSystem)
REASONS = """too_high too_smooth out_of_reach no_walkable_step listener_asleep listener_out_of_sight
partner_gone unreachable no_route_in_budget not_where_known not_fetched too_heavy no_tool no_ground
water_reached no_pit remains_protected not_in_hand receiver_asleep receiver_stage hands_full
not_a_craft not_at_shore weather needs on_the_water craft_away no_room life_stage child_unattended
founded_before not_on_land near_a_settlement near_home content_here no_settlement settlement_closed
already_there only_with_family"""


@pytest.mark.parametrize("reason", REASONS.split())
def test_a_failure_is_told_in_a_sentence_never_as_the_code(reason: str) -> None:
    """GWTL #57463: 'it did not work: no pit' told nothing."""
    data: dict[str, Any] = copy.deepcopy(BASE)
    data["occasion"] = "action_failed"
    data["failure"] = {"action": "inspect", "reason": reason}
    request = DecisionRequest.model_validate(data)
    user = V36.render(build_values(request, V36, VOCAB, 6000, TEXTS)).user
    line = next(row for row in user.splitlines() if "it did not work" in row)
    assert line.endswith(f"it did not work: {V36.settings['failure_reasons'][reason]}.")


def test_every_language_of_the_prompt_has_its_form() -> None:
    assert set(V36.settings["thought_form"]) == set(V36.settings["language_names"])


@pytest.mark.parametrize("locale", ["de", "en"])
def test_the_form_takes_no_room_from_what_is_in_sight(locale: str) -> None:
    for budget in (1500, 2500, 4000):
        assert _render(V36, locale, budget).user == _render(V35, locale, budget).user


@pytest.mark.parametrize(
    "thought",
    [  # shown at English display in L12682
        "Komm her, du frierst.",
        "Na dann, mein Kleines, was denkst du?",
        "Hallo! Wie heißt du?",
        "Du bist nah, lass uns zusammen sein.",
        "Du bist meine kleine Sonne.",
    ],
)
def test_the_check_sees_german_in_an_english_thought(thought: str) -> None:
    assert wrong_language(thought, "en", V35.settings) is None
    assert wrong_language(thought, "en", V36.settings) is not None
    assert wrong_language(thought, "de", V36.settings) is None


@pytest.mark.parametrize(
    "thought",
    [
        "Come here, little one, let me keep you warm.",
        "Was that crying coming from over there?",
        "The hat on my hand is so warm, I will die laughing.",
        "I am in the mood for a red berry.",
    ],
)
def test_the_check_leaves_an_english_thought(thought: str) -> None:
    assert wrong_language(thought, "en", V36.settings) is None


def test_no_word_both_languages_share_counts_as_foreign() -> None:
    """GWTL #57436: 'die', 'was', 'war', 'hat', 'so' ... are English words too."""
    shared = "die was war man hat so warm hand still wild kind arm in an am bin also will gut den"
    shared += " wind"
    foreign = {str(w) for w in V36.settings["thought_check"]["foreign_words"]["en"]}
    assert not foreign & set(shared.split())


def test_the_made_up_words_of_the_form_are_never_shown() -> None:
    form = V36.settings["thought_form"]["en"].lower()
    for word in ("wumple", "snubble"):
        assert word in form
        assert thought_problem(f"Huh, what a {word}.", "en", V36.settings) == "blocked_word"
