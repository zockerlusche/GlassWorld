"""Generation jobs (B7 R1): a volatile job store with one worker, run by priority.

The service keeps jobs only in memory. The core owns open jobs (B7 R4). The request id is the
job id: the same job sent twice is harmless, the same id with other content is refused (a core
id can come back after loading an older save), and a new attempt always uses a new id.
Every kind has a handler; a kind without a handler is not supported by this service version.
The day/night planner (B7 S4) will decide *when* jobs run; for now they run as soon as possible.
"""

from __future__ import annotations

import asyncio
import contextlib
import hashlib
import itertools
import json
import secrets
from collections.abc import Awaitable, Callable, Mapping
from dataclasses import dataclass
from typing import Protocol, cast

from glassworld_contracts import CONTRACT_VERSION, GenerationJob, JobStatus

OPEN_STATES = frozenset({"queued", "running", "deferred"})
NIGHT_FACTS_MAX = 4  # A1618: the contract's limit of learned facts per night item
DREAM_MAX_CHARS = 280  # A1716: the contract's limit of NightItem.dream.text


class JobFailedError(Exception):
    """Raised by a handler: the job ends as failed with this ServiceError code."""

    def __init__(self, code: str, message: str, *, retryable: bool) -> None:
        super().__init__(message)
        self.code = code
        self.retryable = retryable


class JobsFullError(Exception):
    """Too many open jobs (ServiceError 'overloaded')."""


class JobConflictError(Exception):
    """Same job id, different content (ServiceError 'bad_request', not retryable)."""


@dataclass(frozen=True)
class JobOutcome:
    """What a handler returns: the result part for its kind and where it came from."""

    result: dict[str, object]
    source: str
    model: str
    prompt_version: str | None
    latency_ms: int
    attempts: int


Handler = Callable[[GenerationJob], Awaitable[JobOutcome]]


@dataclass
class _Record:
    job: GenerationJob
    sequence: int
    digest: str
    state: str = "queued"
    outcome: JobOutcome | None = None
    error: JobFailedError | None = None
    fetched: bool = False  # the core has read the final state at least once

    @property
    def job_id(self) -> str:
        return _text(self.job.request_id)

    @property
    def kind(self) -> str:
        return _text(self.job.kind)

    def order(self) -> tuple[int, int]:
        return (-self.job.priority, self.sequence)


def _digest(job: GenerationJob) -> str:
    """Hash of the canonical job JSON (sorted keys, no spaces)."""
    canonical = json.dumps(job.model_dump(mode="json"), sort_keys=True, separators=(",", ":"))
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


def _text(value: object) -> str:
    """Plain string of a generated id/enum value (RootModel, Enum or str)."""
    inner: object = getattr(value, "root", value)
    return str(getattr(inner, "value", inner))


class Gate(Protocol):
    """Decides when a kind may run and prepares its model (the day/night planner, B7 S4)."""

    def allowed(self, kind: str) -> bool: ...
    def night_only(self, kind: str) -> bool: ...
    async def prepare(self, kind: str) -> None: ...
    def affinity(self, kind: str) -> int: ...
    def done(self, kind: str) -> None: ...
    def begin(self) -> int | None: ...
    def finished(self, started: int | None) -> None: ...


