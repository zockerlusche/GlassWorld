"""Words and values of the generation-job mocks (A2843, D3723 B10).

The service's mocks (questions, review, invention) and the core's headless MockJobPort take them
from content/ai/mock-jobs.json and answer by the same rules; shared cases in
tests/mock/job-cases.json are checked on both sides (test_mock_jobs.py here,
MockJobPortTests in the core).
"""

from __future__ import annotations

import json
from dataclasses import dataclass, field
from pathlib import Path

from glassworld_ai.words import humanize, plain_id
from glassworld_contracts.models.mock_jobs_schema import MockJobs

DATA_FILE = Path("ai") / "mock-jobs.json"
# A3349: the contract's limit for a name (common.schema.json LocalizedName), not a balancing value.
NAME_MAX_CHARS = 40


@dataclass(frozen=True)
class MockWords:
    data: MockJobs
    # A3097: per language the names of the kinds of things (i18n vocab.object.<type>).
    things: dict[str, dict[str, str]] = field(default_factory=dict[str, dict[str, str]])

    @classmethod
    def load(cls, content_dir: Path) -> MockWords:
        text = (content_dir / DATA_FILE).read_text(encoding="utf-8")
        data = MockJobs.model_validate(json.loads(text))
        return cls(
            data, _thing_names(content_dir, [plain_id(n.locale) for n in data.invention.names])
        )

    def thoughts(self, locale: str) -> tuple[str, str]:
        """(puzzled, guessing) in the job's language, else in the fallback language."""
        entries = {plain_id(t.locale): t for t in self.data.question.thoughts}
        entry = entries.get(locale) or entries[plain_id(self.data.fallback_locale)]
        return entry.puzzled, entry.guessing

    def dream(self, locale: str) -> str:
        entries = {plain_id(d.locale): d.text for d in self.data.review.dreams}
        return entries.get(locale) or entries[plain_id(self.data.fallback_locale)]

    def names(self, material: str, labels: dict[str, str] | None = None) -> dict[str, str]:
        """The invention's name in every language of the data, {material} filled in with the
        material in that language (A3097): its own label (an invented thing), else the name of its
        kind in the data, else its id in words - never the bare id in another language. A thing
        made of a thing made of a thing gets no longer name than the contract allows (A3349)."""
        names: dict[str, str] = {}
        for n in self.data.invention.names:
            locale = plain_id(n.locale)
            word = (labels or {}).get(locale) or self.things.get(locale, {}).get(material)
            name = n.text.replace("{material}", word or humanize(material))
            names[locale] = name[:NAME_MAX_CHARS].rstrip()
        return names


def _thing_names(content_dir: Path, locales: list[str]) -> dict[str, dict[str, str]]:
    """Per language the names of the kinds of things (vocab.object.<type>) from content/i18n."""
    prefix = "vocab.object."
    things: dict[str, dict[str, str]] = {}
    for locale in locales:
        path = content_dir / "i18n" / f"{locale}.json"
        if not path.exists():
            continue
        entries = json.loads(path.read_text(encoding="utf-8"))["entries"]
        things[locale] = {
            str(e["key"])[len(prefix) :]: str(e["text"])
            for e in entries
            if str(e["key"]).startswith(prefix)
        }
    return things
