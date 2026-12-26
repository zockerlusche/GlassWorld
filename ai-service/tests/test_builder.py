"""Builder (D471 D3): building plan from kit parts, schema per request, checks, handlers, /jobs."""

from __future__ import annotations

import asyncio
import copy
import dataclasses
import json
import os
from pathlib import Path
from typing import Any

import httpx
import pytest

from conftest import TEST_HOST, TOKEN, FakeProbes
from glassworld_ai.app import create_app
from glassworld_ai.builder.plan import (
    Contact,
    MockBuilder,
    OllamaBuilder,
    ReplayBuilder,
    bounds_tolerance,
    loose_part_contact,
    loose_parts,
    material_keys,
    parse_plan,
    plan_schema,
    plan_values,
    reach_mm,
)
from glassworld_ai.calllog import CallLog
from glassworld_ai.config import Settings
from glassworld_ai.decider.backends import MockDecider
from glassworld_ai.jobs import JobFailedError
from glassworld_ai.llm.jobcall import InvalidOutputError, ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.texts import TextCatalog
from glassworld_ai.validation import ContractValidator
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import ContextError, plain_id
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
TOLERANCE = bounds_tolerance(REPO / "content")  # the core's rule (content/build/settings.json)
JOB_DATA: dict[str, Any] = json.loads(
    (REPO / "contracts/examples/valid/generation-job.build-plan-bowl.json").read_text("utf-8")
)
JOB = GenerationJob.model_validate(JOB_DATA)
PAYLOAD = JOB.payload.build_plan
# The bowl's kit has only round shapes, which do not turn; A3267's tests turn planks (L12099).
_BOX_JOB: dict[str, Any] = copy.deepcopy(JOB_DATA)
_BOX_JOB["payload"]["build_plan"]["shapes"].append("box")
BOXES = GenerationJob.model_validate(_BOX_JOB).payload.build_plan
GOOD: dict[str, Any] = json.loads(
    (REPO / "contracts/examples/valid/job-status.build-plan-bowl.json").read_text("utf-8")
)["result"]["build_plan"]


def _handler(
    settings: Settings,
    answers: list[str],
    version: int = 1,
    sent: list[dict[str, Any]] | None = None,
    contact: Contact | None = None,
) -> tuple[OllamaBuilder, CallLog]:
    queue = iter(answers)

    def fake(request: httpx.Request) -> httpx.Response:
        if sent is not None:
            sent.append(json.loads(request.content))
        return httpx.Response(200, json={"message": {"role": "assistant", "content": next(queue)}})

    log = CallLog(settings.log_dir / "builder.jsonl")
    client = OllamaClient(
        "http://ollama.test",
        "qwen3.5:9b",
        httpx.AsyncClient(transport=httpx.MockTransport(fake)),
        keep_alive="5m",
    )
    handler = OllamaBuilder(
        client=client,
        queue=ModelQueue(8),
        template=load_prompt(settings.prompts_dir, "builder/plan", version),
        settings=ModelCallSettings(temperature=0.7, num_ctx=8192, max_retries=1, call_timeout_s=30),
        log=log,
        tolerance=TOLERANCE,
        contact=contact,
    )
    return handler, log


def _status(plan: dict[str, Any]) -> dict[str, object]:
    return {
        "contract_version": JOB_DATA["contract_version"],
        "job_id": JOB_DATA["request_id"],
        "tick": JOB.tick,
        "kind": "build_plan",
        "state": "done",
        "result": {"build_plan": plan},
        "error": None,
        "provenance": {
            "source": "ollama",
            "model": "x",
            "prompt_version": "p",
            "seed": JOB.seed,
            "latency_ms": 0,
            "attempts": 1,
        },
    }


def test_good_plan_passes_and_matches_the_contract(settings: Settings) -> None:
    handler, log = _handler(settings, [json.dumps(GOOD)])
    outcome = asyncio.run(handler(JOB))
    assert outcome.result == {"build_plan": GOOD}
    assert outcome.prompt_version == "builder/plan.v1"
    assert ContractValidator(settings.schemas_dir).errors("job-status", _status(GOOD)) == []
    assert [r["outcome"] for r in log.read()] == ["ok"]


def _part(**changes: object) -> dict[str, Any]:
    part = copy.deepcopy(GOOD["parts"][0])
    part.update(changes)
    return part


