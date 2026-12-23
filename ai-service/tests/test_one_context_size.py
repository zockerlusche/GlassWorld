"""A3268 (GWTL #55714 b): every call to the language model uses one context size. Ollama loads the
model again when num_ctx changes, so a warm-up without it, a residency load without it or the word
question's own 2048 each threw the loaded model out and the next decision or reply loaded it again,
under the 8-second deadline of a conversation."""

from __future__ import annotations

import ast
import asyncio
import json
from pathlib import Path
from typing import Any

import httpx

from glassworld_ai.config import load_settings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.residency import OllamaDriver
from glassworld_ai.wordkind import KindMemory, WordInText, WordKinds

REPO = Path(__file__).resolve().parents[2]
SRC = REPO / "ai-service" / "src" / "glassworld_ai"
# GWTL #55815 (2): the service and every measurement tool
CODE = [*sorted(SRC.rglob("*.py")), *sorted((REPO / "tools").rglob("*.py"))]
SETTINGS = load_settings(REPO / "ai-service" / "config.toml")
CTX = SETTINGS.num_ctx


def _bodies(scenario: Any) -> list[tuple[str, dict[str, Any]]]:
    seen: list[tuple[str, dict[str, Any]]] = []

    def handle(request: httpx.Request) -> httpx.Response:
        body: dict[str, Any] = json.loads(request.content)
        seen.append((request.url.path, body))
        if request.url.path == "/api/chat":
            words = [w for w in body["format"].get("properties", {})]
            return httpx.Response(
                200, json={"message": {"content": json.dumps(dict.fromkeys(words, "a thing"))}}
            )
        return httpx.Response(200, json={"done": True})

    async def run() -> None:
        async with httpx.AsyncClient(transport=httpx.MockTransport(handle)) as http:
            await scenario(http)

    asyncio.run(run())
    return seen


def test_the_warm_up_loads_with_the_context_size_of_the_calls() -> None:
    async def scenario(http: httpx.AsyncClient) -> None:
        client = OllamaClient("http://ollama.test", "qwen3.5:9b", http, "30m", num_ctx=CTX)
        await client.warm_up(timeout=5)

    [(path, body)] = _bodies(scenario)
    assert path == "/api/generate" and body["options"] == {"num_ctx": CTX}


def test_the_residency_loads_with_the_context_size_of_the_calls() -> None:
    """The night unloads the model and the residency loads it again (OllamaDriver)."""

    async def scenario(http: httpx.AsyncClient) -> None:
        await OllamaDriver("http://ollama.test", http, "30m", CTX).load("qwen3.5:9b")

    [(path, body)] = _bodies(scenario)
    assert path == "/api/generate" and body["options"] == {"num_ctx": CTX}


def test_the_word_question_asks_with_the_context_size_of_the_model_not_its_own() -> None:
    """kind.v1 keeps its released num_ctx = 2048; it is no longer read while the client has one."""
    template = load_prompt(REPO / "prompts", "wordkind/kind", 1)
    assert template.settings["num_ctx"] == 2048 != CTX

    async def scenario(http: httpx.AsyncClient) -> None:
        client = OllamaClient("http://ollama.test", "qwen3.5:9b", http, "30m", num_ctx=CTX)
        kinds = WordKinds(client=client, template=template, memory=KindMemory(None))
        await kinds.ask("de", [WordInText("Hochzeit", "Wir feiern die Hochzeit.")], timeout=5)

    chats = [body for path, body in _bodies(scenario) if path == "/api/chat"]
    assert chats and {body["options"]["num_ctx"] for body in chats} == {CTX}


def _keyword_values(tree: ast.AST, name: str) -> list[tuple[int, str]]:
    return [
        (node.lineno, ast.unparse(keyword.value))
        for node in ast.walk(tree)
        if isinstance(node, ast.Call)
        for keyword in node.keywords
        if keyword.arg == name
    ]


# Where a num_ctx may come from: the service's one setting, a parameter handed through, or the
# client that carries it (the prompt's own value only as the fallback of a client without one).
ALLOWED = {
    "settings.num_ctx",
    "self._settings.num_ctx",
    "num_ctx",
    "self._num_ctx",
    "self._client.num_ctx or int(settings.get('num_ctx', 2048))",
}


def test_no_call_sends_a_context_size_of_its_own() -> None:
    """The guard: a new call with another num_ctx (a number, a prompt setting) fails here."""
    found = [
        f"{path.relative_to(REPO)}:{line}: num_ctx={value}"
        for path in CODE
        for line, value in _keyword_values(ast.parse(path.read_text(encoding="utf-8")), "num_ctx")
        if value not in ALLOWED
    ]
    assert found == []


def test_every_ollama_client_and_driver_of_the_service_and_tools_knows_the_size() -> None:
    """Built without num_ctx the warm-up loads with Ollama's default and the first call again."""
    missing = [
        f"{path.relative_to(REPO)}:{node.lineno}"
        for path in CODE
        for node in ast.walk(ast.parse(path.read_text(encoding="utf-8")))
        if isinstance(node, ast.Call)
        and ast.unparse(node.func) in ("OllamaClient", "OllamaDriver")
        and not any(k.arg == "num_ctx" for k in node.keywords)
        and len(node.args) < (6 if ast.unparse(node.func) == "OllamaClient" else 4)
    ]
    assert missing == []


def test_no_released_prompt_but_the_word_question_names_a_context_size() -> None:
    """kind.v1's 2048 is the only one and is not read (see above); a new prompt must not add one."""
    named = sorted(
        str(p.relative_to(REPO)).replace("\\", "/")
        for p in (REPO / "prompts").rglob("*.toml")
        if "num_ctx" in p.read_text(encoding="utf-8")
    )
    assert named == ["prompts/wordkind/kind.v1.toml"]


def _bodies_without_size(path: Path) -> list[str]:
    """Dict literals that are an Ollama request body (a model and a prompt or messages) inside a
    function that never names num_ctx. An unload ({model, keep_alive: 0}) has no prompt."""
    tree = ast.parse(path.read_text(encoding="utf-8"))
    found: list[str] = []
    for function in ast.walk(tree):
        if not isinstance(function, (ast.FunctionDef, ast.AsyncFunctionDef)):
            continue
        if "num_ctx" in ast.unparse(function):
            continue
        for node in ast.walk(function):
            if isinstance(node, ast.Dict):
                keys = {k.value for k in node.keys if isinstance(k, ast.Constant)}
                if "model" in keys and keys & {"prompt", "messages"}:
                    found.append(f"{path.relative_to(REPO)}:{node.lineno} ({function.name})")
    return found


def test_every_direct_generate_or_chat_body_carries_the_size() -> None:
    """GWTL #55884: the first start's benchmark posted /api/generate without num_ctx (loaded with
    4096, the first real call loaded again) - a body built by hand is found here too, in tools/."""
    assert [hit for path in CODE for hit in _bodies_without_size(path)] == []
