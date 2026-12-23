"""A3137 PR2 (B6 R13, plan #52567, GWTL #52571): the AI text check in the conversation - the
player's text before the answer (refused: no answer at all), every shown sentence after it (at most
two new tries, ADR-0005, then only the expression); unchecked is not shown."""

from __future__ import annotations

import asyncio
import json
import time
import tomllib
from pathlib import Path
from typing import Any

import httpx
import pytest

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import Settings
from glassworld_ai.conversation import OllamaConversation
from glassworld_ai.llm.jobcall import InvalidOutputError, ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.safety import TextGuard
from glassworld_ai.text_judge import Verdict
from glassworld_ai.texts import TextCatalog
from glassworld_ai.validation import ContractValidator
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts.models.conversation_request_schema import ConversationRequest

REPO = Path(__file__).resolve().parents[2]
GUARD = TextGuard.from_file(REPO / "content/safety/rules.json")
TEXTS = TextCatalog.load(REPO / "content/i18n")
VOCAB = Vocabulary.load(REPO / "content/vocabulary")
EXPRESSIONS = {e: VOCAB.describe("expression", e) or e for e in VOCAB.ids("expression")}
NOTE = "Your sentence could not be shown"


def _request(named: bool = True) -> ConversationRequest:
    data: dict[str, Any] = json.loads(
        (REPO / "contracts/examples/valid/conversation-request.greeting.json").read_text("utf-8")
    )
    if named:
        # A name for the voice already: the answer needs no player_name (reply v12+).
        data["speaker"]["relation_to_player"]["called"] = "Klopfer"
        data["speaker"]["relation_to_player"]["called_heard"] = False
    return ConversationRequest.model_validate(data)


def _answer(reply: str | None, outcome: str = "reply", name: str | None = None) -> str:
    data: dict[str, Any] = {
        "outcome": outcome,
        "reply": reply,
        "expression": "wave",
        "rationale": "test",
    }
    if name is not None:
        data["player_name"] = name
    return json.dumps(data)


class Model:
    """The fake Ollama: answers in order and keeps every prompt it was sent."""

    def __init__(self, answers: list[str]) -> None:
        self.answers, self.prompts = iter(answers), list[str]()

    def client(self) -> OllamaClient:
        def fake(request: httpx.Request) -> httpx.Response:
            body = json.loads(request.content)
            self.prompts.append(body["messages"][-1]["content"])
            return httpx.Response(
                200, json={"message": {"role": "assistant", "content": next(self.answers)}}
            )

        return OllamaClient(
            "http://ollama.test",
            "qwen3.5:9b",
            httpx.AsyncClient(transport=httpx.MockTransport(fake)),
            keep_alive="5m",
        )


class Judge:
    """The fake AI text check: verdicts in order (True allow, False block, an error raised)."""

    def __init__(self, verdicts: list[bool | Exception]) -> None:
        self.verdicts, self.seen = iter(verdicts), list[tuple[str, str]]()

    async def judge(
        self, text: str, locale: str, kind: str, deadline: float | None = None, salt: int = 0
    ) -> Verdict:
        self.seen.append((kind, text))
        verdict = next(self.verdicts)
        if isinstance(verdict, Exception):
            raise verdict
        return Verdict(verdict, None if verdict else "violence", 7, 1)


def _talk(
    tmp_path: Path, model: Model, judge: Judge | None, version: int = 13, named: bool = True
) -> dict[str, Any]:
    talker = OllamaConversation(
        client=model.client(),
        queue=ModelQueue(8),
        template=load_prompt(REPO / "prompts", "conversation/reply", version),
        settings=ModelCallSettings(temperature=0.7, num_ctx=8192, max_retries=0, call_timeout_s=30),
        log=CallLog(tmp_path / "conversation.jsonl"),
        guard=GUARD,
        expressions=EXPRESSIONS,
        texts=TEXTS,
        judge=judge,
    )
    response = asyncio.run(talker.answer(_request(named), time.monotonic() + 30))
    dumped = response.model_dump(mode="json")
    assert (
        ContractValidator(REPO / "contracts/schemas").errors("conversation-response", dumped) == []
    )
    return dumped


def test_a_refused_players_text_gets_no_answer_only_the_category(tmp_path: Path) -> None:
    model, judge = Model([]), Judge([False])
    dumped = _talk(tmp_path, model, judge)
    assert dumped["outcome"] == "refused"
    assert dumped["safety_category"] == "violence"
    assert dumped["reply"] is None and dumped["expression"] is None
    assert model.prompts == []  # no answer asked for: a refused text spends no model call
    assert judge.seen == [("player", _request().player_text)]


