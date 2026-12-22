"""A3102: the service finds the player's ComfyUI and picks the picture per job (auto / off)."""

from __future__ import annotations

import asyncio
import json
from pathlib import Path, PureWindowsPath
from typing import Any, cast

import httpx
import pytest
from fastapi import FastAPI

from conftest import REFERENCE_PC, TEST_HOST, TOKEN, FakeProbes
from glassworld_ai.app import create_app
from glassworld_ai.comfyui_discovery import (
    ComfyFinder,
    Discovery,
    candidates,
    load_discovery,
    models_folder,
)
from glassworld_ai.config import Settings
from glassworld_ai.decider.backends import MockDecider
from glassworld_ai.image import ComfyImages, ImageSwitch, MockImages, load_image_settings
from glassworld_ai.jobs import JobFailedError, JobOutcome
from glassworld_ai.validation import ContractValidator
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
JOB_DATA: dict[str, Any] = json.loads(
    (REPO / "contracts/examples/valid/generation-job.image-vessel.json").read_text("utf-8")
)
JOB = GenerationJob.model_validate(JOB_DATA)
DISCOVERY = load_discovery(REPO / "content/ai/comfyui-discovery.json")


# --- the models folder from /internal/folder_paths ---------------------------------------
def test_the_models_folder_is_the_parent_of_a_model_kinds_first_folder() -> None:
    windows = {
        "checkpoints": [["E:\\KI\\ComfyUI\\models\\checkpoints"], [".safetensors"]],
        "vae": ["E:\\KI\\ComfyUI\\models\\vae", "D:\\extra\\vae"],
    }
    assert str(models_folder(windows)) == str(PureWindowsPath("E:/KI/ComfyUI/models"))
    # diffusion_models lists models/unet first; text_encoders models/clip second
    assert models_folder({"diffusion_models": ["/srv/comfy/models/unet"]}) == Path(
        "/srv/comfy/models"
    )


@pytest.mark.parametrize(
    "answer",
    [
        None,
        [],
        "models",
        {},
        {"vae": []},
        {"vae": [7]},
        {"vae": ["/somewhere/my_vaes"]},  # an extra folder of another name: not the models folder
        {"custom_nodes": ["/srv/comfy/custom_nodes"]},
    ],
)
def test_an_unexpected_answer_gives_no_folder(answer: object) -> None:
    assert models_folder(answer) is None


def test_only_this_computer_is_searched() -> None:
    urls = candidates("http://127.0.0.1:8188", (8188, 8000))
    assert urls == ["http://127.0.0.1:8188", "http://127.0.0.1:8000"]
    # B2459: a configured address elsewhere is never asked
    assert candidates("http://192.168.1.20:8188", (8188,)) == ["http://127.0.0.1:8188"]
    assert DISCOVERY.ports[0] == 8188 and 8000 in DISCOVERY.ports


# --- a fake ComfyUI on one port --------------------------------------------------------
class FakeComfy:
    """Answers only on the given port; folder_paths as given (None = route missing)."""

    def __init__(self, port: int | None, folder_paths: object | None, nodes: bool = True) -> None:
        self.port = port
        self.folder_paths = folder_paths
        self.nodes = nodes
        self.calls: list[str] = []

    def handler(self, request: httpx.Request) -> httpx.Response:
        self.calls.append(f"{request.url.host}:{request.url.port}{request.url.path}")
        if request.url.host != "127.0.0.1" or request.url.port != self.port:
            raise httpx.ConnectError("refused", request=request)
        path = request.url.path
        if path == "/system_stats":
            return httpx.Response(200, json={"system": {"comfyui_version": "0.44.0"}})
        if path == "/internal/folder_paths":
            if self.folder_paths is None:
                return httpx.Response(404, text="not found")
            return httpx.Response(200, json=self.folder_paths)
        if path.startswith("/object_info/"):
            node = path.rsplit("/", 1)[1]
            return httpx.Response(200, json={node: {}} if self.nodes else {})
        return httpx.Response(404)


def _finder(fake: FakeComfy, clock: list[float]) -> ComfyFinder:
    return ComfyFinder(
        Discovery((8188, 8000), 1.0, 60.0),
        "http://127.0.0.1:8188",
        transport=httpx.MockTransport(fake.handler),
        clock=lambda: clock[0],
        is_dir=lambda _: True,
    )


def test_a_comfyui_on_the_desktop_port_is_found_with_its_folder() -> None:
    fake = FakeComfy(8000, {"vae": ["/srv/comfy/models/vae"]})
    found = asyncio.run(_finder(fake, [0.0]).find())
    assert found is not None
    assert found.url == "http://127.0.0.1:8000"
    assert found.models_dir == Path("/srv/comfy/models")


