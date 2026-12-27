"""The godot smoke test is left out only when no changed file can matter to the game."""

from __future__ import annotations

import importlib.util
from pathlib import Path
from types import ModuleType

import pytest


def _module() -> ModuleType:
    spec = importlib.util.spec_from_file_location(
        "godot_affected", Path(__file__).with_name("godot_affected.py")
    )
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


affected = _module()


@pytest.mark.parametrize(
    "name",
    [
        "game/scripts/World/FigureView.cs",
        "game/assets/sound/base/action.sing.wav",
        "src/Simulation.Core/World.cs",
        "content/look/figures.json",
        "contracts/examples/valid/job-status.build-plan-1.json",
        "docs/licenses/godot.txt",
        "tools/godot-smoke.sh",
        "tools/ci/godot-import.sh",
        "tools/ci/godot_affected.py",
        ".github/workflows/ci.yml",
        ".gitattributes",
        "Directory.Packages.props",
        "global.json",
        "a-new-folder/file.txt",
    ],
)
def test_what_the_game_may_use_runs_the_smoke_test(name: str) -> None:
    assert affected.affects_godot([name])
    assert affected.affects_godot(["CHANGELOG.md", name])


def test_what_the_game_never_uses_leaves_it_out() -> None:
    names = [
        "CHANGELOG.md",
        "docs/adr/ADR-0001.md",
        "ai-service/src/glassworld_ai/review.py",
        "prompts/decider/decide.v38.toml",
        "tests/Simulation.Tests/ActivitiesTests.cs",
        "contracts/tests/test_request_fields.py",
        "tools/testsets/x.json",
        "tools/ci/test_shard.py",
        "uv.lock",
    ]
    assert not affected.affects_godot(names)


def test_an_unknown_change_runs_it() -> None:
    assert affected.affects_godot([])
    assert affected.affects_godot(["\n"])
