"""A3235 (GWTL #56146): a test set starts every case and run with nothing shown before. Its cases
are different situations of one inhabitant id at the same tick, and the repeat rule (W1696)
dropped 27 of 30 left-out thoughts of L11769 across cases. In the game the rule stays as it is."""

from __future__ import annotations

import asyncio
import json
from pathlib import Path

import httpx

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import Settings
from glassworld_ai.decider.backends import ModelSettings, OllamaDecider
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.testsets import load_testset, run_cases
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
SET = REPO / "ai-service" / "testsets" / "decider" / "a3204.v2.json"


def _decider(settings: Settings, tmp_path: Path) -> OllamaDecider:
    def answer(request: httpx.Request) -> httpx.Response:
        del request  # every case offers o1
        content = {
            "rationale": "Calm.",
            "option_id": "o1",
            "expression": "ponder",
            "thought": "Was ist das?",
            "name_text": None,  # the cases may offer naming the child (v27)
        }
        return httpx.Response(
            200, json={"message": {"role": "assistant", "content": json.dumps(content)}}
        )

    client = OllamaClient(
        "http://ollama.test",
        "qwen3.5:9b",
        httpx.AsyncClient(transport=httpx.MockTransport(answer)),
        keep_alive="5m",
    )
    return OllamaDecider(
        client=client,
        queue=ModelQueue(8),
        template=load_prompt(settings.prompts_dir, "decider/decide", 29),
        vocab=Vocabulary.load(settings.content_dir / "vocabulary"),
        settings=ModelSettings(temperature=0.7, num_ctx=8192, char_budget=6000, max_retries=0),
        log=CallLog(tmp_path / "decider.jsonl"),
        texts=TextCatalog.load(settings.content_dir / "i18n"),
    )


def test_the_same_thought_in_every_case_and_run_is_kept(settings: Settings, tmp_path: Path) -> None:
    testset = load_testset(SET)
    german = [c for c in testset.cases if c.request["display_locale"] == "de"][:3]
    testset = testset.model_copy(update={"cases": german})
    decider = _decider(settings, tmp_path)
    results = asyncio.run(run_cases(decider, testset, runs=2))
    assert len(results) == 6
    assert [r.thought for r in results] == ["Was ist das?"] * 6


def test_the_game_still_drops_a_repeat(settings: Settings, tmp_path: Path) -> None:
    testset = load_testset(SET)
    decider = _decider(settings, tmp_path)
    request = DecisionRequest.model_validate(testset.cases[0].request)
    first = asyncio.run(decider.decide(request, 1e12))
    again = asyncio.run(decider.decide(request, 1e12))
    assert first.thought is not None
    assert again.thought is None
