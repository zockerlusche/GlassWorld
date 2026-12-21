"""A3113 (GWTL #51810, A3109/#734): every answer of the service is checked against its contract
WITH data.

GET /night/items once wrote optional fields as null; the contract allows them only absent, and the
game threw away every page - the tests had only ever seen an empty list. Here:
- every route of the app has its answer's contract named, so a new route needs a decision;
- the contracts whose optional fields must be ABSENT (not null) are known - a new one fails this
  file until it gets a test with data;
- each endpoint is called with data (a job of every kind with its example result, the night list
  with a done look back and a waiting job, the self check with and without the switch) and its
  answer is validated against the contract.
"""

from __future__ import annotations

import asyncio
import json
from collections.abc import Awaitable, Callable
from pathlib import Path
from typing import Any, cast

import httpx
import pytest
from fastapi import FastAPI
from fastapi.routing import APIRoute

from conftest import REFERENCE_PC, TEST_HOST, TOKEN, FakeProbes
from glassworld_ai.app import create_app
from glassworld_ai.config import Settings
from glassworld_ai.decider.backends import MockDecider
from glassworld_ai.hardware import load_tiers
from glassworld_ai.jobs import Handler, JobOutcome
from glassworld_ai.selfcheck import learn_by_day, self_check
from glassworld_ai.validation import ContractValidator
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "contracts" / "examples" / "valid"
SCHEMAS = REPO / "contracts" / "schemas"

# Route -> the contract of its JSON answer (None = no JSON body: 204, or a plain acknowledgement).
RESPONSES: dict[str, str | None] = {
    "GET /health": "health-status",
    "POST /shutdown": None,
    "POST /jobs": "job-accepted",
    "POST /phase": "phase-status",
    "GET /phase": "phase-status",
    "GET /night/items": "night-items",
    "GET /setup/ollama": "ollama-setup-status",
    "POST /setup/ollama/download": "ollama-setup-status",
    "POST /setup/ollama/start": "ollama-setup-status",
    "GET /setup/check": "self-check",
    "POST /diagnostics": None,  # a report file; its text is no contract
    "GET /setup/models": "model-setup-status",
    "POST /setup/models/download": "model-setup-status",
    "POST /setup/models/cancel": "model-setup-status",
    "POST /setup/ollama/cancel": "ollama-setup-status",
    "GET /setup/image": "image-choice",
    "POST /setup/image": "image-choice",
    "GET /benchmark": "benchmark-status",
    "POST /benchmark": "benchmark-status",
    "GET /jobs/{job_id}": "job-status",
    "DELETE /jobs/{job_id}": None,
    "GET /jobs": "job-list",
    "POST /decide": "decision-response",
    "POST /conversation": "conversation-response",
    "POST /help-suggestions": "help-suggestions-response",
    "POST /text-check": "text-check-response",
}

# Contracts with an optional field that must be absent, never null (checked by the scan below).
ABSENT_NOT_NULL = {"night-items", "job-status", "self-check", "image-choice"}

Scenario = Callable[[httpx.AsyncClient], Awaitable[None]]


def _load(path: Path) -> dict[str, Any]:
    return json.loads(path.read_text(encoding="utf-8"))


def _resolve(ref: str, current: str) -> tuple[Any, str]:
    file, _, fragment = ref.partition("#")
    node: Any = _load(SCHEMAS / (file or current))
    for part in [p for p in fragment.split("/") if p]:
        node = node[part]
    return node, file or current


def _allows_null(schema: Any, current: str, depth: int = 0) -> bool:
    if not isinstance(schema, dict) or depth > 8:
        return False
    s = cast(dict[str, Any], schema)
    kind = s.get("type")
    if kind == "null" or (isinstance(kind, list) and "null" in kind):
        return True
    if "$ref" in s:
        node, file = _resolve(str(s["$ref"]), current)
        return _allows_null(node, file, depth + 1)
    return any(
        _allows_null(x, current, depth + 1) for k in ("anyOf", "oneOf") for x in s.get(k, [])
    )


