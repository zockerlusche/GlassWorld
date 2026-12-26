"""FastAPI application factory."""

from __future__ import annotations

import asyncio
import contextlib
import hashlib
import json
import re
import time
from collections import OrderedDict
from collections.abc import AsyncGenerator, Awaitable, Callable, Mapping
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Any, cast

import httpx
from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse, Response

from glassworld_ai import SERVICE_VERSION
from glassworld_ai.benchmark import Benchmark, HandlerProbe, OllamaLanguageProbe
from glassworld_ai.builder.plan import (
    MockBuilder,
    OllamaBuilder,
    ReplayBuilder,
    bounds_tolerance,
    loose_part_contact,
)
from glassworld_ai.calllog import CallLog
from glassworld_ai.chronicle import MockChronicles, OllamaChronicles, ReplayChronicles
from glassworld_ai.comfyui_discovery import ComfyFinder, Found, load_discovery
from glassworld_ai.config import Settings
from glassworld_ai.conversation import (
    Conversationalist,
    MockConversation,
    OllamaConversation,
    ReplayConversation,
    again_prompt,
)
from glassworld_ai.decider.backends import (
    Decider,
    DecisionError,
    MockDecider,
    ModelSettings,
    OllamaDecider,
    ReplayDecider,
)
from glassworld_ai.decider.mock import MockWeights
from glassworld_ai.decider.window import Window
from glassworld_ai.diagnostics import report
from glassworld_ai.dialogue import MockDialogues, OllamaDialogues, ReplayDialogues
from glassworld_ai.errors import error_response, install_error_handlers
from glassworld_ai.grounding import load_names, word_kinds
from glassworld_ai.hardware import HardwareInfo, detect_hardware, load_tiers, select_tier
from glassworld_ai.health import health_status
from glassworld_ai.help import HelpSuggester, MockHelp, OllamaHelp, ReplayHelp
from glassworld_ai.image import (
    ComfyImages,
    ImageSwitch,
    MockImages,
    load_image_settings,
)
from glassworld_ai.invention.flow import (
    MockInventions,
    OllamaInventions,
    ReplayInventions,
    safety_categories,
    tech_levels,
)
from glassworld_ai.jobs import Handler, JobConflictError, JobFailedError, JobRunner, JobsFullError
from glassworld_ai.llm.jobcall import InvalidOutputError, ModelCallSettings
from glassworld_ai.llm.ollama import (
    OllamaClient,
    OllamaResponseError,
    OllamaUnavailableError,
)
from glassworld_ai.memory.condense import MockMemory, OllamaMemory, ReplayMemory
from glassworld_ai.milestone import MockMilestones, OllamaMilestones, ReplayMilestones
from glassworld_ai.mock_words import MockWords
from glassworld_ai.model3d import Model3dJobs, load_model3d_settings
from glassworld_ai.model_setup import ModelSetup, load_catalog
from glassworld_ai.ollama_setup import OllamaSetup, load_runtime
from glassworld_ai.planner import Planner, load_night_plan
from glassworld_ai.probes import HttpProbes, Probes
from glassworld_ai.process.judge import (
    JudgeContext,
    MockProcesses,
    OllamaProcesses,
    ReplayProcesses,
    guard_settings,
)
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.questions.handlers import MockQuestions, OllamaQuestions, ReplayQuestions
from glassworld_ai.queue import DeadlineExpiredError, ModelQueue, QueueClosedError, QueueFullError
from glassworld_ai.residency import (
    ComfyUIDriver,
    HookDriver,
    OllamaDriver,
    Residency,
    ResidencyError,
    budget_mib,
    load_footprints,
)
from glassworld_ai.review import MockReviews, OllamaReviews, ReplayReviews
from glassworld_ai.safety import TextGuard
from glassworld_ai.security import make_access_guard
from glassworld_ai.selfcheck import image_ready, learn_by_day, self_check
from glassworld_ai.sound import MockSound, MossSound, MossWorker, load_generation_settings
from glassworld_ai.telling import ClaimCheck
from glassworld_ai.text_judge import OllamaTextJudge, TextJudge, categories
from glassworld_ai.texts import TextCatalog
from glassworld_ai.validation import ContractValidator
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.wordkind import KindMemory, LaterKinds, WordKinds
from glassworld_contracts import (
    CONTRACT_VERSION,
    ConversationRequest,
    DecisionRequest,
    DecisionResponse,
    GenerationJob,
    HealthStatus,
    HelpSuggestionsRequest,
    JobAccepted,
    JobList,
    NightItems,
    PhaseChange,
    PhaseStatus,
    TextCheckRequest,
    TextCheckResponse,
)

READY_LINE = "AI_SERVICE_READY port={port}"


def _call_log(settings: Settings, name: str) -> CallLog:
    """A capped call log in the log folder (D1192 #10)."""
    return CallLog(
        settings.log_dir / name,
        max_bytes=int(settings.log_max_mb * 1_000_000),
        keep=settings.log_keep,
    )


