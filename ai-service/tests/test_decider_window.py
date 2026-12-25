"""A3278 (GWTL #56488, L12349): the decider's prompt always fits num_ctx minus its answer and a
reserve. Two island requests of L12349 filled the window (5101 + 19 = 5120 tokens) and their
answers broke off three times. What helps least is left out first (far things, outlines, old
memories); never an option's target or partner, the needs or the family. A cut-off answer is
asked again with a shorter prompt, never the same one."""

from __future__ import annotations

import asyncio
import json
import time
from dataclasses import replace
from pathlib import Path
from typing import Any

import httpx
import pytest

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import load_settings
from glassworld_ai.decider.backends import ModelSettings, OllamaDecider
from glassworld_ai.decider.context import build_values
from glassworld_ai.decider.window import (
    TokenRatio,
    Window,
    _droppable,  # pyright: ignore[reportPrivateUsage]
    _shorter,  # pyright: ignore[reportPrivateUsage]
    aimed_at,
    fit,
)
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
V29 = load_prompt(REPO / "prompts", "decider/decide", 29)
CROWDED = json.loads(
    (REPO / "ai-service/testsets/decider/a3278-crowded.v1.json").read_text(encoding="utf-8")
)
# prompt tokens Ollama counted for these requests in L12349 (decide v29)
TOLD = {"island-tick2164": 5101, "island-tick6960": 5094}
SMALL = json.loads(
    (REPO / "contracts/examples/valid/decision-request.hungry-berries.json").read_text("utf-8")
)
WINDOW = Window.from_settings(load_settings())


def _crowded(case_id: str) -> DecisionRequest:
    case = next(c for c in CROWDED["cases"] if c["id"] == case_id)
    return DecisionRequest.model_validate(case["request"])


def _render(request: DecisionRequest) -> Any:
    return V29.render(build_values(request, V29, VOCAB, 6000, TEXTS))


def _chars(rendered: Any) -> int:
    return len(rendered.system) + len(rendered.user)


def _real_ratio(case_id: str) -> TokenRatio:
    """The ratio the service learns from such an answer: its real tokens per character."""
    ratio = TokenRatio(0.01)
    ratio.note(TOLD[case_id], _chars(_render(_crowded(case_id))))
    return ratio


def _in_sight(request: DecisionRequest) -> set[str]:
    seen = request.perception
    ids = {str(o.id) for o in seen.objects} | {str(i.id) for i in seen.inhabitants}
    ids |= {str(a.id) for a in seen.animals or [] if a.id is not None}
    return ids | {str(r.id) for r in seen.remembered_inhabitants or []}


def test_the_window_leaves_room_for_the_answer_and_a_reserve() -> None:
    settings = load_settings()
    assert settings.num_ctx == 5120  # A1824: the window stays, it costs frames and VRAM
    assert WINDOW.prompt_tokens == 5120 - 200 - 64
    assert WINDOW.output_tokens > 119  # the largest decider answer of L12349


@pytest.mark.parametrize("case_id", sorted(TOLD))
def test_a_crowded_island_request_fits_and_keeps_every_target_and_partner(case_id: str) -> None:
    request = _crowded(case_id)
    ratio = _real_ratio(case_id)
    assert ratio.estimate(_chars(_render(request))) > WINDOW.prompt_tokens  # it did not fit
    fitted = fit(request, _render, WINDOW, ratio)
    assert fitted.estimate <= WINDOW.prompt_tokens
    assert aimed_at(request) <= _in_sight(fitted.request)
    assert fitted.request.options == request.options
    assert fitted.request.inhabitant == request.inhabitant  # needs, family, life
    # GWTL #56584 (D4802): far_things is no step any more - it only left out what v29 never showed
    assert "far_things" not in WINDOW.trim and sum(fitted.dropped.values()) > 0
    assert fitted.fits_note.startswith(f"window_estimate:{fitted.estimate}; window_dropped:")


def test_far_things_go_first_nearer_ones_stay_longer() -> None:
    request = _crowded("island-tick6960")
    steps = ["far_things", *WINDOW.trim]  # the step stays in the code, for prompts that show more
    window = replace(WINDOW, trim=tuple(steps))
    fitted = fit(request, _render, window, _real_ratio("island-tick6960"))
    aimed = aimed_at(request)
    kept_ids = {str(o.id) for o in fitted.request.perception.objects}
    loose = [o for o in request.perception.objects if str(o.id) not in aimed]
    kept = [o.distance_m for o in loose if str(o.id) in kept_ids]
    gone = [o.distance_m for o in loose if str(o.id) not in kept_ids]
    assert gone and (not kept or max(kept) <= min(gone))
    used = [k for k in steps if fitted.dropped[k]]
    # a later step only once every earlier one has nothing left to drop
    for earlier in steps[: steps.index(used[-1])]:
        assert fitted.dropped[earlier] > 0 or not _droppable(request, earlier, aimed)


