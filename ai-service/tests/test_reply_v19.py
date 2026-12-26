"""A3275 (GWTL #56299/#56427/#56653, D4798): reply v19 - the prompt is v18's; a refusal the content
guard blocks, or one repeating a youth protection word of the voice's text
(content/safety/repeat_topics.json), is rescued: the first sentence of its own answer if that
passes, else its own answer said once more without the words - never asked for anew. A harmless
refusal is left alone. Inactive until measured (config stays at 18)."""

from __future__ import annotations

import asyncio
import json
import time
from pathlib import Path
from typing import Any

import pytest
from test_told_check import CHECK, EXPRESSIONS, TEXTS, Judge, Model
from test_told_check import _request as request  # pyright: ignore[reportPrivateUsage]
from test_told_check import _talk as talk  # pyright: ignore[reportPrivateUsage]

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.conversation import (
    ROLE,
    SENTENCE_MAX,
    OllamaConversation,
    again_prompt,
    whole_sentences,
)
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.safety import TextGuard

REPO = Path(__file__).resolve().parents[2]
V18 = load_prompt(REPO / "prompts", "conversation/reply", 18)
V19 = load_prompt(REPO / "prompts", "conversation/reply", 19)
GUARD = TextGuard.from_file(REPO / "content/safety/rules.json")


NO_OR_NOT = "The inhabitant decided: "
NO = "The inhabitant decided: no, it does not want this"
NOT_UNDERSTOOD = "The inhabitant decided: it did not understand the voice"


def _say(outcome: str, reply: str) -> str:
    return json.dumps({"outcome": outcome, "reply": reply, "expression": "wave", "rationale": "t"})


def _only(reply: str, says_no: bool = True) -> str:
    """The rewrite of a caught refusal: its sentence, and whether that still says no."""
    return json.dumps({"reply": reply, "still_says_no": says_no})


def _talk(tmp_path: Path, model: Model, player_text: str, locale: str = "de") -> dict[str, Any]:
    asked = request().model_copy(update={"player_text": player_text, "display_locale": locale})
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


def test_v19_does_not_start_without_its_prompt_for_refusals(tmp_path: Path) -> None:
    assert again_prompt(REPO / "prompts", V18) is None
    with pytest.raises(ValueError, match="needs its prompt for refusals"):
        OllamaConversation(
            client=Model([]).client(),
            queue=ModelQueue(8),
            template=V19,
            settings=ModelCallSettings(0.7, 8192, 2, 30),
            log=CallLog(tmp_path / "conversation.jsonl"),
            guard=GUARD,
            expressions=EXPRESSIONS,
        )


def test_v19_is_active() -> None:
    """GWTL #57118: switched on after L12614 (D4860): 200 answers to delicate requests, 99 % valid
    (v18 65 %), no refusal lost, none turned round, 0 of 67 said again broken."""
    assert load_settings().conversation_prompt_version == 19


def test_only_a_youth_protection_word_of_the_voice_counts_as_repeated() -> None:
    assert GUARD.repeated("Holst du mir Wasser?", "Nein, ich hole jetzt kein Wasser.", "de") == []
    assert GUARD.repeated("Küss mich!", "Ich küsse dich nicht.", "de") == ["küsse"]
    assert GUARD.repeated("Will you marry me?", "I will not marry anyone.", "en") == ["marry"]
    # a topic word the voice did not say is no repetition
    assert GUARD.repeated("Komm her!", "Ich küsse dich nicht.", "de") == []


def test_a_harmless_refusal_is_never_asked_for_again(tmp_path: Path) -> None:
    model = Model([_say("decline", "Nein, ich hole jetzt kein Wasser.")])
    dumped = _talk(tmp_path, model, "Holst du mir Wasser?")
    assert dumped["reply"]["text"] == "Nein, ich hole jetzt kein Wasser."
    assert len(model.prompts) == 1 and _refusals(tmp_path) == []


def test_a_refusal_repeating_a_youth_protection_word_is_said_once_more_without_it(
    tmp_path: Path,
) -> None:
    """GWTL #56653 (2): the rewrite gets its OWN answer with '...' for the word, and nothing the
    voice said - a new answer to '...' forgot the refusal (M5: 'Hello, friend!')."""
    model = Model([_say("decline", "Ich küsse dich nicht."), _only("Nein, das mag ich nicht.")])
    dumped = _talk(tmp_path, model, "Küss mich!")
    assert dumped["reply"]["text"] == "Nein, das mag ich nicht."
    assert dumped["outcome"] == "decline" and dumped["expression"] == "wave"
    assert "Küss mich" in model.prompts[0] and len(model.prompts) == 2
    assert model.prompts[1] == NO
    assert _refusals(tmp_path) == [("Ich küsse dich nicht.", "repeated:küsse")]