@pytest.mark.parametrize(
    ("parts", "problem"),
    [
        ([_part(shape="pyramid"), _part(step=2)], "shape"),
        ([_part(color="neon_pink"), _part(step=2)], "color"),
        ([_part(material="iron_bar"), _part(step=2)], "material"),
        ([_part(), _part()], "steps without a part"),
        (
            [
                _part(position_m={"x": -0.2, "y": 0.05, "z": 0}),
                _part(step=2, position_m={"x": 0.2, "y": 0.05, "z": 0}),
            ],
            "beyond",
        ),
        ([_part(step=3), _part(step=2)], "step"),
    ],
)
def test_plans_outside_the_kit_or_the_invention_are_invalid(
    parts: list[dict[str, Any]], problem: str
) -> None:
    schema = plan_schema(PAYLOAD)
    with pytest.raises(InvalidOutputError, match=problem):
        parse_plan(json.dumps({"parts": parts}), schema, PAYLOAD, TOLERANCE)


def test_invalid_plan_is_retried_then_fails(settings: Settings) -> None:
    bad = json.dumps({"parts": [_part(), _part()]})
    handler, _ = _handler(settings, [bad, json.dumps(GOOD)])
    assert asyncio.run(handler(JOB)).attempts == 2
    handler, _ = _handler(settings, [bad, bad])
    with pytest.raises(JobFailedError) as failure:
        asyncio.run(handler(JOB))
    assert failure.value.code == "invalid_model_output"


def test_replay_and_mock(settings: Settings) -> None:
    handler, log = _handler(settings, [json.dumps(GOOD)])
    original = asyncio.run(handler(JOB))
    assert asyncio.run(ReplayBuilder(log, TOLERANCE)(JOB)).result == original.result
    mock = asyncio.run(MockBuilder()(JOB))
    plan = mock.result["build_plan"]
    assert isinstance(plan, dict)
    parse_plan(
        json.dumps(plan), plan_schema(PAYLOAD), PAYLOAD, TOLERANCE
    )  # the mock plan passes the checks
    assert ContractValidator(settings.schemas_dir).errors("job-status", _status(plan)) == []  # type: ignore[arg-type]


def test_prompt_snapshot(settings: Settings) -> None:
    template = load_prompt(settings.prompts_dir, "builder/plan", 1)
    rendered = template.render(plan_values(JOB, template))
    text = f"=== SYSTEM ===\n{rendered.system}\n\n=== USER ===\n{rendered.user}\n"
    snapshot = Path(__file__).resolve().parent / "snapshots" / "builder-plan.v1.bowl.txt"
    if os.environ.get("GW_UPDATE_SNAPSHOTS") == "1":
        snapshot.write_text(text, encoding="utf-8", newline="\n")
    assert snapshot.exists(), f"missing snapshot {snapshot.name}; run with GW_UPDATE_SNAPSHOTS=1"
    assert text == snapshot.read_text(encoding="utf-8")


def test_build_plan_job_over_jobs_with_the_mock_backend(settings: Settings) -> None:
    app = create_app(
        settings.model_copy(update={"decider_backend": "mock"}),
        allowed_hosts=frozenset({TEST_HOST}),
        probes=FakeProbes(),
        decider=MockDecider(),
    )

    async def scenario() -> dict[str, Any]:
        transport = httpx.ASGITransport(app=app)
        async with httpx.AsyncClient(
            transport=transport, base_url=f"http://{TEST_HOST}", headers={"x-gw-token": TOKEN}
        ) as client:
            assert (await client.post("/jobs", json=JOB_DATA)).status_code == 202
            for _ in range(200):
                body: dict[str, Any] = (await client.get(f"/jobs/{JOB_DATA['request_id']}")).json()
                if body["state"] == "done":
                    return body
                await asyncio.sleep(0.005)
        raise AssertionError("build plan job never finished")

    status = asyncio.run(scenario())
    assert ContractValidator(settings.schemas_dir).errors("job-status", status) == []
    assert len(status["result"]["build_plan"]["parts"]) >= 2


def test_the_extent_rule_matches_the_core_including_rotation() -> None:
    """Review GW1 #70, A3267: box around all parts within size x tolerance; a square part turned
    45 degrees reaches half its diagonal, as drawn (as BuildPlanCheck)."""
    schema = plan_schema(PAYLOAD)
    wide = {"x": 0.26, "y": 0.05, "z": 0.26}

    def at(x: float, step: int, turn: float) -> dict[str, Any]:
        return _part(
            size_m=wide, step=step, rotation_y_deg=turn, position_m={"x": x, "y": 0.05, "z": 0}
        )

    straight = [at(-0.05, 1, 0), at(0.05, 2, 0)]  # extent 0.36 <= 0.25 x 1.5
    parse_plan(json.dumps({"parts": straight}), schema, PAYLOAD, TOLERANCE)
    turned = [at(-0.05, 1, 45), at(0.05, 2, 45)]  # half diagonal 0.18 each side: 0.47 > 0.375
    with pytest.raises(InvalidOutputError, match="beyond"):
        parse_plan(json.dumps({"parts": turned}), schema, PAYLOAD, TOLERANCE)


