"""A2394: tools/check runs the same steps as the CI - a step added to ci.yml fails here until
tools/check.py has it too; and a failing step ends the run red with its name."""

from __future__ import annotations

import importlib.util
import io
import re
import sys
from pathlib import Path
from types import ModuleType

ROOT = Path(__file__).resolve().parents[2]


def _check() -> ModuleType:
    spec = importlib.util.spec_from_file_location("tools_check", ROOT / "tools" / "check.py")
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["tools_check"] = module
    spec.loader.exec_module(module)
    return module


def _ci_commands() -> list[str]:
    """Every one-line `run:` command and every line of a `run: |` block of the dotnet and
    python jobs (the godot-smoke job needs Godot and is not a step)."""
    text = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
    jobs = text.split("\n  godot-smoke:")[0]
    commands: list[str] = []
    block = False
    for line in jobs.splitlines():
        stripped = line.strip()
        if stripped.startswith("run: |"):
            block = True
            continue
        if stripped.startswith("run:"):
            block = False
            commands.append(stripped.removeprefix("run:").strip())
            continue
        if block:
            if stripped.startswith(("- ", "if:", "name:", "uses:", "with:")) or not stripped:
                block = False
            elif not stripped.startswith(("if ", "echo", "else", "fi")):
                commands.append(stripped)
    return [c for c in commands if not c.startswith(("if ", "echo "))]


def _normal(command: str) -> str:
    """python3/python/the interpreter path count as one; whitespace collapsed."""
    command = re.sub(r"^\S*python(3)?(\.exe)?\b", "python", command)
    return " ".join(command.split())


def test_every_ci_step_is_a_step_of_the_full_run() -> None:
    check = _check()
    ours = {_normal(" ".join(s.command)) for s in check.full_steps()}
    missing = [c for c in _ci_commands() if _normal(c) not in ours]
    assert missing == [], f"ci.yml steps not in tools/check.py: {missing}"


def test_a_failing_step_ends_red_with_its_name_and_a_passing_run_green() -> None:
    check = _check()
    py = sys.executable
    out = io.StringIO()
    steps = [
        check.Step("first", [py, "-c", "pass"]),
        check.Step("format", [py, "-c", "raise SystemExit(3)"]),
        check.Step("never", [py, "-c", "pass"]),
    ]
    assert check.run(steps, "test", out) == 1
    last = out.getvalue().strip().splitlines()[-1]
    assert (
        last.startswith("CHECK_RED format (exit 3")
        and "never" not in out.getvalue().split("== ok")[-1]
    )
    green = io.StringIO()
    assert check.run(steps[:1], "test", green) == 0
    assert green.getvalue().strip().splitlines()[-1].startswith("CHECK_GREEN test")
