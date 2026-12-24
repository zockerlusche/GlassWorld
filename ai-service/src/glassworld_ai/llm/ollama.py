"""Ollama client: chat with structured output (JSON Schema), thinking off, fixed seed.

Only HTTP on localhost. The service detects Ollama but never starts it (ADR-0006).
"""

from __future__ import annotations

import asyncio
import contextlib
import time
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from typing import Any, cast

import httpx


class OllamaUnavailableError(Exception):
    """Ollama is not reachable or the model is missing (ServiceError 'model_unavailable')."""


class OllamaRequestError(Exception):
    """Ollama rejected our request (4xx): a bug on our side, retrying does not help."""


class OllamaResponseError(Exception):
    """Ollama answered, but not with a usable result."""


@dataclass(frozen=True)
class ChatMessage:
    role: str  # "system" | "user" | "assistant"
    content: str


@dataclass(frozen=True)
class ChatResult:
    content: str
    duration_ms: int
    prompt_tokens: int | None
    output_tokens: int | None
    # A3278: Ollama's done_reason - "length" = the answer ran into the end of the window (num_ctx)
    done_reason: str | None = None


class OllamaClient:
    def __init__(
        self,
        base_url: str,
        model: str,
        client: httpx.AsyncClient,
        keep_alive: str,
        seed_offset: int = 0,
        num_ctx: int | None = None,
    ) -> None:
        self._base = base_url.rstrip("/")
        self._model = model
        self._client = client
        self._keep_alive = keep_alive
        # A3268 (GWTL #55714): the one context size of every call to this model - Ollama loads the
        # model again when it changes, so the warm-up loads with it too
        self._num_ctx = num_ctx
        # A3268 c) (L12132): a call cut off while the model loads stops the loading - with a
        # loader the model is loaded in the background, never under a call's deadline
        self._loader: Callable[[], Awaitable[None]] | None = None
        self._may_load: Callable[[], bool] = lambda: True
        self._loading: asyncio.Task[None] | None = None
        # R27 (D827 T1): the acceptance runs one world N times with other sampling - the offset
        # shifts every seed sent to the model; the logs keep the request's own seed.
        self._seed_offset = seed_offset

    @property
    def model(self) -> str:
        return self._model

    @property
    def num_ctx(self) -> int | None:
        """The context size the model is loaded with (None: Ollama's default, tools only)."""
        return self._num_ctx

    def load_with(
        self, loader: Callable[[], Awaitable[None]], may_load: Callable[[], bool] = lambda: True
    ) -> None:
        """A3268 c) (GWTL #55817): how the service loads this model - only through the residency
        (its budget, never-together models). From now on a call that finds the model not loaded
        waits for one shared load per model that no deadline cuts off. `may_load` False (the night
        keeps the language model unloaded for images or sound): no load is started, the call goes
        on as before (into its deadline)."""
        self._loader, self._may_load = loader, may_load

    async def close(self) -> None:
        """Service end (GWTL #55817 (4)): a background load still running is cancelled."""
        loading, self._loading = self._loading, None
        if loading is not None and not loading.done():
            loading.cancel()
            with contextlib.suppress(asyncio.CancelledError, Exception):
                await loading

    def _shared_load(self, loader: Callable[[], Awaitable[None]]) -> asyncio.Future[None]:
        """GWTL #55817 (3): one load per model, however many calls wait for it."""
        if self._loading is None or self._loading.done():
            self._loading = asyncio.ensure_future(loader())
            self._loading.add_done_callback(_seen)
        return asyncio.shield(self._loading)

    async def _ready_within(self, timeout: float) -> float:
        """With a loader: wait at most `timeout` for the model to be loaded with this client's
        context size and return the time left for the call. A load is never cut off: the caller
        gives up (as a call that ran out of time), the load goes on for the next one."""
        loader = self._loader
        if loader is None or not self._may_load():
            return timeout
        started = time.monotonic()
        if await self._is_loaded(min(2.0, timeout)):
            return max(0.1, timeout - (time.monotonic() - started))
        try:
            await asyncio.wait_for(
                self._shared_load(loader), max(0.0, timeout - (time.monotonic() - started))
            )
        except TimeoutError as error:
            raise httpx.ReadTimeout("the model is still loading") from error
        return max(0.1, timeout - (time.monotonic() - started))

    async def _is_loaded(self, timeout: float) -> bool:
        """Ollama's list of loaded models (/api/ps); not reachable or unreadable: True, the call
        itself then tells what is wrong."""
        try:
            response = await self._client.get(self._base + "/api/ps", timeout=timeout)
            models: object = response.json().get("models") if response.status_code == 200 else None
        except (httpx.HTTPError, ValueError, AttributeError):
            return True
        if not isinstance(models, list):
            return True
        for entry in cast(list[object], models):
            row = cast(dict[str, object], entry) if isinstance(entry, dict) else {}
            if self._model in (row.get("name"), row.get("model")):
                return self._num_ctx is None or row.get("context_length") in (None, self._num_ctx)
        return False

    async def _post(self, path: str, body: dict[str, Any], timeout: float) -> dict[str, Any]:
        try:
            response = await self._client.post(self._base + path, json=body, timeout=timeout)
        except httpx.TimeoutException:
            raise
        except httpx.HTTPError as error:
            raise OllamaUnavailableError(f"Ollama not reachable: {type(error).__name__}") from error
        if response.status_code == 404:
            raise OllamaUnavailableError(f"model {self._model} not found")
        if response.status_code >= 500:
            raise OllamaUnavailableError(f"Ollama error {response.status_code}")
        if response.status_code >= 400:
            raise OllamaRequestError(f"Ollama rejected the request ({response.status_code})")
        try:
            data = response.json()
        except ValueError as error:
            raise OllamaResponseError("Ollama answer is not JSON") from error
        if not isinstance(data, dict):
            raise OllamaResponseError("Ollama answer is not an object")
        return data  # pyright: ignore[reportUnknownVariableType]

    async def chat(
        self,
        messages: list[ChatMessage],
        *,
        schema: dict[str, Any],
        seed: int,
        temperature: float,
        num_ctx: int,
        timeout: float,
    ) -> ChatResult:
        """One non-streaming chat call whose output must follow `schema`."""
        body: dict[str, Any] = {
            "model": self._model,
            "messages": [{"role": m.role, "content": m.content} for m in messages],
            "format": schema,
            "stream": False,
            "think": False,
            "keep_alive": self._keep_alive,
            "options": {
                "seed": (seed + self._seed_offset) % 2_147_483_648,
                "temperature": temperature,
                "num_ctx": num_ctx,
            },
        }
        started = time.perf_counter()
        timeout = await self._ready_within(timeout)  # A3268 c): never load under the deadline
        data = await self._post("/api/chat", body, timeout)
        message: object = data.get("message")
        content: object = (
            cast(dict[str, object], message).get("content") if isinstance(message, dict) else None
        )
        if not isinstance(content, str):
            raise OllamaResponseError("Ollama answer has no message content")
        return ChatResult(
            content=content,
            duration_ms=int((time.perf_counter() - started) * 1000),
            prompt_tokens=_int_or_none(data.get("prompt_eval_count")),
            output_tokens=_int_or_none(data.get("eval_count")),
            done_reason=reason if isinstance(reason := data.get("done_reason"), str) else None,
        )

    async def warm_up(self, timeout: float) -> None:
        """Load the model into VRAM without generating text."""
        body: dict[str, Any] = {"model": self._model, "prompt": "", "keep_alive": self._keep_alive}
        if self._num_ctx is not None:
            body["options"] = {"num_ctx": self._num_ctx}  # else the first call loads it again
        await self._post("/api/generate", body, timeout)

    async def unload(self, timeout: float) -> None:
        """Unload the model from VRAM (keep_alive 0), e.g. on shutdown."""
        await self._post("/api/generate", {"model": self._model, "keep_alive": 0}, timeout)


def _seen(task: asyncio.Future[None]) -> None:
    """A background load nobody waits for any more: its error is not lost as 'never retrieved';
    the next call starts a new load."""
    if not task.cancelled():
        task.exception()


def _int_or_none(value: object) -> int | None:
    return value if isinstance(value, int) else None
