"""A3205 PR 2 (decide v28, D4694 no. 4): behind the word check of a thought the word kinds - a
word the check does not know passes when the local model sorted it into own_life; one not judged
yet is judged in the background (lowest queue priority, never while the night keeps the language
model unloaded) and the thought is left out as before. The prompt text is v27's."""

from __future__ import annotations

import asyncio
import json
import re
import time
from pathlib import Path
from typing import Any

import httpx
from test_thoughts import REQUEST

from glassworld_ai.calllog import CallLog
from glassworld_ai.config import Settings
from glassworld_ai.decider.backends import ModelSettings, OllamaDecider
from glassworld_ai.grounding import word_kinds
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.wordkind import KindMemory, LaterKinds, WordInText, WordKinds
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
OWN = {"outside": False, "person": False, "touchable": False, "inner": True}
THING = {"outside": False, "person": False, "touchable": True, "inner": False}


def test_v28_is_v27_with_word_kinds_behind_the_check() -> None:
    v27 = load_prompt(PROMPTS, "decider/decide", 27)
    v28 = load_prompt(PROMPTS, "decider/decide", 28)
    assert v28.system == v27.system and v28.user == v27.user
    assert word_kinds(v27.settings) is None
    assert word_kinds(v28.settings) == ("wordkind/kind", 1)
    rest = {k: v for k, v in v28.settings["grounding"].items() if not k.startswith("word_kinds")}
    assert rest == v27.settings["grounding"]
    assert {k: v for k, v in v28.settings.items() if k != "grounding"} == {
        k: v for k, v in v27.settings.items() if k != "grounding"
    }


class Model:
    """One fake Ollama for the decider and the word kinds: thoughts in turn, kinds by word."""

    def __init__(self, thoughts: list[str], kinds: dict[str, dict[str, bool]]) -> None:
        self.thoughts = list(thoughts)
        self.kinds = kinds
        self.kind_calls = 0

    def __call__(self, request: httpx.Request) -> httpx.Response:
        body = json.loads(request.content)
        system = body["messages"][0]["content"]
        if "You sort words" in system:
            self.kind_calls += 1
            words = re.findall(r'^- "([^"]+)"', body["messages"][1]["content"], flags=re.M)
            content = json.dumps({w: self.kinds[w] for w in words if w in self.kinds})
        else:
            thought = self.thoughts.pop(0)
            content = json.dumps(
                {"rationale": "x", "option_id": "o1", "expression": None, "thought": thought}
            )
        return httpx.Response(200, json={"message": {"role": "assistant", "content": content}})


def _decider(
    settings: Settings, model: Model, version: int, memory: Path, may_run: bool = True
) -> tuple[OllamaDecider, LaterKinds]:
    client = OllamaClient(
        "http://ollama.test",
        "qwen3.5:9b",
        httpx.AsyncClient(transport=httpx.MockTransport(model)),
        keep_alive="5m",
    )
    queue = ModelQueue(8)
    kinds = LaterKinds(
        WordKinds(
            client=client,
            template=load_prompt(PROMPTS, "wordkind/kind", 1),
            memory=KindMemory(memory),
        ),
        queue,
        may_run=lambda: may_run,
    )
    decider = OllamaDecider(
        client=client,
        queue=queue,
        template=load_prompt(PROMPTS, "decider/decide", version),
        vocab=Vocabulary.load(settings.content_dir / "vocabulary"),
        settings=ModelSettings(temperature=0.7, num_ctx=8192, char_budget=6000, max_retries=0),
        log=CallLog(settings.log_dir / "decider.jsonl"),
        texts=TextCatalog.load(settings.content_dir / "i18n"),
        kinds=kinds,
    )
    return decider, kinds


def _said(decider: OllamaDecider, kinds: LaterKinds, rounds: int) -> list[str | None]:
    async def run() -> list[str | None]:
        out: list[str | None] = []
        for _ in range(rounds):
            request = DecisionRequest.model_validate(REQUEST)
            answer = await decider.decide(request, time.monotonic() + 60)
            out.append(answer.thought.text if answer.thought else None)
            await kinds.settled()
        return out

    return asyncio.run(run())


def test_an_own_life_word_passes_after_it_was_judged(settings: Settings, tmp_path: Path) -> None:
    model = Model(["Ich vermisse meine Mutter.", "Wo ist meine Mutter?"], {"Mutter": OWN})
    decider, kinds = _decider(settings, model, 28, tmp_path / "kinds.json")
    first, second = _said(decider, kinds, 2)
    assert first is None  # not judged yet: left out as before, judged in the background
    assert second == "Wo ist meine Mutter?"
    assert model.kind_calls == 2  # two rounds, once
    data = json.loads((tmp_path / "kinds.json").read_text(encoding="utf-8"))
    assert data["qwen3.5:9b|wordkind/kind.v1"]["de"] == {"mutter": "own_life"}


