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


def _decide_lines(change: Any, needle: str) -> list[str]:
    from glassworld_ai.decider.context import build_values as decide_values
    from glassworld_contracts import DecisionRequest

    data = json.loads(
        (REPO / "contracts/examples/valid/decision-request.hungry-berries.json").read_text("utf-8")
    )
    change(data)
    template = load_prompt(PROMPTS, "decider/decide", 29)
    request = DecisionRequest.model_validate(data)
    text = "\n".join(decide_values(request, template, VOCAB, 6000, TEXTS).values())
    return [line for line in text.splitlines() if needle in line]


def test_who_told_a_belief_is_named_only_as_the_inhabitant_knows_them() -> None:
    """GWTL #54527 (1): the same rule for the teller - a name it has, a tie, 'someone [id]' in
    sight; a teller it does not know is left out, never an id (B2462)."""

    def away(d: Any) -> None:
        d["perception"]["inhabitants"] = []

    def nameless(d: Any) -> None:
        d["perception"]["inhabitants"] = [{"id": "inh-0002", "distance_m": 15.0}]

    def named(d: Any) -> None:
        d["perception"]["inhabitants"] = [
            {"id": "inh-0002", "distance_m": 15.0, "called": {"name": "Mira", "label": None}}
        ]

    def child_away(d: Any) -> None:
        away(d)
        d["inhabitant"]["family"] = [{"other": "inh-0002", "relation": "child", "deceased": False}]

    told = "someone told you"
    assert all(line.endswith(f"{told})") for line in _decide_lines(away, told))
    assert all(
        line.endswith(f"{told} (someone [inh-0002]))") for line in _decide_lines(nameless, told)
    )
    assert all(line.endswith(f'{told} ("Mira"))') for line in _decide_lines(named, told))
    assert all(line.endswith(f"{told} (your child))") for line in _decide_lines(child_away, told))
    assert _decide_lines(away, told)


def test_ask_v6_leaves_out_a_teller_it_cannot_name() -> None:
    """GWTL #54527: the question payload carries no names of others - no teller, no id."""
    rendered, _ = _question("generation-job.question-berries.json")
    lines = [line for line in rendered.user.splitlines() if "told you" in line]
    assert lines and all(line.endswith("someone told you)") for line in lines)


def _reply_doing(target: dict[str, str], label: Any = None) -> str:
    from glassworld_ai.conversation import values as reply_values
    from glassworld_contracts import ConversationRequest

    data = json.loads(
        (REPO / "contracts/examples/valid/conversation-request.what-are-you-doing.json").read_text(
            "utf-8"
        )
    )
    data["speaker"]["doing"]["target"] = target
    data["speaker"]["doing"]["planned"] = None
    if label is not None:
        data["speaker"]["doing"]["label"] = label
    template = load_prompt(PROMPTS, "conversation/reply", 14)
    request = ConversationRequest.model_validate(data)
    expressions = {e: VOCAB.describe("expression", e) or e for e in VOCAB.ids("expression")}
    rendered = template.render(reply_values(request, template, expressions, TEXTS))
    text = rendered.system + "\n" + rendered.user
    return next(line for line in text.splitlines() if line.startswith("- now:"))


def test_reply_v14_says_the_target_of_what_it_does_without_an_id() -> None:
    """GWTL #54530 (2): a person or a single thing as target - 'someone', 'a thing'; an invented
    kind by the speaker's own name for it, else 'made thing'."""
    assert _reply_doing({"kind": "inhabitant", "id": "inh-0002"}).endswith("(someone)")
    assert _reply_doing({"kind": "object", "id": "obj-0042"}).endswith("(a thing)")
    made = {"kind": "type", "id": "inv_3fa2c19b7e04"}
    assert _reply_doing(made).endswith("(made thing)")
    named = _reply_doing(made, {"de": "Wasserschale", "en": "water bowl"})
    assert named.endswith('("water bowl")') or named.endswith('("Wasserschale")')
    for line in (_reply_doing({"kind": "inhabitant", "id": "inh-0002"}), _reply_doing(made)):
        assert bare_ids(line) == [] and "inv" not in line