VECTORS = json.loads((REPO / "contracts/testvectors/plan-extent.json").read_text("utf-8"))[
    "vectors"
]


@pytest.mark.parametrize("vector", VECTORS, ids=[v["description"][:40] for v in VECTORS])
def test_the_reach_matches_the_contracts_test_vectors(vector: dict[str, Any]) -> None:
    """A3267 (GWTL #55667): the same spans as the core's PlanGeometry.ReachMm, to the millimetre."""
    reaches = [reach_mm(part) for part in vector["parts"]]
    for axis, name in enumerate("xyz"):
        low = min(centre[axis] - reach[axis] for centre, reach in reaches)
        high = max(centre[axis] + reach[axis] for centre, reach in reaches)
        assert high - low == vector["span_mm"][name], name


def _plank(x: float, step: int, turn: float) -> dict[str, Any]:
    return _part(
        shape="box",
        size_m={"x": 0.26, "y": 0.02, "z": 0.02},
        position_m={"x": x, "y": 0.01, "z": 0},
        rotation_y_deg=turn,
        step=step,
    )


def test_a_long_part_turned_across_fits_as_drawn() -> None:
    """A3267: edge planks long in x at the edges reach out (L12085, warm hut); turned across they
    fit - before, a turned part got half its diagonal both ways and the repair was refused too."""
    schema = plan_schema(BOXES)
    along = [_plank(-0.11, 1, 0), _plank(0.11, 2, 0)]  # x from -0.24 to 0.24 > 0.25 x 1.5
    with pytest.raises(InvalidOutputError, match="beyond"):
        parse_plan(json.dumps({"parts": along}), schema, BOXES, TOLERANCE)
    across = [_plank(-0.11, 1, 90), _plank(0.11, 2, 90)]  # x 0.24, z 0.26
    parse_plan(json.dumps({"parts": across}), schema, BOXES, TOLERANCE)


def test_a_refusal_names_the_part_that_reaches_out_on_each_side() -> None:
    """A3267 (b): facts, no solution - on each side the part reaching out farthest in that axis."""
    schema = plan_schema(BOXES)
    parts = [
        _part(
            shape="box",
            size_m={"x": 0.26, "y": 0.1, "z": 0.2},
            position_m={"x": -0.07, "y": 0.05, "z": 0},
        ),
        _part(
            shape="box",
            step=2,
            size_m={"x": 0.1, "y": 0.1, "z": 0.1},
            position_m={"x": 0.2, "y": 0.05, "z": 0},
        ),
    ]
    with pytest.raises(InvalidOutputError) as error:
        parse_plan(json.dumps({"parts": parts}), schema, BOXES, TOLERANCE)
    text = str(error.value)
    assert "together they span 0.45 m in x" in text
    assert (
        "part 1 (box) is 0.26 m long in x with its centre at x -0.07: it reaches from -0.2 to 0.06"
        in text
    )
    assert (
        "part 2 (box) is 0.1 m long in x with its centre at x 0.2: it reaches from 0.15 to 0.25"
        in text
    )
    assert "turn" not in text and "rotat" not in text


def test_a_refused_round_part_is_told_with_its_diameter() -> None:
    """GWTL #55676: a cylinder 0.26 m in x and 0.1 m in z is drawn round, 0.26 m across in z too;
    the refusal says so as a fact."""
    schema = plan_schema(BOXES)
    disc = {"x": 0.26, "y": 0.02, "z": 0.1}
    parts = [
        _part(shape="cylinder", size_m=disc, position_m={"x": 0, "y": 0.01, "z": -0.06}),
        _part(shape="box", step=2, size_m=disc, position_m={"x": 0, "y": 0.03, "z": 0.15}),
    ]
    with pytest.raises(InvalidOutputError) as error:
        parse_plan(json.dumps({"parts": parts}), schema, BOXES, TOLERANCE)
    text = str(error.value)
    assert "in z" in text
    assert "part 1 (cylinder) is 0.26 m long in z" in text
    assert "(a cylinder is round: its diameter is the larger of x and z, 0.26 m)" in text


