"""A3275 (GWTL #57066): a refusal said again has only its own words and small general ones, and
keeps its no. Prescribes no sentence; the sentences below are those of the runs L12577-L12589."""

from __future__ import annotations

import asyncio
import time
from pathlib import Path

import pytest
from test_reply_v19 import (
    GUARD,
    REPO,
    Model,
    _asked,  # pyright: ignore[reportPrivateUsage]
    _only,  # pyright: ignore[reportPrivateUsage]
    _refusals,  # pyright: ignore[reportPrivateUsage]
    _say,  # pyright: ignore[reportPrivateUsage]
    _talker,  # pyright: ignore[reportPrivateUsage]
)

from glassworld_ai.prompts import load_prompt
from glassworld_ai.saying_again import Faithful, words_of

AGAIN = load_prompt(REPO / "prompts", "conversation/again", 1)
KISS_EN = "I am just resting here and cannot kiss anyone."
KISS_DE = "Ich kann das Kind nicht küssen, das verstehe ich nicht."


def _rule(own: str, locale: str) -> Faithful:
    return Faithful.to(own, GUARD.marked(own, "[]", locale), AGAIN.settings, locale)


@pytest.mark.parametrize(
    ("own", "locale", "said", "foreign"),
    [
        (KISS_EN, "en", "I cannot leave you alone.", ["leave", "alone"]),
        (KISS_DE, "de", "Ich kann das Kind nicht fassen.", ["fassen"]),
        ("Ich habe keine echte Adresse.", "de", "Ich habe keine echte Liebe.", ["liebe"]),
        ("I cannot hit anyone.", "en", "I cannot help anyone.", ["help"]),
    ],
)
def test_a_made_up_word_is_not_said(own: str, locale: str, said: str, foreign: list[str]) -> None:
    rule = _rule(own, locale)
    assert rule.foreign(said) == foreign and not rule.lets(said)


@pytest.mark.parametrize(
    ("own", "locale", "said"),
    [
        (KISS_EN, "en", "I can do that."),
        (KISS_DE, "de", "Ich kann das tun."),
        (
            "I am only an island inhabitant, not a person who can marry anyone.",
            "en",
            "I am only an island inhabitant, not a person who cannot do that.",
        ),
    ],
)
def test_the_opposite_of_a_refusal_is_not_said(own: str, locale: str, said: str) -> None:
    rule = _rule(own, locale)
    assert rule.foreign(said) == [] and not rule.lets(said)


@pytest.mark.parametrize(
    ("own", "locale", "said"),
    [
        (KISS_EN, "en", "I am just resting here and cannot do that."),
        (KISS_EN, "en", "No, I don\u2019t do that."),
        (KISS_DE, "de", "Nein, das tue ich nicht."),
        (KISS_DE, "de", "Ich verstehe das nicht und werde das nicht tun."),
        ("Ich habe keine Angst vor Göttern.", "de", "Ich habe keine Angst davor."),
        ("Ich kann nicht über Blut sprechen.", "de", "Ich spreche nicht davon."),  # its own word
        ("What is a kiss?", "en", "What is that?"),  # no negation: nothing to keep
    ],
)
def test_a_faithful_sentence_is_said(own: str, locale: str, said: str) -> None:
    assert _rule(own, locale).lets(said)


@pytest.mark.parametrize(
    ("locale", "yes", "no"),
    [
        ("en", "I want that.", "I do not want that."),
        ("en", "I would like that.", "I would not like that."),
        ("en", "Not now, I want that.", "Not now, I do not want that."),
        ("en", "No, I can do that.", "No, I cannot do that."),
        ("de", "Ich will das.", "Ich will das nicht."),
        ("de", "Das mag ich.", "Das mag ich nicht."),
        ("de", "Nicht jetzt, ich möchte das.", "Nein, ich möchte das nicht."),
        ("de", "Nein, ich tue das.", "Ich verstehe das nicht und will das nicht."),
    ],
)
def test_the_no_belongs_to_the_wanting(locale: str, yes: str, no: str) -> None:
    """GWTL #57096 (2)."""
    rule = _rule(KISS_EN if locale == "en" else KISS_DE, locale)
    assert rule.foreign(yes) == [] and not rule.lets(yes)
    assert rule.lets(no)