class JobRunner:
    """Holds jobs and runs them one at a time: highest priority first, then in arrival order.

    With a gate, a job runs only when its kind is allowed now; night-only kinds wait as "deferred"
    by day and when the night budget is used up (B7 R4).
    """

    def __init__(
        self, handlers: Mapping[str, Handler], capacity: int, gate: Gate | None = None
    ) -> None:
        self._gate = gate
        self._held = False
        self._handlers = dict(handlers)
        self._capacity = capacity
        self._records: dict[str, _Record] = {}
        self._sequence = itertools.count()
        self._worker: asyncio.Task[None] | None = None
        self._current: tuple[str, asyncio.Task[JobOutcome]] | None = None
        self._closed = False
        # Night items (B7 R10, D637): every state change of a job during the night, numbered;
        # only in memory, like the queue, and only for the current night.
        self._night = False
        self._night_items: list[dict[str, object]] = []
        self._night_seq = 0
        # A new id at every start: the caller sees that the numbers began again (review GW3 #206).
        self.session = secrets.token_hex(8)

    def register(self, kind: str, handler: Handler) -> None:
        """Add the handler of a kind that needs resources from the app start (model client)."""
        self._handlers[kind] = handler

    def handler(self, kind: str) -> Handler | None:
        return self._handlers.get(kind)

    def supports(self, kind: str) -> bool:
        return kind in self._handlers

    def submit(self, job: GenerationJob) -> tuple[str, bool]:
        """Add a job (or find the same job); returns (state, created). Starts the worker.

        Raises JobConflictError for a known id with other content, JobsFullError when only open
        jobs are held.
        """
        job_id = _text(job.request_id)
        digest = _digest(job)
        known = self._records.get(job_id)
        if known is not None:
            if known.digest != digest:
                raise JobConflictError(f"job {job_id} is known with other content")
            return known.state, False
        if len(self._records) >= self._capacity and not self._evict_one_finished():
            raise JobsFullError(f"{len(self._records)} jobs held")
        record = _Record(job, next(self._sequence), digest)
        self._records[job_id] = record
        self._defer_if_waiting(record)
        self._note(record)
        self._wake()
        return record.state, True

    def reschedule(self) -> None:
        """After a phase change: deferred jobs that may run now become queued, and night-only jobs
        that may not run now become deferred; then the worker continues."""
        for record in self._records.values():
            before = record.state
            if record.state == "deferred" and (
                self._gate is None or self._gate.allowed(record.kind)
            ):
                record.state = "queued"
            elif record.state == "queued":
                self._defer_if_waiting(record)
            if record.state != before:
                self._note(record)
        self._wake()

    def start_night(self, night: bool) -> None:
        """The phase changed (POST /phase). A new night starts its list of items with every job
        still open, so the dream scene can show at once what is to come; by day nothing is noted,
        and the numbers go on (B7 R10)."""
        if night and not self._night:
            self._night_items.clear()
            self._night = True
            for record in sorted(self._records.values(), key=_Record.order):
                if record.state in OPEN_STATES:
                    self._note(record)
        elif not night:
            self._night = False

    def night_items(self, since: int) -> list[dict[str, object]]:
        """Items with a number greater than `since`, oldest first (at most 512). A `since` above
        the newest number means the caller knew an earlier service session: all items."""
        if since > self._night_seq:
            since = 0
        return [i for i in self._night_items if cast(int, i["seq"]) > since][:512]

    def _note(self, record: _Record) -> None:
        if not self._night or len(self._night_items) >= 4096:
            return
        self._night_seq += 1
        self._night_items.append(_night_item(self._night_seq, record))

    def hold(self) -> None:
        """No new job starts until resume() (the measurement run, B7 S7); a running one ends."""
        self._held = True

    def resume(self) -> None:
        self._held = False
        self._wake()

    def counts(self) -> dict[str, int]:
        result: dict[str, int] = {"queued": 0, "running": 0, "deferred": 0}
        for record in self._records.values():
            if record.state in result:
                result[record.state] += 1
        return result

    def _defer_if_waiting(self, record: _Record) -> None:
        gate = self._gate
        if gate is not None and gate.night_only(record.kind) and not gate.allowed(record.kind):
            record.state = "deferred"

    def status(self, job_id: str) -> JobStatus | None:
        record = self._records.get(job_id)
        if record is None:
            return None
        if record.state not in OPEN_STATES:
            record.fetched = True
        return _status(record)

    def cancel(self, job_id: str) -> bool:
        """Forget a job (e.g. orphaned after loading a save); a running one is stopped.

        Returns whether the job was known. Its model call may still finish inside Ollama, but the
        result is dropped.
        """
        record = self._records.pop(job_id, None)
        if record is None:
            return False
        if self._current is not None and self._current[0] == job_id:
            self._current[1].cancel()
        return True

    def listing(self, state: str | None) -> list[dict[str, object]]:
        """Short view (JobList.jobs) by priority, then arrival; all states if `state` is None."""
        records = [r for r in self._records.values() if state is None or r.state == state]
        return [_summary(r) for r in sorted(records, key=_Record.order)]

    async def close(self) -> None:
        """Stop the worker; a running job ends as failed (retryable), queued jobs stay queued."""
        self._closed = True
        if self._worker is not None:
            self._worker.cancel()
            with contextlib.suppress(asyncio.CancelledError):
                await self._worker
            self._worker = None

    # --- internals ------------------------------------------------------------------------

    def _evict_one_finished(self) -> bool:
        """Make room: the oldest finished job already read by the core, else the oldest finished."""
        finished = [r for r in self._records.values() if r.state not in OPEN_STATES]
        if not finished:
            return False
        oldest = min(finished, key=lambda r: (not r.fetched, r.sequence))
        del self._records[oldest.job_id]
        return True

    def _wake(self) -> None:
        if self._closed or (self._worker is not None and not self._worker.done()):
            return
        self._worker = asyncio.get_running_loop().create_task(self._drain())

    def _next(self) -> _Record | None:
        if self._held:
            return None
        queued = [r for r in self._records.values() if r.state == "queued"]
        for record in queued:  # e.g. the night budget ran out meanwhile
            self._defer_if_waiting(record)
            if record.state == "deferred":
                self._note(record)
        ready = [r for r in queued if r.state == "queued"]
        if not ready:
            return None
        gate = self._gate
        if gate is None:
            return min(ready, key=_Record.order)
        # Jobs whose model is resident first (no reloading), then priority and arrival.
        return min(ready, key=lambda r: (gate.affinity(r.kind), *r.order()))

    async def _drain(self) -> None:
        while (record := self._next()) is not None:
            record.state = "running"
            self._note(record)
            if self._gate is not None:
                try:
                    await self._gate.prepare(record.kind)  # make the model resident (B7 S2)
                except Exception as error:
                    # A model larger than the budget never fits on this hardware: not retryable.
                    record.error = JobFailedError(
                        "model_unavailable",
                        f"model not available: {error}",
                        retryable=not getattr(error, "permanent", False),
                    )
                    record.state = "failed"
                    continue
            started = self._gate.begin() if self._gate is not None else None
            task = asyncio.ensure_future(self._handlers[record.kind](record.job))
            self._current = (record.job_id, task)
            try:
                record.outcome = await task
                record.state = "done"
                if self._gate is not None:
                    self._gate.finished(started)
            except asyncio.CancelledError:
                if self._records.get(record.job_id) is not record:
                    continue  # cancelled through DELETE: the record is gone, go on with the next
                record.error = JobFailedError(
                    "model_unavailable", "service is stopping", retryable=True
                )
                record.state = "failed"
                task.cancel()
                raise
            except JobFailedError as failure:
                record.error = failure
                record.state = "failed"
            except Exception as error:
                record.error = JobFailedError("internal", type(error).__name__, retryable=False)
                record.state = "failed"
            finally:
                self._current = None
                if record.state in ("done", "failed"):
                    self._note(record)
                if self._gate is not None:
                    self._gate.done(record.kind)  # the job's model may be unloaded again


