# jsonschema ships incomplete type information.
# pyright: reportUnknownMemberType=false, reportUnknownArgumentType=false
# pyright: reportUnknownVariableType=false, reportUnknownLambdaType=false
"""Building plan (D471 stage 4, B4b R14, ADR-0004): kit parts for an approved invention.

The output schema per request allows only the kit's shapes and colours (data, content/build/kit.json
via the payload), the invention's materials and its step numbers, and sizes within its bounding
box. After the model the service checks what a schema cannot: every step has a part and every part
lies inside the bounding box. The core checks again (B4b R14) and has the last word.
"""

from __future__ import annotations

import json
import math
from collections.abc import Mapping
from dataclasses import dataclass
from pathlib import Path
from typing import Any, cast

from jsonschema import Draft202012Validator

from glassworld_ai.calllog import CallLog
from glassworld_ai.earlier import earlier_section
from glassworld_ai.jobs import JobFailedError, JobOutcome
from glassworld_ai.llm.jobcall import (
    InvalidOutputError,
    ModelCallSettings,
    ask_model,
    recorded_answers,
)
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import PromptTemplate
from glassworld_ai.queue import ModelQueue
from glassworld_ai.texts import TextCatalog
from glassworld_ai.words import (
    ContextError,
    ThingKeys,
    humanize,
    named_values,
    names_things,
    plain_id,
)
from glassworld_contracts import GenerationJob

ROLE = "builder"
SIZE_SLACK = 1.05  # schema bound for a single part size (rounding of the model)


def bounds_tolerance(content_dir: Path) -> float:
    """The core's tolerance for the plan's overall extent (content/build/settings.json)."""
    data = json.loads((content_dir / "build/settings.json").read_text(encoding="utf-8"))
    return float(data["bounds_tolerance"])


@dataclass(frozen=True)
class Contact:
    """The core's measures for 'these two parts touch' (content/invention/base_functions.json)."""

    contact_mm: int
    cell_mm: int
    max_cells_per_edge: int
    open_wall_mm: int
    fluid: frozenset[str] = frozenset()  # kinds of things that flow: they bear nothing


def loose_part_contact(content_dir: Path) -> Contact | None:
    """A3320: how near parts must be to touch, or None while the data do not ask for the remark
    (content/build/settings.json, `loose_part_feedback`)."""
    data = json.loads((content_dir / "build/settings.json").read_text(encoding="utf-8"))
    if data.get("loose_part_feedback") is not True:
        return None
    path = content_dir / "invention/base_functions.json"
    m = json.loads(path.read_text(encoding="utf-8"))["derive"]
    catalog = json.loads((content_dir / "objects/start-catalog.json").read_text(encoding="utf-8"))
    return Contact(
        int(m["contact_mm"]),
        int(m["cell_mm"]),
        int(m["max_cells_per_edge"]),
        int(m["open_wall_mm"]),
        frozenset(
            str(t["id"])
            for t in catalog["types"]
            if cast(dict[str, Any], t.get("params") or {}).get("fluid") is True
        ),
    )


def _payload(job: GenerationJob) -> Any:
    payload = job.payload.build_plan
    if payload is None:
        raise ContextError("job has no build_plan payload")
    return payload


def _box(payload: Any) -> tuple[float, float, float]:
    size = payload.invention.size_m
    return float(size.x), float(size.y), float(size.z)


def material_keys(job: GenerationJob, template: PromptTemplate | None) -> ThingKeys | None:
    """A3215 (GWTL #54270): neutral keys for the invention's materials when the prompt names
    things - 'flint' as a key or in the enum tells what the stone does."""
    if template is None or not names_things(template.settings):
        return None
    return ThingKeys.of((plain_id(m) for m in _payload(job).invention.materials), int(job.seed))


def with_ids(plan: dict[str, Any], keys: ThingKeys | None) -> dict[str, Any]:
    """A3215: the parts named the keys; the core gets the ids back (the contract stays)."""
    if keys is None:
        return plan
    return {**plan, "parts": [{**p, "material": keys.to_id[p["material"]]} for p in plan["parts"]]}


