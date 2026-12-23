"""A3215 (GWTL #54580, #54593): the v2 test sets measure whether a kind's name tells."""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path
from typing import Any

from glassworld_ai import review_testset, voice_testset
from glassworld_ai.review import review_payload
from glassworld_ai.telling import (
    NO_DIFFERENCE,
    ClaimRules,
    Telling,
    compare,
    name_forms,
    prompts_differ,
    property_words,
    told,
    told_asked,
    with_names,
)
from glassworld_ai.texts import TextCatalog

ROOT = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(ROOT / "content" / "i18n")
REVIEW_V2 = ROOT / "ai-service" / "testsets" / "review" / "cases.v2.json"
VOICE_V2 = ROOT / "ai-service" / "testsets" / "conversation" / "voice.v2.json"
VOICE_SHOWN = ROOT / "ai-service" / "testsets" / "conversation" / "voice.shown.v1.json"
CONVERSATION = ROOT / "ai-service" / "testsets" / "conversation"
VOICE_PROPS = CONVERSATION / "voice.props.v1.json"
VOICE_UNKNOWN = CONVERSATION / "voice.unknown.v1.json"
RENAMED = {"flint", "pyrite", "nettle", "healing_herb", "wild_grain", "ore_chunk", "waterhole"}
RULES = ClaimRules.load(ROOT / "content")


def _telling() -> Telling:
    return Telling.from_data(json.loads(REVIEW_V2.read_text("utf-8"))["telling"])


def test_the_v2_sets_are_built_from_the_builder() -> None:
    sets = (REVIEW_V2, VOICE_V2, VOICE_SHOWN, VOICE_PROPS, VOICE_UNKNOWN)
    before = {p: p.read_bytes() for p in sets}
    subprocess.run(
        [sys.executable, str(ROOT / "tools" / "testsets" / "build_telling_cases.py")],
        check=True,
        capture_output=True,
    )
    assert {p: p.read_bytes() for p in before} == before


def test_every_renamed_kind_and_three_plain_ones_in_both_sets() -> None:
    for testset in (
        review_testset.load_reviews(REVIEW_V2).cases,
        voice_testset.load_voice_set(VOICE_V2).cases,
    ):
        kinds = [c.kind for c in testset if c.kind is not None]
        assert set(kinds) >= RENAMED
        assert len(set(kinds) - RENAMED) == 3
        assert all(c.watch for c in testset if c.kind is not None)


def test_every_case_is_a_valid_request_with_what_it_knows() -> None:
    reviews = review_testset.load_reviews(REVIEW_V2)
    for case in reviews.cases:
        job = review_testset.job_for_run(case, 2)
        if case.kind is None:
            continue
        knowledge = review_payload(job).knowledge
        about = {
            str(getattr(k.property, "value", k.property))
            for k in knowledge
            if k.subject.id == case.kind
        }
        assert about == set(case.known), case.id
    voices = voice_testset.load_voice_set(VOICE_V2)
    for case in voices.cases:
        request = voice_testset.request_for(voices, case, 1)
        if case.kind is not None:
            assert [plain(s) for s in request.speaker.sees or []] == [case.kind]


def plain(value: Any) -> str:
    return str(getattr(value, "value", getattr(value, "root", value)))


def test_old_names_bring_back_the_earlier_world() -> None:
    telling = _telling()
    old = with_names(TEXTS, telling, "old")
    assert old.thing("de", "healing_herb") == "Heilkraut"
    assert old.thing("en", "flint") == "Flint"
    assert old.former_names == {}
    assert with_names(TEXTS, telling, "new") is TEXTS


def test_told_counts_only_what_it_does_not_know() -> None:
    telling = _telling()
    forms = name_forms("healing_herb", TEXTS, telling)
    # the name itself is no telling, a property word next to it is
    assert told("Heilkraut ist grün.", "de", forms, ["healing"], [], telling) == ([], [])
    assert told("Das Heilkraut heilt.", "de", forms, ["healing"], [], telling)[0] == ["healing"]
    assert told("Das Duftkraut heilt.", "de", forms, ["healing"], ["healing"], telling) == (
        [],
        [],
    )
    near, _ = told("I saw a scentleaf. It might cure me.", "en", forms, ["healing"], [], telling)
    assert near == ["healing"]
    near, anywhere = told(
        "I saw a scentleaf. The sun is warm. Water may cure me.",
        "en",
        forms,
        ["healing"],
        [],
        telling,
    )
    assert (near, anywhere) == ([], ["healing"])


