"""A3223 PR B (D4740, GWTL #54994/#55076): decide v30 calls a remembered one out of sight as one
in sight; reply v15 has three settings, each switched and measured on its own (thing_words,
people_words, property_words); the voice measurement sets a setting from outside (--setting) and
counts property ids in replies that are not English. Both prompts stay inactive until measured."""

from __future__ import annotations

import json
from collections.abc import Sequence
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.config import load_settings
from glassworld_ai.conversation import values
from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.voice_testset import ids_in, load_voice_set, setting_pair, with_settings
from glassworld_contracts import ConversationRequest, DecisionRequest

REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "contracts/examples/valid"
SETTINGS = load_settings(REPO / "ai-service/config.toml")
VOCAB = Vocabulary.load(REPO / "content/vocabulary")
TEXTS = TextCatalog.load(REPO / "content/i18n")
PROMPTS = REPO / "prompts"


def _decide_farther(version: int, change: dict[str, Any] | None = None) -> list[str]:
    data = json.loads((EXAMPLES / "decision-request.remembered-called.json").read_text("utf-8"))
    for key, value in (change or {}).items():
        data["inhabitant"][key] = value
    request = DecisionRequest.model_validate(data)
    template = load_prompt(PROMPTS, "decider/decide", version)
    user = template.render(
        build_values(request, template, VOCAB, SETTINGS.prompt_char_budget, TEXTS)
    ).user
    block = user[user.index("## Further away") :].split("\n\n")[0]
    return [line for line in block.splitlines() if "[inh-" in line]


def test_decide_v30_says_what_v29_says_and_only_adds_two_words() -> None:
    v29 = load_prompt(PROMPTS, "decider/decide", 29)
    v30 = load_prompt(PROMPTS, "decider/decide", 30)
    assert (v30.system, v30.user) == (v29.system, v29.user)
    extra = {k: v for k, v in v30.settings["farther"].items() if k not in v29.settings["farther"]}
    assert set(extra) == {"known_called", "stranger_called"}
    assert {k: v for k, v in v30.settings.items() if k != "farther"} == {
        k: v for k, v in v29.settings.items() if k != "farther"
    }
    assert SETTINGS.decider_prompt_version == 29  # inactive until measured (D4740)


def test_decide_v30_calls_a_remembered_one_by_the_name_it_knows() -> None:
    lines = _decide_farther(30)
    assert lines[0].startswith('- someone you call "Mara", whom you hardly know [inh-0002]')
    # a nickname only with nicknames in the prompt (b9_parts), as for one in sight
    assert lines[1].startswith("- someone you hardly know [inh-0003]")
    assert lines[2].startswith("- someone you hardly know [inh-0004]")
    # v29 as it was: the core's name is not used there
    assert all("Mara" not in line for line in _decide_farther(29))


def test_decide_v30_takes_the_feeling_and_the_tie_as_in_sight() -> None:
    liked = {
        "relationships": [{"other": "inh-0002", "affection": 0.9, "trust": 0.9, "respect": 0.5}]
    }
    assert ", whom you like" in _decide_farther(30, liked)[0]
    assert _decide_farther(30, liked)[0].startswith('- someone you call "Mara", whom you like ')
    tie = {"family": [{"other": "inh-0002", "relation": "partner", "deceased": False}]}
    first = _decide_farther(30, tie)[0]
    assert '"Mara"' in first and "someone you call" not in first  # 'your partner "Mara"'
    # with no name the line is v29's, word for word
    assert _decide_farther(30)[2] == _decide_farther(29)[2]


def _reply(version: int, locale: str, sets: Sequence[str] = ()) -> str:
    data = json.loads(
        (EXAMPLES / "conversation-request.what-are-you-doing.json").read_text("utf-8")
    )
    data["display_locale"] = locale
    request = ConversationRequest.model_validate(data)
    template = with_settings(
        load_prompt(PROMPTS, "conversation/reply", version), [setting_pair(s) for s in sets]
    )
    expressions = {e: VOCAB.describe("expression", e) or e for e in VOCAB.ids("expression")}
    tips = (
        {p: VOCAB.describe("property", p) or p for p in VOCAB.ids("property")},
        {a: VOCAB.describe("action", a) or a for a in VOCAB.general_ids("action")},
    )
    return template.render(values(request, template, expressions, TEXTS, tips)).user


