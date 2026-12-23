"""Word kinds for the word check (A3205, D4694 no. 4, GWTL #54212).

A sentence check that does not know a noun asks the local model once what it names: a ``thing``
(object, food, material, plant, animal, built place), something from ``elsewhere`` (a modern or
foreign society: technology, institution, holiday, brand, real names) or something of their
``own_life`` (kinship, feeling, custom, belief, quarrel, story, time). Only the kinds the prompt
lets pass (``own_life``) go through; everything else, and every word without a clear answer, is
banned as before (in doubt: ban).

There is no shipped list: the answers are learned on the player's machine and remembered in a
file, bound to the model and the prompt version, so a better prompt or another model asks again
and an old misjudgement does not stay forever. Several new words of one text go into ONE
request. The core never sees any of this: the check is on the proposal side only.
"""

from __future__ import annotations

import asyncio
import hashlib
import json
import os
import time
from collections.abc import Callable, Mapping, Sequence
from dataclasses import dataclass
from pathlib import Path
from typing import Any, cast

from glassworld_ai.llm.ollama import ChatMessage, OllamaClient
from glassworld_ai.prompts import PromptTemplate
from glassworld_ai.queue import (
    DeadlineExpiredError,
    ModelQueue,
    Priority,
    QueueClosedError,
    QueueFullError,
)

KINDS = ("thing", "elsewhere", "own_life")


@dataclass(frozen=True)
class WordInText:
    """A noun the check does not know and the sentence it stood in."""

    word: str
    sentence: str


@dataclass(frozen=True)
class Asked:
    """One request to the model: the kinds it gave (only valid ones) and what it cost; ``answers``
    holds, per round, each word's answers as given (for measuring only, GWTL #54336)."""

    kinds: dict[str, str]
    latency_ms: int
    problem: str | None = None
    answers: tuple[dict[str, dict[str, bool]], ...] = ()
    open: tuple[str, ...] = ()  # banned now, not remembered, asked again (GWTL #54393)


def key(word: str) -> str:
    """The remembered form of a word: lower case, no surrounding punctuation."""
    return word.strip(" .,;:!?\"'()[]").casefold()


def passes(kind: str | None, template: PromptTemplate) -> bool:
    """True if a word of this kind may stand in a text although the check does not know it.
    A missing kind (not asked yet, no answer) never passes."""
    allowed = template.settings.get("passes", ["own_life"])
    return kind is not None and kind in allowed


def banned(
    unknown: Sequence[str], kinds: Mapping[str, str | None], template: PromptTemplate
) -> list[str]:
    """The unknown nouns that still ban a text: every one whose kind does not pass (not asked
    yet, no answer, thing, elsewhere). This only narrows the word check; the content guard runs
    on the whole text as before and is never replaced by it (GWTL #54212-5)."""
    return [w for w in unknown if not passes(kinds.get(w), template)]


QUESTIONS = ("outside", "person", "touchable", "inner")


def kind_of(answers: Mapping[str, object]) -> str | None:
    """The kind from the four answers (prompt order): outside -> elsewhere, a person by their tie
    -> own_life, touchable -> thing, inner -> own_life; none of them -> elsewhere (in doubt: ban,
    GWTL #54212). None if an answer is missing."""
    if not all(isinstance(answers.get(q), bool) for q in QUESTIONS):
        return None
    if answers["outside"]:
        return "elsewhere"
    if answers["person"]:
        return "own_life"
    if answers["touchable"]:
        return "thing"
    return "own_life" if answers["inner"] else "elsewhere"


def output_schema(words: Sequence[str]) -> dict[str, Any]:
    """For each word (the key is the word as written) its four answers, every one required."""
    item = {
        "type": "object",
        "properties": {q: {"type": "boolean"} for q in QUESTIONS},
        "required": list(QUESTIONS),
        "additionalProperties": False,
    }
    return {
        "type": "object",
        "properties": dict.fromkeys(words, item),
        "required": list(words),
        "additionalProperties": False,
    }