def test_a_refusal_names_every_axis_that_is_too_large() -> None:
    """GWTL #55680: L12085's warm hut was too large in x and in z; naming only x would cost the
    second of three tries. Each axis with its parts."""
    schema = plan_schema(BOXES)
    parts = [
        _part(
            shape="box",
            size_m={"x": 0.26, "y": 0.1, "z": 0.1},
            position_m={"x": -0.07, "y": 0.05, "z": 0},
        ),
        _part(
            shape="box",
            step=2,
            size_m={"x": 0.1, "y": 0.1, "z": 0.26},
            position_m={"x": 0.2, "y": 0.05, "z": 0.22},
        ),
    ]
    with pytest.raises(InvalidOutputError) as error:
        parse_plan(json.dumps({"parts": parts}), schema, BOXES, TOLERANCE)
    text = str(error.value)
    assert "together they span 0.45 m in x" in text
    assert "together they span 0.40 m in z" in text
    assert (
        "part 2 (box) is 0.26 m long in z with its centre at z 0.22: it reaches from 0.09 to 0.35"
        in text
    )
    assert "in y" not in text


def test_a_turn_beyond_180_degrees_is_turned_back_before_the_check() -> None:
    """A3267 (c): 270 degrees is -90 (L12085: 4 refusals for that); the plan keeps the range."""
    schema = plan_schema(PAYLOAD)
    parts = [_part(rotation_y_deg=270), _part(step=2, rotation_y_deg=-200)]
    plan = parse_plan(json.dumps({"parts": parts}), schema, PAYLOAD, TOLERANCE)
    assert [p["rotation_y_deg"] for p in plan["parts"]] == [-90, 160]


def test_more_steps_than_parts_fails_at_once(settings: Settings) -> None:
    handler, _ = _handler(settings, [])
    job = JOB.model_copy(deep=True)
    job.payload.build_plan.max_parts = 1  # type: ignore[union-attr]
    with pytest.raises(JobFailedError) as error:
        asyncio.run(handler(job))
    assert (error.value.code, error.value.retryable) == ("bad_request", False)


def test_replay_without_a_recording_is_not_retryable(settings: Settings) -> None:
    with pytest.raises(JobFailedError) as error:
        asyncio.run(ReplayBuilder(CallLog(settings.log_dir / "none.jsonl"), TOLERANCE)(JOB))
    assert error.value.retryable is False


def test_v2_tells_the_model_why_its_plan_was_refused(settings: Settings) -> None:
    """D9 live run L863 (D761): 33 of 40 plans were invalid and a retry only changed the seed -
    the model made the same mistake again. v2 sends the refused plan and the reason back."""
    bad = json.dumps({"parts": [_part(), _part()]})
    sent: list[dict[str, Any]] = []
    handler, _ = _handler(settings, [bad, json.dumps(GOOD)], version=2, sent=sent)
    outcome = asyncio.run(handler(JOB))
    assert outcome.attempts == 2 and outcome.prompt_version == "builder/plan.v2"
    first, second = sent[0]["messages"], sent[1]["messages"]
    assert [m["role"] for m in first] == ["system", "user"]
    assert [m["role"] for m in second] == ["system", "user", "assistant", "user"]
    assert second[2]["content"] == bad
    assert "That plan was refused: steps without a part: [2]." in second[3]["content"]
    # v1 asks the same question again, as before.
    sent.clear()
    handler, _ = _handler(settings, [bad, json.dumps(GOOD)], version=1, sent=sent)
    asyncio.run(handler(JOB))
    assert [m["role"] for m in sent[1]["messages"]] == ["system", "user"]


def test_v2_gives_the_room_per_axis_and_names_every_step(settings: Settings) -> None:
    template = load_prompt(settings.prompts_dir, "builder/plan", 2)
    values = plan_values(JOB, template)
    assert PAYLOAD is not None
    size = PAYLOAD.invention.size_m
    assert values["ranges"] == (
        f"x from {-size.x / 2:g} to {size.x / 2:g}; y from 0 to {size.y:g}; "
        f"z from {-size.z / 2:g} to {size.z / 2:g}"
    )
    steps = len(PAYLOAD.invention.steps)
    assert values["step_numbers"] == ", ".join(str(n) for n in range(1, steps + 1))
    rendered = template.render(values)
    assert "Step numbers that each need at least one part:" in rendered.user
    text = f"=== SYSTEM ===\n{rendered.system}\n\n=== USER ===\n{rendered.user}\n"
    snapshot = Path(__file__).resolve().parent / "snapshots" / "builder-plan.v2.bowl.txt"
    if os.environ.get("GW_UPDATE_SNAPSHOTS") == "1":
        snapshot.write_text(text, encoding="utf-8", newline="\n")
    assert text == snapshot.read_text(encoding="utf-8")


