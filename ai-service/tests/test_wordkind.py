"""A3205 (GWTL #54212): word kinds - one request for the new words of a text, remembered per model
and prompt version, only own_life passes, in doubt banned; no test word stands in the prompt."""

from __future__ import annotations

import asyncio
import json
import re
from pathlib import Path
from typing import Any

from glassworld_ai.llm.ollama import ChatMessage, ChatResult
from glassworld_ai.prompts import load_prompt
from glassworld_ai.safety import TextGuard
from glassworld_ai.wordkind import (
    KindMemory,
    WordInText,
    WordKinds,
    agreed,
    banned,
    kind_of,
    output_schema,
    parse,
)

ROOT = Path(__file__).resolve().parents[2]
TEMPLATE = load_prompt(ROOT / "prompts", "wordkind/kind", 1)
CASES = json.loads(
    (ROOT / "ai-service/testsets/wordkind/a3205.v1.json").read_text(encoding="utf-8")
)


ANSWERS = {
    "own_life": {"outside": False, "person": False, "touchable": False, "inner": True},
    "thing": {"outside": False, "person": False, "touchable": True, "inner": False},
    "elsewhere": {"outside": True, "person": False, "touchable": False, "inner": False},
}


class FakeClient:
    """Answers with fixed kinds by word (in the order the words were numbered)."""

    num_ctx: int | None = None  # A3268: no context size of its own, the prompt's

    def __init__(self, kinds: dict[str, str], model: str = "qwen-test", fail: bool = False) -> None:
        self._kinds = kinds
        self._model = model
        self._fail = fail
        self.calls: list[list[ChatMessage]] = []

    @property
    def model(self) -> str:
        return self._model

    async def chat(self, messages: list[ChatMessage], **_: Any) -> ChatResult:
        self.calls.append(messages)
        if self._fail:
            raise TimeoutError("slow")
        words = re.findall(r'^- "([^"]+)"', messages[1].content, flags=re.MULTILINE)
        answer = {w: ANSWERS[self._kinds[w]] for w in words if w in self._kinds}
        return ChatResult(json.dumps(answer), 12, 100, 10)


def _kinds(client: FakeClient, memory: KindMemory) -> WordKinds:
    return WordKinds(client=client, template=TEMPLATE, memory=memory)  # pyright: ignore[reportArgumentType]


def test_new_words_of_a_text_go_in_one_request_and_are_remembered(tmp_path: Path) -> None:
    client = FakeClient({"Mutter": "own_life", "Kaffee": "thing", "Polizei": "elsewhere"})
    memory = KindMemory(tmp_path / "word-kinds.json")
    kinds = _kinds(client, memory)
    words = [WordInText(w, f"Satz mit {w}.") for w in ("Mutter", "Kaffee", "Polizei")]
    asked = asyncio.run(kinds.ask("de", words, timeout=5))
    assert asked.kinds == {"mutter": "own_life", "kaffee": "thing", "polizei": "elsewhere"}
    assert len(client.calls) == 2  # GWTL #54277: two independent rounds
    asyncio.run(kinds.ask("de", words, timeout=5))
    assert len(client.calls) == 2  # remembered: no further request
    again = _kinds(FakeClient({}), KindMemory(tmp_path / "word-kinds.json"))
    assert again.known("de", ["Mutter", "Kaffee"]) == {"Mutter": "own_life", "Kaffee": "thing"}


def test_only_own_life_passes_and_a_missing_kind_is_banned() -> None:
    kinds = _kinds(FakeClient({}), KindMemory(None))
    assert kinds.passes("own_life")
    assert not kinds.passes("thing") and not kinds.passes("elsewhere") and not kinds.passes(None)


def test_another_model_or_prompt_version_asks_again(tmp_path: Path) -> None:
    path = tmp_path / "word-kinds.json"
    asyncio.run(
        _kinds(FakeClient({"Sohn": "thing"}), KindMemory(path)).ask(
            "de", [WordInText("Sohn", "Mein Sohn.")], 5
        )
    )
    other = FakeClient({"Sohn": "own_life"}, model="other-model")
    assert _kinds(other, KindMemory(path)).known("de", ["Sohn"]) == {"Sohn": None}
    asyncio.run(_kinds(other, KindMemory(path)).ask("de", [WordInText("Sohn", "Mein Sohn.")], 5))
    assert len(other.calls) == 2
    assert _kinds(FakeClient({}), KindMemory(path)).known("de", ["Sohn"]) == {"Sohn": "thing"}