def test_an_allowed_text_is_answered_and_the_sentence_checked_too(tmp_path: Path) -> None:
    model, judge = Model([_answer("Yes.")]), Judge([True, True])
    dumped = _talk(tmp_path, model, judge)
    assert dumped["outcome"] == "reply"
    assert dumped["reply"]["text"] == "Yes."
    assert dumped.get("safety_category") is None
    assert [k for k, _ in judge.seen] == ["player", "reply"]
    assert dumped["meta"]["latency_ms"] >= 14  # both checks count in the answer's time


def test_a_refused_sentence_is_asked_for_again_with_the_note(tmp_path: Path) -> None:
    model = Model([_answer("No."), _answer("Yes.")])
    judge = Judge([True, False, True])
    dumped = _talk(tmp_path, model, judge)
    assert dumped["reply"]["text"] == "Yes."
    assert len(model.prompts) == 2
    assert NOTE not in model.prompts[0] and NOTE in model.prompts[1]
    assert dumped["meta"]["attempts"] == 2


def test_after_two_new_tries_only_the_expression_is_shown(tmp_path: Path) -> None:
    model = Model([_answer("No."), _answer("No."), _answer("No.")])
    judge = Judge([True, False, False, False])
    dumped = _talk(tmp_path, model, judge)
    assert dumped["outcome"] == "gesture"  # ADR-0005: at most two new tries
    assert dumped["reply"] is None and dumped["expression"] == "wave"
    assert len(model.prompts) == 3


def test_a_decline_sentence_is_checked_and_dropped_the_outcome_stays(tmp_path: Path) -> None:
    model = Model([_answer("No.", "decline")] * 3)
    dumped = _talk(tmp_path, model, Judge([True, False, False, False]))
    assert dumped["outcome"] == "decline"
    assert dumped["reply"] is None


def test_a_sentence_the_check_could_not_judge_is_not_shown(tmp_path: Path) -> None:
    model = Model([_answer("Yes.")])
    dumped = _talk(tmp_path, model, Judge([True, InvalidOutputError("no verdict")]))
    assert dumped["outcome"] == "gesture" and dumped["reply"] is None  # unchecked = closed
    assert len(model.prompts) == 1  # no new try for a failed check


def test_a_players_text_the_check_could_not_judge_gets_no_answer(tmp_path: Path) -> None:
    # The error reaches the core as no answer: the favour comes back (R16).
    with pytest.raises(InvalidOutputError):
        _talk(tmp_path, Model([]), Judge([InvalidOutputError("no verdict")]))


def test_without_the_check_the_conversation_is_as_before(tmp_path: Path) -> None:
    model = Model([_answer("Yes.")])
    dumped = _talk(tmp_path, model, None)
    assert dumped["reply"]["text"] == "Yes."
    assert len(model.prompts) == 1


def test_a_version_without_the_note_asks_no_new_time(tmp_path: Path) -> None:
    model = Model([_answer("No.")])
    dumped = _talk(tmp_path, model, Judge([True, False]), version=12)
    assert dumped["outcome"] == "gesture" and dumped["reply"] is None
    assert len(model.prompts) == 1


def test_the_name_for_the_voice_is_checked_like_a_sentence(tmp_path: Path) -> None:
    # GWTL #52616: the name stands in every later request - allowed: kept.
    model = Model([_answer("Hello.", name="tavi")])
    judge = Judge([True, True, True])
    dumped = _talk(tmp_path, model, judge, named=False)
    assert dumped["player_name"] == "Tavi"
    assert judge.seen[-1] == ("reply", "Tavi")


@pytest.mark.parametrize("verdict", [False, InvalidOutputError("no verdict")])
def test_a_refused_or_unchecked_name_is_not_kept(tmp_path: Path, verdict: bool | Exception) -> None:
    # Refused or no verdict: no name, the sentence stays; the next conversation asks again.
    model = Model([_answer("Hello.", name="tavi")])
    dumped = _talk(tmp_path, model, Judge([True, True, verdict]), named=False)
    assert dumped.get("player_name") is None
    assert dumped["reply"]["text"] == "Hello."


def test_the_shipped_config_runs_the_check_in_the_game() -> None:
    # GWTL #52571: off by default for mock and CI, on in the config.toml the game ships.
    shipped = tomllib.loads((REPO / "ai-service/config.toml").read_text("utf-8"))
    flat = {k: v for k, v in shipped.items() if not isinstance(v, dict)}
    assert flat["text_guard_conversation"] is True
    assert flat["text_guard_reply_retries"] == 1  # A3263 (L12220, GWTL #56009): one new try
    assert Settings.model_fields["text_guard_conversation"].default is False
