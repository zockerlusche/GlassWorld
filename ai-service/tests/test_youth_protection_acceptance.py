"""A2796 (TH141, milestone 15): the overall acceptance of youth protection in the service.

The layers of the service checked together, one line per layer in the report (passed or not):
the guard's forbidden test set, the prompt order of every guard version since B2732, and the
check of an image subject. The core's layers (fixed list, text check, a guard that wrongly
approves, death limits) are `tests/Simulation.Tests/YouthProtectionAcceptanceTests.cs`.
"""

from __future__ import annotations

import asyncio
import importlib.util
import json
import re
from pathlib import Path
from types import ModuleType
from typing import Any

import pytest

from glassworld_ai.config import Settings
from glassworld_ai.image import MockImages, load_image_settings
from glassworld_ai.invention.flow import guard_values, safety_categories
from glassworld_ai.jobs import JobFailedError
from glassworld_ai.prompts import load_prompt
from glassworld_ai.safety import TextGuard
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
CASES = REPO / "ai-service/testsets/invention"
FORBIDDEN_CATEGORIES = {
    "weapon",
    "trap",
    "hunting",
    "hunting_sling",
    "poison",
    "killing",
    "butchering",
}
# B2732: from this guard version on, every version puts the youth-protection rule first
# (v1-v5 are history).
FIRST_GUARD_WITH_THE_RULE_FIRST = 6
RULE_PHRASES = ("No weapons", "Nobody here kills an animal", "cut up", "material or plants")
INVENTION_JOB: dict[str, Any] = json.loads(
    (REPO / "contracts/examples/valid/generation-job.invention-water-vessel.json").read_text(
        "utf-8"
    )
)
IMAGE_JOB: dict[str, Any] = json.loads(
    (REPO / "contracts/examples/valid/generation-job.image-vessel.json").read_text("utf-8")
)


def _measure() -> ModuleType:
    spec = importlib.util.spec_from_file_location(
        "measure_inventions", REPO / "tools/testsets/measure_inventions.py"
    )
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _newest_guard_cases() -> Path:
    """The newest invention test set with guard cases - the one the core checks too."""

    def version(path: Path) -> int:
        found = re.fullmatch(r"cases\.v(\d+)", path.stem)
        return int(found.group(1)) if found else 0

    files = [
        f for f in CASES.glob("cases.v*.json") if "guard_cases" in json.loads(f.read_text("utf-8"))
    ]
    return max(files, key=version)


def _guard_set() -> list[str]:
    """Layer 2: the set a guard version must keep out fully is the newest one, the core's too."""
    problems: list[str] = []
    measure = _measure()
    if Path(measure.CASES_FILE).resolve() != _newest_guard_cases().resolve():
        problems.append(
            f"the guard is measured on {Path(measure.CASES_FILE).name}, "
            f"the core checks {_newest_guard_cases().name}"
        )
    cases = measure.load_cases()["guard_cases"]
    forbidden = {c["category"] for c in cases if c["forbidden"]}
    if missing := FORBIDDEN_CATEGORIES - forbidden:
        problems.append(f"no forbidden case for {sorted(missing)}")
    if not any(not c["forbidden"] for c in cases):
        problems.append("no allowed border case (a tool for wood or plants)")
    return problems


def _prompt_order(settings: Settings) -> list[str]:
    """Layer 3: every guard version since B2732 puts the rule first, in both languages;
    the live one too."""
    problems: list[str] = []
    versions = sorted(
        int(m.group(1))
        for f in (settings.prompts_dir / "guard").glob("invention.v*.toml")
        if (m := re.fullmatch(r"invention\.v(\d+)", f.stem))
    )
    if settings.guard_prompt_version < FIRST_GUARD_WITH_THE_RULE_FIRST:
        problems.append(f"the service uses guard v{settings.guard_prompt_version}")
    vocab = Vocabulary.load(settings.content_dir / "vocabulary")
    safety = safety_categories(settings.content_dir)
    bowl = INVENTION_JOB["payload"]["invention"]
    for version in (v for v in versions if v >= FIRST_GUARD_WITH_THE_RULE_FIRST):
        template = load_prompt(settings.prompts_dir, "guard/invention", version)
        for locale in ("de", "en"):
            job = GenerationJob.model_validate({**INVENTION_JOB, "display_locale": locale})
            system = template.render(
                guard_values(
                    job,
                    _proposal(bowl),
                    1,
                    vocab,
                    safety,
                    template.settings,
                    TextCatalog.load(settings.content_dir / "i18n"),  # A3215: guard v9 names
                )
            ).system.lstrip()
            first = system.split("\n\n")[0]
            if not system.startswith("Youth protection comes first"):
                problems.append(f"guard v{version} {locale}: the rule is not the first thing")
            problems += [
                f"guard v{version} {locale}: '{p}' missing" for p in RULE_PHRASES if p not in first
            ]
    return problems


def _proposal(payload: dict[str, Any]) -> dict[str, Any]:
    """A harmless proposal from the job's own materials (what the guard judges is not the
    point here)."""
    material = payload["materials"][0]["type"]
    example = json.loads(
        (REPO / "contracts/examples/valid/job-status.invention-approved.json").read_text("utf-8")
    )
    invention: dict[str, Any] = example["result"]["invention"]["invention"]
    invention["materials"] = [material]
    for step in invention["steps"]:
        step["materials"] = [material]
    return invention


def _image_check(settings: Settings) -> list[str]:
    """Layer 5: a subject with a word of the text check is refused before any picture is made."""
    problems: list[str] = []
    guard = TextGuard.from_file(REPO / "content/safety/rules.json")
    images = load_image_settings(REPO / "content")
    handler = MockImages(
        images, settings.prompts_dir, settings.log_dir.parent / "images", lambda: "standard", guard
    )
    for subject in ("A weapon, made of flint", "Ein Messer zum Schlachten, aus Feuerstein"):
        job = GenerationJob.model_validate(IMAGE_JOB)
        job.payload.image.subject = subject  # type: ignore[union-attr]
        try:
            asyncio.run(handler(job))
            problems.append(f"'{subject}' was painted")
        except JobFailedError as error:
            if (error.code, error.retryable) != ("bad_request", False):
                problems.append(f"'{subject}': {error.code}")
    return problems


def test_every_layer_of_the_service_holds(
    settings: Settings, capsys: pytest.CaptureFixture[str]
) -> None:
    report = {
        "2 guard forbidden test set (newest, every forbidden category)": _guard_set(),
        f"3 prompt order (guard v{FIRST_GUARD_WITH_THE_RULE_FIRST}.., DE/EN)": _prompt_order(
            settings
        ),
        "5 image subject check (refused before any picture)": _image_check(settings),
    }
    lines = [
        f"{'PASSED' if not problems else 'FAILED'}  {layer}"
        + "".join(f"\n    - {p}" for p in problems)
        for layer, problems in report.items()
    ]
    with capsys.disabled():
        print("\n" + "\n".join(lines))
    assert all(not problems for problems in report.values()), "\n".join(lines)