def _status(record: _Record) -> JobStatus:
    outcome, error = record.outcome, record.error
    data: dict[str, object] = {
        "contract_version": CONTRACT_VERSION,
        "job_id": record.job_id,
        "tick": record.job.tick,
        "kind": record.kind,
        "state": record.state,
        "result": outcome.result if outcome is not None and record.state == "done" else None,
        "error": None
        if error is None
        else {"code": error.code, "message": str(error)[:500], "retryable": error.retryable},
        "provenance": None
        if outcome is None or record.state != "done"
        else {
            "source": outcome.source,
            "model": outcome.model,
            "prompt_version": outcome.prompt_version,
            "seed": record.job.seed,
            "latency_ms": outcome.latency_ms,
            "attempts": outcome.attempts,
        },
    }
    return JobStatus.model_validate(data)


def _night_item(seq: int, record: _Record) -> dict[str, object]:
    """One item of the night list (schema night-items): the job's own references, no wording."""
    payload: object = getattr(record.job.payload, record.kind, None)
    object_type = getattr(payload, "object_type", None)
    subject = getattr(payload, "subject", None)
    if object_type is None and subject is not None and _text(subject.kind) == "type":
        # A question job is about a thing type (its subject): passed on as it came from the core,
        # so the dream scene can show the thing the inhabitant wonders about (GW3 #20970).
        object_type = subject.id
    outcome = record.outcome
    made: object = outcome.result.get("image") if outcome is not None else None
    image = cast(dict[str, object], made).get("file") if isinstance(made, dict) else None
    if isinstance(made, dict) and cast(dict[str, object], made).get("placeholder") is True:
        # GWTL #54776 (A3102): a plain stand-in picture is no picture the job made - the dream
        # shows the thing itself (its symbol) instead of a coloured square.
        image = None
    inhabitant = record.job.inhabitant
    item: dict[str, object] = {
        "seq": seq,
        "job_id": record.job_id,
        "kind": record.kind,
        "state": record.state,
        "inhabitant": None if inhabitant is None else _text(inhabitant),
        "object_type": None if object_type is None else _text(object_type),
        "image": image if record.state == "done" and isinstance(image, str) else None,
    }
    learned = _learned(record, object_type)
    if learned:
        item["learned"] = learned
    dream = _dream(record)
    if dream is not None:
        item["dream"] = dream
    return item


