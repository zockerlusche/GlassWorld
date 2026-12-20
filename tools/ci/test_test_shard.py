"""A3143: the parts of a split test project cover every class exactly once and stay even."""

from __future__ import annotations

import importlib.util
import sys
from pathlib import Path
from types import ModuleType

import pytest


def _module() -> ModuleType:
    spec = importlib.util.spec_from_file_location(
        "test_shard", Path(__file__).with_name("test_shard.py")
    )
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["test_shard"] = module
    spec.loader.exec_module(module)
    return module


shard = _module()
NAMES = [f"GlassWorld.Simulation.Tests.C{n:03d}Tests" for n in range(183)]


@pytest.mark.parametrize("parts", [1, 2, 3, 4, 7])
def test_every_class_runs_in_exactly_one_part(parts: int) -> None:
    seen = [name for part in range(1, parts + 1) for name in shard.part_of(NAMES, parts, part)]
    assert sorted(seen) == sorted(NAMES)  # complete and without a class twice
    sizes = [len(shard.part_of(NAMES, parts, part)) for part in range(1, parts + 1)]
    assert max(sizes) - min(sizes) <= 1  # round-robin: even by count


def test_a_new_class_falls_into_a_part_by_itself() -> None:
    more = [*NAMES, "GlassWorld.Simulation.Tests.ZzNewTests"]
    assert "GlassWorld.Simulation.Tests.ZzNewTests" in {
        name for part in range(1, 5) for name in shard.part_of(more, 4, part)
    }


def test_a_part_outside_the_parts_is_refused() -> None:
    with pytest.raises(ValueError):
        shard.part_of(NAMES, 4, 5)
    with pytest.raises(ValueError):
        shard.part_of(NAMES, 4, 0)


def test_a_missing_test_program_is_exit_2(tmp_path: Path) -> None:
    assert shard.main([str(tmp_path / "Nothing.Tests"), "--parts", "4", "--part", "1"]) == 2


def test_every_test_project_has_a_part_in_ci() -> None:
    root = Path(__file__).resolve().parents[2]
    workflow = (root / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
    projects = sorted(p.parent.name for p in (root / "tests").glob("*/*.csproj"))
    assert projects, "no test project found"
    for name in projects:
        assert f"tests/{name}" in workflow, f"{name} runs in no dotnet-test part"
