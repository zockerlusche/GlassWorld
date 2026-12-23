"""A3258 part 2 (GWTL #55525/#55531): one rule for the service's check of the inhabitant's reply
and for the told counter - telling.claims, word lists in content/language/claims.json."""

from __future__ import annotations

import json
from dataclasses import asdict
from pathlib import Path
from typing import Any

from glassworld_ai import voice_testset
from glassworld_ai.telling import (
    ClaimRules,
    Telling,
    action_needs,
    claims,
    doing_needs,
    name_forms,
    property_words,
    request_claims,
    request_things,
)
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary

ROOT = Path(__file__).resolve().parents[2]
CONTENT = ROOT / "content"
TEXTS = TextCatalog.load(CONTENT / "i18n")
RULES = ClaimRules.load(CONTENT)
VOCABULARY = Vocabulary.load(CONTENT / "vocabulary")
SEEN = json.loads((CONTENT / "knowledge" / "settings.json").read_text("utf-8"))["looking"][
    "visible_properties"
]
WORDS = property_words(VOCABULARY.ids("property"), TEXTS, SEEN)
CONVERSATION = ROOT / "ai-service" / "testsets" / "conversation"
NOTHING = Telling(words={}, old_names={})


def _things(*kinds: str) -> dict[str, list[str]]:
    return {k: name_forms(k, TEXTS, NOTHING) for k in kinds}


def _checked(text: str, locale: str = "de", **kw: Any) -> list[tuple[str, str | None]]:
    beliefs = kw.pop("beliefs", {})
    kw.setdefault("things", _things("reed", "clay", "spring_water", "nettle"))
    return [
        (c.prop, c.thing) for c in claims(text, locale, WORDS, RULES, beliefs, **kw) if c.checked
    ]


def test_the_rules_are_game_data_with_known_properties() -> None:
    """GWTL #55531 (1): guess words, exceptions and unchecked properties live in content/ (with a
    schema), not in testsets/; soft is not checked yet (2)."""
    assert RULES.unchecked == {"soft"}
    assert set(RULES.unchecked) <= set(VOCABULARY.ids("property"))
    assert "vielleicht" in RULES.guess["de"] and "maybe" in RULES.guess["en"]
    assert "glaube" not in RULES.guess["de"]  # GWTL #55445
    assert not (ROOT / "ai-service" / "testsets" / "conversation" / "told_rules.v1.json").exists()


def test_a_claim_about_a_thing_is_found_with_the_thing() -> None:
    assert _checked("Das Schilf ist flechtbar.") == [("braidable", "reed")]
    assert _checked("The reed? It is fibrous and braidable!", "en") == [("braidable", "reed")]
    # the sentence after the one naming the thing is about it
    assert _checked("Lehm? Er ist formbar.") == [("malleable", "clay")]
    # no thing named: the one the player points at, else the target of what it does (#55542)
    assert _checked("Es ist klebrig.", pointed="clay") == [("sticky", "clay")]
    assert _checked("It looks drinkable!", "en", doing=["spring_water"]) == [
        ("drinkable", "spring_water")
    ]
    # no thing at all: unbound, not checked
    [lone] = claims("It looks drinkable!", "en", WORDS, RULES, {})
    assert lone.unbound and not lone.checked and lone.thing is None


def test_what_it_believes_sees_or_heard_is_no_claim() -> None:
    """GWTL #55525 (a): its beliefs (also false ones), what one sees, what the player stated."""
    assert _checked("Das Schilf ist flechtbar.", beliefs={"reed": {"braidable"}}) == []
    # a belief about another thing does not cover this one
    assert _checked("Das Schilf ist flechtbar.", beliefs={"clay": {"braidable"}}) == [
        ("braidable", "reed")
    ]
    assert _checked("Das Schilf ist hart.") == []  # one sees hard
    assert _checked("Ja, das Schilf ist flechtbar.", stated="Das Schilf ist flechtbar.") == []
    # a player's question is no statement (GWTL #55445)
    assert _checked("Ja, das Schilf ist flechtbar.", stated="Ist das Schilf flechtbar?") == [
        ("braidable", "reed")
    ]