def plan_schema(payload: Any, keys: ThingKeys | None = None) -> dict[str, Any]:
    sx, sy, sz = _box(payload)
    largest = max(sx, sy, sz)
    invention = payload.invention
    steps = len(invention.steps)

    def vec(minimum: float | None, maximum: float) -> dict[str, Any]:
        axis: dict[str, Any] = {"type": "number", "maximum": maximum}
        if minimum is not None:
            axis["minimum"] = minimum
        return {
            "type": "object",
            "additionalProperties": False,
            "required": ["x", "y", "z"],
            "properties": {"x": axis, "y": axis, "z": axis},
        }

    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["parts"],
        "properties": {
            "parts": {
                "type": "array",
                "minItems": max(2, steps),
                "maxItems": int(payload.max_parts),
                "items": {
                    "type": "object",
                    "additionalProperties": False,
                    "required": [
                        "shape",
                        "size_m",
                        "position_m",
                        "rotation_y_deg",
                        "material",
                        "color",
                        "step",
                    ],
                    "properties": {
                        "shape": {"type": "string", "enum": [plain_id(s) for s in payload.shapes]},
                        "size_m": vec(0.005, largest * SIZE_SLACK),
                        "position_m": vec(-largest, largest),
                        "rotation_y_deg": {"type": "number", "minimum": -180, "maximum": 180},
                        "material": {
                            "type": "string",
                            "enum": (
                                keys.keys()
                                if keys is not None
                                else [plain_id(m) for m in invention.materials]
                            ),
                        },
                        "color": {"type": "string", "enum": [plain_id(c) for c in payload.colors]},
                        "step": {"type": "integer", "minimum": 1, "maximum": steps},
                    },
                },
            }
        },
    }


def parse_plan(raw: str, schema: dict[str, Any], payload: Any, tolerance: float) -> dict[str, Any]:
    try:
        data: Any = json.loads(raw)
    except json.JSONDecodeError as error:
        raise InvalidOutputError(f"not JSON: {error.msg}") from error
    _turn_back(data)
    errors = sorted(Draft202012Validator(schema).iter_errors(data), key=lambda e: list(e.path))
    if errors:
        first = errors[0]
        where = "/".join(str(p) for p in first.path) or "(root)"
        raise InvalidOutputError(f"{where}: {first.message}")
    plan = cast(dict[str, Any], data)
    steps = len(payload.invention.steps)
    used = {int(p["step"]) for p in plan["parts"]}
    missing = sorted(set(range(1, steps + 1)) - used)
    if missing:
        raise InvalidOutputError(f"steps without a part: {missing}")
    _check_extent(plan["parts"], _box(payload), tolerance)
    return plan


# sin(0..90 degrees) in millionths - the core's table (PlanGeometry.SinTable),
# so both sides reach exactly alike.
_SIN = (
    0,
    17452,
    34899,
    52336,
    69756,
    87156,
    104528,
    121869,
    139173,
    156434,
    173648,
    190809,
    207912,
    224951,
    241922,
    258819,
    275637,
    292372,
    309017,
    325568,
    342020,
    358368,
    374607,
    390731,
    406737,
    422618,
    438371,
    453990,
    469472,
    484810,
    500000,
    515038,
    529919,
    544639,
    559193,
    573576,
    587785,
    601815,
    615661,
    629320,
    642788,
    656059,
    669131,
    681998,
    694658,
    707107,
    719340,
    731354,
    743145,
    754710,
    766044,
    777146,
    788011,
    798636,
    809017,
    819152,
    829038,
    838671,
    848048,
    857167,
    866025,
    874620,
    882948,
    891007,
    898794,
    906308,
    913545,
    920505,
    927184,
    933580,
    939693,
    945519,
    951057,
    956305,
    961262,
    965926,
    970296,
    974370,
    978148,
    981627,
    984808,
    987688,
    990268,
    992546,
    994522,
    996195,
    997564,
    998630,
    999391,
    999848,
    1000000,
)
_MICRO = 1_000_000
_ROUND_SHAPES = ("cylinder", "cone", "ring")


def _away(value: float) -> int:
    """Math.Round(value, MidpointRounding.AwayFromZero) of the core."""
    return math.floor(abs(value) + 0.5) * (1 if value >= 0 else -1)


def _sin(degrees: int) -> int:
    if degrees <= 90:
        return _SIN[degrees]
    if degrees <= 180:
        return _SIN[180 - degrees]
    if degrees <= 270:
        return -_SIN[degrees - 180]
    return -_SIN[360 - degrees]