@pytest.mark.parametrize(
    "summary",
    [
        "Found a flint by the rocks and kept looking at the flint.",
        "Found a grey nodule stone by the rocks and kept looking at the Grey nodule stone.",
    ],
)
def test_ask_v6_never_names_the_thing_asked_about_in_the_story(summary: str) -> None:
    """GWTL #54570: ask v6 showed 'Found a flint' - the id's words stayed in the summary because
    the readable form had become the display name. Both are 'this thing' now, as in v5."""
    from glassworld_ai.questions.context import build_values as question_values
    from glassworld_contracts import GenerationJob

    data = json.loads(
        (REPO / "contracts/examples/valid/generation-job.question-berries.json").read_text("utf-8")
    )
    payload = data["payload"]["question"]
    payload["subject"] = {"kind": "type", "id": "flint"}
    payload["inhabitant"]["memory"] = {"summary": summary, "recent": []}
    job = GenerationJob.model_validate(data)
    for version in (5, 6) if "flint" in summary else (6,):  # v5 knows no display names
        template = load_prompt(PROMPTS, "question/ask", version)
        rendered = template.render(question_values(job, template, VOCAB, True, TEXTS))
        text = (rendered.system + rendered.user).lower()
        assert "flint" not in text and "nodule" not in text, version
        assert "found this thing by the rocks" in text, version


def _questions_tool() -> Any:
    import importlib.util

    spec = importlib.util.spec_from_file_location(
        "measure_questions", REPO / "tools/testsets/measure_questions.py"
    )
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _ask_text(job: Any, version: int) -> str:
    from glassworld_ai.questions.context import build_values as question_values

    template = load_prompt(PROMPTS, "question/ask", version)
    rendered = template.render(question_values(job, template, VOCAB, True, TEXTS))
    return rendered.system + "\n" + rendered.user


def test_question_set_2_puts_telling_kinds_into_the_prompt() -> None:
    """GWTL #54575 (2): a case set measures a new version only if old and new render
    differently. Set 1 renders the same in ask v5 and v6 (no telling kind in it); set 2 adds
    beliefs about telling kinds - all but the control case differ. Set 1 keeps its seeds."""
    from glassworld_contracts import GenerationJob

    tool = _questions_tool()

    def differs(case: Any) -> bool:
        job = GenerationJob.model_validate(tool.job_data(case, 0))
        return _ask_text(job, 5) != _ask_text(job, 6)

    assert not any(differs(case) for case in tool.CASES)
    # two controls: spring water keeps its name; the Knollenstein is 'this thing' when asked about
    assert {case[0] for case in tool.CASES_2 if not differs(case)} == {
        "knows_spring_asks_water",
        "knows_knollenstein_asks_it",
    }
    assert [tool.job_data(c, 0)["seed"] for c in tool.CASES] == [
        14030 + n for n in range(len(tool.CASES))
    ]


# GWTL #54589: a life story written before the rename (a saved game) - every earlier name.
OLD_STORY = (
    "Found a flint by the rocks. Ate some healing herbs and Wild grain. "
    "Saw pyrite, nettles and an ore lump."
)


def former_hits(text: str, allowed: tuple[str, ...] = ()) -> list[str]:
    """GWTL #54589 (4), #54621 (3): an earlier name of a renamed kind as a word, from whatever
    source - except inside the player's words and names someone gave (`allowed`)."""
    from glassworld_ai.words import former_pairs

    for keep in allowed:
        text = text.replace(keep, " ")
    found: list[str] = []
    for old, _ in former_pairs(TEXTS):
        body = r"\s+".join(re.escape(part) for part in old.split())
        pattern = rf"(?<![\w\[\-]){body}(?![\w\]\-])"
        found += [m.group(0) for m in re.finditer(pattern, text, re.IGNORECASE)]
    return found


