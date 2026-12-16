"""One command for green or red: the checks of the CI, locally (A2394, B2971).

    tools/check            every step of .github/workflows/ci.yml (dotnet and python jobs)
    tools/check --kurz     the short run for -p packages: format, build, the short core suite,
                           ruff, pyright, pytest (under 5 minutes on the reference PC)
    tools/check --lang     the long smoke run (A2416, not in the CI): headless runs without AI on
                           start_island, several seeds, 32 game days each; every run must end
                           ACCEPTANCE_OK (nobody neglected over the limit, nobody fading)
    tools/check --list     print the steps of the chosen run and stop

Runs the steps one after the other and stops at the first that fails. The last line is
    CHECK_GREEN <run> <seconds>s           exit code 0
    CHECK_RED <step> (exit <code>) ...     exit code 1 (the step that failed)
--lang runs every seed and ends with CHECK_GREEN lang ... or
    CHECK_RED lang: seed <n> (<reason>); ...  exit code 1
Standard library only, so it runs before `uv sync`: Windows (Git Bash, PowerShell, cmd) and
the CI's Linux. No GPU, no window, no Ollama. The Godot smoke run (job godot-smoke) is not a
step: it needs a Godot installation (tools/godot-smoke.sh).

The steps mirror .github/workflows/ci.yml; change them together with it.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from collections.abc import Callable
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

# The long smoke run (--lang, A2416, report D2861): the rock niche trap went unseen for three weeks
# because the CI computes one game day. Headless, mock decider, the start island, several seeds, a
# month each; the runner's acceptance (exit 0 = ACCEPTANCE_OK) is the verdict.
LONG_PRESET = "start_island"
LONG_SEEDS = (1, 3, 7)
LONG_DAYS = 32
# A2843 (D3723 B10): every long run is saved and replayed - the replay must end on the run's FINAL
# hash (equation c), the runner itself checks the load of the save (hash after load). The first seed
# runs a second time with the parameter core's stores on (a data switch,
# content/headless/switches.json).
LONG_SWITCHED = ("stores", ("body.stores.enabled=true",))


@dataclass(frozen=True)
class LongRun:
    """One long run: its seed and the data switches it sets (none = the data as shipped)."""

    seed: int
    label: str = ""
    switches: tuple[str, ...] = ()

    @property
    def name(self) -> str:
        return f"{self.seed}+{self.label}" if self.label else str(self.seed)


def long_runs(seeds: tuple[int, ...]) -> list[LongRun]:
    """Every seed as shipped, then the first seed with the switches of LONG_SWITCHED."""
    label, switches = LONG_SWITCHED
    return [LongRun(s) for s in seeds] + ([LongRun(seeds[0], label, switches)] if seeds else [])


@dataclass(frozen=True)
class Step:
    name: str
    command: list[str]


def _python() -> str:
    """The Python running this script (python3 on Linux, python on Windows)."""
    return sys.executable or "python3"


# B3067 (A2977): at the end of every run - green or red - the .NET build servers (MSBuild nodes,
# Roslyn compiler server, Razor) are ended, so nothing keeps memory or file locks after a check.
# Directory.Build.rsp (-nodeReuse:false) keeps new nodes from staying in the first place.
SHUTDOWN = Step("dotnet build-server shutdown", ["dotnet", "build-server", "shutdown"])


def shut_down_build_servers(
    out: TextIO = sys.stdout,
    runner: Callable[[list[str]], int] | None = None,
) -> int:
    """Ends the build servers; its own exit code is reported, never turns a run red."""
    if shutil.which(SHUTDOWN.command[0]) is None:
        return 0
    env = dict(os.environ, DOTNET_NOLOGO="true", DOTNET_CLI_TELEMETRY_OPTOUT="true")

    def quiet(command: list[str]) -> int:
        return subprocess.call(
            command, cwd=ROOT, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL
        )

    code = (runner or quiet)(SHUTDOWN.command)
    state = "ok" if code == 0 else f"exit {code}"
    print(f"== {SHUTDOWN.name}: {state}", file=out, flush=True)
    return code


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
        # B3067 (A2977): restored once above, every later dotnet step without its own restore.
        Step(
            "dotnet format (whitespace)",
            ["dotnet", "format", "whitespace", "--verify-no-changes", "--no-restore"],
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


def long_build_step() -> Step:
    """--lang: the headless runner, built once in Release."""
    return Step(
        "build headless",
        ["dotnet", "build", "src/Simulation.Headless", "-c", "Release", "-v", "q", "-nologo"],
    )


def long_run_command(
    seed: int,
    days: int,
    save: str | None = None,
    switches: tuple[str, ...] = (),
    trace: str | None = None,
) -> list[str]:
    """--lang: one headless run without AI (the built runner, no rebuild), saved to `save`."""
    command = [
        "dotnet",
        "run",
        "--project",
        "src/Simulation.Headless",
        "-c",
        "Release",
        "--no-build",
        "--",
        "--preset",
        LONG_PRESET,
        "--seed",
        str(seed),
        "--days",
        str(days),
        "--ai",
        "mock",
        "--quiet",
    ]
    if save is not None:
        command += ["--save", save]
    if trace is not None:
        command += ["--run-trace", trace]
    for switch in switches:
        command += ["--set", switch]
    return command


def replay_command(save: str) -> list[str]:
    """--lang: the replay of a saved long run from its seed and log (the built runner)."""
    return [
        "dotnet",
        "run",
        "--project",
        "src/Simulation.Headless",
        "-c",
        "Release",
        "--no-build",
        "--",
        "replay",
        "--save",
        save,
    ]


def replay_reason(run_output: str, replay_output: str) -> str | None:
    """None if the replay ends on the run's FINAL hash, else why not."""
    final = next(
        (ln.split()[1] for ln in reversed(run_output.splitlines()) if ln.startswith("FINAL ")), None
    )
    line = next((ln.strip() for ln in replay_output.splitlines() if ln.startswith("REPLAY_")), "")
    if final is not None and line.startswith(f"REPLAY_OK {final} "):
        return None
    return f"replay: {line or 'no REPLAY line'}"[:200]