def test_a_thing_stays_banned_and_is_not_asked_again(settings: Settings, tmp_path: Path) -> None:
    model = Model(["Ich will Kaffee.", "Noch mehr Kaffee."], {"Kaffee": THING})
    decider, kinds = _decider(settings, model, 28, tmp_path / "kinds.json")
    assert _said(decider, kinds, 2) == [None, None]
    assert model.kind_calls == 2  # judged once, remembered as thing


def test_v27_never_asks_for_word_kinds(settings: Settings, tmp_path: Path) -> None:
    model = Model(["Ich vermisse meine Mutter.", "Wo ist meine Mutter?"], {"Mutter": OWN})
    decider, kinds = _decider(settings, model, 27, tmp_path / "kinds.json")
    assert _said(decider, kinds, 2) == [None, None]
    assert model.kind_calls == 0


def test_nothing_is_judged_while_the_language_model_is_blocked(
    settings: Settings, tmp_path: Path
) -> None:
    model = Model(["Ich vermisse meine Mutter.", "Wo ist meine Mutter?"], {"Mutter": OWN})
    decider, kinds = _decider(settings, model, 28, tmp_path / "kinds.json", may_run=False)
    assert _said(decider, kinds, 2) == [None, None]
    assert model.kind_calls == 0


def test_an_open_word_is_not_asked_again_in_the_same_sentence(tmp_path: Path) -> None:
    """GWTL #54423: temperature 0 and a fixed seed give the same answer for the same sentence -
    asking again only helps with another sentence, so the same sentence does not count."""
    blank = {"outside": False, "person": False, "touchable": False, "inner": False}

    class Rounds:
        model = "qwen-test"
        num_ctx: int | None = None  # A3268

        def __init__(self) -> None:
            self.calls = 0

        async def chat(self, messages: list[Any], **_: Any) -> Any:
            from glassworld_ai.llm.ollama import ChatResult

            self.calls += 1
            words = re.findall(r'^- "([^"]+)"', messages[1].content, flags=re.M)
            answer = OWN if self.calls % 2 else blank
            return ChatResult(json.dumps({w: answer for w in words}), 12, 100, 10)

    client = Rounds()
    path = tmp_path / "kinds.json"
    kinds = WordKinds(
        client=client,  # pyright: ignore[reportArgumentType]
        template=load_prompt(PROMPTS, "wordkind/kind", 1),
        memory=KindMemory(path),
    )
    same = [WordInText("Hochzeit", "Wir feiern die Hochzeit.")]
    asked = asyncio.run(kinds.ask("de", same, timeout=5))
    assert asked.open == ("hochzeit",) and client.calls == 2
    again = WordKinds(
        client=client,  # pyright: ignore[reportArgumentType]
        template=load_prompt(PROMPTS, "wordkind/kind", 1),
        memory=KindMemory(path),
    )
    assert asyncio.run(again.ask("de", same, timeout=5)).open == ()
    assert client.calls == 2  # the same sentence: not asked, not counted (survives a restart)
    other = [WordInText("Hochzeit", "Bald ist die Hochzeit.")]
    assert asyncio.run(again.ask("de", other, timeout=5)).open == ("hochzeit",)
    assert client.calls == 4
    assert KindMemory(path).asked(again.binding, "de", "Hochzeit") == 2


def test_a_failed_word_question_bans_remembers_nothing_and_never_reaches_the_game(
    settings: Settings, tmp_path: Path
) -> None:
    """GWTL #54437 (4): the model gone or failing in the middle of a word question - the thought
    is left out as before, nothing is remembered, the decision itself comes."""

    class Failing(Model):
        def __call__(self, request: httpx.Request) -> httpx.Response:
            if "You sort words" in json.loads(request.content)["messages"][0]["content"]:
                self.kind_calls += 1
                return httpx.Response(500, json={"error": "model not found"})
            return super().__call__(request)

    model = Failing(["Ich vermisse meine Mutter.", "Wo ist meine Mutter?"], {"Mutter": OWN})
    decider, kinds = _decider(settings, model, 28, tmp_path / "kinds.json")
    assert _said(decider, kinds, 2) == [None, None]
    assert model.kind_calls >= 2 and kinds.failures == 2  # asked again with the second thought
    assert not (tmp_path / "kinds.json").exists()


def test_without_the_file_setting_the_kinds_stay_in_memory(monkeypatch: Any) -> None:
    """GWTL #54437 (5): the game sets GW_AI_WORDKIND_FILE in its user folder; without it the
    service keeps the kinds in memory only (nothing written next to the program)."""
    from glassworld_ai.config import load_settings

    monkeypatch.delenv("GW_AI_WORDKIND_FILE", raising=False)
    assert load_settings(REPO / "ai-service" / "config.toml").wordkind_file is None
    monkeypatch.setenv("GW_AI_WORDKIND_FILE", str(REPO / "x" / "wordkinds.json"))
    assert load_settings(REPO / "ai-service" / "config.toml").wordkind_file == (
        REPO / "x" / "wordkinds.json"
    )
