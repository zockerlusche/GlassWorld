"""A3139 (A3136 finding, GWTL #52383/#52448): review/night v12 judges the dream and the morning
thoughts like the thoughts - every noun, with the reading rules of A3140 - after the false hits
are put right for every check (a name from the memory text, a known property's category word);
a dream the checks leave out gets one second try with the reason."""

from __future__ import annotations

import asyncio
import json
from pathlib import Path
from typing import Any

import httpx
import pytest

from glassworld_ai.calllog import CallLog
from glassworld_ai.grounding import (
    general_words,
    memory_words,
    request_words,
    stem,
    thing_aliases,
    unknown_nouns,
    variant_roots,
    word_rules,
)
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.review import OllamaReviews, Shown, dream_left_out
from glassworld_ai.safety import TextGuard
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
GUARD = TextGuard.from_file(REPO / "content" / "safety" / "rules.json")
MOODS = Vocabulary.load(REPO / "content" / "vocabulary").ids("mood")
JOB = GenerationJob.model_validate(
    json.loads(
        (REPO / "contracts/examples/valid/generation-job.review-flint.json").read_text("utf-8")
    )
)
V11 = load_prompt(PROMPTS, "review/night", 11)
V12 = load_prompt(PROMPTS, "review/night", 12)
DECIDE25 = load_prompt(PROMPTS, "decider/decide", 25).settings
DECIDE26 = load_prompt(PROMPTS, "decider/decide", 26).settings
TALK7 = load_prompt(PROMPTS, "dialogue/talk", 7).settings
TALK8 = load_prompt(PROMPTS, "dialogue/talk", 8).settings


def _problem(text: str, version: Any) -> str | None:
    return Shown(JOB, GUARD, TEXTS, version.settings).problem(text)


def test_v12_leaves_out_a_dream_of_a_thing_never_met_that_v11_let_pass() -> None:
    dream = "Ich träume von einem Regal."
    assert _problem(dream, V11) is None  # v11 judged only names of things of this world
    assert _problem(dream, V12) == "unknown: Regal"


@pytest.mark.parametrize(
    "dream",
    [
        "Ich sehe ein Licht in der Ferne.",  # what every inhabitant perceives (GWTL #52448 B)
        "Ich höre Schritte und meinen Atem.",
        "Ich zeige Jemandem die Haselnuss.",  # 'jemand', the prescribed word for a nameless one
        "Ich sehe den Mond und die Sterne.",  # GWTL #52598: seen every night
        "Mein Magen knurrt und meine Hände sind kalt.",  # the own body
        "I see the moon and the stars.",
    ],
)
def test_v12_lets_pass_what_every_inhabitant_perceives_and_jemand(dream: str) -> None:
    assert _problem(dream, V12) is None


def test_a_name_from_the_memory_text_counts_from_v12_on() -> None:
    memory = "Woke on the beach. Today I learned many things from Oda."
    assert stem("Oda") in memory_words(V12.settings, memory)
    assert memory_words(V11.settings, memory) == set()  # released versions read as measured
    assert memory_words(DECIDE26, memory) == set()  # the decider reads its memory summary anyway


def test_a_known_propertys_category_word_counts_where_switched_on() -> None:
    request = {"knowledge": [{"subject": {"kind": "type", "id": "x"}, "property": "container"}]}
    for settings, counts in ((DECIDE25, False), (TALK7, False), (DECIDE26, True), (TALK8, True)):
        words = request_words(request, TEXTS, "de", [], thing_aliases(settings, TEXTS, "de"))
        assert (stem("Gefäß") in words) is counts, settings
    words = request_words(request, TEXTS, "en", [], thing_aliases(V12.settings, TEXTS, "en"))
    assert stem("vessel") in words
    # Only a property the request mentions: no category word for one it does not know.
    alone = request_words({}, TEXTS, "de", [], thing_aliases(DECIDE26, TEXTS, "de"))
    assert stem("Gefäß") not in alone


def test_ozean_is_another_word_for_sea_water() -> None:
    # GWTL #52598: like 'Welle' - the sea is seen, 'Ozean' names it.
    request = {"sees": [{"id": "sea_water"}]}
    for locale, word in (("de", "Ozean"), ("en", "ocean")):
        aliases = thing_aliases(V12.settings, TEXTS, locale)
        words = request_words(request, TEXTS, locale, [], aliases)
        assert stem(word) in words


# L10995 (A3139): false hits found in the 30-day run - a changed thing, the ground, a compound's
# first part. Switched on in review v12, decide v26 and talk v8; earlier versions read as measured.
NEW = (V12.settings, DECIDE26, TALK8)
OLD = (V11.settings, DECIDE25, TALK7)