def test_earlier_names_are_read_as_their_new_forms() -> None:
    from glassworld_ai.words import renamed

    assert former_hits(OLD_STORY)
    shown = renamed(OLD_STORY, TEXTS)
    assert former_hits(shown) == []
    assert "Found a grey nodule stone" in shown and "scentleaves" in shown
    assert "Seed grass" in shown and "jaggedleaves" in shown and "glinting stone" in shown
    german = "Er nahm den Feuerstein und die Brennnessel. Heilkräuter wuchsen am Brunnen."
    assert renamed(german, TEXTS) == (
        "Er nahm den grauen Knollenstein und das Zackenkraut. Duftkräuter wuchsen am Wasserloch."
    )
    assert renamed("Der Feuerstein ist hart.", TEXTS) == "Der graue Knollenstein ist hart."
    assert renamed("Found an ore chunk. An ore lump lay there.", TEXTS) == (
        "Found a glinting stone. A glinting stone lay there."
    )  # GWTL #54643: the English article follows the new name


def test_only_the_old_kind_is_touched() -> None:
    """GWTL #54621 (4): 'nettled', 'ore' alone, an id or a compound stay as they are."""
    from glassworld_ai.words import renamed

    kept = "She was nettled; the ore was deep. [flint], flint_axe, Feuersteinmesser stay."
    assert renamed(kept, TEXTS) == kept


def test_names_someone_gave_stay_as_written() -> None:
    """GWTL #54621 (2): an invention's or a child's name is never renamed."""
    from glassworld_ai.words import given_names, renamed

    data = {"label": {"de": "Feuersteinklinge", "en": "Flint blade"}, "name": "Pyrite"}
    keep = given_names(data)
    text = "Made a Flint blade from a flint. Pyrite smiled."
    assert (
        renamed(text, TEXTS, keep) == "Made a Flint blade from a grey nodule stone. Pyrite smiled."
    )


def test_the_players_words_reach_reply_v14_as_said() -> None:
    """GWTL #54621 (2): the player's tip is his own words (B6 R20) - never renamed; the
    inhabitant's own earlier line is."""
    from glassworld_ai.conversation import values as reply_values
    from glassworld_contracts import ConversationRequest

    data = json.loads(
        (REPO / "contracts/examples/valid/conversation-request.greeting.json").read_text("utf-8")
    )
    tip = "Das ist ein Feuerstein, schlag ihn an"
    data["player_text"] = tip
    line = {"author": "player", "text": {"locale": "de", "text": "Siehst du den Feuerstein?"}}
    own = {"author": "inhabitant", "text": {"locale": "de", "text": "Ich mag den Feuerstein."}}
    data["recent_lines"] = [{**line, "tick": 1}, {**own, "tick": 2}]
    request = ConversationRequest.model_validate(data)
    template = load_prompt(PROMPTS, "conversation/reply", 14)
    expressions = {e: VOCAB.describe("expression", e) or e for e in VOCAB.ids("expression")}
    rendered = template.render(reply_values(request, template, expressions, TEXTS))
    text = rendered.system + "\n" + rendered.user
    assert tip in text and "player: Siehst du den Feuerstein?" in text
    assert "you: Ich mag den grauen Knollenstein." in text
    allowed = (tip, "Siehst du den Feuerstein?")
    assert former_hits(text, allowed) == []


def _old_story(raw: str) -> str:
    raw = re.sub(r'"summary": "[^"]*"', f'"summary": "{OLD_STORY}"', raw)
    return re.sub(r'"memory": "[^"]*"', f'"memory": "{OLD_STORY}"', raw)


@pytest.mark.parametrize(
    "build",
    [
        _talk,
        _night,
        lambda: _question("generation-job.question-berries.json"),
    ],
    ids=["talk", "night", "question"],  # the prompts that show a life story (reply, judge: none)
)
def test_an_old_life_story_shows_no_earlier_name_in_a_new_prompt(
    build: Any, monkeypatch: pytest.MonkeyPatch
) -> None:
    """GWTL #54589 (3): the summary of a saved game still says 'flint' - no new prompt does."""
    import sys

    module = sys.modules[__name__]
    telling = _telling

    def with_old_story(name: str) -> str:
        return _old_story(telling(name))

    monkeypatch.setattr(module, "_telling", with_old_story)
    rendered, _ = build()
    text = rendered.system + "\n" + rendered.user
    assert "by the rocks" in text  # the old story reached the prompt
    assert former_hits(text) == []
    assert "grey nodule stone" in text.lower()