def create_app(
    settings: Settings,
    *,
    allowed_hosts: frozenset[str],
    probes: Probes | None = None,
    hardware: HardwareInfo | None = None,
    decider: Decider | None = None,
    helper: HelpSuggester | None = None,
    conversation: Conversationalist | None = None,
    text_judge: TextJudge | None = None,
    queue: ModelQueue | None = None,
    on_started: Callable[[], None] | None = None,
    request_exit: Callable[[], None] | None = None,
    transport: httpx.AsyncBaseTransport | None = None,
    job_handlers: Mapping[str, Handler] | None = None,
) -> FastAPI:
    """Build the app.

    Tests pass fake probes and fake hardware; the real service probes Ollama/ComfyUI over HTTP
    and detects the hardware once at start. `request_exit` stops the server (set by __main__);
    POST /shutdown calls it. The decider model is unloaded on every way out (lifespan end).
    """
    tiers = load_tiers(settings.hardware_tiers_file)  # fail fast on a broken data file
    game_vram, footprints = load_footprints(settings.model_footprints_file)
    night_budget, night_kinds = load_night_plan(settings.night_plan_file)
    ollama_runtime = load_runtime(settings.ollama_runtime_file)
    model_catalog = load_catalog(settings.model_downloads_file)

    @asynccontextmanager
    async def lifespan(app: FastAPI) -> AsyncGenerator[None]:
        async with httpx.AsyncClient(transport=transport) as client:
            ollama = OllamaClient(
                str(settings.ollama_url),
                settings.decider_model,
                client,
                settings.keep_alive,
                seed_offset=settings.sampling_seed_offset,
                num_ctx=settings.num_ctx,
            )
            app.state.ollama = ollama
            setup: OllamaSetup = app.state.ollama_setup
            autostart: asyncio.Task[bool] | None = None
            if settings.ollama_autostart and settings.decider_backend == "ollama":
                # B10 R3: our own installed copy is started (warm-up retries); the player's own
                # only with consent (review GW1 #122): saved (A3108, GW_AI_OLLAMA_START_CONSENT)
                # or asked now via POST /setup/ollama/start.
                autostart = asyncio.create_task(setup.ensure_running())
            if probes is None:
                app.state.probes = HttpProbes(settings, client)
            if hardware is None:
                _set_hardware(app, await asyncio.to_thread(detect_hardware))
            residency: Residency = app.state.residency  # exists once the hardware is known
            residency.register_driver(
                "ollama",
                OllamaDriver(
                    str(settings.ollama_url), client, settings.keep_alive, settings.num_ctx
                ),
            )
            if residency.knows(ollama.model):
                # A3268 c) (GWTL #55817): only through the residency, never past the budget, and
                # never while the night keeps the language model unloaded for images or sound
                ollama.load_with(
                    lambda: _load_language_model(residency, ollama.model),
                    lambda: not app.state.planner.language_model_blocked(),
                )
            comfy_driver = ComfyUIDriver(str(settings.comfyui_url), client)
            app.state.comfyui_driver = comfy_driver
            residency.register_driver("comfyui", comfy_driver)
            worker: MossWorker | None = app.state.moss_worker
            if worker is not None:
                # Starting the worker = loading MOSS, ending it = unloading (B8, GW3 #79); only
                # the residency does it, so it never shares the card with the language model.
                residency.register_driver(
                    "hook",
                    HookDriver(worker.load, worker.unload, is_alive=lambda _: worker.running),
                )
            if decider is None:
                app.state.decider = _build_decider(
                    settings,
                    ollama,
                    app.state.queue,
                    lambda: not app.state.planner.language_model_blocked(),
                )
            if helper is None:
                app.state.helper = _build_helper(settings, ollama, app.state.queue)
            if conversation is None:
                app.state.conversation = _build_conversation(settings, ollama, app.state.queue)
            if (
                text_judge is None
                and settings.text_guard_conversation
                and settings.decider_backend == "ollama"
            ):
                # A3145: the same AI text check for the player's name in the settings.
                app.state.text_judge = _text_judge(settings, ollama, app.state.queue)
            if job_handlers is None and settings.image_backend == "comfyui":
                app.state.jobs.register("image", _comfy_images(settings, client, app))
            switch: ImageSwitch | None = app.state.image_switch
            if switch is not None:
                # A3102: the player's ComfyUI, used per job when it is found ready.
                comfy = _comfy_images(settings, client, app, pin=True)
                app.state.image_comfy = comfy
                switch.attach(comfy, lambda: _image_ready(app))
            if job_handlers is None and settings.decider_backend == "ollama":
                app.state.jobs.register("question", _ollama_questions(settings, ollama, app))
                app.state.jobs.register("memory", _ollama_memory(settings, ollama, app))
                app.state.jobs.register("milestone", _ollama_milestones(settings, ollama, app))
                app.state.jobs.register("chronicle", _ollama_chronicles(settings, ollama, app))
                app.state.jobs.register("review", _ollama_reviews(settings, ollama, app))
                app.state.jobs.register("dialogue", _ollama_dialogues(settings, ollama, app))
                app.state.jobs.register("process", _ollama_processes(settings, ollama, app))
                app.state.jobs.register("invention", _ollama_inventions(settings, ollama, app))
                app.state.jobs.register("build_plan", _ollama_builder(settings, ollama, app))
            warm_task: asyncio.Task[None] | None = None
            if settings.warm_up and settings.decider_backend == "ollama":
                app.state.warm_up = "starting"
                warm_task = asyncio.create_task(_warm_up(app, ollama, settings.warm_up_retry_s))
            app.state.benchmark = _build_benchmark(settings, client, app)
            first_run: asyncio.Task[None] | None = None
            if (
                settings.benchmark_on_first_start
                and app.state.benchmark.state == "none"
                and app.state.benchmark.available
                and getattr(app.state, "tier", None) is not None
            ):
                first_run = asyncio.create_task(_first_benchmark(app, warm_task))
            if on_started is not None:
                on_started()
            try:
                yield
            finally:
                if warm_task is not None:
                    warm_task.cancel()
                    with contextlib.suppress(asyncio.CancelledError):
                        await warm_task
                await ollama.close()  # A3268 c): a background load ends with the service
                # Every way out (POST /shutdown, parent gone, signal) frees the VRAM: first close
                # the queue (waiting calls end at once, nothing reloads the model), then unload.
                app.state.stopping = True
                await app.state.queue.close()
                if first_run is not None:
                    first_run.cancel()
                    with contextlib.suppress(asyncio.CancelledError):
                        await first_run
                await app.state.benchmark.close()
                pending_start: asyncio.Task[bool] | None = getattr(app.state, "ollama_start", None)
                if pending_start is not None and not pending_start.done():
                    pending_start.cancel()
                    with contextlib.suppress(asyncio.CancelledError):
                        await pending_start
                if autostart is not None and not autostart.done():
                    autostart.cancel()
                    with contextlib.suppress(asyncio.CancelledError):
                        await autostart
                await app.state.jobs.close()
                with contextlib.suppress(ResidencyError):
                    await app.state.residency.release_all()  # also image/sound models (R3)
                if settings.decider_backend == "ollama":
                    with contextlib.suppress(
                        OllamaUnavailableError, OllamaResponseError, httpx.HTTPError
                    ):
                        await ollama.unload(timeout=10)
                await app.state.model_setup.close()
                await setup.close()  # only an Ollama the service started itself

    app = FastAPI(
        title="GlassWorld AI service",
        version=SERVICE_VERSION,
        lifespan=lifespan,
        docs_url=None,
        redoc_url=None,
        openapi_url=None,
    )
    validator = ContractValidator(settings.schemas_dir)
    app.state.ollama_setup = OllamaSetup(
        ollama_runtime,
        install_dir=settings.ollama_install_dir,
        ollama_url=str(settings.ollama_url),
        transport=transport,
        models_dir=settings.ollama_models_dir,
        start_timeout_s=settings.ollama_start_timeout_s,
        start_consent=settings.ollama_start_consent,
    )
    app.state.model_setup = ModelSetup(
        model_catalog,
        store_dir=settings.model_store_dir,
        ollama_url=str(settings.ollama_url),
        tier=lambda: getattr(app.state, "tier", None),
        transport=transport,
        ollama_models_dir=settings.ollama_models_dir,
        comfyui_models_dir=settings.comfyui_models_dir,
        comfyui_url=str(settings.comfyui_url),
    )
    app.state.queue = queue or ModelQueue(settings.queue_size)
    # Job kinds get their handlers in their own steps (question: B4a S2, image: B7 S5, ...).
    # The Ollama question handler needs the HTTP client and is registered in the lifespan.
    planner = Planner(
        night_budget,
        night_kinds,
        residency=lambda: getattr(app.state, "residency", None),
        tier=lambda: getattr(app.state, "tier", None),
    )
    app.state.planner = planner
    app.state.jobs = JobRunner(
        job_handlers if job_handlers is not None else _offline_handlers(settings),
        settings.job_capacity,
        gate=planner,
    )
    app.state.moss_worker = None
    if job_handlers is None:
        sound_handler, app.state.moss_worker = _sound_handler(settings)
        app.state.jobs.register("sound", sound_handler)
        if app.state.moss_worker is None:
            planner.release("sound")  # the mock needs no VRAM: keep the language model
        app.state.jobs.register(
            "model3d",
            Model3dJobs(
                load_model3d_settings(settings.content_dir),
                settings.model3d_image_dir,
                settings.model3d_output_dir,
                lambda: getattr(app.state, "tier", None),
                settings.model3d_backend,
            ),
        )
    # Without the model clients (tests, before the lifespan) the run has nothing to measure.
    app.state.benchmark = Benchmark(
        store=settings.benchmark_file,
        runner=app.state.jobs,
        residency=lambda: None,
        hardware=lambda: (None, "", 0),
        answer_tokens=settings.benchmark_answer_tokens,
        language=None,
        image=None,
        sound=None,
        on_result=planner.set_job_seconds,
        restore=_nothing,
    )
    app.state.image_switch = None
    app.state.comfyui_finder = ComfyFinder(
        load_discovery(settings.comfyui_discovery_file),
        str(settings.comfyui_url),
        transport=transport,
    )
    if job_handlers is None and settings.image_backend in ("mock", "auto"):
        # A3102: the switch makes the plain picture (off) or, in auto, uses the player's
        # ComfyUI per job; it makes that model resident itself, so the planner never loads it
        # for a plain picture (and a mock picture never unloads the language model).
        planner.release("image")
        switch = ImageSwitch(
            MockImages(
                load_image_settings(settings.content_dir),
                settings.prompts_dir,
                settings.image_output_dir,
                _image_tier(app),
                _text_guard(settings),
            ),
            "auto" if settings.image_backend == "auto" else "off",
        )
        app.state.image_switch = switch
        app.state.jobs.register("image", switch)

    def _set_hardware(target: FastAPI, info: HardwareInfo) -> None:
        target.state.hardware = info
        target.state.tier = select_tier(tiers, info)
        # B7 S2: budget = largest GPU minus the game; drivers come with the HTTP client.
        target.state.residency = Residency(footprints, budget_mib(info, game_vram), {})

    if probes is not None:
        app.state.probes = probes
    if hardware is not None:
        _set_hardware(app, hardware)
    if decider is not None:
        app.state.decider = decider
    if helper is not None:
        app.state.helper = helper
    if conversation is not None:
        app.state.conversation = conversation
    app.state.text_judge = text_judge  # A3145: None = no AI text check (mock), every text allowed
    app.state.warm_up = "done"
    app.state.ollama = None
    app.state.stopping = False
    app.state.decided = OrderedDict()  # A3068: answers by request id, for a repeated request
    app.state.deciding = {}  # A3068: computations under way, by request id
    install_error_handlers(app)
    token = settings.token.get_secret_value() if settings.token else None
    app.middleware("http")(make_access_guard(allowed_hosts, token))

    @app.get("/health")
    async def health() -> HealthStatus:
        current: Probes = app.state.probes
        info: HardwareInfo = app.state.hardware
        tier: str | None = app.state.tier
        return await health_status(
            current,
            settings.decider_model,
            info,
            tier,
            app.state.warm_up,
            tier_gate=settings.decider_backend == "ollama",  # mock/replay need no GPU
        )

    @app.post("/shutdown", status_code=202)
    async def shutdown() -> dict[str, str]:
        """Stop the server (ADR-0006). The model is unloaded when the app ends (lifespan)."""
        app.state.stopping = True  # no new model calls: they would load the model again
        await app.state.queue.close()  # waiting calls end now with model_unavailable
        await app.state.jobs.close()
        if request_exit is not None:
            asyncio.get_running_loop().call_soon(request_exit)
        return {"status": "stopping"}

    @app.post("/jobs")
    async def submit_job(request: Request) -> Response:
        """Accept a generation job (B7 R1); 202 with JobAccepted, also for a known job id."""
        body = await _read_body(request)
        if body is None:
            return error_response("bad_request", f"Request body above {MAX_BODY_BYTES} bytes.")
        try:
            data: object = json.loads(body)
        except (json.JSONDecodeError, UnicodeDecodeError):
            return error_response("bad_request", "Request body is not valid JSON.")
        problems = validator.errors("generation-job", data)
        rid, rtick = _ids_if_valid(data)
        if problems:
            return error_response(
                "bad_request",
                "Invalid GenerationJob: " + "; ".join(problems[:3]),
                request_id=rid,
                tick=rtick,
            )
        job = GenerationJob.model_validate(data)
        kind = str(job.kind.value)
        parts = sorted(job.payload.model_dump(exclude_none=True))
        if parts != [kind]:
            return error_response(
                "bad_request",
                f"payload must hold exactly the part '{kind}', got {parts}",
                request_id=rid,
                tick=rtick,
            )
        runner: JobRunner = app.state.jobs
        if app.state.stopping:
            return error_response(
                "model_unavailable", "Service is stopping.", request_id=rid, tick=rtick
            )
        if settings.decider_backend == "ollama" and getattr(app.state, "tier", "unknown") is None:
            # R9 like /decide: below the minimum tier no AI jobs; the hardware does not change.
            return error_response(
                "model_unavailable",
                "Hardware is below the minimum tier; routine mode only.",
                request_id=rid,
                tick=rtick,
                retryable=False,
            )
        if not runner.supports(kind):
            return error_response(
                "model_unavailable",
                f"Job kind '{kind}' is not supported by this service version.",
                request_id=rid,
                tick=rtick,
                retryable=False,
            )
        try:
            state, _ = runner.submit(job)
        except JobConflictError as error:
            return error_response("bad_request", str(error), request_id=rid, tick=rtick)
        except JobsFullError as error:
            return error_response("overloaded", str(error), request_id=rid, tick=rtick)
        accepted = JobAccepted.model_validate(
            {"contract_version": CONTRACT_VERSION, "job_id": rid, "state": state}
        )
        return JSONResponse(status_code=202, content=accepted.model_dump(mode="json"))

    def _phase_status() -> PhaseStatus:
        runner: JobRunner = app.state.jobs
        counts = runner.counts()
        return PhaseStatus.model_validate(
            {
                "contract_version": CONTRACT_VERSION,
                "phase": planner.phase,
                "budget_left_s": planner.budget_left_s(),
                "queued": counts["queued"],
                "running": counts["running"],
                "deferred": counts["deferred"],
                "done_tonight": planner.done_tonight,
            }
        )

    @app.post("/phase")
    async def change_phase(request: Request) -> Response:
        """Day/night from the core (B7 R3): night kinds may run in the night budget."""
        body = await _read_body(request)
        if body is None:
            return error_response("bad_request", f"Request body above {MAX_BODY_BYTES} bytes.")
        try:
            data: object = json.loads(body)
        except (json.JSONDecodeError, UnicodeDecodeError):
            return error_response("bad_request", "Request body is not valid JSON.")
        problems = validator.errors("phase-change", data)
        if problems:
            return error_response("bad_request", "Invalid PhaseChange: " + "; ".join(problems[:3]))
        change = PhaseChange.model_validate(data)
        phase = str(getattr(change.phase, "value", change.phase))
        changed = planner.change(phase, change.tick)
        if changed and phase == "day":
            model = planner.model_of("question")
            residency = getattr(app.state, "residency", None)
            if model and residency is not None and residency.knows(model):
                # Morning: the language model comes back for the day (runs in the background).
                app.state.morning = asyncio.get_running_loop().create_task(
                    _quietly(residency.ensure(model))
                )
        # B7 R10: a new night starts the list of night items with the jobs still open.
        app.state.jobs.start_night(phase == "night")
        app.state.jobs.reschedule()
        return JSONResponse(_phase_status().model_dump(mode="json"))

    @app.get("/phase")
    async def phase_status() -> Response:
        return JSONResponse(_phase_status().model_dump(mode="json"))

    @app.get("/night/items")
    async def night_items(since: int = 0) -> Response:
        """B7 R10 (D637): what the queue has to do tonight and what got done, numbered, for the
        dream scene; only the job's own references (inhabitant, object type, picture file),
        never the wording of a question, dream or memory."""
        if since < 0:
            return error_response("bad_request", "since must not be negative.")
        runner: JobRunner = app.state.jobs
        items = NightItems.model_validate(
            {
                "contract_version": CONTRACT_VERSION,
                "session": runner.session,
                "phase": _phase_status().phase,
                "items": runner.night_items(since),
            }
        )
        # A3109: 'learned' and 'dream' are optional - absent, never null. Dumped with their None,
        # every item broke the contract and the game threw the night list away (no dream, symbol
        # or fact ever showed). exclude_unset keeps the required nullable fields (inhabitant,
        # object_type, image), which are always set.
        return JSONResponse(items.model_dump(mode="json", exclude_unset=True))

    @app.get("/setup/ollama")
    async def ollama_setup_status() -> Response:
        """B10 R3: is a usable Ollama there, and what the download would be (dialog, R4)."""
        setup: OllamaSetup = app.state.ollama_setup
        return JSONResponse((await setup.status()).model_dump(mode="json"))

    @app.post("/setup/ollama/download")
    async def ollama_setup_download(request: Request) -> Response:
        """Load Ollama, only with {"consent": true} from the game's dialog; poll the GET."""
        refused = await _consent_refused(request)
        if refused is not None:
            return refused
        setup: OllamaSetup = app.state.ollama_setup
        setup.start_download()
        return JSONResponse((await setup.status()).model_dump(mode="json"), status_code=202)

    @app.post("/setup/ollama/start")
    async def ollama_setup_start(request: Request) -> Response:
        """Start an installed Ollama, also the player's own, only with {"consent": true}."""
        refused = await _consent_refused(request)
        if refused is not None:
            return refused
        setup: OllamaSetup = app.state.ollama_setup
        app.state.ollama_start = asyncio.create_task(setup.ensure_running(external=True))
        await asyncio.sleep(0)  # let it reach "starting"
        return JSONResponse((await setup.status()).model_dump(mode="json"), status_code=202)

    async def _consent_refused(request: Request) -> Response | None:
        return (await _consented(request))[0]

    async def _consented(request: Request) -> tuple[Response | None, dict[str, object]]:
        body = await _read_body(request)
        try:
            data: object = json.loads(body or b"null")
        except (json.JSONDecodeError, UnicodeDecodeError):
            data = None
        if not isinstance(data, dict) or cast(dict[str, object], data).get("consent") is not True:
            refused = error_response(
                "bad_request", 'The player has to agree first: {"consent": true}.', retryable=False
            )
            return refused, {}
        if app.state.stopping:
            return error_response("model_unavailable", "Service is stopping."), {}
        return None, cast(dict[str, object], data)

    def _learn_by_day() -> dict[str, object]:
        """B2652 (A1568): the switch 'learn by day' is offered by tier and measured speed."""
        run: Benchmark = app.state.benchmark
        result: dict[str, Any] = run.result or {}
        language = cast(dict[str, object], result.get("language") or {})
        seconds = language.get("seconds_per_job")
        # A JSON true is an int in Python: only real numbers count (review GW1 #284).
        measured = (
            float(seconds)
            if isinstance(seconds, (int, float)) and not isinstance(seconds, bool)
            else None
        )
        return learn_by_day(tiers, app.state.tier, measured)

    @app.get("/setup/check")
    async def setup_check() -> Response:
        """W1703 rule 2: per AI a state with text and fix hint (keys); answers at once."""
        await _locate_comfyui(app)
        ollama = (await app.state.ollama_setup.status()).model_dump(mode="json")
        models = (await app.state.model_setup.status()).model_dump(mode="json")
        return JSONResponse(
            self_check(ollama, models, app.state.tier, app.state.warm_up, _learn_by_day())
        )

    @app.post("/diagnostics")
    async def diagnostics_report() -> Response:
        """W1703 rule 4: a report without tokens or user paths, written into the log folder."""
        ollama = (await app.state.ollama_setup.status()).model_dump(mode="json")
        models = (await app.state.model_setup.status()).model_dump(mode="json")
        current = await health()
        fields = [getattr(settings, name) for name in type(settings).model_fields]
        known = [v for v in fields if isinstance(v, Path)]
        result = report(
            check=self_check(ollama, models, app.state.tier, app.state.warm_up, _learn_by_day()),
            health=current.model_dump(mode="json"),
            ollama=ollama,
            models=models,
            log_dir=settings.log_dir,
            known_dirs=[*known, Path.home()],
        )
        return JSONResponse(result)

    @app.get("/setup/image")
    async def image_choice_status() -> Response:
        """A3102: the player's choice of the image AI and whether a ComfyUI was found."""
        return JSONResponse(_image_choice(app))

    @app.post("/setup/image")
    async def image_choice_set(request: Request) -> Response:
        """A3102: the player chose auto (their own ComfyUI when ready) or off (plain pictures)."""
        switch: ImageSwitch | None = app.state.image_switch
        if switch is None:
            return error_response(
                "bad_request", "The image backend is fixed by the configuration.", retryable=False
            )
        body = await _read_body(request)
        try:
            data: object = json.loads(body or b"null")
        except (json.JSONDecodeError, UnicodeDecodeError):
            data = None
        choice = cast(dict[str, object], data).get("choice") if isinstance(data, dict) else None
        if choice not in ("auto", "off"):
            return error_response(
                "bad_request", 'Choose the image AI: {"choice": "auto" | "off"}.', retryable=False
            )
        switch.choice = choice
        if switch.choice == "auto":
            await _locate_comfyui(app, force=True)
        return JSONResponse(_image_choice(app))

    @app.get("/setup/models")
    async def model_setup_status() -> Response:
        """B10 R4: the detected tier's models, what is there and what the dialog offers."""
        await _locate_comfyui(app)
        models: ModelSetup = app.state.model_setup
        return JSONResponse((await models.status()).model_dump(mode="json"))

    @app.post("/setup/models/download")
    async def model_setup_download(request: Request) -> Response:
        """Load the agreed models: {"consent": true, "models": [ids], "replace": [ids]?}."""
        refused, data = await _consented(request)
        if refused is not None:
            return refused
        ids = data.get("models")
        if (
            not isinstance(ids, list)
            or not ids
            or not all(isinstance(i, str) for i in cast(list[object], ids))
        ):
            return error_response(
                "bad_request", 'Name the agreed models: {"models": [ids]}.', retryable=False
            )
        replace = data.get("replace", [])
        if not isinstance(replace, list) or not all(
            isinstance(i, str) for i in cast(list[object], replace)
        ):
            return error_response(
                "bad_request", "replace must be a list of model ids.", retryable=False
            )
        models: ModelSetup = app.state.model_setup
        unknown = models.start(
            [str(i) for i in cast(list[object], ids)],
            [str(i) for i in cast(list[object], replace)],
        )
        if unknown:
            return error_response(
                "bad_request", f"Not offered for this tier: {', '.join(unknown)}.", retryable=False
            )
        await asyncio.sleep(0)
        return JSONResponse((await models.status()).model_dump(mode="json"), status_code=202)

    @app.post("/setup/models/cancel")
    async def model_setup_cancel() -> Response:
        """Stop the model download; what is on disk stays and the next download continues."""
        models: ModelSetup = app.state.model_setup
        await models.cancel()
        return JSONResponse((await models.status()).model_dump(mode="json"))

    @app.post("/setup/ollama/cancel")
    async def ollama_setup_cancel() -> Response:
        """Stop the download; what is on disk stays and the next download continues."""
        setup: OllamaSetup = app.state.ollama_setup
        await setup.cancel()
        return JSONResponse((await setup.status()).model_dump(mode="json"))

    @app.get("/benchmark")
    async def benchmark_status() -> Response:
        """B7 S7: the measurement run's state and last result."""
        return JSONResponse(app.state.benchmark.status().model_dump(mode="json"))

    @app.post("/benchmark")
    async def benchmark_start() -> Response:
        """Measure again (or for the first time); runs in the background, poll GET /benchmark."""
        run: Benchmark = app.state.benchmark
        if not run.available:
            return error_response(
                "model_unavailable", "No local model to measure (mock backends).", retryable=False
            )
        if app.state.stopping:
            return error_response("model_unavailable", "Service is stopping.")
        run.start()
        return JSONResponse(run.status().model_dump(mode="json"), status_code=202)

    @app.get("/jobs/{job_id}")
    async def job_status(job_id: str) -> Response:
        runner: JobRunner = app.state.jobs
        status = runner.status(job_id)
        if status is None:
            # Retryable: the service may have restarted; the core sends a new attempt (new id).
            return error_response(
                "not_found",
                "Unknown job id (the service may have restarted).",
                request_id=job_id if _UUID.fullmatch(job_id) else None,
                retryable=True,
            )
        return JSONResponse(status.model_dump(mode="json", exclude_unset=True))

    @app.delete("/jobs/{job_id}", status_code=204)
    async def cancel_job(job_id: str) -> Response:
        """Forget a job (orphaned after loading a save); idempotent, unknown ids are fine."""
        runner: JobRunner = app.state.jobs
        runner.cancel(job_id)
        return Response(status_code=204)

    @app.get("/jobs")
    async def list_jobs(state: str | None = None) -> Response:
        if state is not None and state not in _JOB_STATES:
            return error_response("bad_request", f"Unknown job state '{state}'.")
        runner: JobRunner = app.state.jobs
        listing = JobList.model_validate(
            {"contract_version": CONTRACT_VERSION, "jobs": runner.listing(state)[:1024]}
        )
        return JSONResponse(listing.model_dump(mode="json"))

    @app.post("/decide")
    async def decide(request: Request) -> Response:
        received = time.monotonic()
        body = await _read_body(request)
        if body is None:
            return error_response("bad_request", f"Request body above {MAX_BODY_BYTES} bytes.")
        try:
            data: object = json.loads(body)
        except (json.JSONDecodeError, UnicodeDecodeError):
            return error_response("bad_request", "Request body is not valid JSON.")
        problems = validator.errors("decision-request", data) or _worn_problems(data)
        if problems:
            rid, rtick = _ids_if_valid(data)
            return error_response(
                "bad_request",
                "Invalid DecisionRequest: " + "; ".join(problems[:3]),
                request_id=rid,
                tick=rtick,
            )
        decision_request = DecisionRequest.model_validate(data)
        request_id = str(getattr(decision_request.request_id, "root", decision_request.request_id))
        deadline = received + decision_request.deadline_ms / 1000
        if app.state.stopping:
            return error_response(
                "model_unavailable",
                "Service is stopping.",
                request_id=request_id,
                tick=decision_request.tick,
            )
        if settings.decider_backend == "ollama" and getattr(app.state, "tier", "unknown") is None:
            # R9: not retryable - the hardware does not change, the core stays in routine mode.
            return error_response(
                "model_unavailable",
                "Hardware is below the minimum tier; routine mode only.",
                request_id=request_id,
                tick=decision_request.tick,
                retryable=False,
            )
        if settings.decider_backend == "ollama" and planner.language_model_blocked():
            # Night (review GW1 P1): a model that must not share the card is resident (e.g. sound);
            # loading the language model now would overflow the VRAM. Routine mode for a moment.
            return error_response(
                "model_unavailable",
                "Computing night: the language model is unloaded for another model.",
                request_id=request_id,
                tick=decision_request.tick,
            )
        current: Decider = app.state.decider
        try:
            answer = await _decide_once(app, current, decision_request, deadline, body)
        except DecisionError as error:
            return error_response(
                error.code, str(error), request_id=request_id, tick=decision_request.tick
            )
        except Exception as error:
            return error_response(
                "internal", type(error).__name__, request_id=request_id, tick=decision_request.tick
            )
        return JSONResponse(answer.model_dump(mode="json"))

    @app.post("/conversation")
    async def conversation_route(request: Request) -> Response:
        """B6 R13 (A1342): an inhabitant answers the player; the player waits (PLAYER)."""
        received = time.monotonic()
        body = await _read_body(request)
        if body is None:
            return error_response("bad_request", f"Request body above {MAX_BODY_BYTES} bytes.")
        try:
            data: object = json.loads(body)
        except (json.JSONDecodeError, UnicodeDecodeError):
            return error_response("bad_request", "Request body is not valid JSON.")
        problems = validator.errors("conversation-request", data)
        if problems:
            rid, rtick = _ids_if_valid(data)
            return error_response(
                "bad_request",
                "Invalid ConversationRequest: " + "; ".join(problems[:3]),
                request_id=rid,
                tick=rtick,
            )
        talk = ConversationRequest.model_validate(data)
        request_id = str(getattr(talk.request_id, "root", talk.request_id))
        deadline = received + talk.deadline_ms / 1000
        tick = talk.tick
        if app.state.stopping:
            return error_response(
                "model_unavailable", "Service is stopping.", request_id=request_id, tick=tick
            )
        if settings.decider_backend == "ollama" and (
            getattr(app.state, "tier", "unknown") is None or planner.language_model_blocked()
        ):
            return error_response(
                "model_unavailable",
                "The language model is not available now.",
                request_id=request_id,
                tick=tick,
            )
        current: Conversationalist = app.state.conversation
        try:
            answer = await current.answer(talk, deadline)
        except JobFailedError as error:
            return error_response(
                error.code, str(error), request_id=request_id, tick=tick, retryable=error.retryable
            )
        except Exception as error:
            return error_response(
                "internal", type(error).__name__, request_id=request_id, tick=tick
            )
        return JSONResponse(answer.model_dump(mode="json"))

    @app.post("/help-suggestions")
    async def help_suggestions(request: Request) -> Response:
        """B6 R8/R10 (F5238): 1-3 calm suggestions for the player; the player waits (PLAYER)."""
        received = time.monotonic()
        body = await _read_body(request)
        if body is None:
            return error_response("bad_request", f"Request body above {MAX_BODY_BYTES} bytes.")
        try:
            data: object = json.loads(body)
        except (json.JSONDecodeError, UnicodeDecodeError):
            return error_response("bad_request", "Request body is not valid JSON.")
        problems = validator.errors("help-suggestions-request", data)
        if problems:
            rid, rtick = _ids_if_valid(data)
            return error_response(
                "bad_request",
                "Invalid HelpSuggestionsRequest: " + "; ".join(problems[:3]),
                request_id=rid,
                tick=rtick,
            )
        help_request = HelpSuggestionsRequest.model_validate(data)
        request_id = str(getattr(help_request.request_id, "root", help_request.request_id))
        deadline = received + help_request.deadline_ms / 1000
        tick = help_request.tick
        if app.state.stopping:
            return error_response(
                "model_unavailable", "Service is stopping.", request_id=request_id, tick=tick
            )
        if settings.decider_backend == "ollama" and (
            getattr(app.state, "tier", "unknown") is None or planner.language_model_blocked()
        ):
            return error_response(
                "model_unavailable",
                "The language model is not available now.",
                request_id=request_id,
                tick=tick,
            )
        current: HelpSuggester = app.state.helper
        try:
            answer = await current.suggest(help_request, deadline)
        except JobFailedError as error:
            return error_response(
                error.code, str(error), request_id=request_id, tick=tick, retryable=error.retryable
            )
        except Exception as error:
            return error_response(
                "internal", type(error).__name__, request_id=request_id, tick=tick
            )
        return JSONResponse(answer.model_dump(mode="json"))

    @app.post("/text-check")
    async def text_check(request: Request) -> Response:
        """A3145 (B6 R13, GWTL #52681): the AI text check of the player's name before the game
        uses it - the player waits (PLAYER). Without the check (mock) every text is allowed."""
        received = time.monotonic()
        body = await _read_body(request)
        if body is None:
            return error_response("bad_request", f"Request body above {MAX_BODY_BYTES} bytes.")
        try:
            data: object = json.loads(body)
        except (json.JSONDecodeError, UnicodeDecodeError):
            return error_response("bad_request", "Request body is not valid JSON.")
        problems = validator.errors("text-check-request", data)
        if problems:
            rid, _ = _ids_if_valid(data)
            return error_response(
                "bad_request",
                "Invalid TextCheckRequest: " + "; ".join(problems[:3]),
                request_id=rid,
            )
        check = TextCheckRequest.model_validate(data)
        request_id = str(getattr(check.request_id, "root", check.request_id))
        if app.state.stopping:
            return error_response(
                "model_unavailable", "Service is stopping.", request_id=request_id
            )
        judge: TextJudge | None = app.state.text_judge
        if judge is None:
            return JSONResponse(_text_check_answer(request_id, True, None, "mock", "mock", 0, 1))
        locale = str(getattr(check.locale, "value", check.locale))
        try:
            kind = str(getattr(check.kind, "value", check.kind))  # player_name (guard/text v4+)
            verdict = await judge.judge(
                check.text, locale, kind, received + check.deadline_ms / 1000
            )
        except DeadlineExpiredError:
            return error_response("timeout", "No verdict in time.", request_id=request_id)
        except (QueueFullError, QueueClosedError):
            return error_response("overloaded", "The model queue is full.", request_id=request_id)
        except (InvalidOutputError, OSError) as error:
            return error_response("model_unavailable", type(error).__name__, request_id=request_id)
        model = str(getattr(getattr(judge, "_client", None), "model", "model"))
        return JSONResponse(
            _text_check_answer(
                request_id,
                verdict.allowed,
                verdict.category,
                "model",
                model,
                verdict.latency_ms,
                max(1, min(3, verdict.attempts)),
            )
        )

    return app