def test_a_shorter_description_keeps_the_true_and_most_certain_properties() -> None:
    request = _crowded("island-tick2164")
    obj = max(request.perception.objects, key=lambda o: len(o.known_properties))
    shorter, gone = _shorter(request)
    assert gone > 0
    after = next(o for o in shorter.perception.objects if o.id == obj.id)
    assert len(after.known_properties) == len(obj.known_properties) - 1
    left_out = [p for p in obj.known_properties if p not in after.known_properties]
    assert all(
        (not p.value, -p.confidence) >= (not q.value, -q.confidence)
        for p in left_out
        for q in after.known_properties
    )


def test_the_order_is_data() -> None:
    request = _crowded("island-tick2164")
    only_outlines = Window(5120, 200, 64, 0.0, ("outlines", "old_places"))
    fitted = fit(request, _render, only_outlines, _real_ratio("island-tick2164"))
    assert fitted.dropped.get("far_things", 0) == 0 and fitted.dropped["outlines"] > 0


def test_a_prompt_that_fits_loses_nothing() -> None:
    request = DecisionRequest.model_validate(SMALL)
    fitted = fit(request, _render, WINDOW, TokenRatio(0.4))
    assert fitted.fits_note == f"window_estimate:{fitted.estimate}" and fitted.request == request


def test_the_ratio_keeps_the_largest_it_was_told() -> None:
    ratio = TokenRatio(0.25)
    ratio.note(300, 1000)
    ratio.note(200, 1000)
    ratio.note(None, 1000)
    assert ratio.value == 0.3


def test_the_ratio_learns_only_from_long_prompts_and_never_above_the_cap() -> None:
    """GWTL #56501: one short prompt full of odd characters must not shorten every later one."""
    ratio = TokenRatio(0.40, learn_from=2000, most=0.44)
    ratio.note(900, 1000)  # short prompt: not learned
    assert ratio.value == 0.40
    ratio.note(4000, 8000)  # 0.5 - only up to the cap
    assert ratio.value == 0.44
    settings = load_settings()
    assert (
        settings.decider_window_tokens_per_char_max
        <= settings.decider_window_tokens_per_char * 1.1 + 1e-9
    )


def test_a_cut_off_answer_is_asked_again_shorter_never_the_same(tmp_path: Path) -> None:
    request = _crowded("island-tick2164")
    prompts: list[int] = []
    good = json.dumps(
        {
            "rationale": "t",
            "option_id": str(request.options[0].option_id),
            "expression": "ponder",
            "thought": None,
        }
    )

    def fake(http: httpx.Request) -> httpx.Response:
        body = json.loads(http.content)
        prompts.append(sum(len(m["content"]) for m in body["messages"]))
        if len(prompts) == 1:  # as in L12349: 5101 + 19 = 5120, done_reason "length"
            return httpx.Response(
                200,
                json={
                    "message": {"role": "assistant", "content": '{"rationale": "Ich sehe'},
                    "prompt_eval_count": 5101,
                    "eval_count": 19,
                    "done_reason": "length",
                },
            )
        return httpx.Response(
            200,
            json={
                "message": {"role": "assistant", "content": good},
                "prompt_eval_count": 4500,
                "eval_count": 60,
                "done_reason": "stop",
            },
        )

    log = CallLog(tmp_path / "decider.jsonl")
    decider = OllamaDecider(
        client=OllamaClient(
            "http://ollama.test",
            "qwen3.5:9b",
            httpx.AsyncClient(transport=httpx.MockTransport(fake)),
            keep_alive="5m",
        ),
        queue=ModelQueue(8),
        template=V29,
        vocab=VOCAB,
        # a start ratio far too low: the first prompt is sent whole, as in L12349
        settings=ModelSettings(0.7, 5120, 6000, 2, Window(5120, 200, 64, 0.01)),
        log=log,
        texts=TEXTS,
    )
    response = asyncio.run(decider.decide(request, time.monotonic() + 60))
    assert response.meta.attempts == 2 and len(prompts) == 2
    assert prompts[1] < prompts[0]
    rows = log.read()
    assert [r["outcome"] for r in rows] == ["truncated", "ok"]
    assert "window_estimate:" in str(rows[0]["detail"])  # the first: sent whole, as estimated
    assert "window_dropped:far_things=" in str(rows[1]["detail"])