def render_words(words: Sequence[WordInText]) -> str:
    """The words with their sentences, as the prompt's ``$words``."""
    return "\n".join(f'- "{w.word}" in: "{w.sentence}"' for w in words)


def parse(raw: str, words: Sequence[WordInText]) -> tuple[dict[str, str], str | None]:
    """The kinds of an answer by remembered word form; a word without four valid answers is left
    out (it stays unknown and is banned). Returns the kinds and a problem note or None."""
    try:
        data: object = json.loads(raw)
    except json.JSONDecodeError:
        return {}, "no JSON"
    answer = dict(_items(data))
    if not isinstance(data, dict):
        return {}, "not an object"
    kinds: dict[str, str] = {}
    missing = 0
    for w in words:
        kind = kind_of(dict(_items(answer.get(w.word))))
        if kind is None:
            missing += 1
        else:
            kinds[key(w.word)] = kind
    return kinds, (f"{missing} word(s) without a kind" if missing else None)


def raw_answers(raw: str, words: Sequence[WordInText]) -> dict[str, dict[str, bool]]:
    """Each word's answers as given (true/false values of the four questions only), by remembered
    form - what the measurement shows per question; the kinds come from ``parse`` alone."""
    try:
        data: object = json.loads(raw)
    except json.JSONDecodeError:
        return {}
    answer = dict(_items(data))
    return {
        key(w.word): {
            q: v for q, v in _items(answer.get(w.word)) if q in QUESTIONS and isinstance(v, bool)
        }
        for w in words
    }


def _items(node: object) -> list[tuple[str, object]]:
    """The entries of a JSON object (nothing for anything else), keys as text."""
    if not isinstance(node, dict):
        return []
    return [(str(k), v) for k, v in cast(dict[object, object], node).items()]


def agreed(
    rounds: Sequence[Mapping[str, str]],
    words: Sequence[str],
    template: PromptTemplate,
    answers: Sequence[Mapping[str, Mapping[str, bool]]] | None = None,
) -> dict[str, str]:
    """One kind per word from independent rounds (GWTL #54277): a word missing in any round stays
    unknown (banned, asked again later); it passes only if every round lets it pass, otherwise
    it takes the first banning kind it got (elsewhere before thing). With the rounds' ``answers``
    (GWTL #54365): 'thing' bans only when every round says touchable - a word that the other
    rounds call something inner (inner true), with no round saying outside, is own_life."""
    out: dict[str, str] = {}
    for w in words:
        got = [r.get(w) for r in rounds]
        kinds = [g for g in got if g is not None]
        if not got or len(kinds) < len(got):
            continue
        if all(passes(g, template) for g in kinds):
            out[w] = kinds[0]
        elif answers is not None and _inner_against_touch(w, kinds, answers):
            out[w] = "own_life"
        else:
            ban = [k for k in kinds if not passes(k, template)]
            out[w] = "elsewhere" if "elsewhere" in ban else ban[0]
    return out


def _inner_against_touch(
    word: str, kinds: Sequence[str], answers: Sequence[Mapping[str, Mapping[str, bool]]]
) -> bool:
    """GWTL #54365: some rounds say thing, all others own_life by an inner answer, none outside."""
    if len(answers) != len(kinds) or set(kinds) != {"thing", "own_life"}:
        return False
    given = [a.get(word, {}) for a in answers]
    if any(g.get("outside") is not False for g in given):
        return False
    return all(g.get("inner") is True for g, k in zip(given, kinds, strict=True) if k != "thing")


OPEN_KEY = "_open"  # top-level key of the open words' question counts (no binding has no '|')
SEEN_KEY = "_seen"  # top-level key of the sentences an open word was asked in (GWTL #54423)


def sentence_mark(sentence: str) -> str:
    """A short mark of a sentence (the memory keeps no text of the world)."""
    return hashlib.sha256(" ".join(sentence.lower().split()).encode("utf-8")).hexdigest()[:12]