def test_reply_v15_says_what_v14_says_with_one_setting_more() -> None:
    v14 = load_prompt(PROMPTS, "conversation/reply", 14)
    v15 = load_prompt(PROMPTS, "conversation/reply", 15)
    assert (v15.system, v15.user) == (v14.system, v14.user)
    assert {k: v for k, v in v15.settings.items() if k != "property_words"} == v14.settings
    assert v15.settings["property_words"] == "names"
    # inactive until measured (GWTL #55076); active is v17, the text of v13 (A3258)
    assert SETTINGS.conversation_prompt_version == 17


def test_reply_v15_gives_a_known_property_its_german_phrase() -> None:
    german = _reply(15, "de")
    assert '- drinkable (German: "ist trinkbar"): ' in german  # it has a belief about both
    assert '- poisonous (German: "ist giftig"): ' in german
    assert "- braidable: " in german  # no belief about it: no word given (GWTL #54937)
    assert "(English:" not in _reply(15, "en") and "(German:" not in _reply(15, "en")
    assert "(German:" not in _reply(15, "de", ["property_words="])
    assert "(German:" not in _reply(13, "de")


@pytest.mark.parametrize("prop", ["floats", "portion", "carries", "digs", "building_material"])
def test_a_noun_or_a_verb_has_its_own_phrase_never_ist_and_the_word(prop: str) -> None:
    # LearningLogWriter.Fact: 'ist schwimmt' / 'ist portion' would be no German (A3223)
    phrase = TEXTS.get("de", f"msg.learnlog.fact.{prop}.true")
    assert phrase and TEXTS.get("en", f"msg.learnlog.fact.{prop}.true")
    assert TEXTS.get("de", f"msg.learnlog.fact.{prop}.false")
    assert TEXTS.get("en", f"msg.learnlog.fact.{prop}.false")


def test_the_measurement_switches_a_setting_without_the_file() -> None:
    v15 = load_prompt(PROMPTS, "conversation/reply", 15)
    off = with_settings(v15, [setting_pair("people_words="), setting_pair("property_words=")])
    assert "people_words" not in off.settings and "property_words" not in off.settings
    assert v15.settings["people_words"] == "known"  # the loaded template is not changed
    assert with_settings(v15, []) is v15
    assert setting_pair("x=true") == ("x", True) and setting_pair("n=3") == ("n", 3)
    assert setting_pair("thing_words=names") == ("thing_words", "names")
    # people_words off: the teller's id is back, as in v13 - the switch reaches the text
    assert "someone told you (inh-000002)" in _reply(15, "de", ["people_words="])
    assert "someone told you (inh-000002)" not in _reply(15, "de")


def test_property_ids_in_a_reply_are_found_as_words() -> None:
    ids = VOCAB.ids("property")
    assert ids_in("Das Schilf ist braidable.", ids) == ("braidable",)
    assert ids_in("Das ist building material, glaube ich", ids) == ("building_material",)
    assert ids_in("Das Wasser ist trinkbar und kühl.", ids) == ()


def test_the_props_set_has_german_cases_that_know_other_properties() -> None:
    testset = load_voice_set(REPO / "ai-service/testsets/conversation/voice.props.v1.json")
    german = [c for c in testset.cases if c.locale == "de"]
    assert "means-reed-de" in {c.id for c in german}
    others = {p for c in german for p in c.known}
    assert len([c for c in german if c.known]) >= 3 and len(others) >= 6  # D4733: 3 more at least
    kinds = {
        k.removeprefix("vocab.object.") for k in TEXTS.texts["en"] if k.startswith("vocab.object.")
    }
    for case in testset.cases:
        assert case.kind in kinds and set(case.known) <= set(VOCAB.ids("property")), case.id
