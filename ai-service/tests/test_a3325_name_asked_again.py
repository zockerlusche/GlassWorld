"""A3325 (GWTL #57881): whoever chooses to name a child and gives no name is asked again. In 15 of
21 recorded answers without a name the reason spoke of something else and the option was a slip - so
the whole choice is open again and no name is ever forced."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

import httpx
import pytest
from test_decide import (
    _ollama_answer,  # pyright: ignore[reportPrivateUsage]
    _ollama_app,  # pyright: ignore[reportPrivateUsage]
)

from conftest import post
from glassworld_ai.config import Settings
from glassworld_ai.texts import TextCatalog

REPO = Path(__file__).resolve().parents[2]


def _request(naming: bool = True) -> dict[str, Any]:
    path = REPO / "contracts/examples/valid/decision-request.b9-family.json"
    request: dict[str, Any] = copy.deepcopy(json.loads(path.read_text("utf-8")))
    if naming:
        child = request["perception"]["inhabitants"][0]["id"]
        request["options"][0].update(action="name_person", target=child)
    return request


def _answer(request: dict[str, Any], option: int, **fields: Any) -> str:
    return json.dumps(
        {
            "rationale": "I want to look at the berry.",
            "option_id": request["options"][option]["option_id"],
            "expression": None,
            "thought": None,
            **fields,
        }
    )


def _ask(
    settings: Settings, request: dict[str, Any], answers: list[str]
) -> tuple[dict[str, Any], list[dict[str, Any]]]:
    left = iter(answers)

    def handler(_: httpx.Request) -> httpx.Response:
        return _ollama_answer(next(left))

    app, log = _ollama_app(
        settings, handler, version=33, texts=TextCatalog.load(settings.content_dir / "i18n")
    )
    response = post(app, "/decide", request)
    assert response.status_code == 200, response.text
    return response.json(), log.read()


@pytest.mark.parametrize("name", [None, "null", "blauer Knubbel"])
def test_naming_without_a_readable_name_is_asked_again(
    settings: Settings, name: str | None
) -> None:
    request = _request()
    body, log = _ask(
        settings,
        request,
        [_answer(request, 0, name_text=name), _answer(request, 0, name_text="Lumi")],
    )
    assert body["name_text"] == "Lumi" and body["meta"]["attempts"] == 2
    assert [r["outcome"] for r in log] == ["invalid", "ok"]
    assert log[0]["detail"] == "name_person chosen without one readable name"


def test_asked_again_it_may_choose_something_else(settings: Settings) -> None:
    request = _request()
    body, _ = _ask(
        settings,
        request,
        [_answer(request, 0, name_text=None), _answer(request, 1, name_text=None)],
    )
    assert body["option_id"] == request["options"][1]["option_id"]
    assert body.get("name_text") is None


def test_on_the_last_attempt_the_answer_holds_and_the_core_decides(settings: Settings) -> None:
    request = _request()
    body, log = _ask(settings, request, [_answer(request, 0, name_text=None)] * 3)
    assert body["option_id"] == request["options"][0]["option_id"]
    assert body.get("name_text") is None
    assert [r["outcome"] for r in log] == ["invalid", "invalid", "ok"]


def test_every_other_choice_needs_no_name(settings: Settings) -> None:
    request = _request()
    body, _ = _ask(settings, request, [_answer(request, 1, name_text=None)])
    assert body["meta"]["attempts"] == 1
    plain = _request(naming=False)
    body, _ = _ask(settings, plain, [_answer(plain, 0)])
    assert body["meta"]["attempts"] == 1