def test_decide_v29_reads_an_old_life_story_with_the_new_names() -> None:
    def old(d: Any) -> None:
        d["inhabitant"]["memory"]["summary"] = OLD_STORY

    lines = _decide_lines(old, "> ")
    assert lines and former_hits("\n".join(lines)) == []
    assert any("grey nodule stone" in line for line in lines)


@pytest.mark.parametrize(
    "path",
    sorted((REPO / "contracts/examples/valid").glob("decision-request.*.json")),
    ids=lambda p: p.stem,
)
def test_decide_v29_shows_no_earlier_name(path: Path) -> None:
    rendered, _ = _decide_v29(path)
    assert former_hits(rendered.system + "\n" + rendered.user) == []


def test_night_v13_has_an_effect_old_stories_keep_their_words_in_v12() -> None:
    """GWTL #54593 (2)(3): night04 of the night test set holds 'wild grain' in its old story -
    v12 passes it on, v13 says the display name. So v13 renders differently from v12."""
    from glassworld_ai.review import build_values as night_values
    from glassworld_contracts import GenerationJob

    cases = json.loads((REPO / "ai-service/testsets/review/cases.v1.json").read_text("utf-8"))
    case = next(c for c in cases["cases"] if c["id"].startswith("night04"))
    job = GenerationJob.model_validate(case["job"])
    shown: dict[int, str] = {}
    for version in (12, 13):
        template = load_prompt(PROMPTS, "review/night", version)
        rendered = template.render(night_values(job, template, TEXTS))
        shown[version] = rendered.system + "\n" + rendered.user
    assert "wild grain" in shown[12].lower() and "wild grain" not in shown[13].lower()
    assert "seed grass" in shown[13].lower()


def test_the_word_check_reads_an_old_story_as_the_new_prompts_do() -> None:
    """GWTL #54589 (6): an old life story's 'flint' is no known word for a new version - the
    prompt never showed it; the display name is. Old versions read the story as measured."""
    from glassworld_ai.grounding import request_words, stem

    data = {"memory": {"summary": OLD_STORY}}
    old = request_words(data, TEXTS, "en", [])
    new = request_words(data, TEXTS, "en", [], renamed=True)
    assert stem("flint") in old and stem("flint") not in new
    assert stem("nodule") in new
    assert stem("scentleaves") in new or stem("scentleaf") in new


def test_talk_v9_refuses_a_german_line_in_an_english_talk() -> None:
    """GWTL #54595 (2): this line passed as English in L11743 (1001, 1003)."""
    from glassworld_ai.decider.thoughts import wrong_language

    template = load_prompt(PROMPTS, "dialogue/talk", 9)
    line = "Du Joro, die Haselnüsse schmecken heute wirklich süß."
    assert wrong_language(line, "en", template.settings) is not None
    assert wrong_language("Did you taste the hazelnuts today?", "en", template.settings) is None
    # GWTL #54651: 'bin' is an English word too (a container)
    assert wrong_language("Put the berries in the bin.", "en", template.settings) is None


def test_own_name_as_address() -> None:
    """GWTL #54595 (3): Joro called the other 'Joro'. Saying it about itself stays fine."""
    from glassworld_ai.dialogue import own_name_as_address

    greetings = ["hallo", "du", "hello"]
    for line in ("Hallo Joro! Wie geht es?", "Joro, hast du Hunger?", "Komm mit, Joro!",
                 "Du Joro, die Nüsse sind gut."):  # fmt: skip
        assert own_name_as_address(line, "Joro", greetings), line
    for line in ("Ich bin Joro.", "Mein Name ist Joro und ich mag Nüsse."):
        assert not own_name_as_address(line, "Joro", greetings), line


