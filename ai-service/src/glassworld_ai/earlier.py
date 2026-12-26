"""A3269 (D4869, GWTL #55984/#57235): what an inhabitant made before for the same need and found out
about it itself, as a section of the inventor's and the planner's prompt. The words come from the
prompt's [settings.earlier]; the core sends only what the inhabitant tried or saw - no measure, no
cause, and the text adds no advice."""

from __future__ import annotations

from collections.abc import Mapping
from typing import Any, cast

from glassworld_ai.words import RUNTIME_TYPE, humanize, own_names, plain_id, table


def earlier_section(payload: Any, settings: Mapping[str, Any], locale: str) -> str:
    """The whole section - heading and one line per thing, newest first - or empty when the core
    sent nothing, so a prompt never shows an empty section. Empty for a prompt without the words."""
    raw: object = settings.get("earlier")
    things = cast(list[Any], getattr(payload, "earlier", None) or [])
    if not isinstance(raw, dict) or not things:
        return ""
    own = cast(dict[str, Any], raw)
    words = {k: v for k, v in own.items() if isinstance(v, str)}
    sources = table(own, "source_words")

    def named(kind: Any) -> str:
        type_id = plain_id(kind.type)
        name = own_names([(type_id, getattr(kind, "label", None))], locale).get(type_id)
        if name:
            return f'"{name}"'
        said = humanize(type_id)
        return words["unnamed"] if RUNTIME_TYPE.search(said) else said

    lines: list[str] = []
    for thing in things:
        noticed = ", ".join(
            words["is" if n.value else "is_not"]
            .replace("{property}", humanize(plain_id(n.property)))
            .replace("{source}", sources[plain_id(n.source)])
            for n in thing.noticed
        )
        made_of = ", ".join(named(kind) for kind in thing.made_of)
        made = words["made_of"].replace("{materials}", made_of) if made_of else ""
        lines.append(f"- {named(thing)}{made}: {noticed}")
    return "\n".join(["", words["heading"], *lines, ""])