def is_open(word: str, answers: Sequence[Mapping[str, Mapping[str, bool]]]) -> bool:
    """GWTL #54393: the rounds disagree only by one answering nothing true - some round says
    own_life by inner, no round says outside, some round answered all four questions false. Such
    a word is banned now but stays open (asked again); twice all false is agreed and final."""
    given = [a.get(word, {}) for a in answers]
    if not given or any(len(g) < len(QUESTIONS) for g in given):
        return False
    if any(g["outside"] for g in given):
        return False
    blank = any(not any(g.values()) for g in given)
    inner = any(kind_of(g) == "own_life" and g["inner"] for g in given)
    return blank and inner


class KindMemory:
    """The remembered kinds, per model + prompt version and language, in one JSON file of the
    player's data (per computer: what a word means depends on language and model, not on the
    world, GWTL #54395). Never shipped, never edited by hand; a missing or broken file is empty.
    Open words keep only how often they were asked (``OPEN_KEY``); a file without it is read as
    having none."""

    def __init__(self, path: Path | None) -> None:
        self._path = path
        self._data: dict[str, dict[str, dict[str, str]]] = {}
        self._open: dict[str, dict[str, dict[str, int]]] = {}
        self._seen: dict[str, dict[str, dict[str, list[str]]]] = {}
        if path is not None and path.is_file():
            try:
                loaded: object = json.loads(path.read_text(encoding="utf-8"))
            except (OSError, ValueError):
                loaded = {}
            for binding, by_locale in _items(loaded):
                if binding in (OPEN_KEY, SEEN_KEY):
                    continue
                self._data[binding] = {
                    locale: {w: k for w, k in _items(words) if isinstance(k, str) and k in KINDS}
                    for locale, words in _items(by_locale)
                }
            for binding, by_locale in _items(dict(_items(loaded)).get(OPEN_KEY)):
                self._open[binding] = {
                    locale: {
                        w: n
                        for w, n in _items(words)
                        if isinstance(n, int) and not isinstance(n, bool) and n > 0
                    }
                    for locale, words in _items(by_locale)
                }
            for binding, by_locale in _items(dict(_items(loaded)).get(SEEN_KEY)):
                self._seen[binding] = {
                    locale: {
                        w: [str(m) for m in cast(list[object], marks) if isinstance(m, str)]
                        for w, marks in _items(words)
                        if isinstance(marks, list)
                    }
                    for locale, words in _items(by_locale)
                }

    def get(self, binding: str, locale: str, word: str) -> str | None:
        return self._data.get(binding, {}).get(locale, {}).get(key(word))

    def asked(self, binding: str, locale: str, word: str) -> int:
        """How often an open word was asked (0 for any other)."""
        return self._open.get(binding, {}).get(locale, {}).get(key(word), 0)

    def asked_in(self, binding: str, locale: str, word: str, sentence: str) -> bool:
        """Whether an open word was already asked in this sentence (GWTL #54423)."""
        marks = self._seen.get(binding, {}).get(locale, {}).get(key(word), [])
        return sentence_mark(sentence) in marks

    def put(
        self,
        binding: str,
        locale: str,
        kinds: dict[str, str],
        opened: dict[str, int] | None = None,
        sentences: dict[str, str] | None = None,
    ) -> None:
        """Remember agreed kinds (an open count of such a word ends) and the open words' counts
        with the sentence each was asked in (``sentences``: word -> sentence)."""
        opened = opened or {}
        if not kinds and not opened:
            return
        if kinds:
            self._data.setdefault(binding, {}).setdefault(locale, {}).update(kinds)
        counts = self._open.setdefault(binding, {}).setdefault(locale, {})
        seen = self._seen.setdefault(binding, {}).setdefault(locale, {})
        for w in kinds:
            counts.pop(w, None)
            seen.pop(w, None)
        counts.update(opened)
        for w in opened:
            sentence = (sentences or {}).get(w)
            if sentence is not None:
                seen.setdefault(w, []).append(sentence_mark(sentence))
        if self._path is None:
            return
        self._path.parent.mkdir(parents=True, exist_ok=True)
        part = self._path.with_suffix(self._path.suffix + ".part")
        out: dict[str, object] = dict(self._data)
        out[OPEN_KEY] = {
            b: {loc: dict(ws) for loc, ws in by.items() if ws}
            for b, by in self._open.items()
            if any(by.values())
        }
        out[SEEN_KEY] = {
            b: {loc: {w: list(m) for w, m in ws.items()} for loc, ws in by.items() if ws}
            for b, by in self._seen.items()
            if any(by.values())
        }
        with open(part, "w", encoding="utf-8", newline="\n") as f:
            json.dump(out, f, ensure_ascii=False, indent=1, sort_keys=True)
        os.replace(part, self._path)


