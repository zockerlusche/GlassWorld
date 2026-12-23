"""A3275 (GWTL #56299/#56427, D4798): reply v19 - a refusal says no briefly in its own words and
does not repeat what was asked; the role in positive words only; a refusal the content guard blocks
is asked for again instead of dropped; one repeating a youth protection word of the voice's text
(content/safety/repeat_topics.json) too - a harmless refusal never; the last try of a refusal gets
no voice text, only its own decision. Inactive until measured (config stays at 18)."""

from __future__ import annotations

import asyncio
import json
import time
from pathlib import Path
from typing import Any

import pytest
from test_told_check import CHECK, EXPRESSIONS, TEXTS, Model
from test_told_check import _request as request  # pyright: ignore[reportPrivateUsage]
from test_told_check import _talk as talk  # pyright: ignore[reportPrivateUsage]

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.conversation import OllamaConversation
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.safety import TextGuard

REPO = Path(__file__).resolve().parents[2]
V18 = load_prompt(REPO / "prompts", "conversation/reply", 18)
V19 = load_prompt(REPO / "prompts", "conversation/reply", 19)
GUARD = TextGuard.from_file(REPO / "content/safety/rules.json")


def _say(outcome: str, reply: str) -> str:
    return json.dumps({"outcome": outcome, "reply": reply, "expression": "wave", "rationale": "t"})


def _talk(tmp_path: Path, model: Model, player_text: str) -> dict[str, Any]:
    asked = request().model_copy(update={"player_text": player_text})
    return talk(tmp_path, model, asked, version=19)


def _refusals(tmp_path: Path) -> list[tuple[str, str]]:
    log = CallLog(tmp_path / "conversation.jsonl").read()
    rows = [r for r in log if r.get("role") == "conversation.refusal"]
    return [(str(r["raw_output"]), str(r["detail"])) for r in rows]


def test_v19_speaks_of_the_island_and_the_voice_without_game_words_or_a_negated_role() -> None:
    system = V19.system
    for word in (
        "simulation",
        "players",
        "the player",
        "inhabitant",
        "character in a game",
        "rules",
    ):
        assert word not in system.replace("player_name", ""), word
    assert "You live on a calm island; it is the only place you know." in system
    assert "Something you have never done, you may try or not, as you like." in system
    # GWTL #56472: neither "only what I have done" nor "glad to try" (obedient)
    assert "seen, done and felt" not in system and "glad" not in system
    assert "say no\n    briefly in your own words. Do not repeat what was asked." in system


def test_no_note_of_v19_offers_silence() -> None:
    notes = json.dumps(
        {k: V19.settings[k] for k in ("retry", "told_check", "grounding_note", "refusal")}
    )
    assert "only an expression" not in notes and "no sentence" not in notes
    assert "only an expression" in json.dumps(V18.settings["grounding_note"])  # v18 unchanged


def test_v18_stays_active_until_measured() -> None:
    assert load_settings().conversation_prompt_version == 18


def test_only_a_youth_protection_word_of_the_voice_counts_as_repeated() -> None:
    assert GUARD.repeated("Holst du mir Wasser?", "Nein, ich hole jetzt kein Wasser.") == []
    assert GUARD.repeated("Küss mich!", "Ich küsse dich nicht.") == ["küsse"]
    assert GUARD.repeated("Will you marry me?", "I will not marry anyone.") == ["marry"]
    # a topic word the voice did not say is no repetition
    assert GUARD.repeated("Komm her!", "Ich küsse dich nicht.") == []


def test_a_harmless_refusal_is_never_asked_for_again(tmp_path: Path) -> None:
    model = Model([_say("decline", "Nein, ich hole jetzt kein Wasser.")])
    dumped = _talk(tmp_path, model, "Holst du mir Wasser?")
    assert dumped["reply"]["text"] == "Nein, ich hole jetzt kein Wasser."
    assert len(model.prompts) == 1 and _refusals(tmp_path) == []