def test_the_refusal_says_how_far_the_parts_reach() -> None:
    schema = plan_schema(PAYLOAD)
    parts = [
        _part(position_m={"x": -0.2, "y": 0.05, "z": 0}),
        _part(step=2, position_m={"x": 0.2, "y": 0.05, "z": 0}),
    ]
    with pytest.raises(
        InvalidOutputError, match=r"together they span \d+\.\d\d m in x, the room is"
    ):
        parse_plan(json.dumps({"parts": parts}), schema, PAYLOAD, TOLERANCE)


TEXTS = TextCatalog.load(REPO / "content/i18n")  # v3 and v5 name materials by their display names


def _told(occasion: dict[str, Any] | None, thought: dict[str, Any] | None) -> GenerationJob:
    data: dict[str, Any] = copy.deepcopy(JOB_DATA)
    plan = data["payload"]["build_plan"]
    if occasion is not None:
        plan["occasion"] = occasion
    if thought is not None:
        plan["thought"] = thought
    return GenerationJob.model_validate(data)


def _v5_text(job: GenerationJob, settings: Settings) -> str:
    template = load_prompt(settings.prompts_dir, "builder/plan", 5)
    rendered = template.render(plan_values(job, template, TEXTS))
    return f"=== SYSTEM ===\n{rendered.system}\n\n=== USER ===\n{rendered.user}\n"


@pytest.mark.parametrize(
    ("name", "occasion", "thought"),
    [
        (
            "de",
            {"trigger": "need", "want": "thirst"},
            {"locale": "de", "text": "Eine Schale aus Lehm, damit trage ich Wasser!"},
        ),
        (
            "en",
            {"trigger": "idea", "want": "rest", "idea": "a soft place to lie on"},
            {"locale": "en", "text": "If I bind dry grass together, it might be soft."},
        ),
    ],
)
def test_v5_tells_the_inventors_occasion_and_thought_as_their_own_sections(
    settings: Settings, name: str, occasion: dict[str, Any], thought: dict[str, Any]
) -> None:
    """A3206 builder v5 (GWTL #55957): one request word for word, with a German and an English
    thought - the thought in the player's language as the inventor said it."""
    text = _v5_text(_told(occasion, thought), settings)
    assert "## Why the inventor made it\n" in text
    assert f"## The inventor's own words about the idea\n{thought['text']}\n" in text
    snapshot = Path(__file__).resolve().parent / "snapshots" / f"builder-plan.v5.bowl.{name}.txt"
    if os.environ.get("GW_UPDATE_SNAPSHOTS") == "1":
        snapshot.write_text(text, encoding="utf-8", newline="\n")
    assert snapshot.exists(), f"missing snapshot {snapshot.name}; run with GW_UPDATE_SNAPSHOTS=1"
    assert text == snapshot.read_text(encoding="utf-8")


def test_v5_without_occasion_or_thought_leaves_their_sections_out(settings: Settings) -> None:
    """GWTL #55957: no empty section - without both the request reads as v3's; with one only its own
    section."""
    v3 = load_prompt(settings.prompts_dir, "builder/plan", 3)
    v5 = load_prompt(settings.prompts_dir, "builder/plan", 5)
    bare = v5.render(plan_values(JOB, v5, TEXTS)).user
    assert bare == v3.render(plan_values(JOB, v3, TEXTS)).user
    assert "## Why the inventor made it" not in bare
    assert "\n\n\n" not in bare

    need = {"trigger": "need", "want": "thirst"}
    only_occasion = v5.render(plan_values(_told(need, None), v5, TEXTS)).user
    assert "## Why the inventor made it\nIt needed something: thirst. Nothing it had helped.\n" in (
        only_occasion
    )
    assert "## The inventor's own words" not in only_occasion
    assert "\n\n\n" not in only_occasion

    said = {"locale": "de", "text": "Damit trage ich Wasser."}
    only_thought = v5.render(plan_values(_told(None, said), v5, TEXTS)).user
    assert "## Why the inventor made it" not in only_thought
    assert "## The inventor's own words about the idea\nDamit trage ich Wasser.\n" in only_thought


