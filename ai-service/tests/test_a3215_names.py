"""A3215 PR C (F5830 = B, GWTL #54270): the prompts after decide - no telling id of a kind of thing
reaches a new prompt version, neither in its text nor in its answer schema. Where the model must
answer with a kind (inventor, rule guard, builder, help) it answers with neutral keys (m1, m2 ...)
in an order mixed per request; the service translates them back, the contract stays."""

from __future__ import annotations

import asyncio
import copy
import json
import re
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.invention.flow import material_keys, run_flow, tech_levels
from glassworld_ai.prompts import PromptTemplate, RenderedPrompt, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import ThingKeys, humanize
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
CONTENT = REPO / "content"
TEXTS = TextCatalog.load(CONTENT / "i18n")
VOCAB = Vocabulary.load(CONTENT / "vocabulary")
TELLING = ("healing_herb", "flint", "pyrite", "ore_chunk", "nettle", "wild_grain")


def _job(name: str, kinds: dict[str, str]) -> GenerationJob:
    """An example job with some of its kinds of things swapped for telling ones."""
    raw = (REPO / "contracts/examples/valid" / name).read_text("utf-8")
    for old, new in kinds.items():
        raw = re.sub(rf'"{old}"', f'"{new}"', raw)
    return GenerationJob.model_validate_json(raw)


def _clean(*texts: str) -> None:
    for text in texts:
        for type_id in TELLING:
            assert type_id not in text and humanize(type_id) not in text.lower(), type_id


def test_keys_are_mixed_per_request_and_go_back_to_the_ids() -> None:
    kinds = ["flint", "clay_lump", "healing_herb", "reed"]
    first, second = ThingKeys.of(kinds, 1), ThingKeys.of(kinds, 2)
    assert sorted(first.keys()) == ["m1", "m2", "m3", "m4"]
    assert sorted(first.ids(first.keys())) == sorted(kinds)
    assert [first.key(k) for k in kinds] != [second.key(k) for k in kinds]
    assert ThingKeys.of(kinds, 1) == first  # the same request, the same keys


def _bowl(keys: ThingKeys, kind: str) -> dict[str, Any]:
    key = keys.key(kind)
    return {
        "name": {"de": "Schale", "en": "Bowl"},
        "purpose": "drink",
        "category": "object",
        "materials": [key],
        "size_m": {"x": 0.25, "y": 0.12, "z": 0.25},
        "steps": [
            {"process": "shape", "materials": [key]},
            {"process": "dry", "materials": [key]},
        ],
        "introduces": ["container"],
        "tech_level": "building",
    }


def _flow(
    job: GenerationJob, inventor: PromptTemplate, guard: PromptTemplate, answers: list[str]
) -> tuple[dict[str, Any], list[tuple[RenderedPrompt, dict[str, Any]]]]:
    seen: list[tuple[RenderedPrompt, dict[str, Any]]] = []
    queue = iter(answers)

    async def ask(role: str, rendered: RenderedPrompt, schema: dict[str, Any], parse: Any) -> Any:
        seen.append((rendered, schema))
        return parse(next(queue)), 1

    flow = asyncio.run(
        run_flow(job, inventor, guard, VOCAB, tech_levels(CONTENT), ask, "- none", TEXTS)
    )
    return dict(flow.result), seen


def test_inventor_v11_and_guard_v9_see_keys_and_names_the_core_gets_the_ids() -> None:
    job = _job("generation-job.invention-water-vessel.json", {"clay_lump": "flint"})
    inventor = load_prompt(PROMPTS, "invention/invent", 11)
    guard = load_prompt(PROMPTS, "guard/invention", 9)
    keys = material_keys(job, inventor)
    assert keys is not None and "flint" in keys.to_id.values()
    bowl = _bowl(keys, "flint")
    answers = [
        json.dumps({"invention": bowl, "thought": "Eine Schale!"}),
        json.dumps(
            {"note": "ok", "decision": "approve", "reasons": [], "invention": None, "sound": None}
        ),
    ]
    result, seen = _flow(job, inventor, guard, answers)
    for rendered, schema in seen:
        _clean(rendered.system, rendered.user, json.dumps(schema))
    assert f"- {keys.key('flint')}: grey nodule stone" in seen[0][0].user
    made = result["invention"]["invention"]
    assert made["materials"] == ["flint"] and made["steps"][0]["materials"] == ["flint"]


def test_inventor_v10_reads_as_measured() -> None:
    job = _job("generation-job.invention-water-vessel.json", {"clay_lump": "flint"})
    inventor = load_prompt(PROMPTS, "invention/invent", 10)
    assert material_keys(job, inventor) is None
    old = copy.deepcopy(job)
    assert old == job


CATALOG_IDS = sorted(
    (
        t["id"]
        for t in json.loads((CONTENT / "objects/start-catalog.json").read_text("utf-8"))["types"]
    ),
    key=len,
    reverse=True,
)


def _telling(name: str) -> str:
    """An example with every kind of thing of the catalog swapped for a telling one."""
    raw = (REPO / "contracts/examples/valid" / name).read_text("utf-8")
    for n, type_id in enumerate(CATALOG_IDS):
        raw = re.sub(rf'"{type_id}(_v[0-9a-f]{{12}})?"', rf'"{TELLING[n % len(TELLING)]}\1"', raw)
    return raw