def _text_check_answer(
    request_id: str,
    allowed: bool,
    category: str | None,
    source: str,
    model: str,
    latency_ms: int,
    attempts: int,
) -> dict[str, object]:
    """A3145: a TextCheckResponse as JSON (the category only when the text is not allowed)."""
    return TextCheckResponse.model_validate(
        {
            "contract_version": CONTRACT_VERSION,
            "request_id": request_id,
            "allowed": allowed,
            "safety_category": None if allowed else category,
            "meta": {
                "source": source,
                "model": model[:64],
                "latency_ms": latency_ms,
                "attempts": attempts,
            },
        }
    ).model_dump(mode="json")


MAX_BODY_BYTES = 256 * 1024  # largest request; real ones are a few KiB


async def _quietly(work: Awaitable[None]) -> None:
    """Background model load: a failure only means the next job loads it (logged by the driver)."""
    with contextlib.suppress(Exception):
        await work


async def _read_body(request: Request) -> bytes | None:
    """The request body, or None if it is larger than MAX_BODY_BYTES (read stops there)."""
    chunks: list[bytes] = []
    size = 0
    async for chunk in request.stream():
        size += len(chunk)
        if size > MAX_BODY_BYTES:
            return None
        chunks.append(chunk)
    return b"".join(chunks)