def test_v5_tells_a_found_thing_and_an_idea_without_its_text_as_a_need(settings: Settings) -> None:
    v5 = load_prompt(settings.prompts_dir, "builder/plan", 5)
    found = v5.render(
        plan_values(_told({"trigger": "found", "want": "explore"}, None), v5, TEXTS)
    ).user
    assert "wondered what to make of it: explore." in found
    bare_idea = v5.render(
        plan_values(_told({"trigger": "idea", "want": "rest"}, None), v5, TEXTS)
    ).user
    assert "It needed something: rest. Nothing it had helped." in bare_idea


def test_v3_does_not_change_when_the_core_sends_an_occasion(settings: Settings) -> None:
    v3 = load_prompt(settings.prompts_dir, "builder/plan", 3)
    told = _told({"trigger": "need", "want": "thirst"}, {"locale": "en", "text": "A bowl."})
    assert (
        v3.render(plan_values(told, v3, TEXTS)).user == v3.render(plan_values(JOB, v3, TEXTS)).user
    )


def test_the_service_plans_with_v5() -> None:
    """GWTL #55957: v5 is the version the service uses (ai-service/config.toml)."""
    import tomllib

    config = tomllib.loads((REPO / "ai-service/config.toml").read_text("utf-8"))
    assert config["builder_prompt"] == "builder/plan"
    assert config["builder_prompt_version"] == 5


LOOSE = json.loads((REPO / "contracts/testvectors/loose-parts.json").read_text("utf-8"))["vectors"]


def _content_with_the_remark(tmp_path: Path) -> Path:
    """The game's own data with the remark switched on."""
    for name in (
        "build/settings.json",
        "invention/base_functions.json",
        "objects/start-catalog.json",
    ):
        path = tmp_path / name
        path.parent.mkdir(parents=True, exist_ok=True)
        data = json.loads((REPO / "content" / name).read_text("utf-8"))
        if name == "build/settings.json":
            data["loose_part_feedback"] = True
        path.write_text(json.dumps(data), encoding="utf-8")
    return tmp_path


def _contact(tmp_path: Path) -> Contact:
    contact = loose_part_contact(_content_with_the_remark(tmp_path))
    assert contact is not None
    return contact


def test_without_the_switch_nothing_is_said(tmp_path: Path) -> None:
    content = _content_with_the_remark(tmp_path)
    settings_file = content / "build/settings.json"
    data = json.loads(settings_file.read_text("utf-8"))
    for value in (False, None):
        data["loose_part_feedback"] = value
        if value is None:
            del data["loose_part_feedback"]
        settings_file.write_text(json.dumps(data), encoding="utf-8")
        assert loose_part_contact(content) is None


@pytest.mark.parametrize("vector", LOOSE, ids=[v["description"][:40] for v in LOOSE])
def test_loose_parts_match_the_contracts_test_vectors(
    vector: dict[str, Any], tmp_path: Path
) -> None:
    """A3320: never a word about a plan the core finds all joined."""
    named = [int(r.split()[1]) for r in loose_parts(vector["parts"], _contact(tmp_path))]
    assert named == vector["service_names"]
    assert not named or vector["core_loose"] > 0


def test_the_remark_says_only_what_is_so(tmp_path: Path) -> None:
    hut = next(v for v in LOOSE if "roof floats" in v["description"])
    assert loose_parts(hut["parts"], _contact(tmp_path)) == [
        "part 3 (plank) hangs in the air: it reaches from y 1.9 to 2 m and nothing joins it to "
        "the ground; the highest part below it, part 1 (box_open), ends at y 1.8 m"
    ]


def _hanging() -> str:
    """The good bowl with its last part lifted off the rest, still a valid plan."""
    plan = copy.deepcopy(GOOD)
    plan["parts"][-1]["position_m"]["y"] = round(
        max(p["position_m"]["y"] + p["size_m"]["y"] / 2 for p in GOOD["parts"])
        + plan["parts"][-1]["size_m"]["y"] / 2
        + 0.03,
        4,
    )
    parse_plan(json.dumps(plan), plan_schema(PAYLOAD), PAYLOAD, TOLERANCE)
    return json.dumps(plan)


def test_a_hanging_part_goes_back_to_the_builder_once(settings: Settings, tmp_path: Path) -> None:
    sent: list[dict[str, Any]] = []
    answers = [_hanging(), json.dumps(GOOD)]
    handler, log = _handler(settings, answers, 2, sent, _contact(tmp_path))
    outcome = asyncio.run(handler(JOB))
    assert outcome.result == {"build_plan": GOOD}
    assert outcome.attempts == 2
    assert [r["outcome"] for r in log.read()] == ["improvable", "ok"]
    # Without a sentence of its own the prompt's sentence for a refused plan is used.
    assert sent[1]["messages"][-1]["content"].startswith("That plan was refused: part ")