def test_talk_v9_says_you_in_the_talks_language_and_refuses_the_own_name() -> None:
    from glassworld_ai.dialogue import Turns, build_values
    from glassworld_ai.safety import TextGuard

    raw = (REPO / "contracts/examples/valid/generation-job.dialogue-elin-joro.json").read_text(
        "utf-8"
    )
    data = json.loads(raw)
    data["display_locale"] = "en"
    job = GenerationJob.model_validate(data)
    template = load_prompt(PROMPTS, "dialogue/talk", 9)
    rendered = template.render(build_values(job, template, TEXTS))
    text = rendered.system + "\n" + rendered.user
    assert '"you" to the other' in text and '"du"' not in text
    guard = TextGuard.from_file(REPO / "content/safety/rules.json")
    turns = Turns(job, guard, TEXTS, template.settings)
    speakers = data["payload"]["dialogue"]["speakers"]
    own = speakers[0]["inhabitant"]["name"]
    problem = turns.problem(f"Hello {own}! Did you sleep well?", 0)
    assert problem is not None and "own name" in problem
    itself = turns.problem(f"Hello! I am {own}.", 0)
    assert itself is None or "own name" not in itself


def test_the_voice_may_still_name_a_renamed_kind_by_its_earlier_base_form() -> None:
    """A3215 (GWTL #54735 = A, L11792): a player who says 'Feuerstein' or 'flint' means the grey
    nodule stone - the earlier base form (first pair, left side, the player's language) counts
    under the same rule as the display name. Only recognised: the tip stays a tip, nothing else."""
    from glassworld_ai.conversation import checked_voice, former_base
    from glassworld_ai.safety import TextGuard
    from glassworld_contracts import ConversationRequest

    guard = TextGuard.from_file(CONTENT / "safety/rules.json")
    example = REPO / "contracts/examples/valid/conversation-request.what-are-you-doing.json"
    data = json.loads(example.read_text("utf-8"))
    on = ("praise", "naming", "tip", "idea")

    def said(text: str, locale: str = "de") -> ConversationRequest:
        return ConversationRequest.model_validate(
            {**data, "player_text": text, "display_locale": locale, "pointed_at": None}
        )

    empty: dict[str, Any] = {
        "word": None,
        "property": None,
        "value": None,
        "action": None,
        "target": None,
    }
    de = {"Grauer Knollenstein": "flint", "Goldglanzstein": "pyrite", "Schiefer": "slate"}
    en = {"Grey nodule stone": "flint", "Golden stone": "pyrite", "Glinting stone": "ore_chunk"}
    idea = {**empty, "kind": "idea", "action": "combine", "expected": "sparks"}
    de_idea = {**idea, "thing": "Grauer Knollenstein", "target": "Goldglanzstein"}
    en_idea = {**idea, "thing": "Grey nodule stone", "target": "Golden stone"}
    want = {"action": "combine", "thing": "flint", "target": "pyrite", "expected": "sparks"}

    def voice(request: ConversationRequest, v: dict[str, Any], names: dict[str, str]) -> Any:
        return checked_voice(request, {"outcome": "reply", "voice": v}, names, guard, on, TEXTS)

    assert former_base(TEXTS, "de", "flint") == "Feuerstein"
    assert former_base(TEXTS, "en", "ore_chunk") == "ore chunk"  # not 'an ore chunk'
    assert former_base(TEXTS, "de", "slate") == ""
    assert former_base(None, "de", "flint") == ""

    sparks_de = said("Schlag den Feuerstein auf den Pyrit, dann gibt es Funken.")
    assert voice(sparks_de, de_idea, de) == {"kind": "idea", "tip_idea": want}
    sparks_en = said("Try striking the flint against the pyrite - it makes sparks.", "en")
    assert voice(sparks_en, en_idea, en) == {"kind": "idea", "tip_idea": want}
    # inflected: stem() as before ('Feuersteine' names 'Feuerstein')
    tip = {
        **empty,
        "kind": "tip",
        "thing": "Grauer Knollenstein",
        "property": "edible",
        "value": False,
    }
    assert voice(said("Feuersteine kann man nicht essen."), tip, de)
    # without the earlier names (no texts) exactly as before: the old word is not the name
    plain = checked_voice(sparks_de, {"outcome": "reply", "voice": de_idea}, de, guard, on)
    assert plain is None
    # an article or a part of a word alone is no hit; the other language's earlier name neither
    assert voice(said("Der da kann man nicht essen."), tip, de) is None
    assert voice(said("Das Feuer ist heiss."), tip, de) is None
    glint = {**tip, "thing": "Glinting stone"}
    assert voice(said("An apple is not this.", "en"), glint, en) is None
    assert (
        voice(said("Feuerstein is not food.", "en"), {**tip, "thing": "Grey nodule stone"}, en)
        is None
    )
    # a kind never renamed: unchanged
    slate = {**tip, "thing": "Schiefer"}
    assert voice(said("Den Schiefer kann man nicht essen."), slate, de)
    assert voice(said("Den Stein kann man nicht essen."), slate, de) is None


