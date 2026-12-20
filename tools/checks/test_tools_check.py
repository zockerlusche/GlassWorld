"""A2394: tools/check runs the same steps as the CI - a step added to ci.yml fails here until
tools/check.py has it too; and a failing step ends the run red with its name."""

from __future__ import annotations

import importlib.util
import io
import re
import subprocess
import sys
from pathlib import Path
from types import ModuleType

import pytest

ROOT = Path(__file__).resolve().parents[2]
CI_ONLY_JOBS = frozenset({"dotnet-test", "dotnet"})  # A3143: the test parts and their gate


def _check() -> ModuleType:
    spec = importlib.util.spec_from_file_location("tools_check", ROOT / "tools" / "check.py")
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["tools_check"] = module
    spec.loader.exec_module(module)
    return module


def _ci_commands() -> list[str]:
    """Every one-line `run:` command and every line of a `run: |` block of the dotnet and
    python jobs (the godot-smoke job needs Godot and is not a step). A3143: the dotnet test parts
    (dotnet-test, a matrix over tools/ci/test_shard.py) and the gate over them (dotnet) are CI
    orchestration - locally the one whole `dotnet test` runs them all (test below)."""
    text = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
    jobs = text.split("\n  godot-smoke:")[0]
    commands: list[str] = []
    block = False
    job = ""
    for line in jobs.splitlines():
        if (head := re.fullmatch(r"  ([a-z][a-z-]*):", line)) is not None:
            job = head.group(1)
        if job in CI_ONLY_JOBS:
            continue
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


def test_the_full_run_keeps_the_whole_dotnet_test_the_ci_parts_add_up_to() -> None:
    # A3143: CI runs the tests of every project in parts side by side; locally one whole
    # `dotnet test` runs them all - and every test project has a part in CI (tools/ci).
    ours = {_normal(" ".join(s.command)) for s in _check().full_steps()}
    assert "dotnet test --no-build -c Release" in ours
    text = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
    assert "tools/ci/test_shard.py" in text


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


# A2416: the long smoke run (--lang) - a runner's summary as it prints it (start_island, seed 7,
# 32 days on 8b4da32c: two inhabitants caught by a rock niche, report D2861).
RED_RUN = """done  seed 7  days 32  inhabitants 4  ticks 46080  hash 25cf678d
neglect  longest 331 h (limit 72 h)  fading 2
requests  decisions 4405  jobs 0  conversations 0  rejected 0
ACCEPTANCE_FAIL
FINAL hash=25cf678d tick=46080
"""
GREEN_RUN = """done  seed 1  days 32  inhabitants 4  ticks 46080  hash 0a1b
neglect  longest 9 h (limit 72 h)  fading 0
ACCEPTANCE_OK
FINAL hash=0a1b tick=46080
"""


def test_a_long_run_names_why_it_is_red() -> None:
    check = _check()
    assert check.long_reason(RED_RUN, 2) == "longest 331 h (limit 72 h) fading 2"
    assert check.long_reason("save  w.db  hash after load DIFFERENT\nACCEPTANCE_FAIL", 2) == (
        "hash after load DIFFERENT"
    )
    assert check.long_reason("error: boom\n", 1) == "exit 1: error: boom"