def invariants_command(trace: str) -> list[str]:
    """--lang: the invariants of tools/effect_map/invariants.json on a long run's trace (A2843)."""
    return [_python(), "tools/effect_map/invariants.py", trace]


KNOWN_VIOLATIONS = ROOT / "tools" / "effect_map" / "known_violations.json"


def known_violations(path: Path = KNOWN_VIOLATIONS) -> dict[str, str]:
    """Invariant id to the open task that heals it (GWTL #50661); empty without the file."""
    if not path.exists():
        return {}
    data = json.loads(path.read_text(encoding="utf-8"))
    return {str(k): str(v) for k, v in data["violations"].items()}


def invariants_failed(code: int, output: str) -> set[str]:
    """The invariants a trace breaks (n/a passes); an exit naming none counts as 'exit N'."""
    failed = {m.group(1) for m in re.finditer(r"FAIL\s+(inv\d+)", output)}
    return failed or ({f"exit {code}"} if code != 0 else set())


def invariants_reason(failed: set[str], known: dict[str, str]) -> str | None:
    """None if every broken invariant is a known violation, else the unknown ones."""
    unknown = sorted(failed - known.keys())
    return f"invariants: {', '.join(unknown)} FAIL" if unknown else None


def known_note(failed: set[str], known: dict[str, str]) -> str:
    """The known violations of a run, by task - reported so their course stays visible."""
    by_task: dict[str, list[str]] = {}
    for ident in sorted(failed & known.keys()):
        by_task.setdefault(known[ident], []).append(ident)
    return "; ".join(f"{', '.join(ids)} ({task})" for task, ids in sorted(by_task.items()))


def healed_reasons(runs: list[set[str]], known: dict[str, str]) -> list[str]:
    """A known violation that no run broke is healed: it has to leave the list (it only shrinks)."""
    if not runs:
        return []
    broken = set().union(*runs)
    return [
        f"{ident} holds in every run - {task} healed it: take it out of {KNOWN_VIOLATIONS.name}"
        for ident, task in sorted(known.items())
        if ident not in broken
    ]


def long_reason(output: str, code: int) -> str:
    """Why a long run is red, from the runner's summary lines (or its exit code)."""
    lines = output.splitlines()
    neglect = next((ln.strip() for ln in lines if ln.startswith("neglect ")), None)
    save = next((ln.strip() for ln in lines if ln.startswith("save ") and "DIFFERENT" in ln), None)
    if save is not None:
        return "hash after load DIFFERENT"
    if neglect is not None and "ACCEPTANCE_FAIL" in output:
        return " ".join(neglect.split()[1:])
    tail = next((ln.strip() for ln in reversed(lines) if ln.strip()), "no output")
    return f"exit {code}: {tail[:160]}"


def build_headless(build: Step, env: dict[str, str], out: TextIO) -> int:
    """--lang: builds the runner; == lines only (the run's verdict is its last line)."""
    print(f"== {build.name}: {' '.join(build.command)}", file=out, flush=True)
    started = time.monotonic()
    code = subprocess.call(build.command, cwd=ROOT, env=env)
    if code == 0:
        print(f"== ok {build.name} ({time.monotonic() - started:.0f}s)", file=out, flush=True)
    return code


