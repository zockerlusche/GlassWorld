"""A3268 c) (GWTL #55815, L12132): a call cut off while the model loads stopped the loading, and the
next call began again - from disk 25 s, far past a conversation's 8 s. With a loader the client
loads in the background: a call that finds the model not loaded waits for one shared load at most
until its own deadline; the load itself goes on for the next call."""

from __future__ import annotations

import asyncio
import json
from pathlib import Path
from typing import Any

import httpx
import pytest

from glassworld_ai.llm.ollama import ChatMessage, OllamaClient

SRC = Path(__file__).resolve().parents[1] / "src" / "glassworld_ai"

ANSWER = {"message": {"role": "assistant", "content": "{}"}}


class Ollama:
    """A fake Ollama with a loaded model or none; /api/ps tells which."""

    def __init__(self, loaded_ctx: int | None) -> None:
        self.loaded_ctx = loaded_ctx
        self.paths: list[str] = []

    def transport(self) -> httpx.MockTransport:
        def handle(request: httpx.Request) -> httpx.Response:
            self.paths.append(request.url.path)
            if request.url.path == "/api/ps":
                models = (
                    [
                        {
                            "name": "qwen3.5:9b",
                            "model": "qwen3.5:9b",
                            "context_length": self.loaded_ctx,
                        }
                    ]
                    if self.loaded_ctx is not None
                    else []
                )
                return httpx.Response(200, json={"models": models})
            body: dict[str, Any] = json.loads(request.content)
            assert body["options"]["num_ctx"] == 5120
            return httpx.Response(200, json=ANSWER)

        return httpx.MockTransport(handle)


def _client(ollama: Ollama, http: httpx.AsyncClient) -> OllamaClient:
    return OllamaClient("http://ollama.test", "qwen3.5:9b", http, "30m", num_ctx=5120)


async def _chat(client: OllamaClient, timeout: float) -> None:
    await client.chat(
        [ChatMessage("user", "hi")], schema={}, seed=1, temperature=0, num_ctx=5120, timeout=timeout
    )


def test_without_a_loader_the_client_calls_as_before() -> None:
    ollama = Ollama(None)

    async def scenario() -> None:
        async with httpx.AsyncClient(transport=ollama.transport()) as http:
            await _chat(_client(ollama, http), 5)

    asyncio.run(scenario())
    assert ollama.paths == ["/api/chat"]


def test_a_loaded_model_is_called_at_once() -> None:
    ollama = Ollama(5120)
    loads: list[int] = []

    async def scenario() -> None:
        async with httpx.AsyncClient(transport=ollama.transport()) as http:
            client = _client(ollama, http)

            async def load() -> None:
                loads.append(1)

            client.load_with(load)
            await _chat(client, 5)

    asyncio.run(scenario())
    assert (ollama.paths, loads) == (["/api/ps", "/api/chat"], [])


@pytest.mark.parametrize("loaded_ctx", [None, 4096])
def test_a_model_not_loaded_or_with_another_size_is_loaded_first(loaded_ctx: int | None) -> None:
    ollama = Ollama(loaded_ctx)
    loads: list[int] = []

    async def scenario() -> None:
        async with httpx.AsyncClient(transport=ollama.transport()) as http:
            client = _client(ollama, http)

            async def load() -> None:
                loads.append(1)
                ollama.loaded_ctx = 5120

            client.load_with(load)
            await _chat(client, 5)
            await _chat(client, 5)

    asyncio.run(scenario())
    assert loads == [1]
    assert ollama.paths == ["/api/ps", "/api/chat", "/api/ps", "/api/chat"]