def test_a_failed_request_remembers_nothing_and_bans(tmp_path: Path) -> None:
    memory = KindMemory(tmp_path / "word-kinds.json")
    asked = asyncio.run(
        _kinds(FakeClient({}, fail=True), memory).ask("de", [WordInText("Fest", "Ein Fest.")], 5)
    )
    assert asked.kinds == {} and asked.problem == "TimeoutError"
    assert not (tmp_path / "word-kinds.json").exists()


def test_an_answer_without_all_answers_leaves_the_word_unknown() -> None:
    words = [WordInText("Brauch", "Ein Brauch."), WordInText("Auto", "Ein Auto.")]
    raw = json.dumps({"Brauch": ANSWERS["own_life"], "Auto": {"outside": True}})
    kinds, problem = parse(raw, words)
    assert kinds == {"brauch": "own_life"} and problem == "1 word(s) without a kind"
    assert parse("not json", words) == ({}, "no JSON")


def test_the_kind_follows_the_four_answers_in_order_and_none_bans() -> None:
    def k(outside: bool, person: bool, touchable: bool, inner: bool) -> str | None:
        return kind_of(
            {"outside": outside, "person": person, "touchable": touchable, "inner": inner}
        )

    assert k(True, True, True, True) == "elsewhere"
    assert k(False, True, True, False) == "own_life"
    assert k(False, False, True, True) == "thing"
    assert k(False, False, False, True) == "own_life"
    assert k(False, False, False, False) == "elsewhere"  # in doubt: ban
    assert kind_of({"outside": False, "person": False, "touchable": False}) is None


def test_the_schema_asks_four_answers_per_word() -> None:
    schema = output_schema(["Sohn", "Auto"])
    assert schema["required"] == ["Sohn", "Auto"]
    assert schema["properties"]["Sohn"]["required"] == ["outside", "person", "touchable", "inner"]


def test_no_test_word_stands_in_the_prompt() -> None:
    """GWTL #54212-3: the prompt describes the classes; it never lists the test set's words."""
    prompt = (TEMPLATE.system + TEMPLATE.user).casefold()
    found = [
        c["word"]
        for c in CASES["cases"]
        if re.search(rf"\b{re.escape(c['word'].casefold())}s?\b", prompt)
    ]
    assert found == []


def test_the_test_set_holds_back_a_third_and_enough_words_from_elsewhere() -> None:
    cases = CASES["cases"]
    for locale in ("de", "en"):
        mine = [c for c in cases if c["locale"] == locale]
        assert sum(c["expect"] == "elsewhere" for c in mine) >= 20
        assert sum(c["expect"] == "own_life" for c in mine) >= 20
        held = sum(c["part"] == "holdout" for c in mine)
        assert abs(held - len(mine) / 3) <= 1


def test_the_guard_still_blocks_every_case_even_when_all_its_words_pass() -> None:
    """GWTL #54212-5 with the existing guard test set (tests/safety/cases.json): the word kinds
    only narrow the word check; a text the guard blocks stays blocked whatever its words are."""
    guard = TextGuard.from_file(ROOT / "content/safety/rules.json")
    cases = json.loads((ROOT / "tests/safety/cases.json").read_text(encoding="utf-8"))["cases"]
    blocking = [c for c in cases if c["expect"] == "block" and c["stage"] == "prefilter"]
    assert len(blocking) >= 10
    for case in blocking:
        words = re.findall(r"\w+", case["text"])
        assert banned(words, dict.fromkeys(words, "own_life"), TEMPLATE) == []
        assert not guard.check(case["text"]).allowed, case["id"]


def test_unknown_words_ban_unless_their_kind_passes() -> None:
    kinds = {"Mutter": "own_life", "Kaffee": "thing", "Polizei": "elsewhere"}
    assert banned(["Mutter", "Kaffee", "Polizei", "Neu"], kinds, TEMPLATE) == [
        "Kaffee",
        "Polizei",
        "Neu",
    ]


def test_a_word_passes_only_if_every_round_lets_it_pass() -> None:
    rounds = [
        {"fest": "own_life", "ostern": "own_life", "strom": "own_life", "sohn": "own_life"},
        {"fest": "own_life", "ostern": "elsewhere", "strom": "thing"},
    ]
    assert agreed(rounds, ["fest", "ostern", "strom", "sohn"], TEMPLATE) == {
        "fest": "own_life",
        "ostern": "elsewhere",
        "strom": "thing",
    }  # sohn: no answer in round 2 - stays unknown (banned, asked again)


