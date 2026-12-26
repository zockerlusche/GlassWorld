"""POST /decide end to end (in-process), with mock, fake Ollama and replay backends."""

from __future__ import annotations

import asyncio
import json
from collections.abc import Callable
from pathlib import Path
from typing import Any

import httpx
import pytest
from fastapi import FastAPI

from conftest import TOKEN, get, make_app, post
from glassworld_ai.calllog import CallLog
from glassworld_ai.config import Settings
from glassworld_ai.decider.backends import (
    DecisionError,
    MockDecider,
    ModelSettings,
    OllamaDecider,
    ReplayDecider,
)
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.texts import TextCatalog
from glassworld_ai.validation import ContractValidator
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest, DecisionResponse

REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "contracts" / "examples"
REQUEST = json.loads(
    (EXAMPLES / "valid" / "decision-request.hungry-berries.json").read_text("utf-8")
)

Handler = Callable[[httpx.Request], Any]


def _good(option: str = "o1", thought: str | None = "Was sind das fuer Beeren?") -> str:
    return json.dumps(
        {
            "rationale": "Unknown berries, check first.",
            "option_id": option,
            "expression": "ponder",
            "thought": thought,
        }
    )


def _ollama_answer(content: str) -> httpx.Response:
    return httpx.Response(200, json={"message": {"role": "assistant", "content": content}})


def _ollama_app(
    settings: Settings,
    handler: Handler,
    *,
    retries: int = 2,
    queue_size: int = 8,
    version: int = 1,
    texts: TextCatalog | None = None,
) -> tuple[FastAPI, CallLog]:
    log = CallLog(settings.log_dir / "decider.jsonl")
    client = OllamaClient(
        "http://ollama.test",
        "qwen3.5:9b",
        httpx.AsyncClient(transport=httpx.MockTransport(handler)),
        keep_alive="5m",
    )
    decider = OllamaDecider(
        client=client,
        queue=ModelQueue(queue_size),
        template=load_prompt(settings.prompts_dir, "decider/decide", version),
        vocab=Vocabulary.load(settings.content_dir / "vocabulary"),
        settings=ModelSettings(
            temperature=0.7, num_ctx=8192, char_budget=6000, max_retries=retries
        ),
        log=log,
        texts=texts,
    )
    return make_app(settings, decider=decider), log


def _assert_contract(body: object, schema: str, settings: Settings) -> None:
    assert ContractValidator(settings.schemas_dir).errors(schema, body) == []


# --- mock backend -------------------------------------------------------------------------


def test_mock_decider_returns_a_valid_response(settings: Settings) -> None:
    response = post(make_app(settings), "/decide", REQUEST)
    assert response.status_code == 200
    body = response.json()
    _assert_contract(body, "decision-response", settings)
    assert body["request_id"] == REQUEST["request_id"]
    assert body["tick"] == REQUEST["tick"]
    assert body["option_id"] in {o["option_id"] for o in REQUEST["options"]}
    assert body["meta"]["source"] == "mock"
    assert body["thought"]["locale"] == "de"


def test_mock_decider_is_deterministic(settings: Settings) -> None:
    app = make_app(settings)
    assert post(app, "/decide", REQUEST).json() == post(app, "/decide", REQUEST).json()


# --- the same request once (A3068: after loading the core sends its open questions again) -----


class _Counting:
    """The mock decider, counting its computations; fails the first `fail` of them."""

    def __init__(self, fail: int = 0, wait_s: float = 0.0) -> None:
        self.calls = 0
        self._fail = fail
        self._wait_s = wait_s
        self._mock = MockDecider()

    async def decide(self, request: DecisionRequest, deadline: float) -> DecisionResponse:
        self.calls += 1
        await asyncio.sleep(self._wait_s)
        if self.calls <= self._fail:
            raise DecisionError("overloaded", "busy")
        return await self._mock.decide(request, deadline)


def _other_id(request: dict[str, Any], n: int) -> dict[str, Any]:
    rid = str(request["request_id"])
    return {**request, "request_id": rid[:-2] + f"{n:02x}"}


def test_the_same_request_twice_is_answered_once(settings: Settings) -> None:
    counting = _Counting()
    app = make_app(settings, decider=counting)
    first = post(app, "/decide", REQUEST)
    again = post(app, "/decide", REQUEST)
    assert (first.status_code, again.status_code) == (200, 200)
    assert again.json() == first.json()
    assert counting.calls == 1