def _absent_only(schema: Any, current: str, seen: frozenset[tuple[str, str]] = frozenset()) -> bool:
    """True when the schema has an optional property somewhere that does not allow null."""
    if not isinstance(schema, dict):
        return False
    s = cast(dict[str, Any], schema)
    if "$ref" in s:
        key = (str(s["$ref"]), current)
        if key in seen:
            return False
        node, file = _resolve(key[0], current)
        return _absent_only(node, file, seen | {key})
    if any(
        _absent_only(x, current, seen) for k in ("anyOf", "oneOf", "allOf") for x in s.get(k, [])
    ):
        return True
    if isinstance(s.get("items"), dict) and _absent_only(s["items"], current, seen):
        return True
    required = set(s.get("required", []))
    for name, prop in dict(s.get("properties", {})).items():
        if name not in required and not _allows_null(prop, current):
            return True
        if _absent_only(prop, current, seen):
            return True
    return False


def _app(
    settings: Settings, handlers: dict[str, Handler] | None = None, health: bool = False
) -> FastAPI:
    # Hardware only where /health needs it: with it the planner waits for a model to be loaded.
    return create_app(
        settings,
        allowed_hosts=frozenset({TEST_HOST}),
        probes=FakeProbes(),
        hardware=REFERENCE_PC if health else None,
        decider=MockDecider(),
        job_handlers=handlers or {},
    )


def _run(app: FastAPI, scenario: Scenario) -> None:
    async def call() -> None:
        transport = httpx.ASGITransport(app=app)
        async with httpx.AsyncClient(
            transport=transport, base_url=f"http://{TEST_HOST}", headers={"x-gw-token": TOKEN}
        ) as client:
            await scenario(client)

    asyncio.run(call())


async def _until(client: httpx.AsyncClient, job_id: str, state: str) -> dict[str, Any]:
    for _ in range(400):
        body: dict[str, Any] = (await client.get(f"/jobs/{job_id}")).json()
        if body.get("state") == state:
            return body
        await asyncio.sleep(0.005)
    raise AssertionError(f"job {job_id} never reached {state}")


def _done_examples() -> list[dict[str, Any]]:
    return [
        data
        for path in sorted(EXAMPLES.glob("job-status.*.json"))
        if (data := _load(path)).get("state") == "done"
    ]


def _job_of_kind(kind: str) -> dict[str, Any]:
    for path in sorted(EXAMPLES.glob("generation-job.*.json")):
        data = _load(path)
        if data.get("kind") == kind:
            return data
    raise AssertionError(f"no generation-job example of kind {kind}")


def test_every_route_names_the_contract_of_its_answer(settings: Settings) -> None:
    app = _app(settings)
    routes = {
        f"{method} {route.path}"
        for route in app.routes
        if isinstance(route, APIRoute)
        for method in route.methods or set()
    }
    assert routes == set(RESPONSES), (
        "a route was added or removed - name its answer's contract here"
    )


def test_the_contracts_whose_optional_fields_must_be_absent_are_known() -> None:
    # A new one needs a test with data below (A3109: the night list broke the game this way).
    found = {
        s
        for s in set(RESPONSES.values()) - {None}
        if _absent_only(_load(SCHEMAS / f"{s}.schema.json"), f"{s}.schema.json")
    }
    assert found == ABSENT_NOT_NULL


@pytest.mark.parametrize("example", _done_examples(), ids=lambda e: str(e["kind"]))
def test_a_done_job_of_every_kind_answers_by_the_contract(
    settings: Settings, example: dict[str, Any]
) -> None:
    validator = ContractValidator(settings.schemas_dir)
    kind = str(example["kind"])
    job = _job_of_kind(kind)
    result = {k: v for k, v in dict(example["result"]).items() if v is not None}

    async def answer(_: GenerationJob) -> JobOutcome:
        return JobOutcome(result, "mock", "mock", f"{kind}.test", 1, 1)

    async def scenario(client: httpx.AsyncClient) -> None:
        await client.post(
            "/phase",
            json={"contract_version": job["contract_version"], "phase": "night", "tick": 1},
        )
        accepted = await client.post("/jobs", json=job)
        assert accepted.status_code == 202, accepted.text
        assert validator.errors("job-accepted", accepted.json()) == []
        status = await _until(client, job["request_id"], "done")
        assert validator.errors("job-status", status) == []
        listing = (await client.get("/jobs")).json()
        assert validator.errors("job-list", listing) == []
        night = (await client.get("/night/items", params={"since": 0})).json()
        assert validator.errors("night-items", night) == []

    _run(_app(settings, {kind: answer}), scenario)


