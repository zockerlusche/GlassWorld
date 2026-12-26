"""Decider backends: real model (Ollama), deterministic mock (CI), replay from the call log.

Every backend returns a DecisionResponse or raises a DecisionError whose code is a ServiceError
code. A backend never makes a substitute decision (ADR-0006).
"""

from __future__ import annotations

import time
from dataclasses import dataclass, replace
from typing import Any, ClassVar, Protocol

import httpx

from glassworld_ai.calllog import CallLog, CallRecord
from glassworld_ai.decider.context import (
    NAME_PERSON,
    b9_parts,
    build_values,
    name_field,
    offers_naming,
)
from glassworld_ai.decider.mock import MockWeights, pick
from glassworld_ai.decider.output import (
    InvalidModelOutputError,
    ModelChoice,
    output_schema,
    parse_choice,
    readable_name,
)
from glassworld_ai.decider.thoughts import ThoughtMemory, thought_problem, wrong_language
from glassworld_ai.decider.window import TokenRatio, Window, fit
from glassworld_ai.grounding import (
    checks_nouns,
    general_words,
    judged_things,
    noun_list,
    renamed_texts,
    request_words,
    thing_aliases,
    unknown_nouns,
    variant_roots,
    word_kinds,
    word_rules,
)
from glassworld_ai.llm.ollama import (
    ChatMessage,
    ChatResult,
    OllamaClient,
    OllamaRequestError,
    OllamaResponseError,
    OllamaUnavailableError,
)
from glassworld_ai.prompts import PromptTemplate
from glassworld_ai.queue import (
    DeadlineExpiredError,
    ModelQueue,
    Priority,
    QueueClosedError,
    QueueFullError,
    TypicalDuration,
)
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.wordkind import LaterKinds, WordInText
from glassworld_contracts import CONTRACT_VERSION, DecisionRequest, DecisionResponse

ROLE = "decider"


def hidden_ids(request: DecisionRequest) -> frozenset[str]:
    """Entity ids in the request; they must never show in the player-visible thought."""
    ids = {_plain(request.inhabitant.id)}
    ids |= {_plain(o.id) for o in request.perception.objects}
    ids |= {_plain(p.id) for p in request.perception.inhabitants}
    ids |= {_plain(r.other) for r in request.inhabitant.relationships}
    ids |= {_plain(k.told_by) for k in request.inhabitant.knowledge if k.told_by is not None}
    return frozenset(ids)


class DecisionError(Exception):
    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code  # ServiceError code


class Decider(Protocol):
    async def decide(self, request: DecisionRequest, deadline: float) -> DecisionResponse: ...


def _plain(value: object) -> str:
    value = getattr(value, "root", value)
    return str(getattr(value, "value", value))


def _response(
    request: DecisionRequest,
    choice: ModelChoice,
    *,
    source: str,
    model: str,
    latency_ms: int,
    attempts: int,
) -> DecisionResponse:
    locale = _plain(request.display_locale)
    return DecisionResponse.model_validate(
        {
            "contract_version": CONTRACT_VERSION,
            "request_id": _plain(request.request_id),
            "tick": request.tick,
            "option_id": choice.option_id,
            "expression": choice.expression,
            "rationale": choice.rationale[:280],
            "thought": {"locale": locale, "text": choice.thought} if choice.thought else None,
            **({"name_text": choice.name_text} if choice.name_text else {}),
            **({"gossip": choice.gossip} if choice.gossip else {}),
            "meta": {
                "source": source,
                "model": model[:64],
                "latency_ms": latency_ms,
                "attempts": attempts,
            },
        }
    )


@dataclass(frozen=True)
class ModelSettings:
    temperature: float
    num_ctx: int
    char_budget: int
    max_retries: int
    # A3278: the prompt always fits num_ctx minus the answer (None = as before, tests and replay)
    window: Window | None = None


