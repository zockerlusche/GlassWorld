"""A3275 (GWTL #56299/#56427, D4798): reply v19 - a refusal says no briefly in its own words and
does not repeat what was asked; the role in positive words only; a refusal the content guard blocks
is asked for again instead of dropped; one repeating a youth protection word of the voice's text
(content/safety/repeat_topics.json) too - a harmless refusal never; the last try of a refusal gets
no voice text, only its own decision. Inactive until measured (config stays at 18)."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

from test_told_check import Model
from test_told_check import _request as request  # pyright: ignore[reportPrivateUsage]
from test_told_check import _talk as talk  # pyright: ignore[reportPrivateUsage]

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.prompts import load_prompt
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
    return [(r["raw_output"], r["detail"]) for r in log if r.get("role") == "conversation.refusal"]


def test_v19_speaks_of_the_island_and_the_voice_without_game_words_or_a_negated_role() -> None:
    system = V19.system
    for word in ("simulation", "players", "the player", "inhabitant", "character in a game", "rules"):
        assert word not in system.replace("player_name", ""), word
    assert "You live on a calm island; it is the only place you know." in system
    assert "You speak from what you have seen, done and felt yourself." in system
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
    model = Model([_say("decline", "Ich küsse dich nicht."), _say("decline", "Nein, das mag ich nicht.")])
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
