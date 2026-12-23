"""A3263 PR (B) (GWTL #55678, D4767): reply v18 = v17 + the inhabitant's own name, 'player_name
is a name for the voice, never your own', the reading rules of talk v9, the everyday words and
the determiner rule switched on, and a sentence with a noun it cannot know asked for again once
(the note names only its own word) instead of left out at once - in the same budget as told and
the AI text check. Inactive until measured (config stays at 17)."""

from __future__ import annotations

import json
from pathlib import Path

from test_told_check import Judge, Model
from test_told_check import _answer as answer  # pyright: ignore[reportPrivateUsage]
from test_told_check import _request as request  # pyright: ignore[reportPrivateUsage]
from test_told_check import _talk as talk  # pyright: ignore[reportPrivateUsage]

from glassworld_ai import voice_testset
from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.conversation import grounding_note, values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
V17 = load_prompt(PROMPTS, "conversation/reply", 17)
V18 = load_prompt(PROMPTS, "conversation/reply", 18)
NAME_SET = REPO / "ai-service" / "testsets" / "conversation" / "voice.name.v1.json"


def test_v18_is_v17_with_the_name_lines_the_switches_and_the_note() -> None:
    rule = "- player_name is a name for the voice, never your own.\n"
    assert rule in V18.system and V18.system.replace(rule, "") == V17.system
    assert V18.user.replace("$own_name\n", "") == V17.user
    added = {"own_name_known", "own_name_line", "grounding_note"}
    assert {k: v for k, v in V18.settings.items() if k not in added | {"grounding"}} == {
        k: v for k, v in V17.settings.items() if k != "grounding"
    }
    switches = {
        "abstract_words",
        "verbal_nouns",
        "soil_words",
        "everyday_words",
        "determiner_nouns",
    }
    grounding = V18.settings["grounding"]
    assert {k: v for k, v in grounding.items() if k not in switches} == V17.settings["grounding"]
    assert all(grounding[k] is True for k in switches)


def test_v18_stays_off_until_measured() -> None:
    assert load_settings(REPO / "ai-service/config.toml").conversation_prompt_version == 17


def test_the_prompt_says_its_own_name_and_nothing_without_one() -> None:
    named = values(request(name="Mira"), V18, {}, TEXTS, ({}, {}))["own_name"]
    assert named == "Your own name is Mira."
    assert values(request(), V18, {}, TEXTS, ({}, {}))["own_name"] == ""
    assert values(request(name="Mira"), V17, {}, TEXTS, ({}, {}))["own_name"] == ""


def test_the_note_names_only_its_own_words() -> None:
    note = grounding_note(V18, ["Töpfe", "Feuer", "Töpfe"])
    assert note is not None and '"Töpfe", "Feuer"' in note
    assert grounding_note(V17, ["Töpfe"]) is None


def test_an_unknown_noun_is_asked_for_again_once_then_the_new_answer_counts(
    tmp_path: Path,
) -> None:
    model = Model([answer("Ich koche in den Töpfen."), answer("Ich gehe zum Quellwasser.")])
    dumped = talk(tmp_path, model, version=18)
    assert dumped["reply"]["text"] == "Ich gehe zum Quellwasser."
    note = model.prompts[1].removeprefix(model.prompts[0])
    assert '"Töpfen"' in note and "Quellwasser" not in note
    log = CallLog(tmp_path / "conversation.jsonl").read()
    asked = [r for r in log if r.get("role") == "conversation.ungrounded"]
    assert [(r["raw_output"], r["detail"]) for r in asked] == [
        ("Ich koche in den Töpfen.", "unknown:Töpfen")
    ]


def test_the_new_tries_are_shared_with_the_text_check_then_only_the_expression(
    tmp_path: Path,
) -> None:
    """At most the new tries of today (two) for the noun check, told and the AI text check
    together; then no sentence, as before (B2644)."""
    model = Model(
        [
            answer("Ich koche in den Töpfen."),
            answer("Ich gehe zum Quellwasser."),
            answer("Ich koche in den Schalen."),
        ]
    )
    # the player's text passes, the second answer is refused by the AI text check
    dumped = talk(tmp_path, model, judge=Judge([True, False]), version=18)
    assert dumped["reply"] is None and len(model.prompts) == 3


def test_v17_still_leaves_the_sentence_out_at_once(tmp_path: Path) -> None:
    model = Model([answer("Ich koche in den Töpfen.")])
    dumped = talk(tmp_path, model, version=17)
    assert dumped["reply"] is None and len(model.prompts) == 1


def test_the_name_set_asks_who_it_is_with_a_name_and_none_for_the_voice() -> None:
    testset = voice_testset.load_voice_set(NAME_SET)
    assert len(testset.cases) == 10
    assert {c.locale for c in testset.cases} == {"de", "en"}
    request = voice_testset.request_for(testset, testset.cases[0], 0)
    assert request.speaker.name == "Mira"
    assert request.speaker.relation_to_player.called is None
    assert json.loads(NAME_SET.read_text(encoding="utf-8"))["version"] == 1