def test_without_the_internal_route_the_address_is_known_but_not_the_folder() -> None:
    fake = FakeComfy(8188, None)
    found = asyncio.run(_finder(fake, [0.0]).find())
    assert found is not None and found.url == "http://127.0.0.1:8188"
    assert found.models_dir is None


def test_while_nothing_is_found_it_searches_again_only_now_and_then() -> None:
    fake = FakeComfy(None, None)
    clock = [0.0]
    finder = _finder(fake, clock)

    async def scenario() -> None:
        assert await finder.find() is None
        asked = len(fake.calls)
        clock[0] = 30.0
        assert await finder.find() is None
        assert len(fake.calls) == asked  # within search_again_s: not asked again
        fake.port, fake.folder_paths = 8188, {"vae": ["/c/models/vae"]}
        clock[0] = 61.0
        found = await finder.find()
        assert found is not None and found.models_dir == Path("/c/models")
        asked = len(fake.calls)
        clock[0] = 500.0
        assert await finder.find() == found  # found with folder: kept, not asked again
        assert len(fake.calls) == asked
        await finder.find(force=True)
        assert len(fake.calls) > asked

    asyncio.run(scenario())


# --- the switch -------------------------------------------------------------------------
class StubComfy:
    def __init__(self, fail: bool = False) -> None:
        self.fail = fail
        self.jobs = 0

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        self.jobs += 1
        if self.fail:
            raise JobFailedError("model_unavailable", "ComfyUI: ConnectError", retryable=True)
        result: dict[str, object] = {"image": {"file": "img-x.png", "seed_used": 1}}
        return JobOutcome(result, "comfyui", "z-image-turbo", "image/object.v1", 9000, 1)


def _switch(settings: Settings, tier: str, choice: str) -> ImageSwitch:
    out = settings.log_dir.parent / "images"
    mock = MockImages(
        load_image_settings(REPO / "content"), settings.prompts_dir, out, lambda: tier
    )
    return ImageSwitch(mock, "auto" if choice == "auto" else "off")


def _ready(value: bool) -> Any:
    async def ready() -> bool:
        return value

    return ready


def test_off_makes_the_plain_picture_marked_as_a_placeholder(settings: Settings) -> None:
    """GWTL #54776: the plain picture is never shown - also with the image AI off it is marked as
    a placeholder (the game shows the thing itself), and ComfyUI is not asked."""
    switch = _switch(settings, "standard", "off")
    comfy = StubComfy()
    switch.attach(cast(ComfyImages, comfy), _ready(True))
    outcome = asyncio.run(switch(JOB))
    assert outcome.source == "mock" and comfy.jobs == 0
    assert cast(dict[str, Any], outcome.result["image"])["placeholder"] is True


def test_auto_uses_the_players_comfyui_when_it_is_ready(settings: Settings) -> None:
    switch = _switch(settings, "standard", "auto")
    comfy = StubComfy()
    switch.attach(cast(ComfyImages, comfy), _ready(True))
    outcome = asyncio.run(switch(JOB))
    assert outcome.source == "comfyui" and comfy.jobs == 1
    assert "placeholder" not in cast(dict[str, Any], outcome.result["image"])


@pytest.mark.parametrize(("ready", "fail"), [(False, False), (True, True)])
def test_auto_without_a_ready_comfyui_gives_a_placeholder_to_ask_again(
    settings: Settings, ready: bool, fail: bool
) -> None:
    switch = _switch(settings, "standard", "auto")
    switch.attach(cast(ComfyImages, StubComfy(fail)), _ready(ready))
    outcome = asyncio.run(switch(JOB))
    assert outcome.source == "mock"
    assert cast(dict[str, Any], outcome.result["image"])["placeholder"] is True
    status = {
        "contract_version": "0.2",
        "job_id": JOB_DATA["request_id"],
        "tick": JOB.tick,
        "kind": "image",
        "state": "done",
        "result": outcome.result,
        "error": None,
        "provenance": {
            "source": outcome.source,
            "model": outcome.model,
            "prompt_version": outcome.prompt_version,
            "seed": JOB.seed,
            "latency_ms": outcome.latency_ms,
            "attempts": outcome.attempts,
        },
    }
    assert ContractValidator(settings.schemas_dir).errors("job-status", status) == []


def test_auto_on_a_tier_without_image_ai_fails_as_before(settings: Settings) -> None:
    switch = _switch(settings, "minimum", "auto")
    switch.attach(cast(ComfyImages, StubComfy()), _ready(False))
    with pytest.raises(JobFailedError) as error:
        asyncio.run(switch(JOB))
    assert error.value.retryable is False


