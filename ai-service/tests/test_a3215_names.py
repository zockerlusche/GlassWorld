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


BARE_ID = re.compile(r"\b(?:inh|obj)[-_ ]\d+\b|\binv[-_ ][0-9a-f]{6,}\b")


# Found by this guard, reported to GWTL, for decide v30 (v29 is frozen, GWTL #54524 (3)): who
# told a belief is said as '(inh-0002)' in knowledge lines (words.knowledge_line).
KNOWN_FOR_V30 = re.compile(r"told you \((?:inh|obj)-\d+\)")


def bare_ids(text: str, template: PromptTemplate | None = None) -> list[str]:
    """GWTL #54524 (2), #54525: an id as a name in the text - raw ('inh-0002', in quotes or free)
    or read as words ('inh 0002', 'inv 63a8...'). Allowed only as [id] where the answer needs
    it as a target. A line that is word for word the prompt's own instruction text ('no ids like
    "inh-0002"') is not data and not checked - only whole lines, so a data line with the same
    example id is still caught."""
    own: set[str] = (
        {line.strip() for line in (template.system + "\n" + template.user).splitlines()}
        if template is not None
        else set()
    )
    found: list[str] = []
    for line in text.splitlines():
        if line.strip() and line.strip() in own:
            continue
        line = KNOWN_FOR_V30.sub("told you (...)", line)
        for match in BARE_ID.finditer(line):
            start, end = match.span()
            if line[start - 1 : start] == "[" and line[end : end + 1] == "]":
                continue
            found.append(match.group(0))
    return found


def test_the_bare_id_pattern() -> None:
    assert bare_ids("- recently: met inhabitant (person 'inh-0002')") == ["inh-0002"]
    assert bare_ids("inv 63a8f0c1 and obj 001545") == ["inv 63a8f0c1", "obj 001545"]
    assert bare_ids("- someone [inh-0002], 3.0 m away; a thing [obj-0042]") == []


def _decide_v29(path: Path) -> tuple[RenderedPrompt, Any]:
    from glassworld_ai.decider.context import build_values as decide_values
    from glassworld_contracts import DecisionRequest

    template = load_prompt(PROMPTS, "decider/decide", 29)
    request = DecisionRequest.model_validate_json(path.read_text("utf-8"))
    return template.render(decide_values(request, template, VOCAB, 6000, TEXTS)), template


@pytest.mark.parametrize(
    "path",
    sorted((REPO / "contracts/examples/valid").glob("decision-request.*.json")),
    ids=lambda p: p.stem,
)
def test_decide_v29_shows_no_bare_id(path: Path) -> None:
    rendered, template = _decide_v29(path)
    assert bare_ids(rendered.system + rendered.user, template) == []


@pytest.mark.parametrize(
    "build",
    [
        _builder,
        _help,
        _talk,
        _night,
        lambda: _judge("generation-job.process-char-wood.json"),
        lambda: _question("generation-job.question-berries.json"),
        lambda: _reply("conversation-request.greeting.json"),
        lambda: _reply("conversation-request.own-invention.json"),
    ],
    ids=["builder", "help", "talk", "night", "judge", "question", "reply", "reply-invention"],
)
def test_no_new_prompt_shows_a_bare_id(build: Any) -> None:
    rendered, _ = build()
    name, version = rendered.version.rsplit(".v", 1)
    template = load_prompt(PROMPTS, name, int(version))
    assert bare_ids(rendered.system + rendered.user, template) == []


def test_a_person_in_a_memory_is_named_only_as_this_inhabitant_knows_them() -> None:
    """GWTL #54524 (1): the name it has for them, else the tie, else 'someone [id]' in sight,
    else 'someone' - never a name it does not know (B2462)."""
    from glassworld_ai.decider.context import build_values as decide_values
    from glassworld_contracts import DecisionRequest

    data = json.loads(
        (REPO / "contracts/examples/valid/decision-request.hungry-berries.json").read_text("utf-8")
    )
    template = load_prompt(PROMPTS, "decider/decide", 29)

    def recent(change: Any) -> list[str]:
        copy_ = copy.deepcopy(data)
        change(copy_)
        request = DecisionRequest.model_validate(copy_)
        text = "\n".join(decide_values(request, template, VOCAB, 6000, TEXTS).values())
        return [line for line in text.splitlines() if "met inhabitant" in line]

    def away(d: Any) -> None:
        d["perception"]["inhabitants"] = []

    def nameless(d: Any) -> None:
        d["perception"]["inhabitants"] = [{"id": "inh-0002", "distance_m": 15.0}]

    def named(d: Any) -> None:
        d["perception"]["inhabitants"] = [
            {"id": "inh-0002", "distance_m": 15.0, "called": {"name": "Mira", "label": None}}
        ]

    def partner_away(d: Any) -> None:
        away(d)
        d["inhabitant"]["family"] = [
            {"other": "inh-0002", "relation": "partner", "deceased": False}
        ]

    assert recent(away) == ["- recently: met inhabitant (someone)"]
    assert recent(partner_away) == ["- recently: met inhabitant (your partner)"]
    assert recent(nameless) == ["- recently: met inhabitant (someone [inh-0002])"]
    assert recent(named) == ['- recently: met inhabitant ("Mira")']