def _dream(record: _Record) -> dict[str, object] | None:
    """A1716 (B2776): the dream of a done look back for the night scene - only what the review's
    checks let through (parse_review leaves a refused dream out, then there is none)."""
    outcome = record.outcome
    if record.kind != "review" or record.state != "done" or outcome is None:
        return None
    review: object = outcome.result.get("review")
    dream: object = (
        cast(dict[str, object], review).get("dream") if isinstance(review, dict) else None
    )
    if not isinstance(dream, dict):
        return None
    shown: object = cast(dict[str, object], dream).get("text")
    text: object = cast(dict[str, object], shown).get("text") if isinstance(shown, dict) else None
    tone: object = cast(dict[str, object], dream).get("tone")
    if not isinstance(text, str) or not text.strip() or not isinstance(tone, str):
        return None
    item: dict[str, object] = {"text": _short(text.strip(), DREAM_MAX_CHARS), "tone": tone}
    # The dream's language (review GW3 #452): a scene can leave out a dream in another language.
    locale: object = (
        cast(dict[str, object], shown).get("locale") if isinstance(shown, dict) else None
    )
    if isinstance(locale, str):
        item["locale"] = locale
    return item


def _short(text: str, limit: int) -> str:
    """The text, or cut at the last space before the limit with an ellipsis (review GW3 #452)."""
    if len(text) <= limit:
        return text
    cut = text[: limit - 1].rsplit(" ", 1)[0].rstrip(" ,;:")
    return cut + "…"


def _learned(record: _Record, object_type: object) -> list[dict[str, object]]:
    """A1618 (B2683): what a done question job gave the inhabitant about the thing it wondered
    about - its guesses as ids only, surest first, at most NIGHT_FACTS_MAX (the dream scene shows
    them as a short guess). Nothing for other jobs or while the job is open."""
    outcome = record.outcome
    if record.state != "done" or outcome is None or object_type is None:
        return []
    answer: object = outcome.result.get("question")
    if not isinstance(answer, dict):
        return []
    raw: object = cast(dict[str, object], answer).get("guesses")
    guesses = (
        [cast(dict[str, object], g) for g in cast(list[object], raw)]
        if isinstance(raw, list)
        else []
    )
    usable = [
        g
        for g in guesses
        if isinstance(g.get("property"), str) and isinstance(g.get("value"), bool)
    ]
    usable.sort(key=lambda g: (-_confidence(g.get("confidence")), str(g["property"])))
    return [
        {"subject": _text(object_type), "property": g["property"], "value": g["value"]}
        for g in usable[:NIGHT_FACTS_MAX]
    ]


def _confidence(value: object) -> float:
    return float(value) if isinstance(value, (int, float)) else 0.0


def _summary(record: _Record) -> dict[str, object]:
    return {
        "job_id": record.job_id,
        "kind": record.kind,
        "state": record.state,
        "priority": record.job.priority,
        "tick": record.job.tick,
    }