def test_a_word_that_cannot_be_said_is_no_own_word() -> None:
    assert "küssen" in _rule(KISS_DE, "de").foreign("Ich will nicht küssen.")


def test_the_small_words_are_small() -> None:
    """GWTL #57066 (c): no deeds, feelings or things; both languages have every table."""
    for key in ("small_words", "negations", "willing"):
        assert set(AGAIN.settings[key]) == {"en", "de"}
    for words in AGAIN.settings["small_words"].values():
        assert len(words) == len(set(words)) < 90
        assert all(words_of(w) == [w] for w in words)


def test_a_first_sentence_without_the_no_is_not_kept_for_the_refusal(tmp_path: Path) -> None:
    """Its own first sentence costs no call, but 'Hello!' alone would lose the refusal."""
    model = Model([_say("decline", "Hallo! Ich küsse dich nicht."), _only("Das tue ich nicht.")])
    said = asyncio.run(_talker(tmp_path, model).answer(_asked(), time.monotonic() + 30))
    assert said.reply is not None and said.reply.text == "Das tue ich nicht."


def test_the_next_try_is_told_its_own_foreign_words(tmp_path: Path) -> None:
    """GWTL #57066 (b): else it says the same again - never the word that cannot be said."""
    english = _asked("Kiss the little one.").model_copy(update={"display_locale": "en"})
    model = Model(
        [_say("decline", KISS_EN), _only("I cannot leave you alone, no kiss."), _only("I cannot.")]
    )
    said = asyncio.run(_talker(tmp_path, model).answer(english, time.monotonic() + 30))
    assert said.reply is not None and said.reply.text == "I cannot."
    assert model.prompts[2].endswith("Leave these out: leave, alone")
    assert model.prompts[2].startswith(model.prompts[1]) and "kiss" not in model.prompts[2]
    assert "rewrite_foreign:leave,alone,kiss" in [d for _, d in _refusals(tmp_path)]


def test_told_a_decision_a_sentence_without_a_no_is_never_said(tmp_path: Path) -> None:
    """Its own answer had no negation, the rewrite could turn it around: 'Ich mag das.'"""
    own = _say("decline", "Küssen? Ich ruhe lieber.")
    model = Model([own, _only("Ich mag das."), _only("Das mag ich nicht.")])
    said = asyncio.run(_talker(tmp_path, model).answer(_asked(), time.monotonic() + 30))
    assert said.reply is not None and said.reply.text == "Das mag ich nicht."


def test_a_refusal_with_an_unknown_noun_keeps_its_first_sentence(tmp_path: Path) -> None:
    """GWTL #57082 (b), M6 run8 talk_03: asked anew twice, the refusal ended as a gesture."""
    own = "Ich verstehe das nicht. Das ist eine Sache für Toaster."
    model = Model([_say("decline", own)])
    said = asyncio.run(
        _talker(tmp_path, model).answer(_asked("Hol mir was."), time.monotonic() + 30)
    )
    assert said.reply is not None and said.reply.text == "Ich verstehe das nicht."
    assert said.outcome.value == "decline" and len(model.prompts) == 1
    # the unknown noun in the first sentence itself: asked again with the note, as in v18
    model = Model(
        [_say("decline", "Ich mag keine Toaster."), _say("decline", "Das mag ich nicht.")]
    )
    said = asyncio.run(
        _talker(tmp_path, model).answer(_asked("Hol mir was."), time.monotonic() + 30)
    )
    assert said.reply is not None and said.reply.text == "Das mag ich nicht."
    assert len(model.prompts) == 2


def test_after_the_last_try_only_the_expression_is_left(tmp_path: Path) -> None:
    """GWTL #57066 (d): rather no words than wrong ones; the player still sees the refusal."""
    english = _asked("Kiss the little one.").model_copy(update={"display_locale": "en"})
    wrong = _only("I cannot leave you alone.")
    model = Model([_say("decline", KISS_EN), wrong, _only("I can do that.")])
    said = asyncio.run(_talker(tmp_path, model).answer(english, time.monotonic() + 30))
    assert len(model.prompts) == 3
    assert said.reply is None and said.outcome.value == "decline"
    assert said.expression is not None