def test_the_same_request_at_the_same_time_is_computed_once(settings: Settings) -> None:
    counting = _Counting(wait_s=0.2)
    app = make_app(settings, decider=counting)

    async def scenario() -> list[dict[str, Any]]:
        transport = httpx.ASGITransport(app=app)
        headers = {"x-gw-token": TOKEN}
        async with httpx.AsyncClient(transport=transport, base_url="http://testserver") as c:
            calls = [c.post("/decide", json=REQUEST, headers=headers) for _ in range(3)]
            return [r.json() for r in await asyncio.gather(*calls)]

    answers = asyncio.run(scenario())
    assert answers[0] == answers[1] == answers[2]
    assert counting.calls == 1


def test_the_same_id_with_other_content_and_a_failed_answer_are_computed_anew(
    settings: Settings,
) -> None:
    counting = _Counting(fail=1)
    app = make_app(settings, decider=counting)
    assert post(app, "/decide", REQUEST).status_code == 503  # overloaded: not kept
    assert post(app, "/decide", REQUEST).status_code == 200
    assert counting.calls == 2
    other = {**REQUEST, "deadline_ms": REQUEST["deadline_ms"] + 1}
    assert post(app, "/decide", other).status_code == 200
    assert counting.calls == 3


def test_the_same_request_sent_again_after_a_load_is_answered_alike(settings: Settings) -> None:
    # GWTL #50680 (A3068): after loading, the core sends an open question again with the same
    # request_id and line; /decide gives the answer it gave (A3068 #688: answered once) - the
    # same answer, no duplicate refused.
    app = make_app(settings)
    first = post(app, "/decide", REQUEST)
    again = post(app, "/decide", REQUEST)
    assert (first.status_code, again.status_code) == (200, 200)
    assert first.json() == again.json()
    assert again.json()["request_id"] == REQUEST["request_id"]


# --- request validation and access --------------------------------------------------------


def test_invalid_json_is_bad_request(settings: Settings) -> None:
    response = post(make_app(settings), "/decide", b"{not json")
    assert response.status_code == 422
    assert response.json()["code"] == "bad_request"


@pytest.mark.parametrize(
    "example",
    [
        "decision-request.duplicate-weather",
        "decision-request.no-options",
        "decision-request.season-not-allowed",
        "decision-request.wrong-contract-version",
    ],
)
def test_invalid_examples_are_rejected_before_the_model(settings: Settings, example: str) -> None:
    body = json.loads((EXAMPLES / "invalid" / f"{example}.json").read_text("utf-8"))
    response = post(make_app(settings), "/decide", body)
    assert response.status_code == 422, example
    _assert_contract(response.json(), "service-error", settings)


def test_decide_needs_the_session_token(settings: Settings) -> None:
    assert post(make_app(settings), "/decide", REQUEST, headers={}).status_code == 403
    assert (
        post(make_app(settings), "/decide", REQUEST, headers={"x-gw-token": TOKEN}).status_code
        == 200
    )


# --- Ollama backend against a fake Ollama ---------------------------------------------------


def test_model_answer_becomes_a_response_and_is_logged(settings: Settings) -> None:
    seen: list[dict[str, Any]] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(json.loads(request.content))
        return _ollama_answer(_good())

    app, log = _ollama_app(settings, handler)
    body = post(app, "/decide", REQUEST).json()
    _assert_contract(body, "decision-response", settings)
    assert body["option_id"] == "o1"
    assert body["expression"] == "ponder"
    assert body["thought"] == {"locale": "de", "text": "Was sind das fuer Beeren?"}
    assert body["meta"]["source"] == "model" and body["meta"]["attempts"] == 1
    # the model was constrained to exactly the offered option ids
    schema = seen[0]["format"]
    assert schema["properties"]["option_id"]["enum"] == ["o1", "o2", "o3", "o4"]
    assert seen[0]["options"]["seed"] == REQUEST["seed"]
    rows = log.read()
    assert rows[0]["outcome"] == "ok"
    assert rows[0]["prompt_version"] == "decider/decide.v1"
    assert rows[0]["request"] is not None


def test_invalid_answer_is_retried_with_next_seed(settings: Settings) -> None:
    answers = iter([_ollama_answer('{"option_id": "o9"}'), _ollama_answer(_good("o3", None))])
    seeds: list[int] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seeds.append(json.loads(request.content)["options"]["seed"])
        return next(answers)

    app, log = _ollama_app(settings, handler)
    body = post(app, "/decide", REQUEST).json()
    assert body["option_id"] == "o3"
    assert body["thought"] is None
    assert body["meta"]["attempts"] == 2
    assert seeds == [REQUEST["seed"], REQUEST["seed"] + 1]
    assert [r["outcome"] for r in log.read()] == ["invalid", "ok"]


