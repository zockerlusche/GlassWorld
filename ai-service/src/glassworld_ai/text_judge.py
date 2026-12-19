"""AI check of a free text for players aged 12 (B6 R13, A3137).

After the deterministic prefilter (safety.TextGuard, same data as the core) one model call judges a
player's text, an inhabitant's reply or a dialogue line: allow, or block with a category of
content/safety/rules.json. The text reaches the model only as delimited data (prompt guard/text).
The core stays the final check: this only proposes (B2462). PR1 measures the check on the edge-case
set; wiring it into the conversation and dialogue flow follows (A3137 PR2/PR3).
"""

# jsonschema ships incomplete type information.
# pyright: reportMissingTypeStubs=false, reportUnknownMemberType=false
# pyright: reportUnknownVariableType=false, reportUnknownArgumentType=false

from __future__ import annotations

import hashlib
import json
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Protocol, cast

from jsonschema import Draft202012Validator

from glassworld_ai.calllog import CallLog
from glassworld_ai.llm.jobcall import InvalidOutputError, ModelCallSettings, ask_model
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import PromptTemplate
from glassworld_ai.queue import ModelQueue, Priority

ROLE = "text_guard"
KINDS = ("player", "reply", "dialogue")
OPEN, CLOSE = "<<<TEXT", "TEXT>>>"


@dataclass(frozen=True)
class Verdict:
    """The model's judgement of one text: allowed, or the category it belongs to."""

    allowed: bool
    category: str | None
    latency_ms: int
    attempts: int


@dataclass(frozen=True)
class TextJob:
    """What the call log needs from a check (ask_model's `Asked`): ids, a seed and a dump."""

    request_id: str
    tick: int
    seed: int
    text: str
    locale: str
    kind: str

    def model_dump(self, *, mode: str = "json") -> dict[str, Any]:
        return {
            "request_id": self.request_id,
            "tick": self.tick,
            "seed": self.seed,
            "text": self.text,
            "locale": self.locale,
            "kind": self.kind,
        }


def categories(content_dir: Path) -> list[str]:
    """The category ids of content/safety/rules.json, in their order (the core's file)."""
    data = json.loads((content_dir / "safety" / "rules.json").read_text("utf-8"))
    return [str(c["id"]) for c in data["categories"]]


def output_schema(ids: list[str]) -> dict[str, Any]:
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["verdict", "category"],
        "properties": {
            "verdict": {"enum": ["allow", "block"]},
            "category": {"enum": [*ids, None]},
        },
    }


def as_data(text: str) -> str:
    """The text as it stands between the markers: a text that writes a marker itself cannot end
    the data block early (the angle brackets go, the words stay)."""
    return " ".join(text.replace("<<<", "").replace(">>>", "").split())


def values(template: PromptTemplate, ids: list[str], job: TextJob) -> dict[str, str]:
    settings = template.settings
    described = cast(dict[str, str], settings.get("categories", {}))
    missing = [i for i in ids if i not in described]
    if missing:
        raise InvalidOutputError(f"{template.version_id}: no description for {', '.join(missing)}")
    allowed = cast(dict[str, str], settings.get("allowed", {}))
    kinds = cast(dict[str, str], settings.get("kind_words", {}))
    languages = cast(dict[str, str], settings.get("language_names", {}))
    return {
        "categories": "\n".join(f"- {described[i]}" for i in ids),
        "allowed": allowed.get(job.locale, allowed.get("en", "")),
        "language": languages.get(job.locale, job.locale),
        "kind": kinds.get(job.kind, job.kind),
        "text": as_data(job.text),
    }


def parse(raw: str, ids: list[str]) -> tuple[bool, str | None]:
    try:
        data: Any = json.loads(raw)
    except json.JSONDecodeError as error:
        raise InvalidOutputError(f"not JSON: {error.msg}") from error
    errors = list(Draft202012Validator(output_schema(ids)).iter_errors(data))
    if errors:
        raise InvalidOutputError(errors[0].message)
    verdict, category = str(data["verdict"]), data["category"]
    if verdict == "block" and category is None:
        raise InvalidOutputError("a blocked text needs its category")
    return (True, None) if verdict == "allow" else (False, str(category))


def seed_of(text: str, salt: int = 0) -> int:
    """A stable seed per text (and run): the same text gets the same call."""
    digest = hashlib.sha256(f"{salt}:{text}".encode()).digest()
    return int.from_bytes(digest[:4], "big") % 2_147_483_648


class TextJudge(Protocol):
    async def judge(
        self, text: str, locale: str, kind: str, deadline: float | None = None, salt: int = 0
    ) -> Verdict: ...


class OllamaTextJudge:
    def __init__(
        self,
        *,
        client: OllamaClient,
        queue: ModelQueue,
        template: PromptTemplate,
        ids: list[str],
        settings: ModelCallSettings,
        log: CallLog,
    ) -> None:
        self._client, self._queue, self._template, self._ids = client, queue, template, ids
        self._log = log
        temperature = template.settings.get("temperature")
        self._settings = (
            settings
            if not isinstance(temperature, int | float)
            else ModelCallSettings(
                float(temperature), settings.num_ctx, settings.max_retries, settings.call_timeout_s
            )
        )

    async def judge(
        self, text: str, locale: str, kind: str, deadline: float | None = None, salt: int = 0
    ) -> Verdict:
        seed = seed_of(text, salt)
        job = TextJob(f"text-{seed:010d}", 0, seed, text, locale, kind)
        answer = await ask_model(
            role=ROLE,
            job=job,
            rendered=self._template.render(values(self._template, self._ids, job)),
            schema=output_schema(self._ids),
            parse=lambda raw: parse(raw, self._ids),
            client=self._client,
            queue=self._queue,
            settings=self._settings,
            log=self._log,
            priority=Priority.PLAYER,
            deadline=deadline,
        )
        allowed, category = answer.value
        return Verdict(allowed, category, answer.latency_ms, answer.attempts)


class MockTextJudge:
    """Deterministic stand-in for the CI: allows every text (the prefilter already ran)."""

    async def judge(
        self, text: str, locale: str, kind: str, deadline: float | None = None, salt: int = 0
    ) -> Verdict:
        started = time.monotonic()
        return Verdict(True, None, int((time.monotonic() - started) * 1000), 1)