def run_long(
    seeds: tuple[int, ...] = LONG_SEEDS,
    days: int = LONG_DAYS,
    out: TextIO = sys.stdout,
    runner: Callable[[list[str]], subprocess.CompletedProcess[str]] | None = None,
) -> int:
    """--lang: build, then every seed; one LANG line per run, then green or red with the reasons."""
    started = time.monotonic()
    build = long_build_step()
    if missing_tools([build]):
        print("CHECK_RED setup (missing on PATH: dotnet)", file=out, flush=True)
        return 1
    env = dict(os.environ, DOTNET_NOLOGO="true", DOTNET_CLI_TELEMETRY_OPTOUT="true")
    if (code := build_headless(build, env, out)) != 0:
        print(f"CHECK_RED lang: build headless (exit {code})", file=out, flush=True)
        return 1

    def default(command: list[str]) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            command, cwd=ROOT, env=env, capture_output=True, text=True, errors="replace"
        )

    call = runner or default
    red: list[str] = []
    known = known_violations()
    violations: list[set[str]] = []
    with tempfile.TemporaryDirectory(prefix="gw-lang-") as folder:
        for planned in long_runs(seeds):
            switched = f", {' '.join(planned.switches)}" if planned.switches else ""
            print(
                f"== lang seed {planned.name}: {LONG_PRESET}, {days} days, mock AI{switched}",
                file=out,
                flush=True,
            )
            run_started = time.monotonic()
            save = str(Path(folder) / f"seed-{planned.name}.db")
            trace = str(Path(folder) / f"seed-{planned.name}-trace")
            result = call(long_run_command(planned.seed, days, save, planned.switches, trace))
            output = (result.stdout or "") + (result.stderr or "")
            reason = (
                None
                if result.returncode == 0 and "ACCEPTANCE_OK" in output
                else long_reason(output, result.returncode)
            )
            if reason is None:
                replayed = call(replay_command(save))
                reason = replay_reason(output, (replayed.stdout or "") + (replayed.stderr or ""))
            note = ""
            if reason is None:
                checked = call(invariants_command(trace))
                failed = invariants_failed(
                    checked.returncode, (checked.stdout or "") + (checked.stderr or "")
                )
                violations.append(failed)
                reason = invariants_reason(failed, known)
                note = known_note(failed, known)
            seconds = time.monotonic() - run_started
            if reason is None:
                neglect = next(
                    (ln.strip() for ln in output.splitlines() if ln.startswith("neglect ")), ""
                )
                print(
                    f"LANG seed={planned.name} OK ({seconds:.0f}s, replayed, invariants) {neglect}",
                    file=out,
                    flush=True,
                )
                if note:
                    print(f"     known violations: {note}", file=out, flush=True)
            else:
                print(
                    f"LANG seed={planned.name} FAIL ({seconds:.0f}s) {reason}", file=out, flush=True
                )
                red.append(f"seed {planned.name} ({reason})")
    red += healed_reasons(violations, known)
    total = time.monotonic() - started
    if red:
        print(f"CHECK_RED lang: {'; '.join(red)} ({total:.0f}s)", file=out, flush=True)
        return 1
    seeds_text = ",".join(str(s) for s in seeds)
    print(f"CHECK_GREEN lang {total:.0f}s (seeds {seeds_text}, {days} days)", file=out, flush=True)
    return 0


def _seeds(value: str) -> tuple[int, ...]:
    try:
        seeds = tuple(int(s) for s in value.split(",") if s.strip())
    except ValueError as error:
        raise argparse.ArgumentTypeError(f"seeds must be whole numbers: {value}") from error
    if not seeds or any(s < 0 for s in seeds):
        raise argparse.ArgumentTypeError(f"seeds must be whole numbers of at least 0: {value}")
    return seeds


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
    parser.add_argument(
        "--lang",
        action="store_true",
        help="the long smoke run: headless without AI, several seeds, a month each (not in the CI)",
    )
    parser.add_argument(
        "--seeds", type=_seeds, default=LONG_SEEDS, help="--lang: seeds, comma-separated"
    )
    parser.add_argument("--days", type=int, default=LONG_DAYS, help="--lang: game days per run")
    parser.add_argument("--list", action="store_true", help="print the steps and stop")
    args = parser.parse_args(argv)
    if args.kurz and args.lang:
        parser.error("--kurz and --lang are separate runs")
    if args.lang:
        if args.days < 1:
            parser.error("--days must be at least 1")
        if args.list:
            print(f" 1. {long_build_step().name}: {' '.join(long_build_step().command)}")
            for number, planned in enumerate(long_runs(args.seeds), 2):
                save = f"<temp>/seed-{planned.name}.db"
                trace = f"<temp>/seed-{planned.name}-trace"
                command = " ".join(
                    long_run_command(planned.seed, args.days, save, planned.switches, trace)
                )
                print(f"{number:2}. lang seed {planned.name}: {command}")
                print(f"    then: {' '.join(replay_command(save))}")
                print(f"    then: {' '.join(invariants_command(trace))}")
            return 0
        try:
            return run_long(args.seeds, args.days)
        finally:
            shut_down_build_servers()
    steps, label = (short_steps(), "kurz") if args.kurz else (full_steps(), "voll")
    if args.list:
        for number, step in enumerate(steps, 1):
            print(f"{number:2}. {step.name}: {' '.join(step.command)}")
        print(f"   then: {SHUTDOWN.name} (also when red)")
        return 0
    try:
        return run(steps, label)
    finally:
        shut_down_build_servers()


if __name__ == "__main__":
    raise SystemExit(main())