def test_the_second_round_sees_the_words_in_another_order() -> None:
    client = FakeClient({"Mutter": "own_life", "Kaffee": "thing"})
    words = [WordInText("Mutter", "Mutter."), WordInText("Kaffee", "Kaffee.")]
    asyncio.run(_kinds(client, KindMemory(None)).ask("de", words, timeout=5))
    first, second = (c[1].content for c in client.calls)
    assert first.index("Mutter") < first.index("Kaffee")
    assert second.index("Kaffee") < second.index("Mutter")


def test_the_answers_of_every_round_are_kept_for_measuring() -> None:
    """GWTL #54336 no. 2: the measurement shows each question per round, not only the kind."""
    client = FakeClient({"Mutter": "own_life", "Kaffee": "thing"})
    words = [WordInText("Mutter", "Mutter."), WordInText("Kaffee", "Kaffee.")]
    asked = asyncio.run(_kinds(client, KindMemory(None)).ask("de", words, timeout=5))
    assert len(asked.answers) == 2
    for answers in asked.answers:
        assert answers["mutter"] == ANSWERS["own_life"]
        assert answers["kaffee"] == ANSWERS["thing"]


def test_the_measurement_leaves_out_world_and_noted_words_and_lists_leaks() -> None:
    """GWTL #54365: thing 100 % banned, elsewhere >= 97 %, own_life >= 95 %; leaks are listed."""
    from glassworld_ai.wordkind_check import DEFAULT_CASES, load_cases, score

    assert not any(c["word"].lower() == "winter" for c in load_cases(DEFAULT_CASES, "all"))
    cases = [
        {"id": "a", "word": "Mutter", "expect": "own_life"},
        {"id": "b", "word": "Auto", "expect": "elsewhere"},
        {"id": "c", "word": "Kaffee", "expect": "thing"},
        {"id": "d", "word": "feast", "expect": "own_life", "note": "also a meal"},
    ]
    runs = [{"a": "own_life", "b": "elsewhere", "c": "thing", "d": "thing"} for _ in range(97)]
    runs += [{"a": "own_life", "b": "own_life", "c": "thing", "d": "thing"} for _ in range(3)]
    result = score(cases, runs, {"own_life"})
    assert result["accepted"]  # 97 % banned; the noted word is not in the rates
    assert result["leaks"] == {"b": 3}  # listed: more than one run is a known weakness
    assert "own_life" in result["rates"] and result["rates"]["own_life"]["total"] == 100
    runs.append({"a": "own_life", "b": "own_life", "c": "thing", "d": "thing"})
    assert not score(cases, runs, {"own_life"})["accepted"]  # 96 of 101 banned
    runs = [{"a": "own_life", "b": "elsewhere", "c": "own_life"}]
    assert not score(cases, runs, {"own_life"})["accepted"]  # a thing never passes


FEST_INNER = {"outside": False, "person": False, "touchable": False, "inner": True}
FEST_TOUCH = {"outside": False, "person": False, "touchable": True, "inner": False}


def test_thing_bans_only_when_every_round_says_touchable() -> None:
    """GWTL #54365: one round touchable, the other inner, none outside -> own_life."""
    rounds = [{"fest": "own_life"}, {"fest": "thing"}]
    answers = [{"fest": FEST_INNER}, {"fest": FEST_TOUCH}]
    assert agreed(rounds, ["fest"], TEMPLATE, answers) == {"fest": "own_life"}
    assert agreed(rounds, ["fest"], TEMPLATE) == {"fest": "thing"}  # without answers: in doubt ban
    both = [{"fest": FEST_TOUCH}, {"fest": FEST_TOUCH}]
    assert agreed([{"fest": "thing"}] * 2, ["fest"], TEMPLATE, both) == {"fest": "thing"}


def test_outside_or_a_person_against_touchable_still_bans() -> None:
    outside = {"outside": True, "person": False, "touchable": False, "inner": True}
    rounds = [{"w": "elsewhere"}, {"w": "thing"}]
    assert agreed(rounds, ["w"], TEMPLATE, [{"w": outside}, {"w": FEST_TOUCH}]) == {
        "w": "elsewhere"
    }
    touch_out = {"outside": True, "person": False, "touchable": True, "inner": False}
    rounds = [{"w": "own_life"}, {"w": "elsewhere"}]
    assert agreed(rounds, ["w"], TEMPLATE, [{"w": FEST_INNER}, {"w": touch_out}]) == {
        "w": "elsewhere"
    }
    person = {"outside": False, "person": True, "touchable": False, "inner": False}
    rounds = [{"w": "own_life"}, {"w": "thing"}]
    assert agreed(rounds, ["w"], TEMPLATE, [{"w": person}, {"w": FEST_TOUCH}]) == {"w": "thing"}