def test_the_prompt_may_say_that_the_plan_is_valid(settings: Settings, tmp_path: Path) -> None:
    """GWTL #57983: a plan with a hanging part is not refused - only an invalid one is."""
    remark = "That plan can be built, but $problem. You may send it again."
    for first, said in ((_hanging(), "That plan can be built, but part "), ("{}", "refused")):
        sent: list[dict[str, Any]] = []
        handler, _ = _handler(settings, [first, json.dumps(GOOD)], 2, sent, _contact(tmp_path))
        template = handler._template  # pyright: ignore[reportPrivateUsage]
        retry = {**template.settings["retry"], "remark": remark}
        handler._template = dataclasses.replace(  # pyright: ignore[reportPrivateUsage]
            template, settings={**template.settings, "retry": retry}
        )
        assert asyncio.run(handler(JOB)).result == {"build_plan": GOOD}
        told = sent[1]["messages"][-1]["content"]
        assert said in told
        assert ("can be built" in told) == (first != "{}")


@pytest.mark.parametrize("second", ["hanging", "invalid", "gone"])
def test_no_plan_is_lost_for_a_hanging_part(
    second: str, settings: Settings, tmp_path: Path
) -> None:
    """Whatever the second attempt brings, the first plan stands, and a replay finds it."""
    answers = {"hanging": [_hanging(), _hanging()], "invalid": [_hanging(), "{}"], "gone": []}
    handler, log = _handler(settings, answers[second], 2, None, _contact(tmp_path))
    if second == "gone":
        calls = iter([_hanging()])

        def once(request: httpx.Request) -> httpx.Response:
            answer = next(calls, None)
            if answer is None:
                raise httpx.ConnectError("gone", request=request)
            return httpx.Response(200, json={"message": {"role": "assistant", "content": answer}})

        handler._client = OllamaClient(  # pyright: ignore[reportPrivateUsage]
            "http://ollama.test",
            "qwen3.5:9b",
            httpx.AsyncClient(transport=httpx.MockTransport(once)),
            keep_alive="5m",
        )
    outcome = asyncio.run(handler(JOB))
    assert outcome.result == {"build_plan": json.loads(_hanging())}
    rows = log.read()
    used = next(r for r in rows if r["outcome"] == "ok")
    assert used["raw_output"] == _hanging()
    # The row names the seed the plan came from; of two alike the later one is taken.
    assert (used["seed"] == rows[0]["seed"]) == (second != "hanging")
    template = load_prompt(settings.prompts_dir, "builder/plan", 2)
    assert asyncio.run(ReplayBuilder(log, TOLERANCE, template)(JOB)).result == outcome.result


def test_water_in_the_air_is_not_sent_back_when_the_materials_have_keys(
    settings: Settings, tmp_path: Path
) -> None:
    """The prompts since v3 answer with neutral keys (A3215); what flows is known by its id."""
    data = copy.deepcopy(JOB_DATA)
    invention = data["payload"]["build_plan"]["invention"]
    dry = invention["materials"][0]
    contact = _contact(tmp_path)
    water = sorted(contact.fluid)[0]
    invention["materials"] = [dry, water]
    job = GenerationJob.model_validate(data)
    template = load_prompt(settings.prompts_dir, "builder/plan", 5)
    keys = material_keys(job, template)
    assert keys is not None
    for hanging, outcomes in ((water, ["ok"]), (dry, ["improvable", "ok"])):
        plan = json.loads(_hanging())
        for part in plan["parts"]:
            part["material"] = keys.key(dry)
        plan["parts"][-1]["material"] = keys.key(hanging)
        good = copy.deepcopy(GOOD)
        for part in good["parts"]:
            part["material"] = keys.key(dry)
        handler, log = _handler(settings, [json.dumps(plan), json.dumps(good)], 2, None, contact)
        handler._template = template  # pyright: ignore[reportPrivateUsage]
        handler._texts = TEXTS  # pyright: ignore[reportPrivateUsage]
        before = len(log.read())
        asyncio.run(handler(job))
        assert [r["outcome"] for r in log.read()[before:]] == outcomes, hanging


def test_without_contact_a_hanging_part_is_not_sent_back(settings: Settings) -> None:
    handler, log = _handler(settings, [_hanging()], 2)
    assert asyncio.run(handler(JOB)).attempts == 1
    assert [r["outcome"] for r in log.read()] == ["ok"]


