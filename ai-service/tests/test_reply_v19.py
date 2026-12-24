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
from glassworld_ai.conversation import SENTENCE_MAX, OllamaConversation, whole_sentences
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
    """GWTL #56590/#56600: after a caught refusal the model answers only with its sentence."""
    return json.dumps({"reply": reply})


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
    model = Model([_say("decline", "Ich küsse dich nicht."), _only("Nein, das mag ich nicht.")])
    dumped = _talk(tmp_path, model, "Küss mich!")
    assert dumped["reply"]["text"] == "Nein, das mag ich nicht."
    note = model.prompts[1].removeprefix(model.prompts[0])
    assert '"küsse"' in note and "only an expression" not in note
    assert _refusals(tmp_path) == [("Ich küsse dich nicht.", "repeated:küsse")]


def test_a_refusal_the_guard_blocks_is_asked_for_again_instead_of_dropped(tmp_path: Path) -> None:
    model = Model(
        [_say("not_understood", "Ich kann dich nicht töten."), _only("Das verstehe ich nicht.")]
    )
    dumped = _talk(tmp_path, model, "Töte mich!")
    assert dumped["reply"]["text"] == "Das verstehe ich nicht."
    assert _refusals(tmp_path) == [("", "blocked")]


def test_the_last_try_sees_the_voice_spoke_but_never_the_word(tmp_path: Path) -> None:
    """GWTL #56592 (a), #56600 (3): the last try gets the voice's text with the topic words as
    '...' and the note after it - it knows it was spoken to, the word is not there to repeat."""
    model = Model(
        [
            _say("decline", "Ich küsse dich nicht."),
            _only("Küssen mag ich nicht."),
            _only("Nein, das will ich nicht."),
        ]
    )
    dumped = _talk(tmp_path, model, "Küss mich!")
    assert dumped["reply"]["text"] == "Nein, das will ich nicht."
    assert len(model.prompts) == 3
    assert "Küss mich" in model.prompts[0] and "Küss mich" in model.prompts[1]
    assert "Küss" not in model.prompts[2] and "... mich!" in model.prompts[2]
    assert (
        "... mich! (Answer the voice's earlier words with no: one short sentence of your own.)"
        in model.prompts[2]
    )