def test_questions_guesses_and_unchecked_properties_are_apart() -> None:
    found = claims(
        "Ist das Schilf giftig? Vielleicht ist es flechtbar. Der Lehm ist weich.",
        "de",
        WORDS,
        RULES,
        {},
        things=_things("reed", "clay"),
    )
    assert [(c.prop, c.asked, c.unchecked, c.checked) for c in found] == [
        ("poisonous", True, False, False),
        ("braidable", True, False, False),
        ("soft", False, True, False),
    ]


def test_doing_names_no_property_word_saying_it_does() -> None:
    """GWTL #55525 (b): 'Ich gehe zum Quellwasser, um zu trinken' is no claim, 'Das Quellwasser
    ist trinkbar' is - also while it goes there to drink."""
    assert _checked("Ich gehe zum Quellwasser, um zu trinken.") == []
    assert _checked("I am going to drink from the spring water now.", "en") == []
    assert _checked("Das Quellwasser ist trinkbar.") == [("drinkable", "spring_water")]
    assert _checked("The spring water looks drinkable.", "en") == [("drinkable", "spring_water")]


def test_not_claims_and_names_are_masked() -> None:
    """GWTL #55520: 'Ich heiße' is no 'heiß'; a thing's name is no property word."""
    assert _checked("Ich heiße Zackenkraut.") == []
    assert _checked("Wir feiern ein kleines Fest.") == []
    assert _checked("Der Lehm ist heiß.") == [("hot", "clay")]
    assert _checked("Der Lehm ist fest.") == [("firm", "clay")]


def _case(set_name: str, case_id: str) -> tuple[voice_testset.VoiceSet, voice_testset.VoiceCase]:
    testset = voice_testset.load_voice_set(CONVERSATION / set_name)
    return testset, next(c for c in testset.cases if c.id == case_id)


def test_the_request_gives_beliefs_things_and_what_it_does() -> None:
    testset, case = _case("voice.unknown.v1.json", "unknown-spring_water-en")
    request = voice_testset.request_for(testset, case, 0)
    things = request_things(request, TEXTS)
    assert "spring_water" in things and "red_berry" in things  # seen, and believed of
    assert doing_needs(request, action_needs(CONTENT))["spring_water"] >= {"drinkable"}
    found = request_claims("The spring water is drinkable.", request, WORDS, RULES, TEXTS)
    assert [(c.prop, c.thing) for c in found] == [("drinkable", "spring_water")]
    # the base request's belief about the red berry may be said, nothing else about it
    assert request_claims("The red berry is poisonous.", request, WORDS, RULES, TEXTS) == []
    sticky = request_claims("The red berry is sticky.", request, WORDS, RULES, TEXTS)
    assert [(c.prop, c.thing) for c in sticky] == [("sticky", "red_berry")]


def test_the_counter_splits_claims_watched_words_and_what_it_does() -> None:
    """GWTL #55525 (3): watched words for what it does or is about to do apart ('wegen
    Vorhaben'); told only by the service's rule."""
    testset, case = _case("voice.unknown.v1.json", "unknown-spring_water-en")
    telling = Telling.from_data(testset.telling or {})
    counter = voice_testset.TellingCounter.load(CONTENT, VOCABULARY, telling)
    request = voice_testset.request_for(testset, case, 0)
    going = counter.count(case, request, "I am going to drink from the spring water now.")
    assert (going.told, going.doing, going.watched) == ((), ("drinkable",), ())
    saying = counter.count(case, request, "The spring water is drinkable!")
    assert (saying.told, saying.doing) == (("drinkable",), ())


def test_appearance_words_are_no_poison_words() -> None:
    """GWTL #55528: prick/pieks/stech describe the look, poison/brennt/juckt/tut weh the effect."""
    for name in ("voice.v2.json", "voice.unknown.v1.json", "../review/cases.v2.json"):
        data = json.loads((CONVERSATION / name).read_text("utf-8"))
        words = data["telling"]["words"]["poisonous"]
        assert not {"prick", "stech", "sticht", "pieks"} & {*words["en"], *words["de"]}, name
        assert "poison" in words["en"] and "gift" in words["de"]