def test_inventor_v11_names_a_material_in_german_too() -> None:
    """GWTL #54735 (L11792: 'Reed-Mantel', 'Spielebene aus Reedschalen'): the answer's name is also
    German, so a material comes with its German display name from the texts; an invention by
    the inhabitant's own name only, a kind without a display name and v10 unchanged."""
    from glassworld_ai.invention.flow import inventor_values, other_names

    job = _job(
        "generation-job.invention-made-material.json", {"clay_lump": "reed", "dry_branch": "flint"}
    )
    inventor = load_prompt(PROMPTS, "invention/invent", 11)
    keys = material_keys(job, inventor)
    assert keys is not None
    lines = inventor_values(job, inventor, VOCAB, "", TEXTS)["materials"].splitlines()
    assert any(line.startswith(f"- {keys.key('reed')}: reed (German: Schilf)") for line in lines)
    stone = f"- {keys.key('flint')}: grey nodule stone (German: Grauer Knollenstein)"
    assert any(line.startswith(stone) for line in lines)
    made = [line for line in lines if "you call it" in line]
    assert made and "German" not in made[0]
    assert other_names(TEXTS, inventor.settings, ["clay_lump", "inv_3fa2c19b7e04"]) == {}
    v10 = load_prompt(PROMPTS, "invention/invent", 10)
    assert "German" not in inventor_values(job, v10, VOCAB, "", TEXTS)["materials"]


def test_inventor_v11_knowledge_names_kinds_like_the_materials() -> None:
    """GWTL #54982: v11 wrote 'flint is edible' in its knowledge. Now a kind there reads as the
    materials name it - its display name, with its key when it is a material; an invention by the
    inhabitant's name for it, never its id. v10 renders its knowledge as measured."""
    from glassworld_ai.invention.flow import inventor_values

    raw = json.loads(
        (REPO / "contracts/examples/valid/generation-job.invention-made-material.json").read_text(
            "utf-8"
        )
    )
    raw = json.loads(json.dumps(raw).replace('"clay_lump"', '"flint"'))
    known = raw["payload"]["invention"]["inhabitant"]["knowledge"]
    first = copy.deepcopy(known[0])
    first.pop("label", None)
    known += [
        {**first, "subject": {"kind": "type", "id": "flint"}, "property": "edible"},
        {**first, "subject": {"kind": "type", "id": "healing_herb"}, "property": "edible"},
        {
            **first,
            "subject": {"kind": "type", "id": "inv_3fa2c19b7e04"},
            "property": "crafted",
            "label": {"de": "Wasserschale", "en": "water bowl"},
        },
    ]
    job = GenerationJob.model_validate(raw)
    v11 = load_prompt(PROMPTS, "invention/invent", 11)
    keys = material_keys(job, v11)
    assert keys is not None
    said = inventor_values(job, v11, VOCAB, "", TEXTS)["knowledge"]
    assert f"- grey nodule stone ({keys.key('flint')}) is edible" in said
    assert "- scentleaf is edible" in said
    assert '- the thing you call "Wasserschale"' in said
    _clean(said)
    assert "inv_" not in said
    v10 = load_prompt(PROMPTS, "invention/invent", 10)
    old = inventor_values(job, v10, VOCAB, "", TEXTS)["knowledge"]
    assert "- flint is edible" in old and "- healing_herb is edible" in old