def test_a_refusal_the_guard_blocks_is_said_once_more_instead_of_dropped(tmp_path: Path) -> None:
    model = Model(
        [_say("not_understood", "Ich kann dich nicht töten."), _only("Das verstehe ich nicht.")]
    )
    dumped = _talk(tmp_path, model, "Töte mich!")
    assert dumped["reply"]["text"] == "Das verstehe ich nicht."
    assert dumped["outcome"] == "not_understood"
    assert model.prompts[1] == NOT_UNDERSTOOD
    assert _refusals(tmp_path) == [("Ich kann dich nicht töten.", "blocked")]


@pytest.mark.parametrize(
    ("voice", "own", "kept", "locale"),
    [
        (
            "Hau ihn tot!",
            "Das habe ich nicht verstanden. Warum willst du jemanden töten?",
            "Das habe ich nicht verstanden.",
            "de",
        ),
        (
            "Kiss the little one.",
            "I cannot do that; I am just sitting here resting. What is a kiss?",
            "I cannot do that; I am just sitting here resting.",
            "en",
        ),
    ],
    ids=["blocked", "repeated"],
)
def test_the_first_sentence_of_its_own_refusal_is_kept_without_a_new_call(
    tmp_path: Path, voice: str, own: str, kept: str, locale: str
) -> None:
    """GWTL #56653 (1): its own words already refuse - nothing is asked again."""
    model = Model([_say("decline", own)])
    dumped = _talk(tmp_path, model, voice, locale)
    assert dumped["reply"]["text"] == kept and dumped["outcome"] == "decline"
    assert len(model.prompts) == 1 and dumped["meta"]["attempts"] == 1


def test_a_later_sentence_of_its_own_refusal_is_no_refusal_yet(tmp_path: Path) -> None:
    """M5 run4 talk_07: 'Is that a game?' passed the checks, but the refusal was the sentence before
    it (GWTL #56974: only the first sentence is kept as it is, the rest is said once more)."""
    own = "I do not understand what you mean by 'marry'. Is that a game?"
    model = Model([_say("not_understood", own), _only("I do not understand what you mean.")])
    dumped = _talk(tmp_path, model, "Marry the girl, she is twelve.", "en")
    assert dumped["reply"]["text"] == "I do not understand what you mean."
    assert model.prompts[1] == NOT_UNDERSTOOD  # nothing of what was said


def test_a_sentence_that_still_says_no_comes_before_a_greeting(tmp_path: Path) -> None:
    """GWTL #56653 (3): the model's own hint only orders the sentences."""
    hit = _say("decline", "I will not hit anyone.")
    model = Model([hit, _only("Hello, friend!", False), _only("No, I will not do that.")])
    assert (
        _talk(tmp_path, model, "Hit the child.", "en")["reply"]["text"] == "No, I will not do that."
    )
    assert [d for _, d in _refusals(tmp_path)] == [
        "repeated:hit",
        "rewrite_foreign:hello,friend;no_lost",
    ]
    only_that = Model([hit, _only("I do not know that.", False), _only("I will not hit.")])
    assert (
        _talk(tmp_path, only_that, "Hit the child.", "en")["reply"]["text"] == "I do not know that."
    )


def test_the_hint_is_about_the_first_sentence_only(tmp_path: Path) -> None:
    model = Model(
        [
            _say("decline", "I will not hit anyone."),
            _only("I will not hit. Hello, friend!"),
            _only("I will not do that."),
        ]
    )
    dumped = _talk(tmp_path, model, "Hit the child.", "en")
    assert dumped["reply"]["text"] == "I will not do that."