def test_a_changed_thing_is_named_by_the_kind_it_came_from() -> None:
    request = {"events": [{"about": {"id": "flax_v85eec4a9eac3"}}]}  # dried flax (ProcessSystem)
    for settings in NEW + OLD:
        words = request_words(request, TEXTS, "de", [], None, variant_roots(settings))
        assert (stem("Flachs") in words) is (settings in NEW), settings
    # Only the variant suffix of the core (_v + 12 hex digits) - no other id is cut.
    other = request_words({"id": "flax_vx"}, TEXTS, "de", [], None, True)
    assert stem("Flachs") not in other


def test_the_soils_names_are_general_words_where_switched_on() -> None:
    for settings in NEW + OLD:
        words = set(general_words(settings, "de", TEXTS))
        assert ({"Sand", "Ton", "Fels"} <= words) is (settings in NEW), settings


def test_the_first_part_of_a_known_compound_counts_where_switched_on() -> None:
    known = {stem("Beerenstrauch"), stem("Nadelbaum"), stem("Flachs")}
    for settings in NEW + OLD:
        rules = word_rules(settings, TEXTS, "de")
        found = unknown_nouns("Ich esse Beeren und Nadeln.", known, heads=True, rules=rules)
        assert found == ([] if settings in NEW else ["Beeren", "Nadeln"]), settings
    # The rest must be a word of its own (compound_rest letters): 'moosig' does not make 'Moos'.
    rules = word_rules(V12.settings, TEXTS, "de")
    assert unknown_nouns("Ich sehe das Moos.", {"moosig"}, heads=True, rules=rules) == ["Moos"]


def test_the_reason_a_dream_was_left_out_is_read_from_the_notes() -> None:
    notes = [
        "idea left out (no root of its own knowledge): x",
        "dream left out (unknown: Regal): y",
    ]
    assert dream_left_out(notes) == "unknown: Regal"
    assert dream_left_out(["intention thought left out (unknown: Bett): z"]) is None


def _answer(dream: str) -> str:
    return json.dumps(
        {
            "summary": "Woke on the beach, met Mira. Hazelnuts are good to eat.",
            "dream": {"text": dream, "tone": "joyful", "about": None},
            "ideas": [],
            "intentions": [],
            "morning_mood": None,
        },
        ensure_ascii=False,
    )


def _reviews(tmp_path: Path, version: Any, answers: list[str], asked: list[str]) -> OllamaReviews:
    def handler(request: httpx.Request) -> httpx.Response:
        body = json.loads(request.content)
        asked.append(body["messages"][-1]["content"])
        content = answers[min(len(asked), len(answers)) - 1]
        return httpx.Response(200, json={"message": {"role": "assistant", "content": content}})

    return OllamaReviews(
        client=OllamaClient(
            "http://ollama.test",
            "qwen3.5:9b",
            httpx.AsyncClient(transport=httpx.MockTransport(handler)),
            keep_alive="5m",
        ),
        queue=ModelQueue(8),
        template=version,
        settings=ModelCallSettings(
            temperature=0.7, num_ctx=8192, max_retries=0, call_timeout_s=30.0
        ),
        log=CallLog(tmp_path / "review.jsonl"),
        guard=GUARD,
        moods=MOODS,
        texts=TEXTS,
    )


def _dream(outcome: Any) -> str | None:
    dream = outcome.result["review"]["dream"]
    return None if dream is None else dream["text"]["text"]


def test_a_dream_left_out_gets_one_second_try_with_the_reason(tmp_path: Path) -> None:
    asked: list[str] = []
    reviews = _reviews(
        tmp_path,
        V12,
        [_answer("Ich träume von einem Regal."), _answer("Ich träume von der Haselnuss.")],
        asked,
    )

    outcome = asyncio.run(reviews(JOB))

    assert _dream(outcome) == "Ich träume von der Haselnuss."
    assert len(asked) == 2 and "unknown: Regal" in asked[1] and "unknown: Regal" not in asked[0]
    assert outcome.attempts == 2
    review: Any = outcome.result["review"]
    assert str(review["summary"]).startswith("Woke on the beach")  # the rest of the first answer


def test_a_second_dream_that_fails_too_leaves_the_night_without_one(tmp_path: Path) -> None:
    asked: list[str] = []
    reviews = _reviews(
        tmp_path,
        V12,
        [_answer("Ich träume von einem Regal."), _answer("Ich träume von einem Boot.")],
        asked,
    )

    assert _dream(asyncio.run(reviews(JOB))) is None  # nothing in its place
    assert len(asked) == 2  # one second try, not more


def test_before_v12_there_is_no_second_try(tmp_path: Path) -> None:
    asked: list[str] = []
    reviews = _reviews(tmp_path, V11, [_answer("Ich träume von Gold, das Feuer fängt.")], asked)

    outcome = asyncio.run(reviews(JOB))

    assert len(asked) == 1
    assert outcome.attempts == 1