def test_the_long_run_runs_every_seed_and_ends_red_with_seed_and_reason(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    check = _check()
    seen: list[list[str]] = []

    def fake(command: list[str]) -> subprocess.CompletedProcess[str]:
        seen.append(command)
        if any(part.endswith("invariants.py") for part in command):
            # A2843 PR 5: the invariants on the run's trace hold.
            return subprocess.CompletedProcess(command, 0, "inv01 ok\n", "")
        if "replay" in command:
            # A2843: the replay of a green run ends on its FINAL hash.
            return subprocess.CompletedProcess(
                command, 0, "REPLAY_OK hash=0a1b ticks=46080 content=c\n", ""
            )
        red = command[command.index("--seed") + 1] == "7"
        return subprocess.CompletedProcess(
            command, 2 if red else 0, RED_RUN if red else GREEN_RUN, ""
        )

    def built(build: object, env: object, out: object) -> int:
        return 0  # the build step is not run here

    monkeypatch.setattr(check, "build_headless", built)
    monkeypatch.setattr(
        check, "known_violations", dict
    )  # no known violation: the fake traces break none
    out = io.StringIO()
    assert check.run_long((1, 7), 32, out, fake) == 1
    lines: list[str] = out.getvalue().strip().splitlines()
    runs = [c for c in seen if "replay" not in c and not c[-2].endswith("invariants.py")]
    # Every seed, then the first again with the stores on; each green run saved and replayed.
    assert [c[c.index("--seed") + 1] for c in runs] == ["1", "7", "1"]
    assert all(
        c[c.index("--ai") + 1] == "mock" and "start_island" in c and "--save" in c for c in runs
    )
    assert (
        "--set" not in runs[0] and runs[2][runs[2].index("--set") + 1] == "body.stores.enabled=true"
    )
    replays = [c for c in seen if "replay" in c]
    assert [r[r.index("--save") + 1] for r in replays] == [
        runs[0][runs[0].index("--save") + 1],
        runs[2][runs[2].index("--save") + 1],
    ]
    assert any(ln.startswith("LANG seed=1 OK") for ln in lines)
    assert any(ln.startswith("LANG seed=1+stores OK") for ln in lines)
    assert any(ln.startswith("LANG seed=7 FAIL") for ln in lines)
    assert lines[-1].startswith("CHECK_RED lang: seed 7 (longest 331 h (limit 72 h) fading 2)")
    assert sum(ln.startswith("CHECK_") for ln in lines) == 1

    green = io.StringIO()
    assert check.run_long((1,), 32, green, fake) == 0
    assert green.getvalue().strip().splitlines()[-1].startswith("CHECK_GREEN lang")


def test_a_long_run_whose_replay_ends_elsewhere_is_red() -> None:
    """A2843 (D3723 B10, equation c): the replay from seed and log ends on the run's FINAL hash."""
    check = _check()
    assert check.replay_reason(GREEN_RUN, "REPLAY_OK hash=0a1b ticks=46080 content=c") is None
    assert check.replay_reason(GREEN_RUN, "REPLAY_OK hash=ffff ticks=46080 content=c") == (
        "replay: REPLAY_OK hash=ffff ticks=46080 content=c"
    )
    assert check.replay_reason(GREEN_RUN, "REPLAY_DIFF tick=end parts=inhabitants content=c") == (
        "replay: REPLAY_DIFF tick=end parts=inhabitants content=c"
    )
    assert check.replay_reason(GREEN_RUN, "") == "replay: no REPLAY line"


def test_a_long_run_breaking_an_unknown_invariant_is_red_a_known_one_is_reported() -> None:
    """A2843 PR 5 (D3723 B10 point 5, GWTL #50661): invariants.json on a long run's trace;
    a known violation (with its task) is reported, an unknown one is red."""
    check = _check()
    known = {"inv05": "A1816", "inv18": "A3067"}
    assert check.invariants_failed(0, "inv01 ok\ninv02 n/a") == set()
    failed = check.invariants_failed(1, "inv01 ok\nFAIL  inv14 idle 45 min\nFAIL  inv05 x")
    assert failed == {"inv05", "inv14"}
    assert check.invariants_failed(2, "boom") == {"exit 2"}
    assert check.invariants_reason(failed, known) == "invariants: inv14 FAIL"
    assert check.invariants_reason({"inv05", "inv18"}, known) is None
    assert check.known_note({"inv05", "inv18", "inv14"}, known) == "inv05 (A1816); inv18 (A3067)"
    assert check.invariants_command("t")[-2:] == ["tools/effect_map/invariants.py", "t"]


def test_a_known_violation_that_no_long_run_breaks_any_more_must_leave_the_list() -> None:
    """GWTL #50661: the list only shrinks - healed in every run means red until it is taken out."""
    check = _check()
    known = {"inv05": "A1816", "inv18": "A3067"}
    assert check.healed_reasons([{"inv05", "inv18"}, {"inv05"}], known) == []
    healed = check.healed_reasons([{"inv05"}, {"inv05"}], known)
    assert len(healed) == 1 and healed[0].startswith("inv18 holds in every run - A3067 healed it")
    assert check.healed_reasons([], known) == []
    shipped = check.known_violations()
    assert shipped and all(t.startswith("A") for t in shipped.values())


def test_lang_lists_its_runs_and_refuses_bad_options(capsys: pytest.CaptureFixture[str]) -> None:
    check = _check()
    assert check.main(["--lang", "--seeds", "2,5", "--days", "4", "--list"]) == 0
    listed = capsys.readouterr().out.splitlines()
    assert listed[0].startswith(" 1. build headless")
    assert "--seed 2 --days 4 --ai mock" in listed[1] and "replay --save" in listed[2]
    assert "invariants.py" in listed[3] and "--run-trace" in listed[1]
    assert "--seed 5" in listed[4] and "--set body.stores.enabled=true" in listed[7]
    for bad in (["--lang", "--kurz"], ["--lang", "--seeds", "x"], ["--lang", "--days", "0"]):
        with pytest.raises(SystemExit):
            check.main(bad)


def test_every_run_ends_the_build_servers_also_when_red(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    """B3067 (A2977): after a check - green, red or broken - no MSBuild node keeps running."""
    check = _check()
    ended: list[str] = []
    monkeypatch.setattr(check, "shut_down_build_servers", lambda *a, **k: ended.append("x") or 0)
    monkeypatch.setattr(check, "run", lambda steps, label: 1)
    assert check.main(["--kurz"]) == 1
    monkeypatch.setattr(check, "run", lambda steps, label: 0)
    assert check.main([]) == 0

    def broken(steps: object, label: str) -> int:
        raise KeyboardInterrupt

    monkeypatch.setattr(check, "run", broken)
    with pytest.raises(KeyboardInterrupt):
        check.main([])
    monkeypatch.setattr(check, "run_long", lambda seeds, days: 1)
    assert check.main(["--lang"]) == 1
    assert len(ended) == 4
    assert check.main(["--list"]) == 0  # only listing: nothing built, nothing to end
    assert len(ended) == 4


def test_the_shutdown_reports_its_exit_and_never_turns_a_run_red() -> None:
    check = _check()
    out = io.StringIO()
    calls: list[list[str]] = []
    assert check.shut_down_build_servers(out, lambda c: calls.append(c) or 1) in (0, 1)
    if calls:  # dotnet on the PATH
        assert calls == [["dotnet", "build-server", "shutdown"]]
        assert "dotnet build-server shutdown: exit 1" in out.getvalue()


def test_msbuild_keeps_no_nodes_after_a_build() -> None:
    """B3067: MSBuild reads Directory.Build.rsp at the root for every build and test."""
    lines = (ROOT / "Directory.Build.rsp").read_text(encoding="utf-8").splitlines()
    switches = [ln.strip() for ln in lines if ln.strip() and not ln.lstrip().startswith("#")]
    assert switches == ["-nodeReuse:false"]