_JOB_STATES = frozenset({"queued", "running", "done", "failed", "deferred"})
_UUID = re.compile(r"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")


def _worn_problems(data: object) -> list[str]:
    """B2540: at most one worn part per slot (JSON Schema cannot say this; review GW1 #98)."""
    inhabitant = cast(dict[str, object], data).get("inhabitant") if isinstance(data, dict) else None
    worn = cast(dict[str, object], inhabitant).get("worn") if isinstance(inhabitant, dict) else None
    if not isinstance(worn, list):
        return []
    slots = [
        str(cast(dict[str, object], item).get("slot"))
        for item in cast(list[object], worn)
        if isinstance(item, dict)
    ]
    doubled = sorted({s for s in slots if slots.count(s) > 1})
    return [f"inhabitant.worn: more than one part in slot {s}" for s in doubled]


DECIDED_KEPT = 512  # answers kept for a repeated request (a load sends the open ones again)


async def _decide_once(
    app: FastAPI, decider: Decider, request: DecisionRequest, deadline: float, body: bytes
) -> DecisionResponse:
    """A3068 (A3066, D3723 B10 equation b): the same request - the same id with the same content -
    is answered once. After loading, the core sends its open questions again as they were; the
    service gives the answer it gave (or is computing) instead of a second one. The same id with
    other content is computed anew; errors are not kept (a retry after 'overloaded' computes)."""
    request_id = str(getattr(request.request_id, "root", request.request_id))
    digest = hashlib.sha256(json.dumps(json.loads(body), sort_keys=True).encode()).hexdigest()
    decided: OrderedDict[str, tuple[str, DecisionResponse]] = app.state.decided
    deciding: dict[str, tuple[str, asyncio.Task[DecisionResponse]]] = app.state.deciding
    if (kept := decided.get(request_id)) is not None and kept[0] == digest:
        decided.move_to_end(request_id)
        return kept[1]
    running = deciding.get(request_id)
    if running is None or running[0] != digest:
        running = (digest, asyncio.ensure_future(decider.decide(request, deadline)))
        deciding[request_id] = running
    try:
        answer = await asyncio.shield(running[1])
    finally:
        if running[1].done() and deciding.get(request_id) is running:
            del deciding[request_id]
    decided[request_id] = (digest, answer)
    decided.move_to_end(request_id)
    while len(decided) > DECIDED_KEPT:
        decided.popitem(last=False)
    return answer


