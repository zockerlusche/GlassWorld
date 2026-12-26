"""A3278 (GWTL #56488, L12349): the decider's prompt always fits the model window.

num_ctx (5120, A1824) holds the prompt AND the answer. With much in sight the prompt grew to 5101
tokens and the answer broke off after 19 tokens - the decision was lost after three equal tries.
Before sending, the prompt must fit ``num_ctx - output_tokens - reserve_tokens``; if it does not,
a copy of the request loses what helps least, in the data's order (config ``decider_window_trim``):
things in sight that no option aims at (farthest first), animals no option aims at (farthest
first), outlines without a sign (farthest first; one heard crying stays, A3295), people remembered
out of sight that no option aims at (longest ago first), felt places (longest ago first), and last
(GWTL point 3) a shorter description of each thing: fewer known properties - the true ones and the
most certain stay, at least one. Never an
option's target or partner, the needs, the family or the rules - they are not in these lists.
L12349 showed where the length is: decide v29 shows at most 12 things plus the targets, so far
things alone gain little; the 32 option lines and long thing descriptions carry it. Tokens are
estimated from characters: the ratio starts from the data and learns the largest ratio a real
answer reported (prompt_eval_count, only long prompts, capped), so the estimate errs long.
"""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass
from typing import Any

from glassworld_contracts import DecisionRequest
from glassworld_contracts.models.decision_request_schema import PerceivedObject

TRIM_STEPS = ("far_things", "far_animals", "outlines", "old_people", "old_places", "short_targets")


@dataclass(frozen=True)
class Window:
    """The data (config.toml): the model window and what the answer and a reserve need."""

    num_ctx: int
    output_tokens: int
    reserve_tokens: int
    tokens_per_char: float
    trim: tuple[str, ...] = TRIM_STEPS
    # GWTL #56501: learn only from long prompts, never above a cap (one outlier must not shorten
    # every later request)
    learn_from_tokens: int = 2000
    tokens_per_char_max: float | None = None

    @classmethod
    def from_settings(cls, settings: Any) -> Window:
        """The window as config.toml sets it (decider_window_*, num_ctx)."""
        return cls(
            num_ctx=settings.num_ctx,
            output_tokens=settings.decider_window_output_tokens,
            reserve_tokens=settings.decider_window_reserve_tokens,
            tokens_per_char=settings.decider_window_tokens_per_char,
            learn_from_tokens=settings.decider_window_learn_from_tokens,
            tokens_per_char_max=settings.decider_window_tokens_per_char_max,
            trim=tuple(settings.decider_window_trim),
        )

    @property
    def prompt_tokens(self) -> int:
        """The most a prompt may have."""
        return self.num_ctx - self.output_tokens - self.reserve_tokens


class TokenRatio:
    """Tokens per character: the data's start, then the largest a real answer reported - only
    from prompts of at least `learn_from` tokens and never above `most` (GWTL #56501)."""

    def __init__(self, start: float, learn_from: int = 0, most: float | None = None) -> None:
        self._value = start
        self._learn_from = learn_from
        self._most = most

    @property
    def value(self) -> float:
        return self._value

    def note(self, tokens: int | None, chars: int) -> None:
        if tokens and chars > 0 and tokens >= self._learn_from:
            seen = tokens / chars
            self._value = max(self._value, seen if self._most is None else min(seen, self._most))

    def estimate(self, chars: int) -> int:
        return int(chars * self._value) + 1


@dataclass(frozen=True)
class Fitted:
    request: DecisionRequest
    rendered: Any
    estimate: int
    dropped: dict[str, int]

    @property
    def fits_note(self) -> str:
        """For the call log of every request (GWTL #56501): the estimate (against Ollama's real
        prompt_tokens in the same row) and, if it was shortened, what and how much."""
        left = {k: v for k, v in self.dropped.items() if v}
        note = f"window_estimate:{self.estimate}"
        if left:
            note += "; window_dropped:" + ",".join(f"{k}={v}" for k, v in left.items())
        return note


def _id(value: object) -> str:
    root = getattr(value, "root", value)
    return str(getattr(root, "root", root))


def aimed_at(request: DecisionRequest) -> set[str]:
    """Every id an option aims at - target and partners: they always stay (A3276)."""
    ids: set[str] = set()
    for option in request.options:
        if option.target is not None:
            ids.add(_id(option.target))
        ids.update(_id(partner) for partner in option.partners)
    return ids


def _farthest_first(pairs: list[tuple[int, float]]) -> list[int]:
    return [i for i, _ in sorted(pairs, key=lambda p: -p[1])]


