"""Words and values of the generation-job mocks (A2843, D3723 B10).

The service's mocks (questions, review, invention) and the core's headless MockJobPort take them
from content/ai/mock-jobs.json and answer by the same rules; shared cases in
tests/mock/job-cases.json are checked on both sides (test_mock_jobs.py here,
MockJobPortTests in the core).
"""

from __future__ import annotations

import json
from dataclasses import dataclass
from pathlib import Path

from glassworld_ai.words import plain_id
from glassworld_contracts.models.mock_jobs_schema import MockJobs

DATA_FILE = Path("ai") / "mock-jobs.json"


@dataclass(frozen=True)
class MockWords:
    data: MockJobs

    @classmethod
    def load(cls, content_dir: Path) -> MockWords:
        text = (content_dir / DATA_FILE).read_text(encoding="utf-8")
        return cls(MockJobs.model_validate(json.loads(text)))

    def thoughts(self, locale: str) -> tuple[str, str]:
        """(puzzled, guessing) in the job's language, else in the fallback language."""
        entries = {plain_id(t.locale): t for t in self.data.question.thoughts}
        entry = entries.get(locale) or entries[plain_id(self.data.fallback_locale)]
        return entry.puzzled, entry.guessing

    def dream(self, locale: str) -> str:
        entries = {plain_id(d.locale): d.text for d in self.data.review.dreams}
        return entries.get(locale) or entries[plain_id(self.data.fallback_locale)]

    def names(self, material: str) -> dict[str, str]:
        """The invention's name in every language of the data, {material} filled in."""
        return {
            plain_id(n.locale): n.text.replace("{material}", material)
            for n in self.data.invention.names
        }