def test_three_invalid_answers_give_invalid_model_output(settings: Settings) -> None:
    app, log = _ollama_app(settings, lambda _: _ollama_answer("not json at all"))
    response = post(app, "/decide", REQUEST)
    assert response.status_code == 502
    body = response.json()
    _assert_contract(body, "service-error", settings)
    assert body["code"] == "invalid_model_output"
    assert body["request_id"] == REQUEST["request_id"] and body["tick"] == REQUEST["tick"]
    assert body["retryable"] is True
    assert len(log.read()) == 3


def test_unreachable_ollama_is_model_unavailable(settings: Settings) -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("refused", request=request)

    app, _ = _ollama_app(settings, handler)
    response = post(app, "/decide", REQUEST)
    assert response.status_code == 503
    assert response.json()["code"] == "model_unavailable"


def test_slow_model_is_a_timeout_without_substitute_decision(settings: Settings) -> None:
    async def handler(_: httpx.Request) -> httpx.Response:
        await asyncio.sleep(1.0)
        return _ollama_answer(_good())

    app, _ = _ollama_app(settings, handler)
    response = post(app, "/decide", {**REQUEST, "deadline_ms": 200})
    assert response.status_code == 504
    assert response.json()["code"] == "timeout"


# --- replay backend -------------------------------------------------------------------------


def test_replay_answers_like_the_recorded_model_call(settings: Settings) -> None:
    app, log = _ollama_app(settings, lambda _: _ollama_answer(_good("o2", "Ich probiere es.")))
    recorded = post(app, "/decide", REQUEST).json()
    replay_app = make_app(
        settings, decider=ReplayDecider(log, Vocabulary.load(settings.content_dir / "vocabulary"))
    )
    replayed = post(replay_app, "/decide", REQUEST).json()
    assert replayed["meta"]["source"] == "replay"
    for key in ("option_id", "expression", "thought", "rationale", "request_id", "tick"):
        assert replayed[key] == recorded[key]


def test_replay_without_record_is_model_unavailable(settings: Settings) -> None:
    log = CallLog(settings.log_dir / "empty.jsonl")
    app = make_app(
        settings, decider=ReplayDecider(log, Vocabulary.load(settings.content_dir / "vocabulary"))
    )
    assert post(app, "/decide", REQUEST).json()["code"] == "model_unavailable"


def test_ollama_read_timeout_is_a_retryable_timeout_with_ids(settings: Settings) -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        raise httpx.ReadTimeout("slow", request=request)

    app, log = _ollama_app(settings, handler)
    response = post(app, "/decide", REQUEST)
    assert response.status_code == 504
    body = response.json()
    assert (body["code"], body["retryable"]) == ("timeout", True)
    assert (body["request_id"], body["tick"]) == (REQUEST["request_id"], REQUEST["tick"])
    assert [r["outcome"] for r in log.read()] == ["timeout"]


def test_replay_with_unfitting_recorded_answer_is_retryable(settings: Settings) -> None:
    app, log = _ollama_app(settings, lambda _: _ollama_answer(_good("o4")))
    post(app, "/decide", REQUEST)
    fewer = {**REQUEST, "options": REQUEST["options"][:2]}  # o4 no longer offered
    vocab = Vocabulary.load(settings.content_dir / "vocabulary")
    replay_app = make_app(settings, decider=ReplayDecider(log, vocab))
    response = post(replay_app, "/decide", fewer)
    assert response.status_code == 503
    assert response.json()["retryable"] is True


def test_below_minimum_tier_gives_model_unavailable(settings: Settings) -> None:
    from glassworld_ai.hardware import HardwareInfo

    weak = HardwareInfo(gpus=(), cpu_name=None, logical_cpus=4, ram_mib=8192)
    app = make_app(settings, hardware=weak)
    response = post(app, "/decide", REQUEST)
    assert response.status_code == 503
    assert response.json()["code"] == "model_unavailable"
    health = get(app, "/health").json()
    assert health["status"] == "degraded" and "minimum tier" in health["detail"]