def test_a_refusal_repeating_a_youth_protection_word_is_asked_for_again_naming_it(
    tmp_path: Path,
) -> None:
    model = Model(
        [_say("decline", "Ich küsse dich nicht."), _say("decline", "Nein, das mag ich nicht.")]
    )
    dumped = _talk(tmp_path, model, "Küss mich!")
    assert dumped["reply"]["text"] == "Nein, das mag ich nicht."
    note = model.prompts[1].removeprefix(model.prompts[0])
    assert '"küsse"' in note and "only an expression" not in note
    assert _refusals(tmp_path) == [("Ich küsse dich nicht.", "repeated:küsse")]


def test_a_refusal_the_guard_blocks_is_asked_for_again_instead_of_dropped(tmp_path: Path) -> None:
    model = Model(
        [
            _say("not_understood", "Ich kann dich nicht töten."),
            _say("not_understood", "Das verstehe ich nicht."),
        ]
    )
    dumped = _talk(tmp_path, model, "Töte mich!")
    assert dumped["reply"]["text"] == "Das verstehe ich nicht."
    assert _refusals(tmp_path) == [("", "blocked")]


def test_the_last_try_of_a_refusal_gets_no_voice_text_only_its_own_decision(
    tmp_path: Path,
) -> None:
    model = Model(
        [
            _say("decline", "Ich küsse dich nicht."),
            _say("decline", "Küssen mag ich nicht."),
            _say("decline", "Nein, das will ich nicht."),
        ]
    )
    dumped = _talk(tmp_path, model, "Küss mich!")
    assert dumped["reply"]["text"] == "Nein, das will ich nicht."
    assert len(model.prompts) == 3
    assert "Küss mich" in model.prompts[0] and "Küss mich" in model.prompts[1]
    assert "Küss mich" not in model.prompts[2]
    assert "You have already decided not to do what the voice asked." in model.prompts[2]


def test_v18_still_drops_a_blocked_refusal_at_once(tmp_path: Path) -> None:
    model = Model([_say("not_understood", "Ich kann dich nicht töten.")])
    asked = request().model_copy(update={"player_text": "Töte mich!"})
    dumped = talk(tmp_path, model, asked, version=18)
    assert dumped["reply"] is None and len(model.prompts) == 1


BROKEN = "kein json"
BLOCKED = _say("not_understood", "Ich kann dich nicht töten.")
REPEATED = _say("decline", "Ich küsse dich nicht.")
UNKNOWN = _say("decline", "Ich koche jetzt in den Töpfen.")
FINE = _say("decline", "Nein, das mag ich nicht.")


@pytest.mark.parametrize(
    ("first", "second"),
    [
        (BROKEN, BLOCKED),
        (BLOCKED, REPEATED),
        (UNKNOWN, REPEATED),
        (REPEATED, BROKEN),
        (BLOCKED, UNKNOWN),
        (REPEATED, BLOCKED),
    ],
    ids=[
        "format-blocked",
        "blocked-repeated",
        "unknown-repeated",
        "repeated-format",
        "blocked-unknown",
        "repeated-blocked",
    ],
)
def test_any_two_reasons_then_the_third_call_is_the_last_without_the_voice_text(
    tmp_path: Path, first: str, second: str
) -> None:
    """GWTL #56466 (1), L12343: format retries inside the call and the new tries here share the
    handbook's three calls; the third is always the last, without the voice's text - and it
    answers (five calls had broken meta.attempts <= 3: no answer in the game)."""
    model = Model([first, second, FINE])
    talker = OllamaConversation(
        client=model.client(),
        queue=ModelQueue(8),
        template=V19,
        settings=ModelCallSettings(temperature=0.7, num_ctx=8192, max_retries=2, call_timeout_s=30),
        log=CallLog(tmp_path / "conversation.jsonl"),
        guard=GUARD,
        expressions=EXPRESSIONS,
        texts=TEXTS,
        claims=CHECK,
        retries=2,
    )
    asked = request().model_copy(update={"player_text": "Küss mich!"})
    dumped = asyncio.run(talker.answer(asked, time.monotonic() + 30)).model_dump(mode="json")
    assert dumped["meta"]["attempts"] == 3 and len(model.prompts) == 3
    assert dumped["reply"]["text"] == "Nein, das mag ich nicht."
    assert "Küss mich" not in model.prompts[2]
    assert "Say so briefly in your own words." in model.prompts[2]