def _ids_if_valid(data: object) -> tuple[str | None, int | None]:
    """request_id and tick of an invalid request, if they themselves are valid (for the core)."""
    if not isinstance(data, dict):
        return None, None
    fields = cast(dict[str, object], data)
    rid = fields.get("request_id")
    tick = fields.get("tick")
    valid_rid = rid if isinstance(rid, str) and _UUID.fullmatch(rid) else None
    valid_tick = (
        tick if isinstance(tick, int) and not isinstance(tick, bool) and tick >= 0 else None
    )
    return valid_rid, valid_tick


async def _load_language_model(residency: Residency, model: str) -> None:
    """A3268 c): the background load of a call that found the model missing in Ollama (/api/ps) -
    only through the residency (budget, never-together models). The residency may still count it
    as loaded (Ollama let it go after a long pause or was restarted, GWTL #55898): forget that
    first, then load. A refusal (budget, no driver) becomes OllamaUnavailableError, so decisions
    and conversations answer model_unavailable with their log line as for any missing model."""
    residency.lost(model)
    try:
        await residency.ensure(model)
    except ResidencyError as error:
        raise OllamaUnavailableError(f"the language model cannot be loaded: {error}") from error


async def _warm_up(app: FastAPI, ollama: OllamaClient, retry_s: float) -> None:
    """Load the model; on failure stay "failed" (degraded) and try again after `retry_s`."""
    while True:
        try:
            residency: Residency = app.state.residency
            if residency.knows(ollama.model):
                # Through the residency: it unloads never-together models (e.g. sound) first and
                # refuses a model above the budget. A refusal is a failed warm-up, never a
                # load past the budget (review GW1 N1). A3268 c): a call's background load goes
                # the same way; the residency's lock makes it one load, never two.
                await residency.ensure(ollama.model)
            else:
                await ollama.warm_up(timeout=300)  # model without footprint: not tracked
            app.state.warm_up = "done"
            return
        except (OllamaUnavailableError, OllamaResponseError, httpx.HTTPError, ResidencyError):
            app.state.warm_up = "failed"
        await asyncio.sleep(retry_s)