def _builder() -> tuple[RenderedPrompt, Any]:
    from glassworld_ai.builder.plan import material_keys as plan_keys
    from glassworld_ai.builder.plan import plan_schema, plan_values

    job = GenerationJob.model_validate_json(_telling("generation-job.build-plan-bowl.json"))
    template = load_prompt(PROMPTS, "builder/plan", 3)
    keys = plan_keys(job, template)
    assert keys is not None
    return template.render(plan_values(job, template, TEXTS)), plan_schema(
        job.payload.build_plan,  # type: ignore[union-attr]
        keys,
    )


def _help() -> tuple[RenderedPrompt, Any]:
    from glassworld_ai.help import gift_keys, output_schema, values
    from glassworld_contracts.models.help_suggestions_request_schema import (
        HelpSuggestionsRequest,
    )

    request = HelpSuggestionsRequest.model_validate_json(
        _telling("help-suggestions-request.dry-creek.json")
    )
    template = load_prompt(PROMPTS, "help/suggest", 2)
    keys = gift_keys(request, template)
    assert keys is not None
    return template.render(values(request, template, TEXTS)), output_schema(request, keys)


def _judge(name: str) -> tuple[RenderedPrompt, Any]:
    from glassworld_ai.process.judge import JudgeContext, build_values, guard_settings
    from glassworld_ai.process.judge import output_schema as judge_schema

    job = GenerationJob.model_validate_json(_telling(name))
    template = load_prompt(PROMPTS, "process/judge", 5)
    ctx = JudgeContext(
        CONTENT,
        VOCAB,
        guard_settings(template),
        combine=template.settings.get("combine") is True,
        physics_from_data=template.settings.get("physics_from_data") is True,
        neutral_order=template.settings.get("neutral_order") is True,
        prompt_settings=template.settings,
        texts=TEXTS,
    )
    return template.render(build_values(job, ctx)), judge_schema(job, ctx)


def _question(name: str) -> tuple[RenderedPrompt, Any]:
    from glassworld_ai.questions.context import build_values
    from glassworld_ai.questions.handlers import _schema  # pyright: ignore[reportPrivateUsage]

    job = GenerationJob.model_validate_json(_telling(name))
    template = load_prompt(PROMPTS, "question/ask", 6)
    return template.render(build_values(job, template, VOCAB, True, TEXTS)), _schema(
        template, VOCAB, job
    )


def _talk() -> tuple[RenderedPrompt, Any]:
    from glassworld_ai.dialogue import build_values, output_schema

    job = GenerationJob.model_validate_json(_telling("generation-job.dialogue-elin-joro.json"))
    template = load_prompt(PROMPTS, "dialogue/talk", 9)
    return template.render(build_values(job, template, TEXTS)), output_schema(job)


def _night() -> tuple[RenderedPrompt, Any]:
    from glassworld_ai.review import build_values, output_schema

    job = GenerationJob.model_validate_json(_telling("generation-job.review-flint.json"))
    template = load_prompt(PROMPTS, "review/night", 13)
    schema = output_schema(job, VOCAB.ids("mood"), TEXTS, template.settings)
    return template.render(build_values(job, template, TEXTS)), schema


def _reply(name: str) -> tuple[RenderedPrompt, Any]:
    from glassworld_ai.conversation import output_schema, values
    from glassworld_contracts import ConversationRequest

    request = ConversationRequest.model_validate_json(_telling(name))
    template = load_prompt(PROMPTS, "conversation/reply", 14)
    expressions = {e: VOCAB.describe("expression", e) or e for e in VOCAB.ids("expression")}
    return template.render(values(request, template, expressions, TEXTS)), output_schema(
        sorted(expressions)
    )


@pytest.mark.parametrize(
    "build",
    [
        _builder,
        _help,
        lambda: _judge("generation-job.process-char-wood.json"),
        lambda: _judge("generation-job.process-combine-trial.json"),
        lambda: _question("generation-job.question-berries.json"),
        lambda: _question("generation-job.question-made-thing.json"),
        _talk,
        _night,
        lambda: _reply("conversation-request.greeting.json"),
        lambda: _reply("conversation-request.what-are-you-doing.json"),
        lambda: _reply("conversation-request.own-invention.json"),
    ],
    ids=[
        "builder",
        "help",
        "judge-char",
        "judge-combine",
        "question-berries",
        "question-made",
        "talk",
        "night",
        "reply-greeting",
        "reply-doing",
        "reply-invention",
    ],
)
def test_no_new_prompt_shows_a_telling_id(build: Any) -> None:
    """GWTL #54270: the criterion is the rendered prompt AND the answer schema."""
    rendered, schema = build()
    _clean(rendered.system, rendered.user, json.dumps(schema, ensure_ascii=False))


def test_talk_v9_says_the_latest_events_in_words_even_without_a_summary() -> None:
    """GWTL #54520: the summary is empty until the first night; v9 says the latest events with
    names, never ids (v8 leaves them out since the memory fix)."""
    from glassworld_ai.dialogue import build_values

    data = json.loads(_telling("generation-job.dialogue-elin-joro.json"))
    for speaker in data["payload"]["dialogue"]["speakers"]:
        speaker["inhabitant"]["memory"]["summary"] = ""
    job = GenerationJob.model_validate(data)
    text = "\n".join(build_values(job, load_prompt(PROMPTS, "dialogue/talk", 9), TEXTS).values())
    assert "remembers" not in text
    recent = [line for line in text.splitlines() if line.startswith("- recently: ")]
    assert recent and not any(re.search(r"\b(?:inh|obj)-\d+|_", line) for line in recent)
    _clean(text)
