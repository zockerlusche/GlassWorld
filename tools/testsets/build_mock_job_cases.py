"""Builds tests/mock/job-cases.json: the shared cases of the generation-job mocks (A2843, D3723 B10).

    uv run python tools/testsets/build_mock_job_cases.py

Each case is a valid job (a contract example, some with one value changed) and the answer the AI
service's mock gives for it. The core's headless MockJobPort must give the same (MockJobPortTests);
the service checks the file in test_mock_jobs.py. Run it again only on a deliberate change of a
mock's rule or of content/ai/mock-jobs.json, and say so in the pull request.
"""

from __future__ import annotations

import asyncio
import copy
import json
from pathlib import Path
from typing import Any

from glassworld_ai.builder.plan import MockBuilder
from glassworld_ai.chronicle import MockChronicles
from glassworld_ai.dialogue import MockDialogues
from glassworld_ai.invention.flow import MockInventions
from glassworld_ai.memory.condense import MockMemory
from glassworld_ai.mock_words import MockWords
from glassworld_ai.process.judge import MockProcesses
from glassworld_ai.questions.handlers import MockQuestions
from glassworld_ai.review import MockReviews
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import GenerationJob

ROOT = Path(__file__).resolve().parents[2]
CONTENT = ROOT / "content"
EXAMPLES = ROOT / "contracts" / "examples" / "valid"
vocab = Vocabulary.load(CONTENT / "vocabulary")
words = MockWords.load(CONTENT)
HANDLERS: dict[str, Any] = {
    "question": MockQuestions(vocab, words),
    "memory": MockMemory(),
    "review": MockReviews(words),
    "invention": MockInventions(vocab, words),
    "build_plan": MockBuilder(),
    "process": MockProcesses(),
    "chronicle": MockChronicles(),
    "dialogue": MockDialogues(),
}


def example(name: str) -> dict[str, Any]:
    return json.loads((EXAMPLES / f"generation-job.{name}.json").read_text(encoding="utf-8"))


def variant(name: str, change: Any = None) -> dict[str, Any]:
    job = copy.deepcopy(example(name))
    if change is not None:
        change(job)
    return job


def set_(path: list[str | int], value: Any) -> Any:
    def apply(job: dict[str, Any]) -> None:
        node: Any = job
        for key in path[:-1]:
            node = node[key]
        node[path[-1]] = value

    return apply


def both(*changes: Any) -> Any:
    def apply(job: dict[str, Any]) -> None:
        for change in changes:
            change(job)

    return apply


LONG = (
    "Yesterday I walked to the spring and drank. Then I found a sharp stone near the beach and kept it. "
    * 3
)

CASES: list[tuple[str, dict[str, Any]]] = [
    ("question_not_understood", variant("question-berries", set_(["seed"], 300))),
    ("question_guess_de", variant("question-berries", set_(["seed"], 301))),
    (
        "question_guess_en",
        variant("question-berries", both(set_(["seed"], 302), set_(["display_locale"], "en"))),
    ),
    (
        "question_nothing_noticed",
        variant(
            "question-berries",
            both(set_(["seed"], 304), set_(["payload", "question", "perception"], [])),
        ),
    ),
    ("question_made_thing", variant("question-made-thing")),
    ("memory_condense", variant("memory-condense")),
    (
        "memory_cut_to_budget",
        variant(
            "memory-condense",
            both(
                set_(["payload", "memory", "summary"], LONG),
                set_(["payload", "memory", "max_chars"], 100),
            ),
        ),
    ),
    ("review_flint", variant("review-flint")),
    ("review_english", variant("review-flint", set_(["display_locale"], "en"))),
    (
        "review_short_memory",
        variant(
            "review-flint",
            both(
                set_(["payload", "review", "memory"], LONG),
                set_(["payload", "review", "memory_max_chars"], 100),
            ),
        ),
    ),
    ("invention_water_vessel", variant("invention-water-vessel")),
    ("invention_made_material", variant("invention-made-material")),
    (
        "invention_unknown_want",
        variant(
            "invention-water-vessel", set_(["payload", "invention", "want"], "zz_not_an_action")
        ),
    ),
    (
        # A3097: the material's name in the job's languages, not its id ('Ding aus Feuerstein').
        "invention_translated_material",
        variant(
            "invention-water-vessel",
            set_(["payload", "invention", "materials", 0, "type"], "flint"),
        ),
    ),
    (
        # A3097: an invented material first - its own label per language.
        "invention_invented_material_first",
        variant(
            "invention-made-material",
            set_(
                ["payload", "invention", "materials"],
                [
                    {
                        "type": "inv_3fa2c19b7e04",
                        "observed": ["container", "crafted"],
                        "label": {"de": "Wasserschale", "en": "water bowl"},
                    },
                    {"type": "clay_lump", "observed": ["malleable"]},
                ],
            ),
        ),
    ),
    (
        "invention_small_limit",
        variant(
            "invention-water-vessel", set_(["payload", "invention", "limits", "max_size_m"], 0.12)
        ),
    ),
    ("build_plan_bowl", variant("build-plan-bowl")),
    ("process_char_wood", variant("process-char-wood")),
    ("chronicle_day", variant("chronicle-day")),
    ("dialogue_elin_joro", variant("dialogue-elin-joro")),
]


async def main() -> None:
    cases = []
    for case_id, data in CASES:
        job = GenerationJob.model_validate(data)
        outcome = await HANDLERS[data["kind"]](job)
        cases.append({"id": case_id, "job": data, "result": outcome.result})
    document = {
        "description": (
            "A2843 (D3723 B10): shared cases of the generation-job mocks. The AI service's mocks "
            "(test_mock_jobs.py) and the core's headless MockJobPort (MockJobPortTests) must both give "
            "'result' for 'job', with the words of content/ai/mock-jobs.json. Numbers compare by value."
        ),
        "cases": cases,
    }
    target = ROOT / "tests" / "mock" / "job-cases.json"
    target.write_text(
        json.dumps(document, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline=""
    )
    print(f"{len(cases)} cases -> {target}")


if __name__ == "__main__":
    asyncio.run(main())