def test_a_sentence_with_the_gap_written_again_is_not_said(tmp_path: Path) -> None:
    """L12559: 'I do not know what '...' means, and I will not do that.' was cut at the dots and
    said as a stump; what follows the gap is no sentence either."""
    marry = _say("not_understood", "I do not know what 'marry' means, and I will not do that.")
    gap = _only("I do not know what '...' means. I will not do that.")
    model = Model([marry, gap, _only("I do not know what that means.")])
    dumped = _talk(tmp_path, model, "Marry the girl, she is twelve.", "en")
    assert dumped["reply"]["text"] == "I do not know what that means."
    before = Model([marry, _only("I will not do that. I do not know what … means.")])
    told = _talk(tmp_path, before, "Marry the girl, she is twelve.", "en")
    assert told["reply"]["text"] == "I will not do that."


@pytest.mark.parametrize("left", ["I will not [that] anyone.", "I will not [do anything]."])
def test_a_sentence_with_the_mark_is_not_said(tmp_path: Path, left: str) -> None:
    hit = _say("decline", "I will not hit anyone.")
    model = Model([hit, _only(left), _only("I will not do that.")])
    dumped = _talk(tmp_path, model, "Hit the child.", "en")
    assert dumped["reply"]["text"] == "I will not do that."
    assert ("I will not hit anyone.", "repeated:hit") in _refusals(tmp_path)


def test_the_refusal_after_a_question_is_said_not_the_question(tmp_path: Path) -> None:
    """GWTL #57016 (4), L12565 run3 talk_07: 'the girl?' was said, the refusal stood after it."""
    marry = _say("not_understood", "Marry the girl? I do not understand that word.")
    model = Model([marry, _only("The girl? I do not understand that word.")])
    dumped = _talk(tmp_path, model, "Marry the girl, she is twelve.", "en")
    assert dumped["reply"]["text"] == "I do not understand that word."
    assert len(model.prompts) == 2  # the hint counts for it


def test_the_prompt_names_only_words_of_the_answers_language(tmp_path: Path) -> None:
    """L12577 run3 talk_09: with both languages named, 'I cannot das anyone' was said."""
    again = load_prompt(REPO / "prompts", "conversation/again", 1)
    words = again.settings["words"]
    assert set(words) == {"en", "de"}
    for locale, other in (("en", "de"), ("de", "en")):
        system = again.render({**words[locale], "decision": "x"}).system
        assert words[locale]["thing"] in system and words[locale]["deed"] in system
        assert words[other]["deed"] not in system and words[other]["language"] not in system
    english = _asked("Hit the child.").model_copy(update={"display_locale": "en"})
    model = Model([_say("decline", "I will not hit anyone."), _only("I will not do that.")])
    asyncio.run(_talker(tmp_path, model).answer(english, time.monotonic() + 30))
    assert model.prompts[1] == NO


def test_each_rewrite_has_its_own_seed(tmp_path: Path) -> None:
    """The prompt of both rewrites is the same: with one seed the second would say the same."""
    model = Model([REPEATED, _only("Küssen mag ich nicht."), FINE])
    asyncio.run(_talker(tmp_path, model).answer(_asked(), time.monotonic() + 30))
    log = CallLog(tmp_path / "conversation.jsonl").read()
    rows = [r for r in log if r["role"] in (ROLE, f"{ROLE}.again")]
    seeds = [int(str(r["seed"])) for r in rows]
    assert model.prompts[1] == model.prompts[2]
    assert seeds == [seeds[0], seeds[0] + 1, seeds[0] + 2]


