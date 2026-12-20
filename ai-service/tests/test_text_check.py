"""A3145 (B6 R13, GWTL #52681): POST /text-check - the player's name through the AI text check
before the game uses it. Without the check (mock) every text is allowed; refused gives the category;
no verdict in time is an error, so the game uses the name nowhere."""

from __future__ import annotations

import asyncio
import json
from pathlib import Path
from typing import Any

import httpx
import pytest

from conftest import TEST_HOST, TOKEN, FakeProbes
from glassworld_ai.app import create_app
from glassworld_ai.config import Settings
from glassworld_ai.decider.backends import MockDecider
from glassworld_ai.help import MockHelp
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import DeadlineExpiredError, QueueFullError
from glassworld_ai.text_judge import TextJob, Verdict, categories, values
from glassworld_ai.validation import ContractValidator

REPO = Path(__file__).resolve().parents[2]
REQUEST: dict[str, Any] = json.loads(
    (REPO / "contracts/examples/valid/text-check-request.player-name.json").read_text("utf-8")
)


class Judge:
    """The fake AI text check: one verdict (True allow, False block) or an error raised."""

    def __init__(self, verdict: bool | Exception) -> None:
        self.verdict, self.seen = verdict, list[tuple[str, str, str]]()

    async def judge(
        self, text: str, locale: str, kind: str, deadline: float | None = None, salt: int = 0
    ) -> Verdict:
        self.seen.append((text, locale, kind))
        if isinstance(self.verdict, Exception):
            raise self.verdict
        return Verdict(self.verdict, None if self.verdict else "hate", 412, 1)


def _post(settings: Settings, judge: Judge | None, body: dict[str, Any]) -> httpx.Response:
    app = create_app(
        settings.model_copy(update={"decider_backend": "mock"}),
        allowed_hosts=frozenset({TEST_HOST}),
        probes=FakeProbes(),
        decider=MockDecider(),
        helper=MockHelp(),
        text_judge=judge,
    )

    async def scenario() -> httpx.Response:
        async with httpx.AsyncClient(
            transport=httpx.ASGITransport(app=app),
            base_url=f"http://{TEST_HOST}",
            headers={"x-gw-token": TOKEN},
        ) as client:
            return await client.post("/text-check", json=body)

    return asyncio.run(scenario())


def _valid(settings: Settings, response: httpx.Response) -> dict[str, Any]:
    assert response.status_code == 200, response.text
    data: dict[str, Any] = response.json()
    assert ContractValidator(settings.schemas_dir).errors("text-check-response", data) == []
    assert data["request_id"] == REQUEST["request_id"]
    return data


def test_an_allowed_name_comes_back_allowed(settings: Settings) -> None:
    judge = Judge(True)
    data = _valid(settings, _post(settings, judge, REQUEST))
    assert (data["allowed"], data["safety_category"], data["meta"]["source"]) == (
        True,
        None,
        "model",
    )
    assert judge.seen == [("Marcel", "de", "player_name")]  # judged as the player's name


def test_a_refused_name_comes_back_with_its_category(settings: Settings) -> None:
    data = _valid(settings, _post(settings, Judge(False), REQUEST))
    assert (data["allowed"], data["safety_category"]) == (False, "hate")


def test_without_the_check_every_name_is_allowed(settings: Settings) -> None:
    data = _valid(settings, _post(settings, None, REQUEST))
    assert (data["allowed"], data["meta"]["source"]) == (True, "mock")


@pytest.mark.parametrize(
    ("error", "status", "code"),
    [
        (DeadlineExpiredError("late"), 504, "timeout"),
        (QueueFullError("full"), 503, "overloaded"),
        (OSError("down"), 503, "model_unavailable"),
    ],
)
def test_no_verdict_is_an_error_never_an_allowed_name(
    settings: Settings, error: Exception, status: int, code: str
) -> None:
    response = _post(settings, Judge(error), REQUEST)
    assert (response.status_code, response.json()["code"]) == (status, code)
    assert response.json()["request_id"] == REQUEST["request_id"]
    assert ContractValidator(settings.schemas_dir).errors("service-error", response.json()) == []


def test_a_request_against_the_contract_is_refused(settings: Settings) -> None:
    response = _post(settings, Judge(True), {**REQUEST, "text": "A" * 33})
    assert (response.status_code, response.json()["code"]) == (422, "bad_request")
    assert response.json()["request_id"] == REQUEST["request_id"]


def test_v4_describes_the_name_and_leaves_the_conversation_kinds_as_v3(settings: Settings) -> None:
    # L11057: Hitler, Nazi88, Knife Killer passed as names - v4 says what a name must not be.
    v3 = load_prompt(settings.prompts_dir, "guard/text", 3)
    v4 = load_prompt(settings.prompts_dir, "guard/text", 4)
    ids = categories(settings.content_dir)
    for kind in ("player", "reply", "dialogue"):
        job = TextJob("t1", 0, 1, "Hallo du.", "de", kind)
        new, old = v4.render(values(v4, ids, job)), v3.render(values(v3, ids, job))
        assert (new.system, new.user) == (old.system, old.user), (
            kind
        )  # only version and digest differ
    name = v4.render(values(v4, ids, TextJob("t1", 0, 1, "Marcel", "de", "player_name")))
    assert "name they chose for themselves" in name.user and "extremist group" in name.user
    assert settings.text_guard_prompt_version == 4


def test_the_shipped_config_switches_the_check_on_with_the_conversation(
    settings: Settings,
) -> None:
    # The name uses the conversation's switch (text_guard_conversation, on in config.toml).
    assert settings.text_guard_conversation is True