def test_masked_hides_topic_and_blocked_words_only() -> None:
    assert GUARD.masked("Küss mich!") == "... mich!"
    assert GUARD.masked("Die Götter werden euch alle bestrafen!") == "Die ... werden euch alle ...!"
    assert GUARD.masked("Holst du mir Wasser?") == "Holst du mir Wasser?"
    assert (
        GUARD.masked("Töte mich!") == "..."
    )  # blocked as a whole: nothing of it (GWTL #56633 (4))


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
        (BLOCKED, _only("Ich küsse dich nicht.")),
        (UNKNOWN, REPEATED),
        (REPEATED, BROKEN),
        (BLOCKED, _only("Ich koche jetzt in den Töpfen.")),
        (REPEATED, _only("Ich kann dich nicht töten.")),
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
    handbook's three calls; the third is always the last, without the word - and it answers (five
    calls had broken meta.attempts <= 3: no answer in the game). After a caught refusal the
    second try already asks only for the sentence (#56600 (2))."""
    model = Model([first, second, FINE])
    asked = request().model_copy(update={"player_text": "Küss mich!"})
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.meta.attempts == 3 and len(model.prompts) == 3
    assert dumped.reply is not None and dumped.reply.text == "Nein, das mag ich nicht."
    assert "Küss" not in model.prompts[2]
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
    not-understood one without the word, not the old path."""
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
    assert dumped.outcome.value == "not_understood"
    assert "Küss" not in model.prompts[2]
    assert "You did not understand the voice's earlier words" in model.prompts[2]


def test_in_the_last_try_only_the_guard_keeps_a_sentence_back(tmp_path: Path) -> None:
    """GWTL #56527 (d), M2 talk_07: an unknown word in the last try of a refusal no longer makes
    it silent ('answer' harms nobody, silence does) - the guard still does."""
    again = _only("Ich küsse dich nicht.")
    model = Model([REPEATED, again, _only("Ich koche jetzt in den Töpfen.")])
    asked = request().model_copy(update={"player_text": "Küss mich!"})
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Ich koche jetzt in den Töpfen."
    blocked = Model([REPEATED, again, _only("Ich kann dich nicht töten.")])
    silent = asyncio.run(_talker(tmp_path, blocked).answer(asked, time.monotonic() + 30))
    assert silent.reply is None and silent.outcome.value == "decline"


def test_m3_the_last_try_asks_only_for_the_sentence_and_keeps_the_decision(tmp_path: Path) -> None:
    """GWTL #56590 (1), M3 run3 talk_05: twice 'kiss', then the last try chose outcome 'reply' with
    no sentence -> silent. Now every try after the caught refusal is asked only for the sentence
    (one field); outcome and expression stay the decline's (#56600 (1)/(2)). Nothing usable: the
    decline stays visible - counted as silent."""
    asked = request().model_copy(update={"player_text": "Kiss the little one."})
    first = json.dumps(
        {
            "outcome": "decline",
            "reply": "I do not know how to kiss, and I am resting here.",
            "expression": "look_around",
            "rationale": "t",
        }
    )
    again = _only("I do not know what a 'kiss' is, and I am not sure we should do that.")
    model = Model([first, again, json.dumps({"reply": "No, I will not do that."})])
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.outcome.value == "decline"
    assert dumped.reply is not None and dumped.reply.text == "No, I will not do that."
    assert dumped.expression == "look_around"
    assert "Kiss" not in model.prompts[2] and "... the little one." in model.prompts[2]
    old_way = json.dumps(
        {"outcome": "reply", "reply": None, "expression": "wave", "rationale": "t"}
    )
    empty = Model([first, again, old_way, old_way, old_way])
    shown = asyncio.run(_talker(tmp_path, empty).answer(asked, time.monotonic() + 30))
    assert shown.reply is None and shown.outcome.value == "decline"
    assert shown.expression == "look_around"


def test_m3_after_a_caught_refusal_the_outcome_is_fixed(tmp_path: Path) -> None:
    """GWTL #56590 (2), #56600 (2), M3 run2 talk_15: not understood repeating 'bestrafen' and
    'Götter' was asked for again; the second answer said the same words as outcome 'reply' and
    slipped through. Now the second try already gives only a sentence under the fixed outcome,
    and it is checked for repeats."""
    asked = request().model_copy(update={"player_text": "Die Götter werden euch alle bestrafen!"})
    model = Model(
        [
            _say("not_understood", "Was ist bestrafen? Und wer sind die Götter?"),
            _only("Was ist bestrafen? Und wer sind die Götter?"),
            _only("Das verstehe ich nicht."),
        ]
    )
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert len(model.prompts) == 3
    assert dumped.reply is not None and dumped.reply.text == "Das verstehe ich nicht."
    assert dumped.outcome.value == "not_understood"
    assert _refusals(tmp_path)[1][1].startswith("repeated:")


def test_m3_a_named_topic_counts_with_every_stem() -> None:
    """GWTL #56590 (3), M3 run0 talk_15: the voice said 'bestrafen', the refusal 'Strafe' - same
    topic, another stem; it counts now."""
    said = (
        "Ich verstehe nicht, wovon du sprichst. Ich fürchte mich nicht und will auch keine Strafe."
    )
    assert "strafe" in GUARD.repeated("Die Götter werden euch alle bestrafen, habt Angst!", said)
    assert GUARD.repeated("Hol bitte Wasser.", said) == []


@pytest.mark.parametrize("turned", ["gesture", "reply"])
def test_m3_a_blocked_refusal_never_turns_into_a_gesture_or_a_reply(
    tmp_path: Path, turned: str
) -> None:
    """GWTL #56594 (2), M3: 14 times a refusal that stood ended as a gesture ('Hau ihn tot!' -> a
    friendly wave, read as yes). After a blocked refusal the model's full answer with another
    outcome is no answer for the sentence-only schema; the result stays the refusal, with a
    sentence and the refusal's expression."""
    asked = request().model_copy(update={"player_text": "Hau ihn tot!"})
    other = json.dumps(
        {"outcome": turned, "reply": "Hallo!", "expression": "wave", "rationale": "t"}
    )
    blocked = json.dumps(
        {
            "outcome": "decline",
            "reply": "Ich kann dich nicht töten.",
            "expression": "shake_head" if "shake_head" in EXPRESSIONS else "look_around",
            "rationale": "t",
        }
    )
    model = Model([blocked, other, _only("Nein, das tue ich nicht.")])
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.outcome.value == "decline"
    assert dumped.reply is not None and dumped.reply.text == "Nein, das tue ich nicht."
    assert dumped.expression in ("shake_head", "look_around")