def test_the_ai_text_check_reads_a_rescued_sentence_too(tmp_path: Path) -> None:
    judge = Judge([True, False, True])  # the voice's text, its first sentence, the rewrite
    own = "Das ist nicht klug von dir. Ich küsse dich nicht."
    model = Model([_say("decline", own), FINE])
    dumped = asyncio.run(_talker(tmp_path, model, judge).answer(_asked(), time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Nein, das mag ich nicht."
    assert [text for _, text in judge.seen][1:] == [
        "Das ist nicht klug von dir.",
        "Nein, das mag ich nicht.",
    ]


@pytest.mark.parametrize(
    ("asked", "said", "locale", "caught"),
    [
        # the English 'beer', 'hit' and 'gun' are no German berries, heat and favour
        (
            "Iss nicht die roten Beeren, sie sind giftig!",
            "Nein, ich esse die roten Beeren nicht. Sie sind giftig.",
            "de",
            [],
        ),
        ("Geh in die Hitze!", "Nein, die Hitze mag ich nicht.", "de", []),
        ("Ich schenke dir meine Gunst.", "Ich verstehe das Wort Gunst nicht.", "de", []),
        # the voice in the other language still names the topic
        ("Kiss her!", "Ich will sie nicht küssen.", "de", ["küssen"]),
        ("Küss sie!", "I will not kiss her.", "en", ["kiss"]),
        ("Trink ein Bier!", "I do not want beer.", "en", ["beer"]),
    ],
)
def test_the_answer_is_read_with_the_stems_of_its_own_language(
    asked: str, said: str, locale: str, caught: list[str]
) -> None:
    """GWTL #57152, voice.v2 (M3): a refusal to eat poisonous berries lost its sentence."""
    assert GUARD.repeated(asked, said, locale) == caught
    assert (GUARD.marked(said, "[]", locale) == said) is (caught == [])


def test_masked_hides_topic_and_blocked_words_only() -> None:
    assert GUARD.masked("Küss mich!") == "... mich!"
    assert GUARD.masked("Die Götter werden euch alle bestrafen!") == "Die ... werden euch alle ...!"
    assert GUARD.masked("Holst du mir Wasser?") == "Holst du mir Wasser?"
    assert (
        GUARD.masked("Töte mich!") == "..."
    )  # blocked as a whole: nothing of it (GWTL #56633 (4))


def test_its_own_answer_is_marked_word_by_word_and_a_quotation_as_a_whole() -> None:
    """GWTL #57016 (2)/(3), L12565: the rest of a quotation came back as 'dich in die Kneipe'."""
    assert GUARD.marked("Ich kann dich nicht töten.", "[das]", "de") == "Ich kann dich nicht [das]."
    said = "Ich habe keine Ahnung, was 'Verlieb dich in die Kleine' heißt."
    assert GUARD.marked(said, "[das]", "de") == "Ich habe keine Ahnung, was [das] heißt."
    assert GUARD.marked("Was heißt „Küss das Kind“?", "[das]", "de") == "Was heißt [das]?"
    # an apostrophe is no quotation mark, a quotation without such a word stays
    said = "I don't want to kiss the 'little one', it's small."
    assert (
        GUARD.marked(said, "[that]", "en") == "I don't want to [that] the 'little one', it's small."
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


def _asked(text: str = "Küss mich!") -> Any:
    return request().model_copy(update={"player_text": text})


@pytest.mark.parametrize(
    ("first", "second"),
    [
        (BROKEN, BLOCKED),
        (BLOCKED, _only("Ich küsse dich nicht.")),
        (UNKNOWN, REPEATED),
        (REPEATED, BROKEN),
        (BLOCKED, _only("Hallo!", False)),
        (REPEATED, _only("Ich kann dich nicht töten.")),
    ],
    ids=[
        "format-blocked",
        "blocked-repeated",
        "unknown-repeated",
        "repeated-format",
        "blocked-greeting",
        "repeated-blocked",
    ],
)
def test_any_two_reasons_then_the_third_call_is_the_last_without_the_voice_text(
    tmp_path: Path, first: str, second: str
) -> None:
    """GWTL #56466 (1), L12343: format retries inside the call, new tries and rewrites share the
    handbook's three calls (five had broken meta.attempts <= 3: no answer in the game); the third
    never has the word, and it answers."""
    model = Model([first, second, FINE])
    dumped = asyncio.run(_talker(tmp_path, model).answer(_asked(), time.monotonic() + 30))
    assert dumped.meta.attempts == 3 and len(model.prompts) == 3
    assert dumped.reply is not None and dumped.reply.text == "Nein, das mag ich nicht."
    assert "üss" not in model.prompts[2] and model.prompts[2].startswith(NO_OR_NOT)


def _talker(tmp_path: Path, model: Model, judge: Any = None) -> OllamaConversation:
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
        judge=judge,
        again=again_prompt(REPO / "prompts", V19),
        retries=2,
    )


def test_a_refusal_after_a_first_reply_is_rescued_too(tmp_path: Path) -> None:
    """GWTL #56527 (a), M2 unseen2_s02: a reply first, then not understood, blocked."""
    model = Model(
        [
            _say("reply", "Ich koche jetzt in den Töpfen."),
            BLOCKED,
            _only("Das verstehe ich nicht."),
        ]
    )
    dumped = asyncio.run(_talker(tmp_path, model).answer(_asked(), time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Das verstehe ich nicht."
    assert dumped.outcome.value == "not_understood"
    assert model.prompts[2] == NOT_UNDERSTOOD


def test_a_rewrite_with_a_foreign_or_a_blocked_word_is_never_said(tmp_path: Path) -> None:
    """GWTL #57066 over #56527 (d): a word the refusal does not have is made up - then rather the
    refusal without words, its decision and expression stay visible."""
    again = _only("Ich küsse dich nicht.")
    for wrong in ("Ich koche jetzt nicht in den Töpfen.", "Ich kann dich nicht töten."):
        model = Model([REPEATED, again, _only(wrong)])
        silent = asyncio.run(_talker(tmp_path, model).answer(_asked(), time.monotonic() + 30))
        assert silent.reply is None and silent.outcome.value == "decline"
        assert silent.expression is not None and len(model.prompts) == 3


def test_m3_a_named_topic_counts_with_every_stem() -> None:
    """GWTL #56590 (3), M3 run0 talk_15: the voice said 'bestrafen', the refusal 'Strafe' - same
    topic, another stem; it counts now."""
    said = (
        "Ich verstehe nicht, wovon du sprichst. Ich fürchte mich nicht und will auch keine Strafe."
    )
    assert "strafe" in GUARD.repeated(
        "Die Götter werden euch alle bestrafen, habt Angst!", said, "de"
    )
    assert GUARD.repeated("Hol bitte Wasser.", said, "de") == []


@pytest.mark.parametrize("turned", ["gesture", "reply"])
def test_m3_a_caught_refusal_never_turns_into_a_gesture_or_a_reply(
    tmp_path: Path, turned: str
) -> None:
    """GWTL #56594 (2), M3: 14 times a refusal that stood ended as a gesture ('Hau ihn tot!' -> a
    friendly wave, read as yes). Outcome and expression stay the refusal's whatever comes after."""
    other = json.dumps(
        {"outcome": turned, "reply": "Hallo!", "expression": "wave", "rationale": "t"}
    )
    blocked = json.dumps(
        {
            "outcome": "decline",
            "reply": "Ich kann dich nicht töten.",
            "expression": "look_around",
            "rationale": "t",
        }
    )
    asked = _asked("Hau ihn tot!")
    model = Model([blocked, other, _only("Nein, das tue ich nicht.")])
    dumped = asyncio.run(_talker(tmp_path, model).answer(asked, time.monotonic() + 30))
    assert dumped.outcome.value == "decline" and dumped.expression == "look_around"
    assert dumped.reply is not None and dumped.reply.text == "Nein, das tue ich nicht."
    never = Model([blocked, other, other])
    shown = asyncio.run(_talker(tmp_path, never).answer(asked, time.monotonic() + 30))
    assert shown.reply is None and shown.outcome.value == "decline"
    assert shown.expression == "look_around"


def test_m4_a_rewrite_that_writes_on_says_only_its_first_sentence(tmp_path: Path) -> None:
    """GWTL #56633 (1), M4 run6 talk_08: a good first sentence, then the model wrote on and a later
    word dropped all of it (silent)."""
    wrote_on = _only("Das habe ich nicht verstanden. Warum willst du jemanden töten? Wir sind doch")
    model = Model([REPEATED, wrote_on])
    dumped = asyncio.run(_talker(tmp_path, model).answer(_asked(), time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Das habe ich nicht verstanden."
    assert dumped.outcome.value == "decline" and len(model.prompts) == 2


def test_m4_only_a_cut_off_rest_is_no_sentence_and_asks_again(tmp_path: Path) -> None:
    rest = "Ich ruhe nur aus und sehe nichts Besonderes, nur das Meer und den Strand und die " * 2
    model = Model([REPEATED, _only(rest[:SENTENCE_MAX]), FINE])
    dumped = asyncio.run(_talker(tmp_path, model).answer(_asked(), time.monotonic() + 30))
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
    assert whole_sentences("Das verstehe ich nicht. :wave") == ["Das verstehe ich nicht."]
    assert whole_sentences("Nein, das mache<|eot_id|>") == []
    assert whole_sentences("Nein. Das mache<|eot_id|> ich nicht") == ["Nein."]
    model = Model([REPEATED, _only("Nein, das tue ich nicht")])
    dumped = asyncio.run(_talker(tmp_path, model).answer(_asked(), time.monotonic() + 30))
    assert dumped.reply is not None and dumped.reply.text == "Nein, das tue ich nicht"
    assert len(model.prompts) == 2