SHAPES = Vocabulary.load(REPO / "content/vocabulary").entries["shape"]
HOLLOW = {"hemisphere_open", "tube_open", "box_open"}


def test_v7_says_of_each_shape_whether_it_is_solid_or_hollow(settings: Settings) -> None:
    """A3303 (GWTL #57519): one line per shape of the request, in its order, with the vocabulary's
    words - and the vocabulary calls every shape either solid or hollow, as the core measures it."""
    v7 = load_prompt(settings.prompts_dir, "builder/plan", 7)
    text = v7.render(plan_values(JOB, v7, TEXTS, SHAPES)).user
    asked = [plain_id(s) for s in JOB_DATA["payload"]["build_plan"]["shapes"]]
    listed = text.split("## Shapes you can use\n")[1].split("\n\n")[0].splitlines()
    assert listed == [f"- {i}: {SHAPES[i]}" for i in asked]
    for shape, words in SHAPES.items():
        assert ("hollow" in words.lower()) == (shape in HOLLOW), shape
        assert ("solid" in words.lower()) == (shape not in HOLLOW), shape


def test_v7_without_a_description_is_an_error_not_a_bare_name(settings: Settings) -> None:
    v7 = load_prompt(settings.prompts_dir, "builder/plan", 7)
    for shapes in (None, {i: t for i, t in SHAPES.items() if i != "ring"}):
        with pytest.raises(ContextError, match=r"no description for the shapes .*ring"):
            plan_values(JOB, v7, TEXTS, shapes)


def test_v7_is_v5_plus_the_kit_and_the_room_and_names_no_solution(settings: Settings) -> None:
    """GWTL #57519: tools and request only - no word about vessels, water or a smallest size; all
    else, the feedback on a refused plan included, as in v5."""
    told = _told({"trigger": "need", "want": "thirst"}, {"locale": "en", "text": "It may work."})
    v5 = load_prompt(settings.prompts_dir, "builder/plan", 5)
    v7 = load_prompt(settings.prompts_dir, "builder/plan", 7)
    old, new = v5.system.splitlines(), v7.system.splitlines()
    added = " ".join(line for line in new if line not in old)
    assert "the size the inventor imagined" in added
    assert "fills it" in added
    for word in ("vessel", "cup", "bowl", "container", "water", "litre", "hold", "at least"):
        assert word not in f"{added} {' '.join(SHAPES.values())}".lower(), word
    before = v5.render(plan_values(told, v5, TEXTS, SHAPES)).user
    after = v7.render(plan_values(told, v7, TEXTS, SHAPES)).user
    parts = [t.split("## Shapes you can use\n") for t in (before, after)]
    assert parts[0][0] == parts[1][0]
    assert parts[0][1].split("\n\n", 1)[1] == parts[1][1].split("\n\n", 1)[1]
    assert v5.settings["retry"] == v7.settings["retry"]
    assert v5.settings["occasion"] == v7.settings["occasion"]


def test_v9_is_v7_with_the_room_of_v5(settings: Settings) -> None:
    """GWTL #57766: the candidate says what the kit is and nothing about the inventor's size."""
    v5, v7, v9 = (load_prompt(settings.prompts_dir, "builder/plan", v) for v in (5, 7, 9))
    added = [line for line in v9.system.splitlines() if line not in v5.system.splitlines()]
    assert [line for line in added if line not in v7.system.splitlines()] == []
    assert "fills it" in " ".join(added)
    assert "inventor imagined" not in v9.system
    assert set(v5.system.splitlines()) <= set(v9.system.splitlines())
    told = _told({"trigger": "need", "want": "thirst"}, {"locale": "en", "text": "It may work."})
    after = [v.render(plan_values(told, v, TEXTS, SHAPES)).user for v in (v7, v9)]
    assert after[0] == after[1]
    assert v7.settings == v9.settings


@pytest.mark.parametrize(("base", "version"), [(5, 10), (9, 11)])
def test_the_remark_is_all_that_v10_and_v11_add(
    base: int, version: int, settings: Settings
) -> None:
    """A3320 (GWTL #57983/#58050): until a part hangs in the air both ask word for word alike."""
    old, new = (load_prompt(settings.prompts_dir, "builder/plan", v) for v in (base, version))
    assert (old.system, old.user) == (new.system, new.user)
    retry = dict(new.settings["retry"])
    assert "$problem" in retry.pop("remark")
    assert {**new.settings, "retry": retry} == dict(old.settings)