# --- the endpoints ----------------------------------------------------------------------
def _app(settings: Settings, tmp_path: Path, fake: FakeComfy, backend: str = "auto") -> FastAPI:
    patched = settings.model_copy(
        update={
            "ollama_url": "http://127.0.0.1:9",
            "ollama_install_dir": tmp_path / "ollama",
            "model_store_dir": tmp_path / "store",
            "ollama_autostart": False,
            "image_backend": backend,
            "comfyui_models_dir": None,
        }
    )
    return create_app(
        patched,
        allowed_hosts=frozenset({TEST_HOST}),
        probes=FakeProbes(),
        hardware=REFERENCE_PC,
        decider=MockDecider(),
        transport=httpx.MockTransport(fake.handler),
    )


async def _calls(app: FastAPI, *requests: tuple[str, str, object]) -> list[httpx.Response]:
    async with httpx.AsyncClient(
        transport=httpx.ASGITransport(app=app),
        base_url=f"http://{TEST_HOST}",
        headers={"x-gw-token": TOKEN},
    ) as client:
        answers: list[httpx.Response] = []
        for method, path, body in requests:
            if method == "GET":
                answers.append(await client.get(path))
            else:
                answers.append(await client.post(path, json=body))
        return answers


def _image_line(check: httpx.Response) -> dict[str, Any]:
    return next(c for c in check.json()["checks"] if c["ai"] == "image")


def test_auto_finds_the_folder_so_the_self_check_no_longer_asks_for_it(
    settings: Settings, tmp_path: Path
) -> None:
    models = tmp_path / "comfy" / "models"
    (models / "vae").mkdir(parents=True)
    fake = FakeComfy(8000, {"vae": [str(models / "vae")]})
    choice, check = asyncio.run(
        _calls(
            _app(settings, tmp_path, fake),
            ("GET", "/setup/image", None),
            ("GET", "/setup/check", None),
        )
    )
    validator = ContractValidator(settings.schemas_dir)
    assert check.status_code == 200
    assert _image_line(check)["reason"] == "models_missing"  # found; the files are not there
    assert choice.json() == {"contract_version": "0.2", "choice": "auto", "comfyui_found": False}
    (answer,) = asyncio.run(
        _calls(
            _app(settings, tmp_path, fake),
            ("POST", "/setup/image", {"contract_version": "0.2", "choice": "auto"}),
        )
    )
    assert answer.json()["comfyui_found"] is True
    assert validator.errors("image-choice", answer.json()) == []


@pytest.mark.parametrize("folder_paths", [None, {"vae": ["/nowhere/vae"]}, ["broken"]])
def test_a_failing_internal_route_falls_back_to_folder_unknown(
    settings: Settings, tmp_path: Path, folder_paths: object | None
) -> None:
    (check,) = asyncio.run(
        _calls(
            _app(settings, tmp_path, FakeComfy(8188, folder_paths)), ("GET", "/setup/check", None)
        )
    )
    assert _image_line(check)["reason"] == "folder_unknown"


def test_off_searches_nothing_and_the_choice_can_change(settings: Settings, tmp_path: Path) -> None:
    fake = FakeComfy(8188, {"vae": [str(tmp_path / "vae")]})
    app = _app(settings, tmp_path, fake, backend="mock")
    off, check, bad, auto, back = asyncio.run(
        _calls(
            app,
            ("GET", "/setup/image", None),
            ("GET", "/setup/check", None),
            ("POST", "/setup/image", {"contract_version": "0.2", "choice": "on"}),
            ("POST", "/setup/image", {"contract_version": "0.2", "choice": "auto"}),
            ("GET", "/setup/image", None),
        )
    )
    assert off.json()["choice"] == "off"
    assert _image_line(check)["reason"] == "folder_unknown"
    assert bad.status_code == 422
    assert auto.json() == {"contract_version": "0.2", "choice": "auto", "comfyui_found": True}
    assert back.json()["choice"] == "auto"


def test_off_never_asks_any_port(settings: Settings, tmp_path: Path) -> None:
    fake = FakeComfy(8188, {"vae": [str(tmp_path / "vae")]})
    asyncio.run(
        _calls(
            _app(settings, tmp_path, fake, backend="mock"),
            ("GET", "/setup/check", None),
            ("GET", "/setup/models", None),
        )
    )
    assert not any(c.endswith("/system_stats") or "folder_paths" in c for c in fake.calls)


def test_a_fixed_backend_refuses_the_choice(settings: Settings, tmp_path: Path) -> None:
    app = _app(settings, tmp_path, FakeComfy(None, None), backend="comfyui")
    (answer,) = asyncio.run(
        _calls(app, ("POST", "/setup/image", {"contract_version": "0.2", "choice": "off"}))
    )
    assert answer.status_code == 422
