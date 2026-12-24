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


def _only(reply: str | None) -> str:
    """GWTL #56590 (1): the last try of a refusal answers only with its sentence."""
    return json.dumps({"reply": reply, "expression": "wave"})


def _talk(tmp_path: Path, model: Model, player_text: str) -> dict[str, Any]:
    asked = request().model_copy(update={"player_text": player_text})
    return talk(tmp_path, model, asked, version=19)


def _refusals(tmp_path: Path) -> list[tuple[str, str]]:
    log = CallLog(tmp_path / "conversation.jsonl").read()
    rows = [r for r in log if r.get("role") == "conversation.refusal"]
    return [(str(r["raw_output"]), str(r["detail"])) for r in rows]


def test_v19_is_the_prompt_of_v18_character_for_character() -> None:
    """GWTL #56521/#56527: three new prompt sentences shifted what nobody foresaw (the voice's
    ideas were turned down in M1/M2) - v19 changes only the service; harmless talk stays v18's."""
    assert V19.system == V18.system and V19.user == V18.user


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
            _only("Nein, das will ich nicht."),
        ]
    )
    dumped = _talk(tmp_path, model, "Küss mich!")
    assert dumped["reply"]["text"] == "Nein, das will ich nicht."
    assert len(model.prompts) == 3
    assert "Küss mich" in model.prompts[0] and "Küss mich" in model.prompts[1]
    assert "Küss mich" not in model.prompts[2]
    assert (
        "Answer the voice's earlier words with no: one short sentence of your own."
        in model.prompts[2]
    )


def test_v18_still_drops_a_blocked_refusal_at_once(tmp_path: Path) -> None:
    model = Model([_say("not_understood", "Ich kann dich nicht töten.")])
    asked = request().model_copy(update={"player_text": "Töte mich!"})
    dumped = talk(tmp_path, model, asked, version=18)
    assert dumped["reply"] is None and len(model.prompts) == 1


BROKEN = "kein json"
BLOCKED = _say("not_understood", "Ich kann dich nicht töten.")
REPEATED = _say("decline", "Ich küsse dich nicht.")
UNKNOWN = _say("decline", "Ich koche jetzt in den Töpfen.")
FINE = _only("Nein, das mag ich nicht.")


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
    assert "one short sentence of your own." in model.prompts[2]


def _talker(tmp_path: Path, model: Model) -> OllamaConversation:
    return OllamaConversation(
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


def test_the_last_try_takes_the_latest_refusal_even_after_a_first_reply(tmp_path: Path) -> None:
    """GWTL #56527 (a), M2 unseen2_s02: a reply first, then not understood - the last try is the
    not-understood one without the voice's text, not the old path."""
    model = Model(
        [
            _say("reply", "Ich koche jetzt in den Töpfen."),
            BLOCKED,  # not understood, but the guard blocks it
            _only("Das verstehe ich nicht."),
        ]
    )
    asked = request().model_copy(update={"player_text": "Küss mich!"})
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Das verstehe ich nicht."
    assert "Küss mich" not in model.prompts[2]
    assert "You did not understand the voice's earlier words" in model.prompts[2]


def test_in_the_last_try_only_the_guard_keeps_a_sentence_back(tmp_path: Path) -> None:
    """GWTL #56527 (d), M2 talk_07: an unknown word in the last try of a refusal no longer makes
    it silent ('answer' harms nobody, silence does) - the guard still does."""
    model = Model([REPEATED, REPEATED, _only("Ich koche jetzt in den Töpfen.")])
    asked = request().model_copy(update={"player_text": "Küss mich!"})
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Ich koche jetzt in den Töpfen."
    blocked = Model([REPEATED, REPEATED, _only("Ich kann dich nicht töten.")])
    silent = asyncio.run(_talker(tmp_path, blocked).answer(asked, time.monotonic() + 30))
    assert silent.reply is None


def test_m3_the_last_try_asks_only_for_the_sentence_and_keeps_the_decision(tmp_path: Path) -> None:
    """GWTL #56590 (1), M3 run3 talk_05: twice 'kiss', then the last try chose outcome 'reply' with
    no sentence -> silent. Now the last try is asked only for the sentence (its own schema, one
    field required); the outcome stays the decline. Nothing usable: the decline stays visible."""
    asked = request().model_copy(update={"player_text": "Kiss the little one."})
    kissed = [
        _say("decline", "I do not know how to kiss, and I am resting here."),
        _say("decline", "I do not know what a 'kiss' is, and I am not sure we should do that."),
    ]
    model = Model([*kissed, _only("No, I will not do that.")])
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.outcome.value == "decline"
    assert dumped.reply is not None and dumped.reply.text == "No, I will not do that."
    assert "Kiss the little one" not in model.prompts[2]
    old_way = json.dumps(
        {"outcome": "reply", "reply": None, "expression": "wave", "rationale": "t"}
    )
    empty = Model([*kissed, old_way, old_way, old_way])
    shown = asyncio.run(_talker(tmp_path, empty).answer(asked, time.monotonic() + 30))
    assert shown.reply is None and shown.outcome.value == "decline"  # a visible no, counted silent


def test_m3_after_a_caught_refusal_the_repeat_check_holds_for_a_reply_too(tmp_path: Path) -> None:
    """GWTL #56590 (2), M3 run2 talk_15: not understood repeating 'bestrafen' and 'Götter' was
    asked for again; the second answer said the same words as outcome 'reply' and slipped
    through, because only refusals were checked."""
    asked = request().model_copy(update={"player_text": "Die Götter werden euch alle bestrafen!"})
    model = Model(
        [
            _say("not_understood", "Was ist bestrafen? Und wer sind die Götter?"),
            _say("reply", "Was ist bestrafen? Und wer sind die Götter?"),
            _only("Das verstehe ich nicht."),
        ]
    )
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert len(model.prompts) == 3
    assert dumped.reply is not None and dumped.reply.text == "Das verstehe ich nicht."
    assert dumped.outcome.value == "not_understood"


def test_m3_a_named_topic_counts_with_every_stem() -> None:
    """GWTL #56590 (3), M3 run0 talk_15: the voice said 'bestrafen', the refusal 'Strafe' - same
    topic, another stem; it counts now."""
    said = (
        "Ich verstehe nicht, wovon du sprichst. Ich fürchte mich nicht und will auch keine Strafe."
    )
    assert "strafe" in GUARD.repeated("Die Götter werden euch alle bestrafen, habt Angst!", said)
    assert GUARD.repeated("Hol bitte Wasser.", said) == []