def test_tier_gate_only_for_the_real_model(settings: Settings) -> None:
    from glassworld_ai.hardware import HardwareInfo

    weak = HardwareInfo(gpus=(), cpu_name=None, logical_cpus=4, ram_mib=8192)
    mock_settings = settings.model_copy(update={"decider_backend": "mock"})
    assert post(make_app(mock_settings, hardware=weak), "/decide", REQUEST).status_code == 200
    assert get(make_app(mock_settings, hardware=weak), "/health").json()["status"] == "ready"
    gated = post(make_app(settings, hardware=weak), "/decide", REQUEST).json()
    assert gated["retryable"] is False  # hardware does not change: no endless resending


def test_bad_request_keeps_valid_ids(settings: Settings) -> None:
    body: dict[str, object] = {**REQUEST, "options": []}
    error = post(make_app(settings), "/decide", body).json()
    assert (error["code"], error["request_id"], error["tick"]) == (
        "bad_request",
        REQUEST["request_id"],
        REQUEST["tick"],
    )


def test_full_queue_and_expired_deadline_at_the_endpoint(settings: Settings) -> None:
    async def slow(_: httpx.Request) -> httpx.Response:
        await asyncio.sleep(0.5)
        return _ollama_answer(_good())

    app, _ = _ollama_app(settings, slow, queue_size=1)  # one waiting call at most

    async def scenario() -> list[int]:
        transport = httpx.ASGITransport(app=app)
        headers = {"x-gw-token": TOKEN}
        async with httpx.AsyncClient(transport=transport, base_url="http://testserver") as c:
            # Three different requests: the same one three times would be answered once (A3068).
            requests = [_other_id(REQUEST, n) for n in range(3)]
            calls = [c.post("/decide", json=r, headers=headers) for r in requests]
            results = await asyncio.gather(*calls)
        return sorted(r.status_code for r in results)

    codes = asyncio.run(scenario())
    assert 503 in codes  # overloaded
    expired = post(app, "/decide", {**REQUEST, "deadline_ms": 100})
    assert expired.status_code in (200, 504)


def test_worn_parts_one_per_slot(settings: Settings) -> None:
    """B2540: the worn example is accepted; two parts in one slot are a bad request (#98)."""
    request = json.loads(
        (EXAMPLES / "valid/decision-request.cold-wearing-tunic.json").read_text("utf-8")
    )
    assert post(make_app(settings), "/decide", request).status_code == 200
    request["inhabitant"]["worn"].append({"slot": "body", "type_id": "bark_cape", "properties": []})
    response = post(make_app(settings), "/decide", request)
    assert (response.status_code, response.json()["code"]) == (422, "bad_request")
    assert "slot body" in response.json()["message"]


def test_thought_with_an_internal_id_is_retried(settings: Settings) -> None:
    answers = iter([_good(thought="Was ist obj-0042 nur?"), _good()])
    app, log = _ollama_app(settings, lambda _: _ollama_answer(next(answers)))
    body = post(app, "/decide", REQUEST).json()
    assert body["meta"]["attempts"] == 2
    assert [r["outcome"] for r in log.read()] == ["invalid", "ok"]


@pytest.mark.parametrize("spelling", ["obj-0042", "OBJ 0042", "obj_0042", "Obj0042"])
def test_internal_ids_are_caught_in_any_spelling(settings: Settings, spelling: str) -> None:
    answers = iter([_good(thought=f"Was ist {spelling} nur?"), _good()])
    app, _ = _ollama_app(settings, lambda _: _ollama_answer(next(answers)))
    assert post(app, "/decide", REQUEST).json()["meta"]["attempts"] == 2


def test_a_thought_in_the_wrong_language_is_asked_again(settings: Settings) -> None:
    """TL #26281 (D1126 'I schaue mir das Meerwasser genauer an'): v15 asks again for a thought
    with a word of the other language; the second answer is shown."""
    answers = iter([_good(thought="I schaue mir das Meerwasser genauer an."), _good()])
    app, log = _ollama_app(settings, lambda _: _ollama_answer(next(answers)), version=15)
    body = post(app, "/decide", REQUEST).json()
    assert body["meta"]["attempts"] == 2
    assert [r["outcome"] for r in log.read()] == ["invalid", "ok"]
    assert "wrong language ('i')" in str(log.read()[0]["detail"])


def test_on_the_last_attempt_the_foreign_thought_is_left_out_the_choice_holds(
    settings: Settings,
) -> None:
    app, log = _ollama_app(
        settings, lambda _: _ollama_answer(_good(thought="I schaue mir das an.")), version=15
    )
    body = post(app, "/decide", REQUEST).json()
    assert body["option_id"] == "o1" and body.get("thought") is None
    assert "language 'i'" in str(log.read()[-1]["detail"])
