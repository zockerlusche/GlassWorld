"""Day/night planner (B7 R3/R4, D471 D4): which job kinds may run now, and which model they need.

The core reports the world's phase (POST /phase). By day only kinds marked "any" run (questions,
inventions, build plans, processes) as soon as the language model is free. In the computing night
also the "night" kinds run (memory, review, chronicle, image, sound) within the night budget; what
does not finish becomes "deferred" and runs in the next night. On the comfort tier "night" kinds
may run any time (B7 R5). Before a job starts, the residency makes its model resident (it unloads
others first, never two big models above the budget). All values are data
(content/hardware/night.json, placeholders until Marcel decides).
"""

from __future__ import annotations

import json
import time
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path

from glassworld_ai.residency import Residency, ResidencyError
from glassworld_contracts.models.night_plan_schema import NightPlan


@dataclass(frozen=True)
class KindPlan:
    when: str  # "any" | "night"
    model: str | None


def load_night_plan(path: Path) -> tuple[int, dict[str, KindPlan]]:
    data = NightPlan.model_validate(json.loads(path.read_text(encoding="utf-8")))
    kinds: dict[str, KindPlan] = {}
    for entry in data.kinds:
        kind = str(getattr(entry.kind, "value", entry.kind))
        when = str(getattr(entry.when, "value", entry.when))
        if kind in kinds:
            raise ValueError(f"{path.name}: kind {kind} listed twice")
        kinds[kind] = KindPlan(when, entry.model)
    return data.night_budget_s, kinds


class Planner:
    """Gate for the job runner: allowed(kind) and prepare(kind) (makes the model resident)."""

    def __init__(
        self,
        budget_s: int,
        kinds: dict[str, KindPlan],
        residency: Callable[[], Residency | None],
        tier: Callable[[], str | None],
        clock: Callable[[], float] = time.monotonic,
    ) -> None:
        self._budget_s = budget_s
        self._kinds = kinds
        self._residency = residency
        self._tier = tier
        self._clock = clock
        self.phase = "day"
        self._night_started: float | None = None
        self.done_tonight = 0
        self._night = 0  # number of the current (or last) night; jobs remember it (A3178)
        self._last_tick = -1
        self._job_seconds: dict[str, float] = {}  # by model, from the measurement run (B7 S7)
        self.measuring = False  # the measurement run holds the card (B7 S7)

    def set_job_seconds(self, seconds: dict[str, float]) -> None:
        """Measured seconds per job by model (B7 S7); used for the night budget."""
        self._job_seconds = dict(seconds)

    def expected_s(self, kind: str) -> float:
        model = self.model_of(kind)
        return self._job_seconds.get(model, 0.0) if model is not None else 0.0

    def change(self, phase: str, tick: int) -> bool:
        """Apply a phase change from the core; idempotent (review GW1 P2).

        The same phase again changes nothing (retry, service restart): the night budget keeps
        running. A lower tick with another phase is applied: loading an older save turns the
        clock back (review #82); the core sends its phase changes in order.
        Returns whether it changed.
        """
        self._last_tick = tick
        if phase == self.phase:
            return False
        if phase == "night":
            self.start_night()
        else:
            self.start_day()
        return True

    def start_night(self) -> None:
        self.phase = "night"
        self._night_started = self._clock()
        self.done_tonight = 0
        self._night += 1

    def start_day(self) -> None:
        self.phase = "day"
        self._night_started = None

    def budget_left_s(self) -> int:
        if self.phase != "night" or self._night_started is None:
            return self._budget_s
        return max(0, int(self._budget_s - (self._clock() - self._night_started)))

    def night_only(self, kind: str) -> bool:
        plan = self._kinds.get(kind)
        return plan is not None and plan.when == "night" and self._tier() != "comfort"

    def allowed(self, kind: str) -> bool:
        """May a job of this kind start now?"""
        if not self.night_only(kind):
            return True
        # A night job starts only if its measured time still fits into the budget (B7 S7);
        # unmeasured kinds need only some budget left.
        left = self.budget_left_s()
        return self.phase == "night" and left > 0 and left >= self.expected_s(kind)

    async def prepare(self, kind: str) -> None:
        """Make the kind's model resident before the job runs (no-op without model or residency)."""
        plan = self._kinds.get(kind)
        residency = self._residency()
        if (
            plan is None
            or plan.model is None
            or residency is None
            or not residency.knows(plan.model)
        ):
            return
        await residency.ensure(plan.model)
        residency.pin(plan.model)  # in use until done(kind): never unloaded mid-job (GW3 #85)

    def affinity(self, kind: str) -> int:
        """0 if the kind's model is resident now (run it first: no reloading), else 1."""
        plan = self._kinds.get(kind)
        residency = self._residency()
        if (
            plan is None
            or plan.model is None
            or residency is None
            or not residency.knows(plan.model)
        ):
            return 0
        return 0 if residency.is_loaded(plan.model) else 1

    def language_model_blocked(self) -> bool:
        """Review GW1 P1: a decision must not load the language model next to a night model that
        must not share the card (e.g. sound). Then the core stays in routine mode for a moment."""
        if self.measuring:
            return True  # the measurement run loads and unloads models one after the other
        model = self.model_of("question")
        residency = self._residency()
        if model is None or residency is None or not residency.knows(model):
            return False
        return not residency.fits_now(model)

    def release(self, kind: str) -> None:
        """The kind's handler uses no real model (mock backend): no residency changes for it, so a
        mock picture never unloads the language model. When it runs stays as in the plan."""
        plan = self._kinds.get(kind)
        if plan is not None:
            self._kinds[kind] = KindPlan(plan.when, None)

    def done(self, kind: str) -> None:
        """The job of this kind ended (done, failed or cancelled): its model may be unloaded."""
        plan = self._kinds.get(kind)
        residency = self._residency()
        if plan is None or plan.model is None or residency is None:
            return
        if residency.pinned(plan.model):
            residency.unpin(plan.model)

    def begin(self) -> int | None:
        """A job starts now: the number of the current night, or None by day (A3178)."""
        return self._night if self.phase == "night" else None

    def finished(self, started: int | None) -> None:
        """A job ended done. It counts for tonight only if it started in this night (A3178):
        a day job that reports back after night fell, or one begun the night before, does not."""
        if self.phase == "night" and started is not None and started == self._night:
            self.done_tonight += 1

    def model_of(self, kind: str) -> str | None:
        plan = self._kinds.get(kind)
        return plan.model if plan else None


__all__ = ["KindPlan", "Planner", "ResidencyError", "load_night_plan"]
