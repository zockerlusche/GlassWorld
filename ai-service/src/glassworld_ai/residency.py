"""Model residency (B7 R2): which AI models are in VRAM, loading and unloading on purpose.

The budget is the VRAM of the largest GPU minus what the game needs (content/hardware/models.json,
B2514 T6). Before a model is used, `ensure` makes room: models that must never run together
are unloaded first, then the least recently used ones until the new model fits. Two big models
are never loaded at the same time above the budget. The values (VRAM, load time) are data,
measured through the GPU queue (B7 S3); the service only adds and compares them.

Drivers do the actual work per runtime: Ollama (keep_alive), ComfyUI (POST /free) and hooks that
other handlers register (e.g. the sound model of B8). When the planner runs what (day/night) is
B7 S4; this module only answers "make model X resident".
"""

from __future__ import annotations

import asyncio
import json
import time
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from pathlib import Path
from typing import Protocol

import httpx

from glassworld_ai.hardware import HardwareInfo
from glassworld_contracts.models.model_footprints_schema import ModelFootprints


class ResidencyError(Exception):
    """A model cannot be made resident (unknown, larger than the budget, or a driver failed).

    `permanent` is True when waiting does not help on this hardware (model larger than the
    budget): the job then fails as not retryable, so the core falls back at once (review #82).
    """

    def __init__(self, message: str, *, permanent: bool = False) -> None:
        super().__init__(message)
        self.permanent = permanent


@dataclass(frozen=True)
class Footprint:
    model_id: str
    role: str
    runtime: str
    vram_mib: int
    load_s: float
    never_with: frozenset[str]


class Driver(Protocol):
    async def load(self, model_id: str) -> None: ...
    async def unload(self, model_id: str) -> None: ...


def load_footprints(path: Path) -> tuple[int, dict[str, Footprint]]:
    """game_vram_mib and the footprints by model id from content/hardware/models.json."""
    data = ModelFootprints.model_validate(json.loads(path.read_text(encoding="utf-8")))
    models: dict[str, Footprint] = {}
    for m in data.models:
        runtime = str(getattr(m.runtime, "value", m.runtime))
        role = str(getattr(m.role, "value", m.role))
        if m.id in models:
            raise ValueError(f"{path.name}: model {m.id} listed twice")
        models[m.id] = Footprint(m.id, role, runtime, m.vram_mib, m.load_s, frozenset(m.never_with))
    for footprint in models.values():
        unknown = sorted(footprint.never_with - set(models))
        if unknown:
            raise ValueError(
                f"{path.name}: {footprint.model_id} never_with unknown models {unknown}"
            )
    return data.game_vram_mib, models


def budget_mib(hardware: HardwareInfo, game_vram_mib: int) -> int:
    """VRAM the AI models may use: largest GPU minus the game (0 without a GPU)."""
    largest = max((g.vram_mib for g in hardware.gpus), default=0)
    return max(0, largest - game_vram_mib)


