"""GWTL #54502: no finished prompt carries traces of a Python object. The dialogue prompt gave the
model `str()` of the memory object - 'summary=... recent=[MemoryEvent(tick=..., about=Subject(
kind=<Kind.inhabitant: ...>, id='inh-0002'))]' - in every talk of the game. Every prompt builder in
use (config.toml) is rendered with every valid contract example of its kind."""

from __future__ import annotations

import json
import re
from collections.abc import Callable
from pathlib import Path

import pytest

from glassworld_ai.config import load_settings
from glassworld_ai.prompts import PromptTemplate, RenderedPrompt, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import ConversationRequest, DecisionRequest, GenerationJob

REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "contracts/examples/valid"
CONTENT = REPO / "content"
SETTINGS = load_settings(REPO / "ai-service/config.toml")
TEXTS = TextCatalog.load(CONTENT / "i18n")
VOCAB = Vocabulary.load(CONTENT / "vocabulary")
# What a Python object leaves in text: a repr, an enum, a field list, a None or a datetime.
TRACES = re.compile(
    r"=<|<[A-Z][A-Za-z]*\.[A-Za-z_]+:|\b[A-Z][A-Za-z]+\((?:[a-z_]+=)|\b[a-z_]+=(?:None|'|\[)"
    r"|\bNone\b|\bdatetime\b|RootModel|model_config"
)


def _active(setting: str) -> PromptTemplate:
    return load_prompt(
        SETTINGS.prompts_dir,
        getattr(SETTINGS, f"{setting}_prompt"),
        getattr(SETTINGS, f"{setting}_prompt_version"),
    )


def _examples(prefix: str) -> list[Path]:
    found = sorted(EXAMPLES.glob(f"{prefix}*.json"))
    assert found, prefix
    return found


def _job(path: Path) -> GenerationJob:
    return GenerationJob.model_validate_json(path.read_text("utf-8"))