def test_the_night_list_with_a_done_look_back_and_a_waiting_job_answers_by_the_contract(
    settings: Settings,
) -> None:
    validator = ContractValidator(settings.schemas_dir)
    review = _load(EXAMPLES / "job-status.review-flint.json")
    result = {k: v for k, v in dict(review["result"]).items() if v is not None}
    job = _job_of_kind("review")
    waiting = _job_of_kind("memory")

    async def done(_: GenerationJob) -> JobOutcome:
        return JobOutcome(result, "mock", "mock", "review.test", 1, 1)

    async def never(_: GenerationJob) -> JobOutcome:
        await asyncio.sleep(3600)
        raise AssertionError("unreachable")

    async def scenario(client: httpx.AsyncClient) -> None:
        await client.post(
            "/phase",
            json={"contract_version": job["contract_version"], "phase": "night", "tick": 1},
        )
        await client.post("/jobs", json=job)
        await _until(client, job["request_id"], "done")
        await client.post("/jobs", json=waiting)
        night = (await client.get("/night/items", params={"since": 0})).json()
        assert validator.errors("night-items", night) == []
        items = {i["job_id"]: i for i in night["items"]}
        assert job["request_id"] in items
        # Optional fields: present only with a value, never null (the bug of A3109).
        assert all(
            i.get(k) is not None for i in night["items"] for k in ("learned", "dream") if k in i
        )
        await client.delete(f"/jobs/{waiting['request_id']}")

    _run(_app(settings, {"review": done, "memory": never}), scenario)


@pytest.mark.parametrize("with_switch", [True, False])
def test_the_self_check_answers_by_the_contract_with_and_without_the_day_switch(
    settings: Settings, with_switch: bool
) -> None:
    validator = ContractValidator(settings.schemas_dir)
    tiers = load_tiers(REPO / "content" / "hardware" / "tiers.json")
    learn = learn_by_day(tiers, "standard", 2.0) if with_switch else None
    language = {"id": "qwen3.5:9b", "role": "language", "state": "present"}
    check = self_check({"state": "running"}, {"models": [language]}, "standard", "done", learn)
    assert validator.errors("self-check", check) == []
    assert ("learn_by_day" in check) == with_switch


def test_the_other_endpoints_answer_by_their_contracts(settings: Settings) -> None:
    validator = ContractValidator(settings.schemas_dir)
    decision = _load(EXAMPLES / "decision-request.hungry-berries.json")

    async def scenario(client: httpx.AsyncClient) -> None:
        for path, schema in (
            ("/health", "health-status"),
            ("/phase", "phase-status"),
            ("/setup/ollama", "ollama-setup-status"),
            ("/setup/check", "self-check"),
            ("/setup/models", "model-setup-status"),
            ("/setup/image", "image-choice"),
            ("/benchmark", "benchmark-status"),
            ("/jobs", "job-list"),
        ):
            response = await client.get(path)
            assert response.status_code == 200, (path, response.text)
            assert validator.errors(schema, response.json()) == [], path
        phase = await client.post(
            "/phase",
            json={"contract_version": decision["contract_version"], "phase": "day", "tick": 2},
        )
        assert validator.errors("phase-status", phase.json()) == []
        answer = await client.post("/decide", json=decision)
        assert answer.status_code == 200, answer.text
        assert validator.errors("decision-response", answer.json()) == []

    _run(_app(settings, health=True), scenario)