def _droppable(request: DecisionRequest, step: str, aimed: set[str]) -> list[tuple[str, int]]:
    """(perception list, index) of what this step may drop, the least helpful first."""
    seen = request.perception
    if step == "far_things":
        pairs = [(i, o.distance_m) for i, o in enumerate(seen.objects) if _id(o.id) not in aimed]
        return [("objects", i) for i in _farthest_first(pairs)]
    if step == "far_animals":
        pairs = [
            (i, a.distance_m)
            for i, a in enumerate(seen.animals or [])
            if a.id is None or _id(a.id) not in aimed
        ]
        return [("animals", i) for i in _farthest_first(pairs)]
    if step == "outlines":
        # A3295 (GWTL #57250): one with a sign (a child heard crying) always stays - it is far
        pairs = [(i, o.distance_m) for i, o in enumerate(seen.outlines or []) if o.sign is None]
        return [("outlines", i) for i in _farthest_first(pairs)]
    if step == "old_people":
        pairs = [
            (i, float(p.hours_ago))
            for i, p in enumerate(seen.remembered_inhabitants or [])
            if _id(p.id) not in aimed
        ]
        return [("remembered_inhabitants", i) for i in _farthest_first(pairs)]
    if step == "old_places":
        pairs = [(i, float(p.hours_ago)) for i, p in enumerate(seen.felt_places or [])]
        return [("felt_places", i) for i in _farthest_first(pairs)]
    if step == "short_targets":
        return []  # not a list: see _shorter
    raise ValueError(f"unknown window trim step: {step}")


def _without(request: DecisionRequest, drop: list[tuple[str, int]]) -> DecisionRequest:
    seen = request.perception
    update: dict[str, list[Any]] = {}
    for field in {f for f, _ in drop}:
        gone = {i for f, i in drop if f == field}
        items: list[Any] = list(getattr(seen, field) or [])
        update[field] = [x for i, x in enumerate(items) if i not in gone]
    return request.model_copy(update={"perception": seen.model_copy(update=update)})


def _shorter(request: DecisionRequest) -> tuple[DecisionRequest, int]:
    """Each thing keeps one known property less (the true and most certain first, at least one);
    returns the request and how many properties went."""
    seen = request.perception
    most = max((len(o.known_properties) for o in seen.objects), default=0)
    if most <= 1:
        return request, 0
    keep, gone = most - 1, 0
    objects: list[PerceivedObject] = []
    for obj in seen.objects:
        props = list(obj.known_properties)
        if len(props) > keep:
            ranked = sorted(
                range(len(props)), key=lambda i: (not props[i].value, -props[i].confidence, i)
            )
            kept = sorted(ranked[:keep])
            gone += len(props) - keep
            obj = obj.model_copy(update={"known_properties": [props[i] for i in kept]})
        objects.append(obj)
    perception = seen.model_copy(update={"objects": objects})
    return request.model_copy(update={"perception": perception}), gone


def fit(
    request: DecisionRequest,
    render: Callable[[DecisionRequest], Any],
    window: Window,
    ratio: TokenRatio,
    limit: int | None = None,
) -> Fitted:
    """The request as it fits the window (``limit`` prompt tokens, default the window's): each step
    of the data's order drops half of what it may drop until the prompt fits or that step has
    nothing left, then the next step. When everything droppable is gone it is sent as it is
    (the targets alone; the caller logs it)."""
    most = window.prompt_tokens if limit is None else limit
    rendered = render(request)
    estimate = ratio.estimate(_chars(rendered))
    dropped = dict.fromkeys(window.trim, 0)
    aimed = aimed_at(request)
    for step in window.trim:
        while estimate > most and step == "short_targets":
            request, gone = _shorter(request)
            if not gone:
                break
            dropped[step] += gone
            rendered = render(request)
            estimate = ratio.estimate(_chars(rendered))
        while estimate > most and step != "short_targets":
            candidates = _droppable(request, step, aimed)
            if not candidates:
                break
            # half of what is left (at least one): few renders, and never more than needed by much
            take = candidates[: max(1, len(candidates) // 2)]
            if len(candidates) > 1 and estimate - most < estimate // 20:
                take = candidates[: max(1, len(candidates) // 8)]  # close to the limit: small steps
            request = _without(request, take)
            dropped[step] += len(take)
            rendered = render(request)
            estimate = ratio.estimate(_chars(rendered))
        if estimate <= most:
            break
    return Fitted(request, rendered, estimate, dropped)


def _chars(rendered: Any) -> int:
    return len(rendered.system) + len(rendered.user)