def _sound_handler(settings: Settings) -> tuple[Handler, MossWorker | None]:
    """Sound jobs (D471 D7): the MOSS worker if configured, otherwise the deterministic mock."""
    generation = load_generation_settings(settings.content_dir)
    if settings.sound_backend == "moss":
        if (
            settings.moss_python is None
            or settings.moss_model_dir is None
            or settings.moss_code_dir is None
        ):
            raise ValueError(
                "sound_backend moss needs moss_python, moss_model_dir and moss_code_dir"
            )
        worker = MossWorker(
            settings.moss_python,
            settings.moss_worker_script,
            settings.moss_model_dir,
            settings.moss_code_dir,
            settings.moss_start_timeout_s,
        )
        handler = MossSound(
            worker, settings.sound_output_dir, generation, settings.sound_render_timeout_s
        )
        return handler, worker
    return MockSound(settings.sound_output_dir, generation), None


def _text_guard(settings: Settings) -> TextGuard:
    return TextGuard.from_file(settings.content_dir / "safety" / "rules.json")


async def _nothing() -> None:
    return None


async def _first_benchmark(app: FastAPI, warm_task: asyncio.Task[None] | None) -> None:
    """Measure once after the first start, when the warm-up is over (B7 R6)."""
    if warm_task is not None:
        with contextlib.suppress(Exception):
            await warm_task
    run: Benchmark = app.state.benchmark
    run.start()


def _bench_job(kind: str, payload: dict[str, object], seed: int) -> GenerationJob:
    return GenerationJob.model_validate(
        {
            "contract_version": CONTRACT_VERSION,
            "request_id": BENCH_IDS[kind],
            "tick": 0,
            "seed": seed,
            "display_locale": "en",
            "kind": kind,
            "priority": 0,
            "inhabitant": None,
            "object": None,
            "payload": {kind: payload},
        }
    )


BENCH_IDS = {
    "image": "00000000-0000-8000-8000-0000000b0001",
    "sound": "00000000-0000-8000-8000-0000000b0002",
}


def _build_benchmark(settings: Settings, client: httpx.AsyncClient, app: FastAPI) -> Benchmark:
    """The measurement run with probes for the models this PC really uses (B7 S7)."""
    runner: JobRunner = app.state.jobs
    planner: Planner = app.state.planner
    tier: str | None = getattr(app.state, "tier", None)
    language = (
        OllamaLanguageProbe(
            str(settings.ollama_url),
            client,
            settings.decider_model,
            settings.keep_alive,
            num_ctx=settings.num_ctx,  # A3268: measured as it is used, loaded once
        )
        if settings.decider_backend == "ollama"
        else None
    )
    image: HandlerProbe | None = None
    image_handler = runner.handler("image")
    plans = load_image_settings(settings.content_dir).by_tier
    plan = plans.get(tier) if tier is not None else None
    if settings.image_backend == "comfyui" and image_handler is not None and plan is not None:
        width, height = load_image_settings(settings.content_dir).sizes["icon"]
        image_payload: dict[str, object] = {
            "subject": "a smooth round pebble",  # D1096 #12: nature, no possible invention
            "purpose": "icon",
            "style": "warm_comic",
            "width": width,
            "height": height,
            "object_type": None,
        }
        image = HandlerProbe(
            plan.model, image_handler, lambda seed: _bench_job("image", image_payload, seed)
        )
    sound: HandlerProbe | None = None
    sound_handler = runner.handler("sound")
    if settings.sound_backend == "moss" and sound_handler is not None:
        generation = json.loads(
            (settings.content_dir / "sound" / "generation.json").read_text(encoding="utf-8")
        )
        sound_payload: dict[str, object] = {
            "description": "wooden door creaks",
            "kind": "one_shot",
            "seconds": generation["seconds"]["one_shot"],
            "steps": generation["default_steps"],
            "object_type": None,
        }
        sound = HandlerProbe(
            "moss-sound", sound_handler, lambda seed: _bench_job("sound", sound_payload, seed)
        )

    def hardware() -> tuple[str | None, str, int]:
        info: HardwareInfo | None = getattr(app.state, "hardware", None)
        if info is None or not info.gpus:
            return tier, "", 0
        largest = max(info.gpus, key=lambda g: g.vram_mib)
        return tier, largest.name, largest.vram_mib

    async def restore() -> None:
        residency: Residency | None = getattr(app.state, "residency", None)
        model = settings.decider_model
        if planner.phase == "day" and residency is not None and residency.knows(model):
            await residency.ensure(model)  # the language model back for the day

    def measuring(on: bool) -> None:
        planner.measuring = on

    return Benchmark(
        store=settings.benchmark_file,
        runner=runner,
        residency=lambda: getattr(app.state, "residency", None),
        hardware=hardware,
        answer_tokens=settings.benchmark_answer_tokens,
        language=language,
        image=image,
        sound=sound,
        on_result=planner.set_job_seconds,
        restore=restore,
        measuring=measuring,
        overall_timeout_s=settings.benchmark_timeout_s,
    )


def _image_tier(app: FastAPI) -> Callable[[], str | None]:
    return lambda: getattr(app.state, "tier", None)