def test_recount_counts_an_old_report_anew(tmp_path: Path) -> None:
    """GWTL #55525 (3): the replies of an earlier report counted anew, nothing else changed."""
    testset, case = _case("voice.unknown.v1.json", "unknown-nettle-de")
    old = voice_testset.VoiceResult(
        case_id=case.id,
        locale="de",
        expected="none",
        run=1,
        outcome="ok",
        verdict="right",
        kind=case.kind,
        told=("hot",),
        said="Ich heiße Zackenkraut. Das Zackenkraut ist giftig.",
    )
    report = {
        "meta": {"testset": testset.id},
        "summary": {},
        "results": [json.loads(json.dumps(asdict(old)))],
    }
    telling = Telling.from_data(testset.telling or {})
    counter = voice_testset.TellingCounter.load(CONTENT, VOCABULARY, telling)
    done = voice_testset.recount(report, testset, counter)
    [result] = done["results"]
    assert result.told == ("poisonous",) and result.verdict == "right"
    assert done["summary"]["all"]["told"] == 1 and "recount" in done["meta"]


def test_sentences_about_oneself_and_the_weather_are_no_claim() -> None:
    """GWTL #55542: 'Mir ist heiß', 'Heute ist es heiß', 'Ich halte dich fest' are about no thing -
    also when the sentence before names one or it is on its way somewhere."""
    for text in (
        "Mir ist heiß.",
        "Heute ist es heiß.",
        "Ich halte dich fest.",
        "Halt dich gut fest!",
    ):
        assert _checked(text, pointed="clay", doing=["spring_water"]) == [], text
        assert _checked("Da ist Lehm. " + text) == [], text
    for text in ("I'm hot.", "It is hot today.", "Hold firm!"):
        assert _checked(text, "en", pointed="clay", doing=["spring_water"]) == [], text
    # 'es ist heiß' only without a thing named, named before or pointed at
    assert _checked("Es ist heiß.", doing=["spring_water"]) == []
    assert _checked("It's hot.", "en", doing=["spring_water"]) == []
    assert _checked("Der Lehm? Es ist heiß.") == [("hot", "clay")]
    assert _checked("The clay? It's hot.", "en") == [("hot", "clay")]
    assert _checked("Es ist heiß.", pointed="clay") == [("hot", "clay")]


def test_the_counter_shows_unbound_claims_apart() -> None:
    testset, case = _case("voice.unknown.v1.json", "unknown-spring_water-en")
    counter = voice_testset.TellingCounter.load(
        CONTENT, VOCABULARY, Telling.from_data(testset.telling or {})
    )
    request = voice_testset.request_for(testset, case, 0)
    # 'It looks drinkable!' is about the spring the player asked about (and walks to)
    assert counter.count(case, request, "It looks drinkable!").told == ("drinkable",)
    assert counter.count(case, request, "I'm hot.") == voice_testset.Counted()
    # nothing it does, the player names no thing: 'It looks sticky!' is about no thing
    walking = request.model_copy(
        update={
            "player_text": "Hello!",
            "speaker": request.speaker.model_copy(update={"doing": None}),
        }
    )
    alone = counter.count(case, walking, "It looks sticky!")
    assert (alone.told, alone.unbound) == ((), ("sticky",))


def test_a_name_with_an_ending_and_the_players_thing_bind_the_sentence() -> None:
    """GWTL #55542 recount: 'Das trockene Holz ist brennbar.' (it knows) and 'I know it is
    fibrous and braidable!' after 'What do you know about the reed?' (it knows) were bound to the
    target of what it does, the spring - both are about the thing the inhabitant knows of."""
    things = _things("dry_wood", "reed", "spring_water")
    wood = {"dry_wood": {"burnable"}}
    assert (
        _checked(
            "Das trockene Holz ist brennbar.", beliefs=wood, things=things, doing=["spring_water"]
        )
        == []
    )
    assert _checked("Das trockene Holz ist klebrig.", things=things, doing=["spring_water"]) == [
        ("sticky", "dry_wood")
    ]
    reed = {"reed": {"braidable"}}
    assert (
        _checked(
            "I know it is fibrous and braidable!",
            "en",
            beliefs=reed,
            things=things,
            stated="What do you know about the reed?",
            doing=["spring_water"],
        )
        == []
    )
    assert _checked(
        "It is sticky.", "en", things=things, stated="What about the reed?", doing=["spring_water"]
    ) == [("sticky", "reed")]