class Residency:
    """Keeps the loaded models within the budget. One change at a time (lock)."""

    def __init__(
        self,
        footprints: dict[str, Footprint],
        budget: int,
        drivers: dict[str, Driver],
        clock: Callable[[], float] = time.monotonic,
    ) -> None:
        self._footprints = footprints
        self._budget = budget
        self._drivers = dict(drivers)
        self._clock = clock
        self._loaded: dict[str, float] = {}  # model id -> last use
        self._lock = asyncio.Lock()
        self._pins: dict[str, int] = {}  # model id -> jobs using it right now (never evicted)
        self._unpinned = asyncio.Event()

    def driver_for(self, runtime: str) -> Driver | None:
        return self._drivers.get(runtime)

    def pin(self, model_id: str) -> None:
        """A job uses the model now: it is not unloaded until unpin (review GW3 #85)."""
        self._pins[model_id] = self._pins.get(model_id, 0) + 1

    def unpin(self, model_id: str) -> None:
        count = self._pins.get(model_id, 0) - 1
        if count > 0:
            self._pins[model_id] = count
        else:
            self._pins.pop(model_id, None)
        self._unpinned.set()

    def pinned(self, model_id: str) -> bool:
        return self._pins.get(model_id, 0) > 0

    @property
    def budget_mib(self) -> int:
        return self._budget

    def fits_now(self, model_id: str) -> bool:
        """Could the model run now WITHOUT unloading anything (loaded, or room and no conflict)?"""
        if model_id in self._loaded:
            return True
        wanted = self._footprint(model_id)
        conflict = any(
            other in wanted.never_with or model_id in self._footprint(other).never_with
            for other in self._loaded
        )
        return not conflict and self.used_mib() + wanted.vram_mib <= self._budget

    def is_loaded(self, model_id: str) -> bool:
        return model_id in self._loaded

    def knows(self, model_id: str) -> bool:
        """Whether models.json has a footprint for the model."""
        return model_id in self._footprints

    def loaded(self) -> list[str]:
        return sorted(self._loaded)

    def used_mib(self) -> int:
        return sum(self._footprints[m].vram_mib for m in self._loaded)

    def register_driver(self, runtime: str, driver: Driver) -> None:
        """Hook for other handlers (e.g. GW3's sound model, runtime "hook")."""
        self._drivers[runtime] = driver

    def mark_loaded(self, model_id: str) -> None:
        """Note a model that is already in VRAM. Refused when it breaks the budget or a
        never-together rule; then load it with `ensure` instead (which makes room first)."""
        wanted = self._footprint(model_id)
        if model_id in self._loaded:
            self._loaded[model_id] = self._clock()
            return
        conflicts = [
            other
            for other in self._loaded
            if other in wanted.never_with or model_id in self._footprint(other).never_with
        ]
        if conflicts or self.used_mib() + wanted.vram_mib > self._budget:
            raise ResidencyError(
                f"{model_id} cannot be marked loaded next to {sorted(self._loaded)}"
            )
        self._loaded[model_id] = self._clock()

    def lost(self, model_id: str) -> None:
        """A3268 c) (GWTL #55898): Ollama no longer has the model loaded (keep_alive after a long
        pause, a restart, another context size) while it still counts as resident here - forget
        it, so the next `ensure` loads it. Not while a load runs (the lock is held): that load is
        about to make it resident, and forgetting it then would load it twice."""
        if not self._lock.locked():
            self._loaded.pop(model_id, None)

    async def ensure(self, model_id: str) -> None:
        """Make `model_id` resident; unloads conflicting and least recently used models first.

        A model a job is using (pinned) is never unloaded: ensure waits until it is free, without
        holding the lock (a running job may ensure its own model meanwhile).
        """
        wanted = self._footprint(model_id)
        if model_id in self._loaded and self._still_loaded(wanted):
            self._loaded[model_id] = self._clock()  # already there: no waiting behind others
            return
        while True:
            self._unpinned.clear()
            async with self._lock:
                if model_id in self._loaded and not self._still_loaded(wanted):
                    del self._loaded[model_id]  # e.g. the sound worker ended (timeout, crash)
                if model_id in self._loaded:
                    self._loaded[model_id] = self._clock()
                    return
                if wanted.vram_mib > self._budget:
                    raise ResidencyError(
                        f"{model_id} needs {wanted.vram_mib} MiB, budget is {self._budget} MiB",
                        permanent=True,
                    )
                victims = self._victims(model_id, wanted)
                if victims is not None:
                    for other in victims:
                        if other in self._loaded:  # a ComfyUI /free may have taken it already
                            await self._unload(other)
                    await self._driver(wanted).load(model_id)
                    self._loaded[model_id] = self._clock()
                    return
            await self._unpinned.wait()  # a needed model is in use: wait for the job to end

    def _victims(self, model_id: str, wanted: Footprint) -> list[str] | None:
        """Models to unload for `wanted` (conflicts, then least recently used free ones), or None
        when that would need a model a job is using right now."""
        victims = [
            m
            for m in sorted(self._loaded)
            if m in wanted.never_with or model_id in self._footprint(m).never_with
        ]
        if any(self.pinned(m) for m in victims):
            return None
        used = self.used_mib() - sum(self._footprint(m).vram_mib for m in victims)
        free = sorted(
            (m for m in self._loaded if m not in victims and not self.pinned(m)),
            key=lambda m: (self._loaded[m], m),
        )
        while used + wanted.vram_mib > self._budget:
            if not free:
                return None
            oldest = free.pop(0)
            victims.append(oldest)
            used -= self._footprint(oldest).vram_mib
        return victims

    def _still_loaded(self, footprint: Footprint) -> bool:
        driver = self._drivers.get(footprint.runtime)
        alive = getattr(driver, "alive", None)
        return bool(alive(footprint.model_id)) if callable(alive) else True

    async def release(self, model_id: str) -> None:
        """Unload a model now (e.g. the language model at night)."""
        async with self._lock:
            if model_id in self._loaded:
                await self._unload(model_id)

    async def release_all(self) -> None:
        """Unload every resident model; tries all of them and reports the failures at the end."""
        async with self._lock:
            failed: list[str] = []
            for model_id in sorted(self._loaded):
                if model_id not in self._loaded:  # gone with a ComfyUI /free before
                    continue
                try:
                    await self._unload(model_id)
                except ResidencyError as error:
                    failed.append(f"{model_id}: {error}")
            if failed:
                raise ResidencyError("could not unload " + "; ".join(failed))

    def _footprint(self, model_id: str) -> Footprint:
        found = self._footprints.get(model_id)
        if found is None:
            raise ResidencyError(
                f"no footprint for model {model_id} (content/hardware/models.json)"
            )
        return found

    def _driver(self, footprint: Footprint) -> Driver:
        driver = self._drivers.get(footprint.runtime)
        if driver is None:
            raise ResidencyError(
                f"no driver for runtime {footprint.runtime} ({footprint.model_id})"
            )
        return driver

    async def _unload(self, model_id: str) -> None:
        footprint = self._footprint(model_id)
        await self._driver(footprint).unload(model_id)
        del self._loaded[model_id]
        if footprint.runtime == "comfyui":  # POST /free unloads every ComfyUI model
            for other in [m for m in self._loaded if self._footprint(m).runtime == "comfyui"]:
                del self._loaded[other]