class OllamaDecider:
    def __init__(
        self,
        *,
        client: OllamaClient,
        queue: ModelQueue,
        template: PromptTemplate,
        vocab: Vocabulary,
        settings: ModelSettings,
        log: CallLog,
        texts: TextCatalog | None = None,
        kinds: LaterKinds | None = None,
    ) -> None:
        self._client = client
        self._kinds = kinds  # A3205 (v28): word kinds behind the word check
        self._queue = queue
        self._template = template
        self._vocab = vocab
        self._settings = settings
        self._log = log
        self._texts = texts
        self._shown = ThoughtMemory()
        self._typical = TypicalDuration()
        window = settings.window
        self._ratio = (
            TokenRatio(window.tokens_per_char, window.learn_from_tokens, window.tokens_per_char_max)
            if window is not None
            else None
        )

    def _fitted(self, request: DecisionRequest, limit: int | None = None) -> tuple[Any, str | None]:
        """A3278: the rendered prompt, fitted into the window when the data sets one."""

        def render(asked: DecisionRequest) -> Any:
            return self._template.render(
                build_values(
                    asked, self._template, self._vocab, self._settings.char_budget, self._texts
                )
            )

        window = self._settings.window
        if window is None or self._ratio is None:
            return render(request), None
        fitted = fit(request, render, window, self._ratio, limit)
        note = fitted.fits_note
        if fitted.estimate > (window.prompt_tokens if limit is None else limit):
            note = (note + "; " if note else "") + f"window_still_over:{fitted.estimate}"
        return fitted.rendered, note

    def forget_shown(self) -> None:
        """A3235 (GWTL #56146): a test set starts every case and run with nothing shown before -
        its cases are different inhabitants at the same tick under one id, and the repeat rule
        dropped 27 of 30 thoughts of L11769 across cases. The game never calls it."""
        self._shown = ThoughtMemory()

    @staticmethod
    def _nameless(request: DecisionRequest, choice: ModelChoice, schema: dict[str, Any]) -> bool:
        """A3325: the answer names a child but gives no name the core could take."""
        return (
            "name_text" in schema["properties"]
            and readable_name(choice.name_text) is None
            and any(
                _plain(o.option_id) == choice.option_id and _plain(o.action) == NAME_PERSON
                for o in request.options
            )
        )

    def _b9_fields(self, request: DecisionRequest, choice: ModelChoice) -> ModelChoice:
        """Prompt v5 (B9 R6/R11): a name only with name_person (one readable word), gossip only
        with gossip and only about someone in the request and a known property. The core checks
        both again (R27, per-observer names)."""
        option = next((o for o in request.options if _plain(o.option_id) == choice.option_id), None)
        action = _plain(option.action) if option is not None else ""
        name = readable_name(choice.name_text) if action == NAME_PERSON else None
        gossip = choice.gossip if action == "gossip" else None
        if gossip is not None and (
            str(gossip.get("about")) not in hidden_ids(request)
            or str(gossip.get("property")) not in self._vocab.ids("property")
        ):
            gossip = None
        return replace(choice, name_text=name, gossip=gossip)

    def _natural(self, request: DecisionRequest, choice: ModelChoice) -> tuple[ModelChoice, str]:
        """Prompt v4 (W1687): a thought with foreign words, ids or too many words is left out
        (B2644, Marcel F5296 = B: no fixed stand-in sentence; the action runs). Returns the note
        for the log."""
        if self._template.version < 4 or not choice.thought:
            return choice, ""
        locale = _plain(request.display_locale)
        settings = self._template.settings
        note = ""
        problem = thought_problem(choice.thought, locale, settings)
        if problem is not None:
            return replace(choice, thought=None), f"thought left out ({problem}): {choice.thought}"
        # v11 (TL #22567, W1937): a thought names only what the inhabitant knows or sees - 'Ich
        # zeige ihm, wie man Feuer macht' from someone who knows nothing about fire is not shown.
        if checks_nouns(settings, locale):
            words = request_words(
                request.model_dump(mode="json"),
                self._texts,
                locale,
                general_words(settings, locale, self._texts),
                thing_aliases(settings, self._texts, locale),
                variant_roots(settings),
                renamed_texts(settings),
            )
            unknown = unknown_nouns(
                choice.thought,
                words,
                heads=True,
                only=judged_things(settings, self._texts, locale),
                nouns=noun_list(self._texts, locale),
                rules=word_rules(settings, self._texts, locale),
            )
            if unknown and self._kinds is not None and word_kinds(settings):
                # A3205 (v28): a word the check does not know passes when its remembered kind
                # passes (own_life: Mutter, Fest, Brauch); one not judged yet is judged in the
                # background, and this thought is left out as before.
                passing = self._kinds.passing(locale, unknown)
                waiting = [u for u in unknown if u not in passing]
                self._kinds.judge_later(locale, [WordInText(u, choice.thought) for u in waiting])
                if passing and not waiting:
                    note = f"thought kept by word kinds ({', '.join(sorted(passing))})"
                unknown = waiting
            if unknown:
                return replace(choice, thought=None), (
                    f"thought left out (unknown: {', '.join(unknown[:3])}): {choice.thought}"
                )
        if choice.thought:
            # W1696: the same inhabitant does not say the same thing again soon - silence instead.
            who = _plain(request.inhabitant.id)
            if self._shown.repeated(who, request.tick, choice.thought, settings):
                return replace(choice, thought=None), (
                    f"{note}; " if note else ""
                ) + f"thought left out (repeat): {choice.thought}"
            self._shown.remember(who, request.tick, choice.thought)
        return choice, note

    def _record(
        self,
        request: DecisionRequest,
        prompt_version: str,
        seed: int,
        attempt: int,
        call_started: float,
        outcome: str,
        raw: str | None,
        detail: str | None = None,
        tokens: tuple[int | None, int | None] = (None, None),
    ) -> None:
        self._log.write(
            CallRecord(
                role=ROLE,
                request_id=_plain(request.request_id),
                tick=request.tick,
                prompt_version=prompt_version,
                prompt_digest=self._template.digest or None,
                model=self._client.model,
                seed=seed,
                temperature=self._settings.temperature,
                attempt=attempt,
                latency_ms=int((time.monotonic() - call_started) * 1000),
                outcome=outcome,
                raw_output=raw,
                request=request.model_dump(mode="json") if attempt == 1 else None,
                detail=detail,
                prompt_tokens=tokens[0],
                output_tokens=tokens[1],
            )
        )

    async def decide(self, request: DecisionRequest, deadline: float) -> DecisionResponse:
        started = time.monotonic()
        rendered, window_note = self._fitted(request)
        option_ids = [_plain(o.option_id) for o in request.options]
        schema = output_schema(
            option_ids,
            self._vocab.ids("expression"),
            b9=b9_parts(self._template),
            # v27 (A3204): the name field only when naming one's child is offered.
            name=name_field(self._template) and offers_naming(request),
        )
        messages = [ChatMessage("system", rendered.system), ChatMessage("user", rendered.user)]
        attempts = 1 + self._settings.max_retries
        last_problem = ""
        for attempt in range(1, attempts + 1):
            seed = (request.seed + attempt - 1) % 2_147_483_648
            call_started = time.monotonic()

            def log(
                outcome: str,
                raw: str | None,
                detail: str | None = None,
                tokens: tuple[int | None, int | None] = (None, None),
                *,
                seed: int = seed,
                attempt: int = attempt,
                at: float = call_started,
                version: str = rendered.version,
            ) -> None:
                self._record(request, version, seed, attempt, at, outcome, raw, detail, tokens)

            async def call(seed: int = seed, sent: list[ChatMessage] = messages) -> ChatResult:
                began = time.monotonic()
                answer = await self._client.chat(
                    sent,
                    schema=schema,
                    seed=seed,
                    temperature=self._settings.temperature,
                    num_ctx=self._settings.num_ctx,
                    timeout=max(0.1, deadline - time.monotonic()),
                )
                self._typical.note(time.monotonic() - began)  # only calls that came through
                return answer

            try:
                # Not begun when the usual duration of a decision does not fit any more (A1487).
                result = await self._queue.run(
                    Priority.DECISION, deadline, call, needs_s=self._typical.seconds
                )
            except QueueClosedError as error:
                log("unavailable", None, str(error))
                raise DecisionError("model_unavailable", "service is stopping") from error
            except OllamaRequestError as error:
                log("error", None, str(error))
                raise DecisionError("internal", str(error)) from error
            except QueueFullError as error:
                log("overloaded", None, str(error))
                raise DecisionError("overloaded", "model queue is full") from error
            except DeadlineExpiredError as error:
                log("timeout", None, str(error))
                raise DecisionError("timeout", str(error)) from error
            except httpx.TimeoutException as error:
                # The HTTP read timeout to Ollama is set from the deadline: report it as a
                # retryable timeout with request id and tick (B2487: the core keeps the question).
                log("timeout", None, type(error).__name__)
                raise DecisionError("timeout", "model call exceeded the deadline") from error
            except OllamaUnavailableError as error:
                log("unavailable", None, str(error))
                raise DecisionError("model_unavailable", str(error)) from error
            except httpx.HTTPError as error:
                log("unavailable", None, type(error).__name__)
                raise DecisionError(
                    "model_unavailable", f"Ollama error: {type(error).__name__}"
                ) from error
            except OllamaResponseError as error:
                log("error", None, str(error))
                last_problem = str(error)
                continue
            usage = (result.prompt_tokens, result.output_tokens)
            if self._ratio is not None:
                self._ratio.note(result.prompt_tokens, len(rendered.system) + len(rendered.user))
            if result.done_reason == "length":
                # A3278: the answer ran into the end of the window - never the same prompt again,
                # a shorter one (the ratio has just learned this prompt's real length).
                window = self._settings.window
                cut = f"num_ctx {self._settings.num_ctx}" + (
                    f"; {window_note}" if window_note else ""
                )
                log("truncated", result.content, cut, usage)
                last_problem = "the answer was cut off at the end of the model window"
                if window is not None:
                    told = min(result.prompt_tokens or window.prompt_tokens, window.prompt_tokens)
                    rendered, window_note = self._fitted(request, told - window.output_tokens // 2)
                    messages = [
                        ChatMessage("system", rendered.system),
                        ChatMessage("user", rendered.user),
                    ]
                continue
            try:
                choice = parse_choice(result.content, schema, hidden_ids(request))
            except InvalidModelOutputError as error:
                log("invalid", result.content, str(error), usage)
                last_problem = str(error)
                continue
            # A3325 (GWTL #57881): naming a child without a name is asked again while attempts are
            # left. Mostly the reason speaks of something else ("inspect the berry") and the option
            # is a slip, so a name is never forced: the whole choice is open again.
            if attempt < attempts and self._nameless(request, choice, schema):
                last_problem = "name_person chosen without one readable name"
                log("invalid", result.content, last_problem, usage)
                continue
            # v15 (TL #26281): a thought in the other language is asked again while attempts are
            # left; on the last one the check below leaves the thought out and the choice holds.
            foreign = (
                wrong_language(
                    choice.thought, _plain(request.display_locale), self._template.settings
                )
                if choice.thought
                else None
            )
            if foreign is not None and attempt < attempts:
                last_problem = f"thought in the wrong language ('{foreign}')"
                log("invalid", result.content, last_problem, usage)
                continue
            if foreign is not None:
                choice = replace(choice, thought=None)
            choice, note = self._natural(request, choice)
            if foreign is not None:
                note = (f"{note}; " if note else "") + f"thought left out (language '{foreign}')"

            choice = self._b9_fields(request, choice)
            if window_note:
                note = (f"{note}; " if note else "") + window_note
            log("ok", result.content, note or None, usage)
            return _response(
                request,
                choice,
                source="model",
                model=self._client.model,
                latency_ms=int((time.monotonic() - started) * 1000),
                attempts=attempt,
            )
        raise DecisionError(
            "invalid_model_output", f"no valid answer after {attempts} attempts: {last_problem}"
        )


class MockDecider:
    """Deterministic generic stand-in for CI and core tests (Bogen 34 R26): the seed picks one of
    the options by the data's weights (decider/mock.py, the same rule as the core's mock)."""

    THOUGHTS: ClassVar[dict[str, str]] = {
        "de": "Ich schaue mal, was ich tun kann.",
        "en": "Let me see what I can do.",
    }

    def __init__(self, weights: MockWeights | None = None) -> None:
        self._weights = weights or MockWeights()

    async def decide(self, request: DecisionRequest, deadline: float) -> DecisionResponse:
        options = [(_plain(o.option_id), _plain(o.action)) for o in request.options]
        option_id = pick(options, int(request.seed), self._weights)
        choice = ModelChoice(
            rationale="Mock decider: option chosen by seed and the data's weights.",
            option_id=option_id,
            expression=None,
            thought=self.THOUGHTS.get(_plain(request.display_locale)),
        )
        return _response(request, choice, source="mock", model="mock", latency_ms=0, attempts=1)


class ReplayDecider:
    """Answers from a call log: the first valid model answer recorded for the request id."""

    def __init__(self, log: CallLog, vocab: Vocabulary) -> None:
        self._log = log
        self._vocab = vocab

    async def decide(self, request: DecisionRequest, deadline: float) -> DecisionResponse:
        request_id = _plain(request.request_id)
        option_ids = [_plain(o.option_id) for o in request.options]
        schema = output_schema(option_ids, self._vocab.ids("expression"))
        for row in self._log.read():
            if (
                row.get("role") == ROLE
                and row.get("request_id") == request_id
                and row.get("outcome") == "ok"
                and isinstance(row.get("raw_output"), str)
            ):
                try:
                    choice = parse_choice(str(row["raw_output"]), schema, hidden_ids(request))
                except InvalidModelOutputError as error:
                    # Recorded answer does not fit this request (e.g. other options): no
                    # substitute decision, a retryable error instead.
                    raise DecisionError(
                        "model_unavailable", f"recorded answer does not fit request {request_id}"
                    ) from error
                model = str(row.get("model", "replay"))
                attempts = row.get("attempt", 1)
                return _response(
                    request,
                    choice,
                    source="replay",
                    model=model,
                    latency_ms=0,
                    attempts=attempts if isinstance(attempts, int) else 1,
                )
        raise DecisionError("model_unavailable", f"no recorded answer for request {request_id}")