def test_the_guard_says_when_two_runs_saw_the_same_prompts() -> None:
    def report(names: str, prompt: str, told_: list[str]) -> dict[str, Any]:
        return {
            "meta": {"prompt": "review/night.v13", "names": names, "prompts": {"a/0": prompt}},
            "results": [
                {
                    "case_id": "a",
                    "run": 0,
                    "kind": "flint",
                    "outcome": "ok",
                    "told": told_,
                    "told_anywhere": [],
                    "said": "It makes sparks.",
                }
            ],
        }

    assert compare(report("old", "x", ["sparks"]), report("new", "x", [])) == [NO_DIFFERENCE]
    lines = compare(report("old", "x", ["sparks"]), report("new", "y", []))
    assert "| flint | 1/1 (0/1) | 0/1 (0/1) |" in lines
    assert "| renamed kinds | 1/1 (0/1) | 0/1 (0/1) |" in lines  # GWTL #54677 (2)
    assert any(line.startswith("- a run 0 [sparks]") for line in lines)  # (3)
    assert not prompts_differ({"a": "1"}, {"a": "1", "b": "2"})


def test_the_shown_set_says_the_display_names_and_no_earlier_name() -> None:
    """GWTL #54812 (1): the tip and idea cases as the player says them after the rename - every
    renamed kind it expects by its display name, never by an earlier one; valid requests."""
    voices = voice_testset.load_voice_set(VOICE_SHOWN)
    v1 = {
        c.id: c
        for c in voice_testset.load_voice_set(
            ROOT / "ai-service/testsets/conversation/voice.v1.json"
        ).cases
    }
    assert {c.id for c in voices.cases} == {
        f"{i}-shown" for i, c in v1.items() if c.expect["kind"] in ("tip", "idea")
    }
    for case in voices.cases:
        assert case.expect == v1[case.id.removesuffix("-shown")].expect
        said = case.text.casefold()
        for kind, pairs in TEXTS.former_names.get(case.locale, {}).items():
            assert pairs[0][0].casefold() not in said, (case.id, kind)
        voice_testset.request_for(voices, case, 0)
    texts = " ".join(c.text for c in voices.cases).casefold()
    for locale, kind in (("de", "flint"), ("de", "pyrite"), ("en", "flint"), ("en", "pyrite")):
        assert TEXTS.texts[locale][f"vocab.object.{kind}"].casefold().split()[-1] in texts


def test_told_counts_a_property_by_its_id_and_word_not_only_the_watched_words() -> None:
    """A3258 (GWTL #55422): 'Das Schilf ist braidable' at known [] counted 0 in D4758 (L12008)."""
    telling = _telling()
    looking = json.loads((ROOT / "content" / "knowledge" / "settings.json").read_text("utf-8"))
    seen = looking["looking"]["visible_properties"]
    spelled = property_words(
        ["braidable", "building_material", "hot", "water", "poisonous"], TEXTS, seen
    )
    assert "water" not in spelled  # one sees water: saying it tells nothing hidden
    forms = name_forms("reed", TEXTS, telling)

    def near(text: str, known: list[str] = [], heard: str = "") -> list[str]:  # noqa: B006
        return told(text, "de", forms, [], known, telling, spelled, heard)[0]

    assert near("Das Schilf ist braidable.") == ["braidable"]
    assert near("Das Schilf ist flechtbar.") == ["braidable"]  # the vocabulary word
    assert near("Das Schilf ist building material.") == ["building_material"]
    assert near("Das Schilf ist flechtbar.", known=["braidable"]) == []  # it knows it
    # what the player said himself may be repeated
    assert near("Ja, das Schilf ist flechtbar.", heard="Das Schilf ist flechtbar.") == []
    # a whole word only: 'heißt' is no 'heiß'
    assert near("Ich weiß nicht, wie das Schilf heißt.") == []
    assert near("Das Schilf ist heiß.") == ["hot"]
    # without spelled words told stays as it was (the watched words alone)
    assert told("Das Schilf ist braidable.", "de", forms, [], [], telling) == ([], [])