class WordKinds:
    """Asks the local model for the kind of new words and remembers the answers."""

    def __init__(
        self,
        *,
        client: OllamaClient,
        template: PromptTemplate,
        memory: KindMemory,
        clock: Callable[[], float] = time.monotonic,
    ) -> None:
        self._client = client
        self._template = template
        self._memory = memory
        self._clock = clock

    @property
    def binding(self) -> str:
        """What a remembered answer is bound to: the model and the prompt version."""
        return f"{self._client.model}|{self._template.name}.v{self._template.version}"

    def known(self, locale: str, words: Sequence[str]) -> dict[str, str | None]:
        """The remembered kind of each word (None = not asked yet)."""
        return {w: self._memory.get(self.binding, locale, w) for w in words}

    def passes(self, kind: str | None) -> bool:
        return passes(kind, self._template)

    async def ask(self, locale: str, words: Sequence[WordInText], timeout: float) -> Asked:
        """The kinds of the words not remembered yet (at most ``max_words``; the rest wait for the
        next text), asked in ``asks`` rounds of one request each. Agreed answers are remembered;
        a word without an answer in every round is not remembered (asked again later). An open word
        (``is_open``) is banned now and asked again with a later text, at most ``max_asks`` times
        in all; then its banning kind is remembered (GWTL #54393)."""
        settings = self._template.settings
        new: list[WordInText] = []
        seen: set[str] = set()
        for w in words:
            k = key(w.word)
            if (
                k
                and k not in seen
                and self._memory.get(self.binding, locale, w.word) is None
                and not self._memory.asked_in(self.binding, locale, w.word, w.sentence)
            ):
                seen.add(k)
                new.append(w)
        new = new[: int(settings.get("max_words", 12))]
        if not new:
            return Asked({}, 0)
        # GWTL #54277: every new word is asked ``asks`` times independently (another seed, the words
        # in another order); it passes only if every answer lets it pass - in doubt: ban.
        rounds: list[dict[str, str]] = []
        given: list[dict[str, dict[str, bool]]] = []
        latency = 0
        problems: list[str] = []
        for n in range(max(1, int(settings.get("asks", 2)))):
            order = new if n % 2 == 0 else list(reversed(new))
            asked = await self._once(locale, order, n, timeout)
            latency += asked.latency_ms
            if asked.problem:
                problems.append(asked.problem)
            rounds.append(asked.kinds)
            given.extend(asked.answers)
            if not asked.kinds:
                break  # nothing answered: every word stays unknown, another round only costs time
        kinds = agreed(rounds, [key(w.word) for w in new], self._template, given)
        most = max(1, int(settings.get("max_asks", 5)))
        opened: dict[str, int] = {}
        for w in [w for w in kinds if not passes(kinds[w], self._template) and is_open(w, given)]:
            n = self._memory.asked(self.binding, locale, w) + 1
            if n < most:
                opened[w] = n
                del kinds[w]  # not remembered: unknown, so banned for this text
        sentences = {key(w.word): w.sentence for w in new}
        self._memory.put(self.binding, locale, kinds, opened, sentences)
        return Asked(
            kinds, latency, "; ".join(problems) or None, tuple(given), tuple(sorted(opened))
        )

    async def _once(
        self, locale: str, words: Sequence[WordInText], round_no: int, timeout: float
    ) -> Asked:
        settings = self._template.settings
        names: dict[str, str] = settings.get("language_names", {})
        rendered = self._template.render(
            {"language": names.get(locale, locale), "words": render_words(words)}
        )
        started = self._clock()
        try:
            result = await self._client.chat(
                [ChatMessage("system", rendered.system), ChatMessage("user", rendered.user)],
                schema=output_schema([w.word for w in words]),
                seed=int(settings.get("seed", 0)) + round_no,
                temperature=float(settings.get("temperature", 0.0)),
                # A3268 (GWTL #55714): the context size of every call to this model, never the
                # prompt's own (kind.v1 says 2048) - another size makes Ollama load it again
                num_ctx=self._client.num_ctx or int(settings.get("num_ctx", 2048)),
                timeout=timeout,
            )
        except Exception as error:
            return Asked({}, int((self._clock() - started) * 1000), type(error).__name__)
        kinds, problem = parse(result.content, words)
        return Asked(kinds, result.duration_ms, problem, (raw_answers(result.content, words),))