def _comfy_images(
    settings: Settings, client: httpx.AsyncClient, app: FastAPI, *, pin: bool = False
) -> ComfyImages:
    async def ensure(model_id: str) -> None:
        residency: Residency | None = getattr(app.state, "residency", None)
        if residency is not None and residency.knows(model_id):
            await residency.ensure(model_id)
            if pin:
                # A3102: the switch's ComfyUI job pins its model itself (the planner does not,
                # see planner.release): never unloaded mid-job.
                residency.pin(model_id)

    def release(model_id: str) -> None:
        residency: Residency | None = getattr(app.state, "residency", None)
        if residency is not None and residency.pinned(model_id):
            residency.unpin(model_id)

    return ComfyImages(
        base_url=str(settings.comfyui_url),
        client=client,
        settings=load_image_settings(settings.content_dir),
        workflows_dir=settings.image_workflows_dir,
        prompts_dir=settings.prompts_dir,
        content_dir=settings.content_dir,
        output_dir=settings.image_output_dir,
        tier=_image_tier(app),
        ensure_model=ensure,
        poll_s=settings.image_poll_s,
        timeout_s=settings.image_timeout_s,
        guard=_text_guard(settings),
        release_model=release if pin else None,
    )


async def _locate_comfyui(app: FastAPI, *, force: bool = False) -> Found | None:
    """A3102: in auto, look for the player's ComfyUI (not too often) and tell its address and
    folder to the model setup, the image handler and the residency. Off: nothing is searched."""
    finder: ComfyFinder = app.state.comfyui_finder
    switch: ImageSwitch | None = app.state.image_switch
    if switch is None or switch.choice != "auto":
        return finder.found
    found = await finder.find(force=force)
    if found is not None:
        cast(ModelSetup, app.state.model_setup).locate_comfyui(found.url, found.models_dir)
        comfy: ComfyImages | None = getattr(app.state, "image_comfy", None)
        if comfy is not None:
            comfy.use_url(found.url)
        driver: ComfyUIDriver | None = getattr(app.state, "comfyui_driver", None)
        if driver is not None:
            driver.use_url(found.url)
    return found


async def _image_ready(app: FastAPI) -> bool:
    """A3102: may this job use the player's ComfyUI? Its self-check line says ready."""
    await _locate_comfyui(app)
    models = (await cast(ModelSetup, app.state.model_setup).status()).model_dump(mode="json")
    return image_ready(models)


def _image_choice(app: FastAPI) -> dict[str, object]:
    switch: ImageSwitch | None = app.state.image_switch
    finder: ComfyFinder = app.state.comfyui_finder
    return {
        "contract_version": CONTRACT_VERSION,
        "choice": switch.choice if switch is not None else "auto",
        "comfyui_found": finder.found is not None,
    }


def _offline_handlers(settings: Settings) -> dict[str, Handler]:
    """Handlers that need no model client: mock and replay."""
    vocab = Vocabulary.load(settings.content_dir / "vocabulary")
    if settings.decider_backend == "mock":
        words = MockWords.load(settings.content_dir)
        return {
            "question": MockQuestions(vocab, words),
            "memory": MockMemory(),
            "milestone": MockMilestones(),
            "chronicle": MockChronicles(),
            "review": MockReviews(words),
            "dialogue": MockDialogues(),
            "process": MockProcesses(),
            "invention": MockInventions(vocab, words),
            "build_plan": MockBuilder(),
        }
    if settings.decider_backend == "replay":
        template = load_prompt(
            settings.prompts_dir, settings.question_prompt, settings.question_prompt_version
        )
        return {
            "question": ReplayQuestions(_question_log(settings), template, vocab),
            "memory": ReplayMemory(_memory_log(settings)),
            "chronicle": ReplayChronicles(
                _chronicle_log(settings),
                _text_guard(settings),
                _texts(settings),
                load_prompt(
                    settings.prompts_dir,
                    settings.chronicle_prompt,
                    settings.chronicle_prompt_version,
                ),
            ),
            "milestone": ReplayMilestones(
                _milestone_log(settings),
                _text_guard(settings),
                _texts(settings),
                load_prompt(
                    settings.prompts_dir,
                    settings.milestone_prompt,
                    settings.milestone_prompt_version,
                ),
            ),
            "review": ReplayReviews(
                _review_log(settings),
                _text_guard(settings),
                vocab.ids("mood"),
                _texts(settings),
                load_prompt(
                    settings.prompts_dir, settings.review_prompt, settings.review_prompt_version
                ).settings,
            ),
            "dialogue": ReplayDialogues(
                _dialogue_log(settings),
                _text_guard(settings),
                _texts(settings),
                load_prompt(
                    settings.prompts_dir, settings.dialogue_prompt, settings.dialogue_prompt_version
                ).settings,
            ),
            "process": ReplayProcesses(_process_log(settings), _judge_context(settings)),
            "invention": ReplayInventions(
                _invention_log(settings),
                *_invention_prompts(settings),
                vocab,
                tech_levels(settings.content_dir),
                safety_categories(settings.content_dir),
                _texts(settings),
            ),
            "build_plan": ReplayBuilder(
                _builder_log(settings),
                bounds_tolerance(settings.content_dir),
                load_prompt(
                    settings.prompts_dir, settings.builder_prompt, settings.builder_prompt_version
                ),
            ),
        }
    return {}


def _invention_log(settings: Settings) -> CallLog:
    return _call_log(settings, "inventions.jsonl")


def _invention_prompts(settings: Settings) -> tuple[PromptTemplate, PromptTemplate]:
    return (
        load_prompt(
            settings.prompts_dir, settings.invention_prompt, settings.invention_prompt_version
        ),
        load_prompt(settings.prompts_dir, settings.guard_prompt, settings.guard_prompt_version),
    )


def _ollama_inventions(settings: Settings, ollama: OllamaClient, app: FastAPI) -> OllamaInventions:
    inventor, guard = _invention_prompts(settings)
    return OllamaInventions(
        client=ollama,
        queue=app.state.queue,
        inventor=inventor,
        guard=guard,
        vocab=Vocabulary.load(settings.content_dir / "vocabulary"),
        levels=tech_levels(settings.content_dir),
        settings=_call_settings(settings),
        log=_invention_log(settings),
        safety=safety_categories(settings.content_dir),
        texts=_texts(settings),
    )


def _process_log(settings: Settings) -> CallLog:
    return _call_log(settings, "processes.jsonl")


def _judge_context(settings: Settings) -> JudgeContext:
    template = load_prompt(
        settings.prompts_dir, settings.process_prompt, settings.process_prompt_version
    )
    return JudgeContext(
        settings.content_dir,
        Vocabulary.load(settings.content_dir / "vocabulary"),
        guard_settings(template),
        combine=template.settings.get("combine") is True,
        physics_from_data=template.settings.get("physics_from_data") is True,
        neutral_order=template.settings.get("neutral_order") is True,
        prompt_settings=template.settings,
        texts=_texts(settings),
    )


def _ollama_processes(settings: Settings, ollama: OllamaClient, app: FastAPI) -> OllamaProcesses:
    return OllamaProcesses(
        client=ollama,
        queue=app.state.queue,
        template=load_prompt(
            settings.prompts_dir, settings.process_prompt, settings.process_prompt_version
        ),
        context=_judge_context(settings),
        settings=_call_settings(settings),
        log=_process_log(settings),
    )


def _chronicle_log(settings: Settings) -> CallLog:
    return _call_log(settings, "chronicle.jsonl")


def _ollama_chronicles(settings: Settings, ollama: OllamaClient, app: FastAPI) -> OllamaChronicles:
    return OllamaChronicles(
        client=ollama,
        queue=app.state.queue,
        template=load_prompt(
            settings.prompts_dir, settings.chronicle_prompt, settings.chronicle_prompt_version
        ),
        settings=_call_settings(settings),
        log=_chronicle_log(settings),
        guard=_text_guard(settings),
        texts=_texts(settings),
    )


def _milestone_log(settings: Settings) -> CallLog:
    return _call_log(settings, "milestones.jsonl")


def _ollama_milestones(settings: Settings, ollama: OllamaClient, app: FastAPI) -> OllamaMilestones:
    return OllamaMilestones(
        client=ollama,
        queue=app.state.queue,
        template=load_prompt(
            settings.prompts_dir, settings.milestone_prompt, settings.milestone_prompt_version
        ),
        settings=_call_settings(settings),
        log=_milestone_log(settings),
        guard=_text_guard(settings),
        texts=_texts(settings),
    )


def _review_log(settings: Settings) -> CallLog:
    return _call_log(settings, "review.jsonl")


def _dialogue_log(settings: Settings) -> CallLog:
    return _call_log(settings, "dialogue.jsonl")