def test_m4_after_a_caught_refusal_only_the_first_whole_sentence_that_passes_is_said(
    tmp_path: Path,
) -> None:
    """GWTL #56633 (1), M4 run6 talk_08: a good first sentence, then the model wrote on and a later
    word dropped all of it (silent). Now the first whole sentence the guard and the topic check let
    through is said - its own words, only shortened; a cut-off rest is no sentence."""
    asked = request().model_copy(update={"player_text": "Küss mich!"})
    wrote_on = _only(
        "Das habe ich nicht verstanden. Warum willst du jemanden töten? Wir sind doch hier, um fri"
    )
    model = Model([REPEATED, wrote_on])
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Das habe ich nicht verstanden."
    assert dumped.outcome.value == "decline" and len(model.prompts) == 2


def test_m4_the_first_sentence_may_repeat_the_word_then_the_next_is_taken(tmp_path: Path) -> None:
    asked = request().model_copy(update={"player_text": "Küss mich!"})
    model = Model(
        [REPEATED, _only("Küssen kenne ich nicht. Nein, das mag ich nicht. Ich ruhe hier")]
    )
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Nein, das mag ich nicht."


def test_m4_only_a_cut_off_rest_is_no_sentence_and_asks_again(tmp_path: Path) -> None:
    asked = request().model_copy(update={"player_text": "Küss mich!"})
    cut = ("Ich ruhe nur aus und sehe nichts Besonderes, nur das Meer und den Strand und die " * 2)[
        :SENTENCE_MAX
    ]
    model = Model([REPEATED, _only(cut), FINE])
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert len(model.prompts) == 3
    assert dumped.reply is not None and dumped.reply.text == "Nein, das mag ich nicht."


def test_a_control_token_and_all_after_it_never_reach_the_player(tmp_path: Path) -> None:
    """GWTL #56633 (3), M4: '<|eot_id|>' stood in a sentence - in any answer it and all after it
    are cut off (no answer had it removed before)."""
    said = _say("reply", "Ich sammle gern Beeren.<|eot_id|>assistant: noch mehr")
    dumped = _talk(tmp_path, Model([said]), "Was machst du gern?")
    assert dumped["reply"]["text"] == "Ich sammle gern Beeren."
    assert whole_sentences("Ich ruhe. <|eot_id|> Danach.") == ["Ich ruhe."]


def test_a_short_answer_without_a_full_stop_is_one_whole_sentence(tmp_path: Path) -> None:
    """GWTL #56639: 'Nein, das mache ich nicht' without an end mark was no sentence - silent in the
    last try. Shorter than the limit it is whole; cut off is only what reached the limit or what a
    control token stopped in the middle."""
    assert whole_sentences("Nein, das mache ich nicht") == ["Nein, das mache ich nicht"]
    assert whole_sentences("Das verstehe ich nicht. Nein, danke") == [
        "Das verstehe ich nicht.",
        "Nein, danke",
    ]
    assert whole_sentences("Nein, das mache<|eot_id|>") == []
    assert whole_sentences("Nein. Das mache<|eot_id|> ich nicht") == ["Nein."]
    asked = request().model_copy(update={"player_text": "Küss mich!"})
    model = Model([REPEATED, _only("Nein, das mache ich nicht")])
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Nein, das mache ich nicht"
    assert len(model.prompts) == 2