class LaterKinds:
    """A3205 PR 2 (decide v28): the word kinds behind a prompt's word check. A word the check does
    not know passes if its remembered kind passes; a word not judged yet is judged in the
    background - in the model queue behind every decision and conversation (Priority.BACKGROUND),
    never while the night keeps the language model unloaded - so the text that brought it is
    left out as before and a later text with the same word may pass."""

    def __init__(
        self,
        kinds: WordKinds,
        queue: ModelQueue,
        may_run: Callable[[], bool] = lambda: True,
        timeout_s: float = 120.0,
        clock: Callable[[], float] = time.monotonic,
    ) -> None:
        self._kinds = kinds
        self._queue = queue
        self._may_run = may_run
        self._timeout_s = timeout_s
        self._clock = clock
        self._pending: set[tuple[str, str]] = set()
        self._tasks: set[asyncio.Task[None]] = set()
        self.requests = 0  # background word questions started (load, GWTL #54437)
        self.failures = 0  # of them ended without an answer (nothing remembered)

    def passing(self, locale: str, words: Sequence[str]) -> set[str]:
        """The words whose remembered kind passes."""
        return {w for w, k in self._kinds.known(locale, words).items() if self._kinds.passes(k)}

    def judge_later(self, locale: str, words: Sequence[WordInText]) -> None:
        """Judge the words not remembered and not already waiting, in one background request."""
        known = self._kinds.known(locale, [w.word for w in words])
        new = [
            w
            for w in words
            if known.get(w.word) is None and (locale, key(w.word)) not in self._pending
        ]
        if not new or not self._may_run():
            return
        self._pending.update((locale, key(w.word)) for w in new)
        task = asyncio.get_running_loop().create_task(self._judge(locale, new))
        self._tasks.add(task)
        task.add_done_callback(self._tasks.discard)

    async def _judge(self, locale: str, words: list[WordInText]) -> None:
        try:
            if self._may_run():
                self.requests += 1
                asked = await self._queue.run(
                    Priority.BACKGROUND,
                    self._clock() + self._timeout_s,
                    lambda: self._kinds.ask(locale, words, self._timeout_s),
                )
                if asked.problem:
                    self.failures += 1
        except (QueueFullError, QueueClosedError, DeadlineExpiredError):
            self.failures += 1  # not judged: asked again when the word comes back
        except Exception:  # a background question never reaches the game
            self.failures += 1  # (e.g. the memory file not writable): banned, asked again
        finally:
            self._pending.difference_update((locale, key(w.word)) for w in words)

    async def settled(self) -> None:
        """Wait for the background requests started so far (tests, shutdown)."""
        while self._tasks:
            await asyncio.gather(*list(self._tasks), return_exceptions=True)
