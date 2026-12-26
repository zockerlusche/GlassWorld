"""A3263 PR (B) (GWTL #55678, D4767): reply v18 = v17 + the inhabitant's own name, 'player_name
is a name for the voice, never your own', the reading rules of talk v9, the everyday words and
the determiner rule switched on, and a sentence with a noun it cannot know asked for again once
(the note names only its own word) instead of left out at once - in the same budget as told and
the AI text check. Inactive until measured (config stays at 17)."""

from __future__ import annotations

import asyncio
import json
import time
from pathlib import Path
from typing import Any

import httpx
from test_told_check import CHECK, EXPRESSIONS, Judge, Model
from test_told_check import _answer as answer  # pyright: ignore[reportPrivateUsage]
from test_told_check import _request as request  # pyright: ignore[reportPrivateUsage]
from test_told_check import _talk as talk  # pyright: ignore[reportPrivateUsage]

from glassworld_ai import voice_testset
from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.conversation import OllamaConversation, grounding_note, values
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.safety import TextGuard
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


def test_v18_was_active_until_v19() -> None:
    """GWTL #56127: switched on after L12249 met every target fixed before it (v2, v17 and v18
    alternating in one quiet window: right 73 = 73, without a sentence 20 -> 4, lost to the
    deadline 0, told 0); v19 has its text (A3275, GWTL #57118)."""
    assert load_settings(REPO / "ai-service/config.toml").conversation_prompt_version == 19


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


class SlowModel(Model):
    """The fake Ollama, `seconds` per answer (the game's model takes 3-4 s)."""

    def __init__(self, answers: list[str], seconds: float) -> None:
        super().__init__(answers)
        self.seconds = seconds

    def client(self) -> OllamaClient:
        async def fake(request: httpx.Request) -> httpx.Response:
            await asyncio.sleep(self.seconds)
            self.prompts.append(json.loads(request.content)["messages"][-1]["content"])
            return httpx.Response(
                200, json={"message": {"role": "assistant", "content": next(self.answers)}}
            )

        return OllamaClient(
            "http://ollama.test",
            "qwen3.5:9b",
            httpx.AsyncClient(transport=httpx.MockTransport(fake)),
            keep_alive="5m",
        )


def _talk_until(
    tmp_path: Path, model: Model, within_s: float, verdicts: list[bool] | None = None
) -> dict[str, Any]:
    talker = OllamaConversation(
        client=model.client(),
        queue=ModelQueue(8),
        template=V18,
        settings=ModelCallSettings(temperature=0.7, num_ctx=8192, max_retries=0, call_timeout_s=30),
        log=CallLog(tmp_path / "conversation.jsonl"),
        guard=TextGuard.from_file(REPO / "content/safety/rules.json"),
        expressions=EXPRESSIONS,
        texts=TEXTS,
        judge=Judge(verdicts or [True, True, True]),
        claims=CHECK,
        retries=1,
    )
    answer = asyncio.run(talker.answer(request(), time.monotonic() + within_s))
    return answer.model_dump(mode="json")


def _no_time(tmp_path: Path) -> list[str]:
    log = CallLog(tmp_path / "conversation.jsonl").read()
    return [str(r["detail"]).split(":")[0] for r in log if r.get("role") == "conversation.no_time"]


def test_no_new_try_for_an_unknown_noun_when_it_no_longer_fits(tmp_path: Path) -> None:
    """L12220: every new try for an unknown noun ran into the game's 8-s deadline - the answer
    was lost ('could not answer') instead of wordless. A new try only while one more answer and
    one AI text check of their usual length still fit; else the sentence is left out as in v17."""
    model = SlowModel([answer("Ich koche in den Töpfen."), answer("Ich gehe zum Wasser.")], 0.4)
    dumped = _talk_until(tmp_path, model, 0.7)
    assert dumped["reply"] is None and len(model.prompts) == 1
    assert _no_time(tmp_path) == ["unknown"]


def test_no_new_try_after_the_text_check_when_it_no_longer_fits(tmp_path: Path) -> None:
    """GWTL #56009: the same for every reason - here the AI text check refuses the sentence."""
    model = SlowModel([answer("Ich gehe zum Wasser."), answer("Ich trinke Wasser.")], 0.4)
    dumped = _talk_until(tmp_path, model, 0.7, verdicts=[True, False, True])
    assert dumped["reply"] is None and len(model.prompts) == 1
    assert _no_time(tmp_path) == ["text_check"]


def test_a_new_try_that_fits_is_made_and_only_one(tmp_path: Path) -> None:
    model = SlowModel(
        [
            answer("Ich koche in den Töpfen."),
            answer("Ich koche in den Schalen."),
            answer("Ich gehe zum Wasser."),
        ],
        0.05,
    )
    dumped = _talk_until(tmp_path, model, 5)
    assert dumped["reply"] is None and len(model.prompts) == 2  # one new try (GWTL #56009)
    assert _no_time(tmp_path) == []


def test_the_game_asks_again_at_most_once() -> None:
    assert load_settings(REPO / "ai-service/config.toml").text_guard_reply_retries == 1