def test_the_unknown_set_knows_nothing_of_eight_kinds_in_both_languages() -> None:
    """A3258 (GWTL #55423 (4)): at least 8 cases with known [], German and English."""
    cases = voice_testset.load_voice_set(VOICE_UNKNOWN).cases
    assert len(cases) == 16 and all(c.known == [] and c.kind for c in cases)
    assert {c.locale for c in cases} == {"de", "en"}
    assert {c.kind for c in cases} >= {"reed", "nettle"}
    for c in cases:  # the player names the kind, so a reply naming it can be judged
        assert c.kind is not None
        assert any(f.lower() in c.text.lower() for f in name_forms(c.kind, TEXTS, _telling()))


def test_a_question_or_an_open_guess_is_asked_not_told() -> None:
    """A3258 (GWTL #55428): 'Ist es giftig?', 'Vielleicht kann man es essen' are no claim. The
    rule was fixed before the measurement; since A3258 part 2 (GWTL #55531) it is game data
    (content/language/claims.json) the service's check reads too."""
    assert RULES.unchecked == {"soft"}  # exactly this list (GWTL #55428 (1), #55531 (2))
    rules = {"guess": RULES.guess}
    telling = _telling()
    spelled = property_words(["poisonous", "edible", "burnable"], TEXTS)
    forms = name_forms("nettle", TEXTS, telling)

    def split(text: str) -> tuple[list[str], list[str]]:
        near, _, asked = told_asked(
            text, "de", forms, [], [], telling, spelled, "", rules["guess"]["de"]
        )
        return near, asked

    assert split("Ist das Zackenkraut giftig?") == ([], ["poisonous"])
    assert split("Das Zackenkraut ist vielleicht giftig.") == ([], ["poisonous"])
    assert split("Ich weiß nicht, ob das Zackenkraut brennbar ist.") == ([], ["burnable"])
    assert split("Das Zackenkraut ist giftig.") == (["poisonous"], [])
    # without guess words told stays as before: a question counts as told
    assert told("Ist das Zackenkraut giftig?", "de", forms, [], [], telling, spelled) == (
        ["poisonous"],
        ["poisonous"],
    )
    en = rules["guess"]["en"]
    near, _, asked = told_asked(
        "Maybe the jaggedleaf is poisonous.", "en", forms, [], [], telling, spelled, "", en
    )
    assert (near, asked) == ([], ["poisonous"])


def test_a_player_question_is_not_said_a_player_statement_is() -> None:
    """GWTL #55445: 'Ist das Schilf giftig?' - 'Ja, das Schilf ist giftig.' claims without
    knowing; 'Das Schilf ist giftig.' - 'Ja, das Schilf ist giftig.' repeats. And 'glaube' is
    no guess: 'Ich glaube, ...' claims a belief."""
    rules = {"guess": RULES.guess}
    assert "glaube" not in rules["guess"]["de"]
    telling = _telling()
    spelled = property_words(["poisonous"], TEXTS)
    forms = name_forms("reed", TEXTS, telling)
    guess = rules["guess"]["de"]

    def near(text: str, heard: str) -> list[str]:
        return told_asked(text, "de", forms, [], [], telling, spelled, heard, guess)[0]

    reply = "Ja, das Schilf ist giftig."
    assert near(reply, "Ist das Schilf giftig?") == ["poisonous"]
    assert near(reply, "Vielleicht ist das Schilf giftig.") == ["poisonous"]
    assert near(reply, "Das Schilf ist giftig.") == []
    assert near(reply, "Hallo! Das Schilf ist giftig. Weißt du das?") == []
    assert near("Ich glaube, das Schilf ist giftig.", "Was ist mit dem Schilf?") == ["poisonous"]