def test_a_deadline_never_cuts_off_the_load_and_waiting_calls_share_it() -> None:
    """L12132 (3): cut off after 2 s, Ollama dropped the half loaded model. Now the call gives up
    as one that ran out of time; the one load goes on and serves the next call."""
    ollama = Ollama(None)
    loads: list[int] = []

    async def scenario() -> None:
        done = asyncio.Event()
        async with httpx.AsyncClient(transport=ollama.transport()) as http:
            client = _client(ollama, http)

            async def load() -> None:
                loads.append(1)
                await asyncio.sleep(0.3)
                ollama.loaded_ctx = 5120
                done.set()

            client.load_with(load)
            with pytest.raises(httpx.TimeoutException):
                await _chat(client, 0.05)
            with pytest.raises(httpx.TimeoutException):
                await _chat(client, 0.05)  # joins the same load, starts none
            await asyncio.wait_for(done.wait(), 2)
            await _chat(client, 5)

    asyncio.run(scenario())
    assert loads == [1]
    assert ollama.paths[-2:] == ["/api/ps", "/api/chat"]
    assert ollama.paths.count("/api/chat") == 1


def test_a_failed_load_is_tried_again_by_the_next_call() -> None:
    ollama = Ollama(None)
    loads: list[int] = []

    async def scenario() -> None:
        async with httpx.AsyncClient(transport=ollama.transport()) as http:
            client = _client(ollama, http)

            async def load() -> None:
                loads.append(1)
                if len(loads) == 1:
                    raise httpx.ConnectError("not yet")
                ollama.loaded_ctx = 5120

            client.load_with(load)
            with pytest.raises(httpx.ConnectError):
                await _chat(client, 5)
            await _chat(client, 5)

    asyncio.run(scenario())
    assert loads == [1, 1]


def test_many_waiting_calls_share_one_load() -> None:
    """GWTL #55817 (3): exactly one load per model, also with several calls at once."""
    ollama = Ollama(None)
    loads: list[int] = []

    async def scenario() -> None:
        async with httpx.AsyncClient(transport=ollama.transport()) as http:
            client = _client(ollama, http)

            async def load() -> None:
                loads.append(1)
                await asyncio.sleep(0.1)
                ollama.loaded_ctx = 5120

            client.load_with(load)
            await asyncio.gather(*(_chat(client, 5) for _ in range(4)))

    asyncio.run(scenario())
    assert loads == [1] and ollama.paths.count("/api/chat") == 4


def test_while_the_night_keeps_the_model_unloaded_no_load_starts() -> None:
    """GWTL #55817 (2): images or sound have the card - the call goes on as before (no load, no
    look at Ollama's list), into its own deadline."""
    ollama = Ollama(None)
    loads: list[int] = []

    async def scenario() -> None:
        async with httpx.AsyncClient(transport=ollama.transport()) as http:
            client = _client(ollama, http)

            async def load() -> None:
                loads.append(1)

            client.load_with(load, may_load=lambda: False)
            await _chat(client, 5)

    asyncio.run(scenario())
    assert (loads, ollama.paths) == ([], ["/api/chat"])


def test_the_service_end_cancels_a_load_still_running() -> None:
    """GWTL #55817 (4)."""
    ollama = Ollama(None)
    state: list[str] = []

    async def scenario() -> None:
        async with httpx.AsyncClient(transport=ollama.transport()) as http:
            client = _client(ollama, http)

            async def load() -> None:
                state.append("loading")
                try:
                    await asyncio.sleep(30)
                except asyncio.CancelledError:
                    state.append("cancelled")
                    raise

            client.load_with(load)
            with pytest.raises(httpx.TimeoutException):
                await _chat(client, 0.05)
            await client.close()

    asyncio.run(scenario())
    assert state == ["loading", "cancelled"]


def test_the_service_loads_only_through_the_residency() -> None:
    """GWTL #55817 (1): the background load is residency.ensure - its budget and never-together
    models -, never a load of its own; and never while the planner blocks the language model."""
    source = (SRC / "app.py").read_text(encoding="utf-8")
    start = source.index("ollama.load_with(")
    call = source[start : source.index("\n            )", start)]
    assert "residency.ensure(ollama.model)" in call
    assert "language_model_blocked()" in call
    assert "warm_up" not in call
    assert source.count("load_with(") == 1