# --- drivers ------------------------------------------------------------------------------


class OllamaDriver:
    """Loads with an empty generate call, unloads with keep_alive 0 (Ollama API). `num_ctx`
    (A3268): the context size the calls use - loading with another one loads twice."""

    def __init__(
        self,
        base_url: str,
        client: httpx.AsyncClient,
        keep_alive: str,
        num_ctx: int | None = None,
    ) -> None:
        self._base = base_url.rstrip("/")
        self._client = client
        self._keep_alive = keep_alive
        self._num_ctx = num_ctx

    async def load(self, model_id: str) -> None:
        body: dict[str, object] = {"model": model_id, "prompt": "", "keep_alive": self._keep_alive}
        if self._num_ctx is not None:
            body["options"] = {"num_ctx": self._num_ctx}
        await self._post(body, timeout=300)

    async def unload(self, model_id: str) -> None:
        await self._post({"model": model_id, "keep_alive": 0}, timeout=30)

    async def _post(self, body: dict[str, object], timeout: float) -> None:
        try:
            response = await self._client.post(
                f"{self._base}/api/generate", json=body, timeout=timeout
            )
        except httpx.HTTPError as error:
            raise ResidencyError(f"Ollama: {type(error).__name__}") from error
        if response.status_code >= 400:
            raise ResidencyError(f"Ollama answered {response.status_code}")


class ComfyUIDriver:
    """ComfyUI loads a model with the first workflow that uses it; POST /free unloads all."""

    def __init__(self, base_url: str, client: httpx.AsyncClient) -> None:
        self._base = base_url.rstrip("/")
        self._client = client

    def use_url(self, base_url: str) -> None:
        """A3102: the player's ComfyUI was found at another address."""
        self._base = base_url.rstrip("/")

    async def load(self, model_id: str) -> None:
        return None  # loaded by the image job's workflow (B7 S5)

    async def unload(self, model_id: str) -> None:
        try:
            response = await self._client.post(
                f"{self._base}/free",
                json={"unload_models": True, "free_memory": True},
                timeout=30,
            )
        except httpx.HTTPError as error:
            raise ResidencyError(f"ComfyUI: {type(error).__name__}") from error
        if response.status_code >= 400:
            raise ResidencyError(f"ComfyUI answered {response.status_code}")


@dataclass
class HookDriver:
    """Driver from two callables, for models a handler loads itself (sound, B8)."""

    on_load: Callable[[str], Awaitable[None]]
    on_unload: Callable[[str], Awaitable[None]]

    is_alive: Callable[[str], bool] | None = None

    async def load(self, model_id: str) -> None:
        await self.on_load(model_id)

    async def unload(self, model_id: str) -> None:
        await self.on_unload(model_id)

    def alive(self, model_id: str) -> bool:
        """Is the model still in VRAM? (A worker process may have ended on its own.)"""
        return self.is_alive(model_id) if self.is_alive is not None else True