def _ollama_dialogues(settings: Settings, ollama: OllamaClient, app: FastAPI) -> OllamaDialogues:
    return OllamaDialogues(
        client=ollama,
        queue=app.state.queue,
        template=load_prompt(
            settings.prompts_dir, settings.dialogue_prompt, settings.dialogue_prompt_version
        ),
        settings=_call_settings(settings),
        log=_dialogue_log(settings),
        guard=_text_guard(settings),
        texts=_texts(settings),
        quiet=Vocabulary.load(settings.content_dir / "vocabulary").silent_when_false,
    )


def _texts(settings: Settings) -> TextCatalog:
    return TextCatalog.load(settings.content_dir / "i18n")


def _ollama_reviews(settings: Settings, ollama: OllamaClient, app: FastAPI) -> OllamaReviews:
    return OllamaReviews(
        client=ollama,
        queue=app.state.queue,
        template=load_prompt(
            settings.prompts_dir, settings.review_prompt, settings.review_prompt_version
        ),
        settings=_call_settings(settings),
        log=_review_log(settings),
        guard=_text_guard(settings),
        moods=Vocabulary.load(settings.content_dir / "vocabulary").ids("mood"),
        texts=_texts(settings),
        quiet=Vocabulary.load(settings.content_dir / "vocabulary").silent_when_false,
    )


def _builder_log(settings: Settings) -> CallLog:
    return _call_log(settings, "builder.jsonl")


def _ollama_builder(settings: Settings, ollama: OllamaClient, app: FastAPI) -> OllamaBuilder:
    return OllamaBuilder(
        client=ollama,
        queue=app.state.queue,
        template=load_prompt(
            settings.prompts_dir, settings.builder_prompt, settings.builder_prompt_version
        ),
        settings=_call_settings(settings),
        log=_builder_log(settings),
        tolerance=bounds_tolerance(settings.content_dir),
        texts=_texts(settings),
        contact=loose_part_contact(settings.content_dir),
        shapes=Vocabulary.load(settings.content_dir / "vocabulary").entries.get("shape"),
    )


def _memory_log(settings: Settings) -> CallLog:
    return _call_log(settings, "memory.jsonl")


def _call_settings(settings: Settings) -> ModelCallSettings:
    return ModelCallSettings(
        temperature=settings.temperature,
        num_ctx=settings.num_ctx,
        max_retries=settings.max_retries,
        call_timeout_s=settings.question_call_timeout_s,
    )


def _ollama_memory(settings: Settings, ollama: OllamaClient, app: FastAPI) -> OllamaMemory:
    return OllamaMemory(
        client=ollama,
        queue=app.state.queue,
        template=load_prompt(
            settings.prompts_dir, settings.memory_prompt, settings.memory_prompt_version
        ),
        settings=_call_settings(settings),
        log=_memory_log(settings),
    )


def _question_log(settings: Settings) -> CallLog:
    return _call_log(settings, "questions.jsonl")


def _ollama_questions(settings: Settings, ollama: OllamaClient, app: FastAPI) -> OllamaQuestions:
    return OllamaQuestions(
        client=ollama,
        queue=app.state.queue,
        template=load_prompt(
            settings.prompts_dir, settings.question_prompt, settings.question_prompt_version
        ),
        vocab=Vocabulary.load(settings.content_dir / "vocabulary"),
        settings=_call_settings(settings),
        log=_question_log(settings),
        is_night=lambda: getattr(app.state, "planner", None) is not None
        and app.state.planner.phase == "night",
        texts=_texts(settings),
    )


def _build_conversation(
    settings: Settings, ollama: OllamaClient, queue: ModelQueue
) -> Conversationalist:
    guard = TextGuard.from_file(settings.content_dir / "safety" / "rules.json")
    vocab = Vocabulary.load(settings.content_dir / "vocabulary")
    expressions = {e: vocab.describe("expression", e) or e for e in vocab.ids("expression")}
    log = _call_log(settings, "conversation.jsonl")
    if settings.decider_backend == "mock":
        return MockConversation()
    texts = TextCatalog.load(settings.content_dir / "i18n")
    if settings.decider_backend == "replay":
        return ReplayConversation(
            log,
            guard,
            expressions,
            texts,
            prompts_dir=settings.prompts_dir,
            names=load_names(settings.content_dir),
            voice_kinds=tuple(
                Vocabulary.load(settings.content_dir / "vocabulary").ids("voice_kind")
            ),
        )
    vocabulary = Vocabulary.load(settings.content_dir / "vocabulary")
    template = load_prompt(
        settings.prompts_dir, settings.conversation_prompt, settings.conversation_prompt_version
    )
    return OllamaConversation(
        client=ollama,
        queue=queue,
        template=template,
        again=again_prompt(settings.prompts_dir, template),  # A3275 (v19): refusals said again
        settings=_call_settings(settings),
        log=log,
        guard=guard,
        expressions=expressions,
        texts=texts,
        names=load_names(settings.content_dir),  # W1737: names are no invented things
        # A1538: what the voice's text is, from the vocabulary (only a v6 prompt asks for it)
        voice_kinds=tuple(vocabulary.ids("voice_kind")),
        # A1805: what a tip or a suggestion may name (properties, actions of the world)
        tip_words=(
            {p: vocabulary.describe("property", p) or p for p in vocabulary.ids("property")},
            {a: vocabulary.describe("action", a) or a for a in vocabulary.general_ids("action")},
        ),
        judge=_text_judge(settings, ollama, queue) if settings.text_guard_conversation else None,
        retries=settings.text_guard_reply_retries,
        quiet=vocabulary.silent_when_false,  # A3149
        # A3258 part 2: claims of properties it does not know (only a reply v17+ asks for it)
        claims=ClaimCheck.load(settings.content_dir, vocabulary.ids("property"), texts),
    )


def _text_judge(settings: Settings, ollama: OllamaClient, queue: ModelQueue) -> OllamaTextJudge:
    """A3137 PR2 (B6 R13): the AI text check of the conversation (guard/text, same model)."""
    return OllamaTextJudge(
        client=ollama,
        queue=queue,
        template=load_prompt(
            settings.prompts_dir, settings.text_guard_prompt, settings.text_guard_prompt_version
        ),
        ids=categories(settings.content_dir),
        settings=_call_settings(settings),
        log=_call_log(settings, "text_guard.jsonl"),
    )


def _build_helper(settings: Settings, ollama: OllamaClient, queue: ModelQueue) -> HelpSuggester:
    guard = TextGuard.from_file(settings.content_dir / "safety" / "rules.json")
    log = _call_log(settings, "help.jsonl")
    if settings.decider_backend == "mock":
        return MockHelp()
    template = load_prompt(settings.prompts_dir, settings.help_prompt, settings.help_prompt_version)
    if settings.decider_backend == "replay":
        return ReplayHelp(log, guard, template)
    return OllamaHelp(
        client=ollama,
        queue=queue,
        template=template,
        settings=_call_settings(settings),
        log=log,
        guard=guard,
        texts=_texts(settings),
    )


def _build_decider(
    settings: Settings,
    ollama: OllamaClient,
    queue: ModelQueue,
    may_judge: Callable[[], bool] = lambda: True,
) -> Decider:
    vocab = Vocabulary.load(settings.content_dir / "vocabulary")
    log = _call_log(settings, "decider.jsonl")
    if settings.decider_backend == "mock":
        weights = settings.content_dir / "ai" / "mock-weights.json"
        return MockDecider(MockWeights.load(weights) if weights.exists() else None)
    if settings.decider_backend == "replay":
        return ReplayDecider(log, vocab)
    template = load_prompt(
        settings.prompts_dir, settings.decider_prompt, settings.decider_prompt_version
    )
    asks = word_kinds(template.settings)
    kinds = (
        LaterKinds(
            WordKinds(
                client=ollama,
                template=load_prompt(settings.prompts_dir, asks[0], asks[1]),
                memory=KindMemory(settings.wordkind_file),
            ),
            queue,
            may_run=may_judge,  # never while the night keeps the language model unloaded
        )
        if asks is not None
        else None
    )
    return OllamaDecider(
        client=ollama,
        queue=queue,
        template=template,
        vocab=vocab,
        settings=ModelSettings(
            temperature=settings.temperature,
            num_ctx=settings.num_ctx,
            char_budget=settings.prompt_char_budget,
            max_retries=settings.max_retries,
            window=Window.from_settings(settings),  # A3278
        ),
        log=log,
        texts=TextCatalog.load(settings.content_dir / "i18n"),
        kinds=kinds,
    )
