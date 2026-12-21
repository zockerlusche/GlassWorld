"""A1525 (L821): a crashed Godot import is reported and tried once more - no Godot needed."""

from __future__ import annotations

import shutil
import subprocess
from pathlib import Path

import pytest

SCRIPT = Path(__file__).with_name("godot-import.sh")


def _find_bash() -> str | None:
    """The bash the scripts run in: on Windows Git Bash, never System32's WSL launcher."""
    bash = shutil.which("bash")
    if bash is not None and "system32" not in bash.lower():
        return bash
    git = shutil.which("git")
    if git is not None:
        # Git for Windows: <root>/cmd/git.exe beside <root>/bin/bash.exe.
        candidate = Path(git).resolve().parents[1] / "bin" / "bash.exe"
        if candidate.exists():
            return str(candidate)
    return None


BASH = _find_bash()

pytestmark = pytest.mark.skipif(BASH is None, reason="needs bash (CI: Linux; Windows: Git Bash)")


def _bash_path(path: Path) -> str:
    return path.as_posix()


def _run(tmp_path: Path, *steps: tuple[int, str]) -> tuple[int, str, list[str]]:
    """Runs godot_import with a fake Godot that ends call n with steps[n] (exit code, log line)."""
    calls = tmp_path / "calls.txt"
    lines = [
        "#!/usr/bin/env bash",
        f'echo "$*" >> "{_bash_path(calls)}"',
        f'n=$(wc -l < "{_bash_path(calls)}")',
    ]
    for index, (code, text) in enumerate(steps, start=1):
        lines.append(f'if [ "$n" -eq {index} ]; then echo "{text}"; exit {code}; fi')
    lines.append("exit 0")
    fake = tmp_path / "godot"
    fake.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
    fake.chmod(0o755)
    assert BASH is not None
    result = subprocess.run(
        [
            BASH,
            "-c",
            'source "$0"; godot_import "$1" "$2"',
            _bash_path(SCRIPT),
            _bash_path(fake),
            "game",
        ],
        capture_output=True,
        text=True,
        timeout=60,
        check=False,
    )
    made = calls.read_text(encoding="utf-8").splitlines() if calls.exists() else []
    return result.returncode, result.stderr, made


def test_a_crash_is_reported_and_the_import_runs_once_more(tmp_path: Path) -> None:
    code, err, calls = _run(tmp_path, (139, "Program crashed with signal 11"), (0, "ok"))
    assert code == 0
    assert "GODOT_IMPORT_CRASH code=139 try=1" in err
    assert "Program crashed with signal 11" in err  # the end of its log
    assert calls == ["--headless --path game --import"] * 2  # the same switches as before


def test_a_second_crash_stops_the_caller(tmp_path: Path) -> None:
    code, err, calls = _run(tmp_path, (139, "a"), (134, "b"))
    assert code == 1
    assert "GODOT_IMPORT_CRASH code=134 try=2" in err
    assert "GODOT_IMPORT_FAIL" in err
    assert len(calls) == 2  # never a third try


def test_the_crash_handler_line_counts_as_a_crash_whatever_the_exit_code(tmp_path: Path) -> None:
    code, err, calls = _run(tmp_path, (1, "CrashHandlerException: Program crashed"), (0, "ok"))
    assert code == 0
    assert "GODOT_IMPORT_CRASH code=1 try=1" in err
    assert len(calls) == 2


@pytest.mark.parametrize("exit_code", [0, 1, 124])
def test_success_an_import_error_or_a_timeout_go_on_as_before(
    tmp_path: Path, exit_code: int
) -> None:
    # An ordinary error and the timeout are reported by the run after the import, as before.
    code, err, calls = _run(tmp_path, (exit_code, "ERROR: something"))
    assert code == 0
    assert "GODOT_IMPORT_CRASH" not in err
    assert len(calls) == 1


def test_the_timeout_is_a_value_in_the_head_of_the_script() -> None:
    text = SCRIPT.read_text(encoding="utf-8")
    assert 'GODOT_IMPORT_TIMEOUT_S="${GODOT_IMPORT_TIMEOUT_S:-600}"' in text
    callers = [Path("tools/godot-smoke.sh"), Path("tools/export-windows.sh")]
    root = Path(__file__).resolve().parents[2]
    for caller in callers:
        body = (root / caller).read_text(encoding="utf-8")
        assert "godot_import " in body, caller
        assert "--import >/dev/null 2>&1 || true" not in body, caller
