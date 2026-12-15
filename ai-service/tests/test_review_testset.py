"""A2834: the review runner measures the look back on its test set - here with the mock."""

from __future__ import annotations

import asyncio
from pathlib import Path
from typing import Any

from conftest import MOCK_WORDS
from glassworld_ai.jobs import JobFailedError, JobOutcome
from glassworld_ai.review import MockReviews
from glassworld_ai.review_testset import (
    DEFAULT_CASES,
    job_for_run,
    load_reviews,
    run_reviews,
    summarize_reviews,
    write_review_report,
)
from glassworld_contracts import GenerationJob


class FlakyReviews:
    """Fails every third job, otherwise the mock; names the calling when it is offered."""

    def __init__(self) -> None:
        self.calls = 0
        self.mock = MockReviews(MOCK_WORDS)

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        self.calls += 1
        if self.calls % 3 == 0:
            raise JobFailedError("invalid_model_output", "test", retryable=False)
        outcome = await self.mock(job)
        raw: Any = outcome.result["review"]
        review: dict[str, Any] = dict(raw)
        if job.payload.review is not None and job.payload.review.callings:
            review["calling_names"] = [
                {"field": "gathering", "name": {"locale": "de", "text": "Sammlerin"}}
            ]
        return JobOutcome({"review": review}, "mock", "mock", None, 5, 1)


def test_the_checked_in_cases_are_jobs_of_both_languages() -> None:
    testset = load_reviews(DEFAULT_CASES)
    assert len(testset.cases) == 12
    locales = {str(getattr(job_for_run(c, 0).display_locale, "value", "")) for c in testset.cases}
    assert locales == {"de", "en"}


def test_each_run_has_its_own_seed_and_carries_a_calling_to_name() -> None:
    case = load_reviews(DEFAULT_CASES).cases[0]
    first, second = job_for_run(case, 0), job_for_run(case, 1)
    assert first.request_id != second.request_id and first.seed != second.seed
    assert first.payload.review is not None and first.payload.review.callings
    plain = job_for_run(case, 0, callings=False)
    assert plain.payload.review is not None and not plain.payload.review.callings


def test_the_runner_measures_validity_dreams_and_names_by_language(tmp_path: Path) -> None:
    testset = load_reviews(DEFAULT_CASES)
    results = asyncio.run(run_reviews(FlakyReviews(), testset, runs=1))
    assert len(results) == 12
    summary = summarize_reviews(results, wall_seconds=60)
    assert summary["all"]["valid_rate"] == 8 / 12
    assert summary["all"]["errors"] == {"invalid_model_output": 4}
    assert summary["all"]["calling_named_rate"] == 1.0
    assert set(summary["by_locale"]) == {"de", "en"}
    write_review_report(
        tmp_path,
        summary,
        results,
        {
            "testset": "t",
            "version": 1,
            "model": "mock",
            "prompt": "p",
            "runs": 1,
            "cases": 12,
            "callings": True,
        },
    )
    assert "calling named" in (tmp_path / "report.md").read_text(encoding="utf-8")
    assert (tmp_path / "report.json").exists()