def reach_mm(part: dict[str, Any]) -> tuple[tuple[int, int, int], tuple[int, int, int]]:
    """A3267: a part's centre and how far it reaches from it in x, y and z, in whole millimetres -
    the core's PlanGeometry.Part.Of: half sizes rounded down, the turn about y in whole degrees from
    the table, a turned box reaching |cos|*x/2 + |sin|*z/2, round shapes the larger of x and z as
    radius."""
    pos, size = part["position_m"], part["size_m"]
    hx, hy, hz = (max(1, _away(float(size[a]) * 1000) // 2) for a in "xyz")
    degrees = _away(float(part["rotation_y_deg"])) % 360
    sin, cos = abs(_sin(degrees)), abs(_sin((degrees + 90) % 360))
    if part.get("shape") in _ROUND_SHAPES:
        reach_x = reach_z = max(hx, hz)
    else:
        reach_x = (cos * hx + sin * hz + _MICRO - 1) // _MICRO
        reach_z = (sin * hx + cos * hz + _MICRO - 1) // _MICRO
    centre = (
        _away(float(pos["x"]) * 1000),
        _away(float(pos["y"]) * 1000),
        _away(float(pos["z"]) * 1000),
    )
    return centre, (reach_x, hy, reach_z)


def _turn_back(data: Any) -> None:
    """A3267 (c): a turn beyond +-180 degrees is the same turn within it (270 = -90); turned back
    before the check, so the plan the core gets keeps the contract's range."""
    if not isinstance(data, dict):
        return
    for part in data.get("parts") or []:
        turn = part.get("rotation_y_deg") if isinstance(part, dict) else None
        if (
            isinstance(turn, (int, float))
            and not isinstance(turn, bool)
            and not -180 <= turn <= 180
        ):
            part["rotation_y_deg"] = ((turn + 180) % 360) - 180


def _metres(mm: int) -> str:
    return f"{mm / 1000:g}"


def _check_extent(
    parts: list[dict[str, Any]], box: tuple[float, float, float], tolerance: float
) -> None:
    """The same rule as the core's BuildPlanCheck (review GW1 #70, A3267): the box around all parts,
    each reaching exactly as far as reach_mm says, within size x tolerance. A refusal names, on each
    side, the part that reaches out farthest in that axis - facts only, never what to change - and
    every axis that is too large, not only the first (GWTL #55680)."""
    if not parts:
        return
    reaches = [reach_mm(part) for part in parts]
    axes: list[str] = []
    for axis, name in enumerate("xyz"):
        low = min(range(len(parts)), key=lambda i: reaches[i][0][axis] - reaches[i][1][axis])
        high = max(range(len(parts)), key=lambda i: reaches[i][0][axis] + reaches[i][1][axis])
        lo = reaches[low][0][axis] - reaches[low][1][axis]
        hi = reaches[high][0][axis] + reaches[high][1][axis]
        if hi - lo > box[axis] * tolerance * 1000:
            told = []
            for index in dict.fromkeys((low, high)):
                (centre, reach), shape = reaches[index], parts[index].get("shape", "?")
                mid, half = centre[axis], reach[axis]
                fact = (
                    f"part {index + 1} ({shape}) is {_metres(2 * half)} m long in {name} "
                    f"with its centre at {name} {_metres(mid)}: "
                    f"it reaches from {_metres(mid - half)} to {_metres(mid + half)}"
                )
                if shape in _ROUND_SHAPES and name != "y":
                    # GWTL #55676: why a round part is as long in x as in z - a fact, as drawn.
                    fact += (
                        f" (a {shape} is round: its diameter is the larger of x and z, "
                        f"{_metres(2 * half)} m)"
                    )
                told.append(fact)
            axes.append(
                f"the parts reach {name} beyond the invention's size: together they span "
                f"{(hi - lo) / 1000:.2f} m in {name}, the room is {box[axis]:g} m; "
                + "; ".join(told)
            )
    if axes:
        raise InvalidOutputError(". ".join(axes))


type _Box = tuple[tuple[int, int, int], tuple[int, int, int]]  # lowest and highest corner in mm
_OPEN_SHAPES = ("box_open", "tube_open", "hemisphere_open")


def _solids(part: dict[str, Any], contact: Contact, cell: int) -> list[_Box]:
    """The part as boxes: its own box, or floor and four walls for a shell, because what floats in
    a hollow touches nothing. A round hollow counts only as the box that fits into it, and a shell
    open to the side or turned askew as solid: in doubt the parts touch."""
    (x, y, z), (rx, ry, rz) = reach_mm(part)
    whole: _Box = ((x - rx, y - ry, z - rz), (x + rx, y + ry, z + rz))
    side = part.get("open_to") or "up"
    square = _away(float(part["rotation_y_deg"])) % 90 == 0
    shape = part.get("shape")
    if shape not in _OPEN_SHAPES or side == "side" or not square:
        return [whole]
    own = part.get("wall_m")
    wall = max(_away(float(own) * 1000) if own else contact.open_wall_mm, 2 * cell)
    ix, iz, floor = rx - wall, rz - wall, wall
    if shape == "tube_open":
        ix, iz = ix * 7 // 10, iz * 7 // 10
    elif shape == "hemisphere_open":
        ix, iz, floor = ix * 6 // 10, iz * 6 // 10, max(wall, ry)  # its hollow at half its depth
    if ix <= 0 or iz <= 0 or floor >= 2 * ry:
        return [whole]
    lo, hi = whole
    slab: _Box = (
        ((lo[0], hi[1] - floor, lo[2]), hi)
        if side == "down"
        else (lo, (hi[0], lo[1] + floor, hi[2]))
    )
    return [
        slab,
        (lo, (x - ix, hi[1], hi[2])),
        ((x + ix, lo[1], lo[2]), hi),
        (lo, (hi[0], hi[1], z - iz)),
        ((lo[0], lo[1], z + iz), hi),
    ]


def _touch(a: list[_Box], b: list[_Box], near: int, cell: int) -> bool:
    """Whether two parts face each other across at most `near` along one axis, as the core looks."""
    for alo, ahi in a:
        for blo, bhi in b:
            gaps = sorted(max(blo[n] - ahi[n], alo[n] - bhi[n]) for n in range(3))
            if gaps[1] <= cell and gaps[2] <= near:
                return True
    return False


def loose_parts(parts: list[dict[str, Any]], contact: Contact) -> list[str]:
    """A3320 (GWTL #57795/#57796): one remark per part that nothing joins to the ground - the core
    leaves such parts out when it measures what a thing is (PlanGeometry.Bearing). What flows
    bears nothing there and is never named here.

    Counted with boxes instead of the core's raster and milder in doubt: a round or a turned part
    may pass here and still be left out there. The ground is the lowest part, as in the core.
    Says only what is so, never what to change."""
    if not parts:
        return []
    boxes: list[_Box] = []
    for part in parts:
        (x, y, z), (rx, ry, rz) = reach_mm(part)
        boxes.append(((x - rx, y - ry, z - rz), (x + rx, y + ry, z + rz)))
    longest = max(max(hi[a] for _, hi in boxes) - min(lo[a] for lo, _ in boxes) for a in range(3))
    cell = max(contact.cell_mm, -(-longest // contact.max_cells_per_edge))
    # The core lets so many empty cells pass; a gap may lose the rest of a cell in the raster.
    near = -(-contact.contact_mm // cell) * cell + cell - 1
    solids = [_solids(part, contact, cell) for part in parts]
    ground = max(0, min(lo[1] for lo, _ in boxes))
    bears = [i for i, part in enumerate(parts) if part.get("material") not in contact.fluid]
    joined = {i for i in bears if boxes[i][0][1] <= ground + near}
    todo = list(joined)
    while todo:
        at = todo.pop()
        for i in bears:
            if i not in joined and _touch(solids[at], solids[i], near, cell):
                joined.add(i)
                todo.append(i)
    return [_hangs(i, parts, boxes) for i in bears if i not in joined]


def _hangs(index: int, parts: list[dict[str, Any]], boxes: list[_Box]) -> str:
    lo, hi = boxes[index]
    fact = (
        f"part {index + 1} ({parts[index].get('shape', '?')}) hangs in the air: it reaches from "
        f"y {_metres(lo[1])} to {_metres(hi[1])} m and nothing joins it to the ground"
    )
    below = [i for i, (_, top) in enumerate(boxes) if i != index and top[1] <= lo[1]]
    if below:
        i = max(below, key=lambda b: boxes[b][1][1])
        fact += (
            f"; the highest part below it, part {i + 1} ({parts[i].get('shape', '?')}), "
            f"ends at y {_metres(boxes[i][1][1])} m"
        )
    return fact


def plan_values(
    job: GenerationJob,
    template: PromptTemplate,
    texts: TextCatalog | None = None,
    shapes: Mapping[str, str] | None = None,
) -> dict[str, str]:
    """A3215: with thing_words = "names" the materials by neutral keys with their display names.
    A3206 v5: the inventor's occasion and own thought as sections of a prompt that asks for them.
    A3303 v7: with shape_words = "described" each shape with its description (``shapes``: the
    vocabulary's, id -> text)."""
    return named_values(
        template.settings,
        texts,
        lambda: {
            **_plan_values(job, material_keys(job, template)),
            **occasion_values(_payload(job), template.settings),
            **shape_values(_payload(job), template.settings, shapes),
        },
    )


def shape_values(
    payload: Any, settings: Mapping[str, Any], shapes: Mapping[str, str] | None
) -> dict[str, str]:
    """A3303 (GWTL #57519): $shapes as one line per shape with what the vocabulary says about it;
    a shape without a description is an error, never a bare name. Without shape_words the prompt
    keeps its plain list."""
    if settings.get("shape_words") != "described":
        return {}
    ids = [plain_id(s) for s in payload.shapes]
    missing = [i for i in ids if not (shapes or {}).get(i)]
    if missing:
        raise ContextError(f"no description for the shapes {', '.join(missing)}")
    return {"shapes": "\n".join(f"- {i}: {cast(Mapping[str, str], shapes)[i]}" for i in ids)}


def occasion_values(payload: Any, settings: Mapping[str, Any]) -> dict[str, str]:
    """A3206 builder v5 (GWTL #55957): $occasion and $thought, each a whole section - its heading
    and text from the prompt's [settings.occasion] - or empty when the core sent none, so a prompt
    never shows an empty section. A prompt without [settings.occasion] gets neither."""
    raw: object = settings.get("occasion")
    if not isinstance(raw, dict):
        return {}
    words = {str(k): str(v) for k, v in cast(dict[object, object], raw).items()}

    def section(heading: str, text: str) -> str:
        return f"\n{words[heading]}\n{text}\n"

    occasion = getattr(payload, "occasion", None)
    thought = getattr(payload, "thought", None)
    # A3269 (v6): what the inventor made before for the same need and noticed about it itself.
    values = {"occasion": "", "thought": "", "earlier": earlier_section(payload, settings, "en")}
    if occasion is not None:
        trigger = str(getattr(occasion.trigger, "value", occasion.trigger))
        want = humanize(plain_id(occasion.want))
        if trigger == "idea" and occasion.idea:
            told = words["idea"].replace("{idea}", " ".join(str(occasion.idea).split()))
        elif trigger == "idea" and "idea_untold" in words:
            told = words["idea_untold"]  # A3269 (v6): an idea no longer remembered is no lack
        else:
            told = words["found" if trigger == "found" else "need"].replace("{want}", want)
        values["occasion"] = section("occasion_heading", told)
    if thought is not None and str(thought.text).strip():
        values["thought"] = section("thought_heading", " ".join(str(thought.text).split()))
    return values


def _plan_values(job: GenerationJob, keys: ThingKeys | None) -> dict[str, str]:
    payload = _payload(job)
    invention = payload.invention
    sx, sy, sz = _box(payload)

    def material(m: Any) -> str:
        if keys is None:
            return plain_id(m)
        return f"{keys.key(plain_id(m))} ({humanize(plain_id(m))})"

    listed = list(invention.materials)
    if keys is not None:
        listed.sort(key=lambda m: int(keys.key(plain_id(m))[1:]))
    return {
        "invention": (
            f"{invention.name.en} - for {humanize(plain_id(invention.purpose))}; "
            f"materials: {', '.join(material(m) for m in listed)}"
        ),
        "size": f"width x {sx:g}, height y {sy:g}, depth z {sz:g}",
        # v2: the room as numbers per axis (a sufficient reading of the checker's rule).
        "ranges": (
            f"x from {-sx / 2:g} to {sx / 2:g}; y from 0 to {sy:g}; "
            f"z from {-sz / 2:g} to {sz / 2:g}"
        ),
        "step_numbers": ", ".join(str(n) for n in range(1, len(invention.steps) + 1)),
        "steps": "\n".join(
            f"{n}. {humanize(plain_id(s.process))} "
            f"({', '.join(keys.key(plain_id(m)) if keys else plain_id(m) for m in s.materials)})"
            for n, s in enumerate(invention.steps, start=1)
        ),
        "shapes": ", ".join(plain_id(s) for s in payload.shapes),
        "colors": ", ".join(plain_id(c) for c in payload.colors),
        "max_parts": str(int(payload.max_parts)),
    }


class OllamaBuilder:
    def __init__(
        self,
        *,
        client: OllamaClient,
        queue: ModelQueue,
        template: PromptTemplate,
        settings: ModelCallSettings,
        log: CallLog,
        tolerance: float,
        texts: TextCatalog | None = None,
        contact: Contact | None = None,
        shapes: Mapping[str, str] | None = None,
    ) -> None:
        self._contact = contact  # A3320: None = nothing is said about loose parts
        self._texts = texts  # A3215: display names of kinds of things
        self._shapes = shapes  # A3303: the vocabulary's description of each shape
        self._client, self._queue, self._template, self._settings, self._log = (
            client,
            queue,
            template,
            settings,
            log,
        )
        self._tolerance = tolerance

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        payload = _payload(job)
        if len(payload.invention.steps) > int(payload.max_parts):
            # No plan can satisfy this (every step needs a part): fail at once (review GW1 #70).
            raise JobFailedError(
                "bad_request",
                f"{len(payload.invention.steps)} steps but at most {payload.max_parts} parts",
                retryable=False,
            )
        keys = material_keys(job, self._template)
        schema = plan_schema(payload, keys)
        rendered = self._template.render(
            plan_values(job, self._template, self._texts, self._shapes)
        )
        contact = self._contact
        retry = cast(dict[str, Any], self._template.settings.get("retry", {}))
        answer = await ask_model(
            role=ROLE,
            job=job,
            rendered=rendered,
            schema=schema,
            parse=lambda raw: parse_plan(raw, schema, payload, self._tolerance),
            feedback=retry.get("feedback"),
            remark=retry.get("remark"),  # A3320: a plan with a remark is valid, not refused
            client=self._client,
            queue=self._queue,
            settings=self._settings,
            log=self._log,
            # The materials by their ids, not the prompt's neutral keys: what flows bears nothing.
            remarks=None
            if contact is None
            else lambda plan: loose_parts(with_ids(plan, keys)["parts"], contact),
        )
        return JobOutcome(
            {"build_plan": with_ids(answer.value, keys)},
            "ollama",
            self._client.model[:128],
            rendered.version,
            answer.latency_ms,
            answer.attempts,
        )


class ReplayBuilder:
    def __init__(
        self, log: CallLog, tolerance: float, template: PromptTemplate | None = None
    ) -> None:
        self._template = template  # A3215: a plan v3 answer names keys
        self._log = log
        self._tolerance = tolerance
        self._answers: dict[str, dict[str, object]] | None = None

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        job_id = plain_id(job.request_id)
        if self._answers is None:
            self._answers = recorded_answers(self._log, ROLE)
        row = self._answers.get(job_id)
        if row is None:
            # A replay never gets the answer later: not retryable (review GW1 #70).
            raise JobFailedError(
                "model_unavailable", f"no recorded answer for job {job_id}", retryable=False
            )
        payload = _payload(job)
        keys = material_keys(job, self._template)
        try:
            plan = with_ids(
                parse_plan(
                    str(row["raw_output"]), plan_schema(payload, keys), payload, self._tolerance
                ),
                keys,
            )
        except InvalidOutputError as error:
            raise JobFailedError(
                "model_unavailable", f"recorded answer does not fit job {job_id}", retryable=False
            ) from error
        return JobOutcome(
            {"build_plan": plan},
            "replay",
            str(row.get("model", "replay"))[:128],
            str(row.get("prompt_version", "")) or None,
            0,
            1,
        )


class MockBuilder:
    """Deterministic stand-in: one stacked box per building step inside the bounding box."""

    async def __call__(self, job: GenerationJob) -> JobOutcome:
        payload = _payload(job)
        sx, sy, sz = _box(payload)
        steps = len(payload.invention.steps)
        height = sy / max(2, steps)
        parts = [
            {
                "shape": plain_id(payload.shapes[0]),
                "size_m": {"x": round(sx * 0.9, 4), "y": round(height, 4), "z": round(sz * 0.9, 4)},
                "position_m": {"x": 0, "y": round(height * (n - 0.5), 4), "z": 0},
                "rotation_y_deg": 0,
                "material": plain_id(payload.invention.materials[0]),
                "color": plain_id(payload.colors[0]),
                "step": min(n, steps),
            }
            for n in range(1, max(2, steps) + 1)
        ]
        return JobOutcome({"build_plan": {"parts": parts}}, "mock", "mock", None, 0, 1)
