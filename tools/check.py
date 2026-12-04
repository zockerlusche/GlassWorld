"""One command for green or red: the checks of the CI, locally (A2394, B2971).

    tools/check            every step of .github/workflows/ci.yml (dotnet and python jobs)
    tools/check --kurz     the short run for -p packages: format, build, the short core suite,
                           ruff, pyright, pytest (under 5 minutes on the reference PC)
    tools/check --list     print the steps of the chosen run and stop

Runs the steps one after the other and stops at the first that fails. The last line is
    CHECK_GREEN <run> <seconds>s           exit code 0
    CHECK_RED <step> (exit <code>) ...     exit code 1 (the step that failed)
Standard library only, so it runs before `uv sync`: Windows (Git Bash, PowerShell, cmd) and
the CI's Linux. No GPU, no window, no Ollama. The Godot smoke run (job godot-smoke) is not a
step: it needs a Godot installation (tools/godot-smoke.sh).

The steps mirror .github/workflows/ci.yml; change them together with it.
"""

from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
import time
from dataclasses import dataclass
from pathlib import Path
from typing import TextIO

ROOT = Path(__file__).resolve().parents[1]

# The short core suite (--kurz): the tests that guard the heart of the world without the long
# Simulation.Tests run (~7 min in CI). World loop and determinism (WorldTests, 9 s), the ADR-0009
# request switch (17 s), decisions (7 s) and the AI budget (10 s), and of the save tests (63 s as a
# class) the one that holds them all: the hash before saving equals the hash after loading. Plus
# every small test project in full. Measured 04.12.2026 on the reference PC.
SHORT_CORE_CLASSES = (
    "GlassWorld.Simulation.Tests.WorldTests",
    "GlassWorld.Simulation.Tests.RequestValidationTests",
    "GlassWorld.Simulation.Tests.DecisionTests",
    "GlassWorld.Simulation.Tests.AiBudgetTests",
)
SHORT_CORE_METHODS = (
    "GlassWorld.Simulation.Tests.SaveGameTests.HashBeforeSavingEqualsHashAfterLoadingAndRunsOnIdentically",
)
SHORT_PROJECTS = ("tests/Contracts.Tests", "tests/AiClient.Tests", "tests/Localization.Tests")


@dataclass(frozen=True)
class Step:
    name: str
    command: list[str]


def _python() -> str:
    """The Python running this script (python3 on Linux, python on Windows)."""
    return sys.executable or "python3"


def full_steps() -> list[Step]:
    """Every step of the dotnet and python jobs of ci.yml, in their order."""
    py = _python()
    return [
        Step("dotnet restore", ["dotnet", "restore"]),
        Step("dotnet format", ["dotnet", "format", "--verify-no-changes", "--no-restore"]),
        Step("dotnet build", ["dotnet", "build", "--no-restore", "-c", "Release"]),
        Step("dotnet test", ["dotnet", "test", "--no-build", "-c", "Release"]),
        Step("licenses (NuGet assets)", [py, "tools/licenses/check_licenses.py", "--nuget-assets"]),
        Step(
            "contract types (C#)",
            [
                "dotnet",
                "run",
                "--project",
                "tools/ContractGen",
                "-c",
                "Release",
                "--no-build",
                "--",
                "--check",
            ],
        ),
        Step("uv sync", ["uv", "sync", "--locked", "--all-packages"]),
        Step("ruff check", ["uv", "run", "ruff", "check"]),
        Step("ruff format", ["uv", "run", "ruff", "format", "--check"]),
        Step("pyright", ["uv", "run", "pyright"]),
        Step(
            "contract models (Python)",
            ["uv", "run", "python", "contracts/generate_python.py", "--check"],
        ),
        Step("licenses", ["uv", "run", "python", "tools/licenses/check_licenses.py"]),
        Step("pytest", ["uv", "run", "pytest"]),
    ]


def short_steps() -> list[Step]:
    """--kurz: format, build, the short core suite, ruff, pyright, pytest."""
    # xunit joins --filter-class and --filter-method with AND, so every entry is a method filter
    # (a whole class as "<class>.*").
    core_filter: list[str] = []
    for name in [*(f"{c}.*" for c in SHORT_CORE_CLASSES), *SHORT_CORE_METHODS]:
        core_filter += ["--filter-method", name]
    steps = [
        Step("dotnet restore", ["dotnet", "restore"]),
        # Whitespace only: the build checks the code style itself (EnforceCodeStyleInBuild,
        # TreatWarningsAsErrors in Directory.Build.props), the full format pass takes ~90 s.
        Step(
            "dotnet format (whitespace)", ["dotnet", "format", "whitespace", "--verify-no-changes"]
        ),
        Step("dotnet build", ["dotnet", "build", "--no-restore", "-c", "Release"]),
        Step(
            "core short suite",
            [
                "dotnet",
                "test",
                "--no-build",
                "-c",
                "Release",
                "--project",
                "tests/Simulation.Tests",
                "--",
                *core_filter,
            ],
        ),
    ]
    steps += [
        Step(
            f"test {Path(p).name}",
            ["dotnet", "test", "--no-build", "-c", "Release", "--project", p],
        )
        for p in SHORT_PROJECTS
    ]
    steps += [
        Step("uv sync", ["uv", "sync", "--locked", "--all-packages"]),
        Step("ruff check", ["uv", "run", "ruff", "check"]),
        Step("ruff format", ["uv", "run", "ruff", "format", "--check"]),
        Step("pyright", ["uv", "run", "pyright"]),
        Step("pytest", ["uv", "run", "pytest", "-q"]),
    ]
    return steps


def missing_tools(steps: list[Step]) -> list[str]:
    """The programs the steps need that are not on the PATH."""
    return sorted(
        {
            s.command[0]
            for s in steps
            if shutil.which(s.command[0]) is None and s.command[0] != _python()
        }
    )


def run(steps: list[Step], label: str, out: TextIO = sys.stdout) -> int:
    started = time.monotonic()
    missing = missing_tools(steps)
    if missing:
        print(f"CHECK_RED setup (missing on PATH: {', '.join(missing)})", file=out, flush=True)
        return 1
    env = dict(os.environ, DOTNET_NOLOGO="true", DOTNET_CLI_TELEMETRY_OPTOUT="true")
    for number, step in enumerate(steps, 1):
        print(
            f"== [{number}/{len(steps)}] {step.name}: {' '.join(step.command)}",
            file=out,
            flush=True,
        )
        step_started = time.monotonic()
        code = subprocess.call(step.command, cwd=ROOT, env=env)
        seconds = time.monotonic() - step_started
        if code != 0:
            where = f"step {number} of {len(steps)}"
            print(
                f"CHECK_RED {step.name} (exit {code}, after {seconds:.0f}s; {where})",
                file=out,
                flush=True,
            )
            return 1
        print(f"== ok {step.name} ({seconds:.0f}s)", file=out, flush=True)
    print(f"CHECK_GREEN {label} {time.monotonic() - started:.0f}s", file=out, flush=True)
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        prog="tools/check", description="One command for green or red: the CI checks, locally."
    )
    parser.add_argument(
        "--kurz", action="store_true", help="the short run (format, build, short suites)"
    )
    parser.add_argument("--list", action="store_true", help="print the steps and stop")
    args = parser.parse_args(argv)
    steps, label = (short_steps(), "kurz") if args.kurz else (full_steps(), "voll")
    if args.list:
        for number, step in enumerate(steps, 1):
            print(f"{number:2}. {step.name}: {' '.join(step.command)}")
        return 0
    return run(steps, label)


if __name__ == "__main__":
    raise SystemExit(main())
