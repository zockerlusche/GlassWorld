"""A2843 (D3723 B10): the service's job mocks give the shared answers of tests/mock/job-cases.json.

The core's headless MockJobPort checks the same cases (MockJobPortTests), so a mock run of the core
and the service with its mock backend answer every job alike.
"""

from __future__ import annotations

import asyncio
import json
from typing import Any

import pytest

from conftest import MOCK_WORDS, SERVICE_DIR
from glassworld_ai.builder.plan import MockBuilder
from glassworld_ai.chronicle import MockChronicles
from glassworld_ai.dialogue import MockDialogues
from glassworld_ai.invention.flow import MockInventions
from glassworld_ai.memory.condense import MockMemory
from glassworld_ai.process.judge import MockProcesses
from glassworld_ai.questions.handlers import MockQuestions
from glassworld_ai.review import MockReviews
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import GenerationJob

ROOT = SERVICE_DIR.parent
CASES: list[dict[str, Any]] = json.loads(
    (ROOT / "tests" / "mock" / "job-cases.json").read_text(encoding="utf-8")
)["cases"]
VOCAB = Vocabulary.load(ROOT / "content" / "vocabulary")
HANDLERS: dict[str, Any] = {
    "question": MockQuestions(VOCAB, MOCK_WORDS),
    "memory": MockMemory(),
    "review": MockReviews(MOCK_WORDS),
    "invention": MockInventions(VOCAB, MOCK_WORDS),
    "build_plan": MockBuilder(),
    "process": MockProcesses(),
    "chronicle": MockChronicles(),
    "dialogue": MockDialogues(),
}


def test_the_cases_cover_every_kind_the_mock_answers() -> None:
    assert {c["job"]["kind"] for c in CASES} == set(HANDLERS)


@pytest.mark.parametrize("case", CASES, ids=[c["id"] for c in CASES])
def test_the_mock_gives_the_shared_answer(case: dict[str, Any]) -> None:
    job = GenerationJob.model_validate(case["job"])
    outcome = asyncio.run(HANDLERS[case["job"]["kind"]](job))
    assert outcome.result == case["result"]
    assert (outcome.source, outcome.model) == ("mock", "mock")