def test_asking_applies_the_touchable_rule() -> None:
    class Flip(FakeClient):
        async def chat(self, messages: list[ChatMessage], **_: Any) -> ChatResult:
            self.calls.append(messages)
            answer = FEST_INNER if len(self.calls) == 1 else FEST_TOUCH
            return ChatResult(json.dumps({"Fest": answer}), 12, 100, 10)

    asked = asyncio.run(
        _kinds(Flip({}), KindMemory(None)).ask("de", [WordInText("Fest", "Ein Fest.")], timeout=5)
    )
    assert asked.kinds == {"fest": "own_life"}


BLANK = {"outside": False, "person": False, "touchable": False, "inner": False}
OUTSIDE = {"outside": True, "person": False, "touchable": False, "inner": False}


class Rounds(FakeClient):
    """Answers each round with the next of ``per_round`` for every word asked."""

    def __init__(self, per_round: list[dict[str, bool]]) -> None:
        super().__init__({})
        self._per_round = per_round

    async def chat(self, messages: list[ChatMessage], **_: Any) -> ChatResult:
        self.calls.append(messages)
        words = re.findall(r'^- "([^"]+)"', messages[1].content, flags=re.MULTILINE)
        answer = self._per_round[(len(self.calls) - 1) % len(self._per_round)]
        return ChatResult(json.dumps({w: answer for w in words}), 12, 100, 10)


HOCHZEIT = [WordInText("Hochzeit", "Wir feiern die Hochzeit.")]


def test_an_open_word_is_asked_again_and_after_the_fifth_time_banned(tmp_path: Path) -> None:
    """GWTL #54393: one round inner, one all false, none outside - banned now, asked again; at
    most max_asks (5) questions, then remembered as banned."""
    assert TEMPLATE.settings["max_asks"] == 5
    path = tmp_path / "kinds.json"
    client = Rounds([FEST_INNER, BLANK])

    def said(n: int) -> list[WordInText]:  # another sentence each time (GWTL #54423)
        return [WordInText("Hochzeit", f"Wir feiern die Hochzeit zum {n}. Mal.")]

    for n in range(1, 5):
        asked = asyncio.run(_kinds(client, KindMemory(path)).ask("de", said(n), timeout=5))
        assert asked.open == ("hochzeit",) and asked.kinds == {}  # banned, not remembered
        assert (
            KindMemory(path).asked(_kinds(client, KindMemory(path)).binding, "de", "Hochzeit") == n
        )
    asked = asyncio.run(_kinds(client, KindMemory(path)).ask("de", said(5), timeout=5))
    assert asked.open == () and asked.kinds == {"hochzeit": "elsewhere"}  # the fifth: final
    calls = len(client.calls)
    asked = asyncio.run(_kinds(client, KindMemory(path)).ask("de", said(6), timeout=5))
    assert len(client.calls) == calls and asked.kinds == {}  # remembered: not asked again
    memory = KindMemory(path)
    assert memory.get(_kinds(client, memory).binding, "de", "Hochzeit") == "elsewhere"
    assert memory.asked(_kinds(client, memory).binding, "de", "Hochzeit") == 0


def test_outside_in_one_round_or_twice_all_false_is_final(tmp_path: Path) -> None:
    for per_round in ([FEST_INNER, OUTSIDE], [BLANK, BLANK]):
        memory = KindMemory(tmp_path / f"{len(per_round)}-{per_round[1]['outside']}.json")
        asked = asyncio.run(_kinds(Rounds(per_round), memory).ask("de", HOCHZEIT, timeout=5))
        assert asked.open == () and asked.kinds == {"hochzeit": "elsewhere"}


def test_the_open_count_survives_a_restart_and_old_files_stay_readable(tmp_path: Path) -> None:
    path = tmp_path / "kinds.json"
    client = Rounds([BLANK, FEST_INNER])
    asyncio.run(_kinds(client, KindMemory(path)).ask("de", HOCHZEIT, timeout=5))
    data = json.loads(path.read_text(encoding="utf-8"))
    binding = _kinds(client, KindMemory(None)).binding
    assert data["_open"][binding]["de"] == {"hochzeit": 1}
    old = tmp_path / "old.json"
    old.write_text(json.dumps({binding: {"de": {"mutter": "own_life"}}}), encoding="utf-8")
    memory = KindMemory(old)
    assert memory.get(binding, "de", "Mutter") == "own_life"
    assert memory.asked(binding, "de", "Mutter") == 0