def _decider(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.decider.context import build_values

    template = _active("decider")
    request = DecisionRequest.model_validate_json(path.read_text("utf-8"))
    return [
        template.render(build_values(request, template, VOCAB, SETTINGS.prompt_char_budget, TEXTS))
    ]


def _conversation(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.conversation import values

    template = _active("conversation")
    request = ConversationRequest.model_validate_json(path.read_text("utf-8"))
    expressions = {e: VOCAB.describe("expression", e) or e for e in VOCAB.ids("expression")}
    return [template.render(values(request, template, expressions, TEXTS))]


def _dialogue(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.dialogue import build_values

    template = _active("dialogue")
    return [template.render(build_values(_job(path), template, TEXTS))]


def _review(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.review import build_values

    template = _active("review")
    return [template.render(build_values(_job(path), template, TEXTS))]


def _question(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.questions.context import build_values

    template = _active("question")
    job = _job(path)
    return [
        template.render(build_values(job, template, VOCAB, night, TEXTS)) for night in (False, True)
    ]


def _invention(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.invention.flow import (
        guard_values,
        inventor_values,
        material_keys,
        safety_categories,
    )

    inventor, guard = _active("invention"), _active("guard")
    job = _job(path)
    invention = job.payload.invention
    assert invention is not None
    first = [str(getattr(m.type, "root", m.type)) for m in invention.materials][:1]
    # A3215: inventor v11 / guard v9 see neutral keys - the invention answers with them.
    keys = material_keys(job, inventor)
    if keys is not None:
        first = [keys.key(t) for t in first]
    bowl = {
        "name": {"de": "Schale", "en": "Bowl"},
        "purpose": "drink",
        "category": "object",
        "materials": first,
        "size_m": {"x": 0.25, "y": 0.12, "z": 0.25},
        "steps": [],
        "introduces": ["container"],
        "tech_level": "building",
    }
    safety = safety_categories(CONTENT)
    return [
        inventor.render(inventor_values(job, inventor, VOCAB, "", TEXTS)),
        guard.render(guard_values(job, bowl, 1, VOCAB, safety, guard.settings, TEXTS, keys)),
    ]


def _judge(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.process.judge import JudgeContext, build_values, guard_settings

    template = _active("process")
    ctx = JudgeContext(
        CONTENT,
        VOCAB,
        guard_settings(template),
        combine=template.settings.get("combine") is True,
        physics_from_data=template.settings.get("physics_from_data") is True,
        neutral_order=template.settings.get("neutral_order") is True,
    )
    return [template.render(build_values(_job(path), ctx))]


def _builder(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.builder.plan import plan_values

    template = _active("builder")
    return [template.render(plan_values(_job(path), template, TEXTS))]


def _help(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.help import values
    from glassworld_contracts.models.help_suggestions_request_schema import (
        HelpSuggestionsRequest,
    )

    template = _active("help")
    request = HelpSuggestionsRequest.model_validate_json(path.read_text("utf-8"))
    return [template.render(values(request, template, TEXTS))]


def _memory(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.memory.condense import build_values

    template = _active("memory")
    return [template.render(build_values(_job(path), template))]


def _chronicle(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.chronicle import build_values

    template = _active("chronicle")
    return [template.render(build_values(_job(path), template, TEXTS))]


def _milestone(path: Path) -> list[RenderedPrompt]:
    from glassworld_ai.milestone import build_values

    template = _active("milestone")
    return [template.render(build_values(_job(path), template, TEXTS))]


BUILDERS: list[tuple[str, Callable[[Path], list[RenderedPrompt]]]] = [
    ("decision-request.", _decider),
    ("conversation-request.", _conversation),
    ("generation-job.dialogue", _dialogue),
    ("generation-job.review", _review),
    ("generation-job.question", _question),
    ("generation-job.invention", _invention),
    ("generation-job.process", _judge),
    ("generation-job.build-plan", _builder),
    ("help-suggestions-request.", _help),
    ("generation-job.memory", _memory),
    ("generation-job.chronicle", _chronicle),
    ("generation-job.milestone", _milestone),
]
CASES = [(path, build) for prefix, build in BUILDERS for path in _examples(prefix)]


@pytest.mark.parametrize(("path", "build"), CASES, ids=[p.stem for p, _ in CASES])
def test_no_prompt_in_use_shows_a_python_object(
    path: Path, build: Callable[[Path], list[RenderedPrompt]]
) -> None:
    for rendered in build(path):
        for part in (rendered.system, rendered.user):
            found = sorted({m.group(0) for m in TRACES.finditer(part)})
            lines = [line for line in part.splitlines() if TRACES.search(line)]
            assert not found, (found, lines[:3])


def test_the_trace_pattern_finds_the_dialogue_bug() -> None:
    old = (
        "- remembers: > summary='Woke up.' recent=[MemoryEvent(tick=1100, kind='met_inhabitant',"
        " about=Subject(kind=<Kind.inhabitant: 'inhabitant'>, id='inh-0002'))]"
    )
    assert TRACES.search(old)
    assert not TRACES.search("- remembers: > Woke up alone on a beach. Found a stream.")
    assert not TRACES.search(json.dumps({"a": 1}))


def test_the_dialogue_says_only_the_summary_and_nothing_without_one() -> None:
    """GWTL #54502 (1): only memory.summary; an empty summary leaves the line out."""
    from glassworld_ai.dialogue import build_values

    template = _active("dialogue")
    path = EXAMPLES / "generation-job.dialogue-elin-joro.json"
    text = "\n".join(build_values(_job(path), template, TEXTS).values())
    assert "- remembers: > Woke up alone on a beach." in text
    data = json.loads(path.read_text("utf-8"))
    for speaker in data["payload"]["dialogue"]["speakers"]:
        speaker["inhabitant"]["memory"]["summary"] = ""
    empty = GenerationJob.model_validate(data)
    assert "remembers" not in "\n".join(build_values(empty, template, TEXTS).values())
