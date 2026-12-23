"""A3235 (GWTL #56214/#56217, D4789/D4790): decide v31 and v32 - inactive until measured.

L12270: with real kinds the fixed phrase was gone, but in the family cases 30 of 39 thoughts were
about the nearby red berry and 2 about the child or partner. Two causes in v29: all four tone
examples were wonders about a thing, and a rule forbade thinking about what the other person is
to one. v31 spreads the tone examples over a feeling, a wish and a wonder; v32 has no examples of
content at all. Both keep the rule against reasons and purposes only, end with 'only about what
you see, know, remember or feel', count colours as general words and write display names in lower
case inside a sentence. Everything else is v29."""

from __future__ import annotations

import asyncio
import copy
import json
from pathlib import Path
from typing import Any

import httpx
import pytest

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import Settings
from glassworld_ai.decider.backends import ModelSettings, OllamaDecider
from glassworld_ai.decider.context import build_values
from glassworld_ai.grounding import general_words
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import in_sentence
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
FAMILY = json.loads(
    (REPO / "ai-service/testsets/decider/a3204.v2.json").read_text(encoding="utf-8")
)
V29 = load_prompt(PROMPTS, "decider/decide", 29)
V31 = load_prompt(PROMPTS, "decider/decide", 31)
V32 = load_prompt(PROMPTS, "decider/decide", 32)

BOND_RULE = "never about\n    trust, bonds, connecting or what the other person is to you."
OLD_END = "about what is really there."
NEW_END = "only about what you see, know, remember or feel."


def _case(case_id: str) -> DecisionRequest:
    case = next(c for c in FAMILY["cases"] if c["id"] == case_id)
    return DecisionRequest.model_validate(copy.deepcopy(case["request"]))


def _rendered(version: int, case_id: str) -> str:
    template = load_prompt(PROMPTS, "decider/decide", version)
    values = build_values(_case(case_id), template, VOCAB, 6000, TEXTS)
    rendered = template.render(values)
    return rendered.system + "\n" + rendered.user


def _tone(system: str) -> str:
    """The part of the system text from the rule against reasons to the end of the thought rules."""
    start = system.index("  - No reasons and no purposes")
    return system[start : system.index('"""', start) if '"""' in system[start:] else None]


@pytest.mark.parametrize("template", [V31, V32], ids=["v31", "v32"])
def test_only_the_thought_rules_change_against_v29(template: Any) -> None:
    assert BOND_RULE in V29.system and BOND_RULE not in template.system
    assert OLD_END in V29.system and OLD_END not in template.system
    assert NEW_END in template.system
    # the text before the rule against reasons is v29's, word for word
    head = V29.system.index("  - No reasons and no purposes")
    assert template.system[:head] == V29.system[:head]
    assert template.user == V29.user
    settings = copy.deepcopy(template.settings)
    assert settings.pop("thing_case") == "in_sentence"
    grounding = settings["grounding"]
    assert set(grounding.pop("colour_words")) == {"de", "en"}
    check = settings["thought_check"]
    old = V29.settings["thought_check"]["blocked_words"]
    for locale in ("de", "en"):
        added = [w for w in check["blocked_words"][locale] if w not in old[locale]]
        if template is V31:  # the made-up words of the new tone examples are blocked as well
            assert {"fimmeln", "fimmelig"} <= set(added)
            check["blocked_words"][locale] = old[locale]
        else:
            assert added == []
    assert settings == V29.settings


def test_v31_spreads_the_tone_over_a_feeling_a_wish_and_a_wonder() -> None:
    tone = _tone(V31.system)
    assert "a feeling" in tone and "a wish" in tone and "a wonder" in tone
    assert "komischer Knubbel" not in tone and "Na so was" not in tone
    assert '"um Vertrauen aufzubauen"' in tone


def test_v32_has_no_examples_of_content() -> None:
    tone = _tone(V32.system)
    assert "Knubbel" not in tone and "fimmel" not in tone and "Vertrauen" not in tone
    quoted = {" ".join(part.split()) for n, part in enumerate(tone.split('"')) if n % 2 == 1}
    # only the form words of the rules (as in v29: 'to ...', ids) and 'the object' - no content
    assert quoted == {"to ...", "so that ...", "because ...", "inh-0002", "obj-0042", "the object"}


@pytest.mark.parametrize(
    ("name", "locale", "expected"),
    [
        ("Red berry", "en", "red berry"),
        ("Grey nodule stone", "en", "grey nodule stone"),
        ("Rote Beere", "de", "rote Beere"),
        ("Grauer Knollenstein", "de", "grauer Knollenstein"),
        ("Duftkraut", "de", "Duftkraut"),
    ],
)
def test_a_display_name_inside_a_sentence(name: str, locale: str, expected: str) -> None:
    assert in_sentence(name, locale) == expected


def test_v31_writes_the_names_as_inside_a_sentence() -> None:
    assert "Rote Beere" in _rendered(29, "n01-calm-parent")
    assert "rote Beere" in _rendered(31, "n01-calm-parent")
    assert "Rote Beere" not in _rendered(31, "n01-calm-parent")
    assert "red berry" in _rendered(32, "n02-calm-parent-en")
    assert "Red berry" not in _rendered(32, "n02-calm-parent-en")


def test_colours_are_general_words_only_from_v31_on() -> None:
    for locale, colour in (("de", "Rote"), ("en", "blue")):
        assert colour not in general_words(V29.settings, locale, TEXTS)
        assert colour in general_words(V31.settings, locale, TEXTS)
        assert colour in general_words(V32.settings, locale, TEXTS)


def _decider(settings: Settings, tmp_path: Path, version: int, thought: str) -> OllamaDecider:
    def answer(request: httpx.Request) -> httpx.Response:
        del request
        content = {
            "rationale": "Calm.",
            "option_id": "o1",
            "expression": "ponder",
            "thought": thought,
            "name_text": None,
        }
        return httpx.Response(
            200, json={"message": {"role": "assistant", "content": json.dumps(content)}}
        )

    return OllamaDecider(
        client=OllamaClient(
            "http://ollama.test",
            "qwen3.5:9b",
            httpx.AsyncClient(transport=httpx.MockTransport(answer)),
            keep_alive="5m",
        ),
        queue=ModelQueue(8),
        template=load_prompt(settings.prompts_dir, "decider/decide", version),
        vocab=Vocabulary.load(settings.content_dir / "vocabulary"),
        settings=ModelSettings(temperature=0.7, num_ctx=8192, char_budget=6000, max_retries=0),
        log=CallLog(tmp_path / f"v{version}.jsonl"),
        texts=TextCatalog.load(settings.content_dir / "i18n"),
    )


@pytest.mark.parametrize(
    ("case_id", "thought"),
    [
        (
            "n01-calm-parent",
            "Die roten Beeren dort sind ganz schön rot.",
        ),  # name part, plural, colour
        ("n01-calm-parent", "Mein Kind schläft so ruhig."),  # its child - allowed by the rule now
        ("n02-calm-parent-en", "Those red berries look so red."),
    ],
)
@pytest.mark.parametrize("version", [31, 32])
def test_a_thought_about_what_it_sees_or_its_child_is_kept(
    settings: Settings, tmp_path: Path, version: int, case_id: str, thought: str
) -> None:
    decider = _decider(settings, tmp_path, version, thought)
    answer = asyncio.run(decider.decide(_case(case_id), 1e12))
    assert answer.thought is not None, (tmp_path / f"v{version}.jsonl").read_text("utf-8")
    assert answer.thought.text == thought
