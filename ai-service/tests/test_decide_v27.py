"""Decide v27 (A3204, D4694 no. 3 and 12): the inhabitant is no longer always an adult who woke up
here - "Your life" says the life stage, age, whether it was born here and its family; the answer
has a name field only when the option name_person is offered (the core dropped every naming)."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

from glassworld_ai.decider.backends import _plain  # pyright: ignore[reportPrivateUsage]
from glassworld_ai.decider.context import (
    b9_parts,
    build_values,
    life_part,
    name_field,
    offers_naming,
)
from glassworld_ai.decider.output import output_schema, parse_choice
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

ROOT = Path(__file__).resolve().parents[2]
PROMPTS = ROOT / "prompts"
TEXTS = TextCatalog.load(ROOT / "content" / "i18n")
VOCAB = Vocabulary.load(ROOT / "content" / "vocabulary")
V26 = load_prompt(PROMPTS, "decider/decide", 26)
V27 = load_prompt(PROMPTS, "decider/decide", 27)
FAMILY: dict[str, Any] = json.loads(
    (ROOT / "contracts" / "examples" / "valid" / "decision-request.b9-family.json").read_text(
        encoding="utf-8"
    )
)
NAMING: dict[str, Any] = {
    "option_id": "o5",
    "action": "name_person",
    "target": "inh-0007",
    "partners": [],
}


def _request(
    naming: bool = False, family: list[dict[str, Any]] | None = None, **me: Any
) -> DecisionRequest:
    raw = copy.deepcopy(FAMILY)
    if naming:
        raw["options"].append(NAMING)
    if family is not None:
        raw["inhabitant"]["family"] = family
    raw["inhabitant"].update(me)
    return DecisionRequest.model_validate(raw)


def _render(request: DecisionRequest) -> tuple[str, str]:
    rendered = V27.render(build_values(request, V27, VOCAB, 6000, TEXTS))
    return rendered.system, rendered.user


def _life(user: str) -> list[str]:
    block = user.split("## Your life\n", 1)[1].split("\n\n", 1)[0]
    return block.splitlines()


def _schema(request: DecisionRequest) -> dict[str, Any]:
    return output_schema(
        [_plain(o.option_id) for o in request.options],
        VOCAB.ids("expression"),
        b9=b9_parts(V27),
        name=name_field(V27) and offers_naming(request),
    )


def test_v27_has_life_and_the_name_field_but_none_of_the_other_b9_parts() -> None:
    assert life_part(V27) and name_field(V27) and not b9_parts(V27)
    assert not life_part(V26) and not name_field(V26)


def test_nobody_is_always_an_adult_who_woke_up_here() -> None:
    system, _ = _render(_request())
    assert "adult\nhuman who woke up" not in system and "is an adult" not in system
    assert '"Your life"' in system


def test_a_child_born_here_knows_its_age_its_origin_and_its_parents() -> None:
    family = [
        {"other": "inh-0001", "relation": "parent", "deceased": False},
        {"other": "inh-0002", "relation": "parent", "deceased": False},
    ]
    _, user = _render(_request(family=family, life_stage="child", age_years=6))
    life = _life(user)
    assert life[0] == "- You are a child, 6 years old."
    assert life[1] == "- You were born on this island."
    assert '- your partner: "Mara"' not in life and any(
        line.startswith("- your parent:") for line in life
    )


def test_a_first_inhabitant_woke_up_here_and_has_no_parent() -> None:
    family = [{"other": "inh-0002", "relation": "partner", "deceased": False}]
    _, user = _render(_request(family=family, life_stage="adult", age_years=30))
    life = _life(user)
    assert "- You woke up on this island knowing nothing about it." in life
    assert "- You were born on this island." not in life


def test_life_shows_no_reputation_grief_or_second_name_line() -> None:
    _, user = _render(_request())
    life = "\n".join(_life(user))
    assert "Others think" not in life and "You miss" not in life
    assert "Your name is" not in life  # the name stays under "Your name"
    assert "## Your people and customs" not in user


def test_the_name_rule_and_field_come_only_with_name_person() -> None:
    plain, naming = _request(), _request(naming=True)
    assert "name_text" not in _render(plain)[0]
    assert "name_text" in _render(naming)[0]
    assert "name_text" not in _schema(plain)["properties"]
    assert "name_text" in _schema(naming)["required"]
    assert "gossip" not in _schema(naming)["properties"]


def test_a_name_in_the_answer_reaches_the_choice() -> None:
    request = _request(naming=True)
    raw = json.dumps(
        {
            "rationale": "A name for the baby.",
            "option_id": "o5",
            "expression": None,
            "thought": None,
            "name_text": "Lumi",
        }
    )
    assert parse_choice(raw, _schema(request)).name_text == "Lumi"


def test_v26_renders_as_before() -> None:
    rendered = V26.render(build_values(_request(naming=True), V26, VOCAB, 6000, TEXTS))
    assert "## Your life" not in rendered.user and "name_text" not in rendered.system
    assert "adult\nhuman who woke up on this island" in rendered.system


def test_a_child_offered_for_naming_has_no_name_yet_said_only_then() -> None:
    naming = _life(_render(_request(naming=True))[1])
    plain = _life(_render(_request())[1])
    assert "- your child: [inh-0007] - has no name yet" in naming
    assert "- your child: [inh-0007]" in plain and not any("no name" in line for line in plain)


def _people(user: str) -> list[str]:
    return user.split("## People you see\n", 1)[1].split("\n\n", 1)[0].splitlines()


def test_family_in_sight_shows_with_its_tie_and_is_never_a_stranger() -> None:
    people = _people(_render(_request(naming=True))[1])
    assert any(line.startswith("- your child [inh-0007]") for line in people)
    assert any(line.startswith('- your partner "Mara" [inh-0002]') for line in people)
    assert not any(
        "stranger" in line or "(a child)" in line for line in people if "inh-0007" in line
    )


def test_v26_still_shows_the_child_as_before() -> None:
    rendered = V26.render(build_values(_request(naming=True), V26, VOCAB, 6000, TEXTS))
    assert not any(line.startswith("- your child") for line in _people(rendered.user))


def test_a_big_family_is_cut_to_eight_but_keeps_partner_parents_and_the_child_to_name() -> None:
    family = [
        {"other": "inh-0002", "relation": "partner", "deceased": False},
        {"other": "inh-0003", "relation": "parent", "deceased": True},
        {"other": "inh-0004", "relation": "parent", "deceased": False},
        *[{"other": f"inh-00{n}", "relation": "child", "deceased": False} for n in range(10, 16)],
        {"other": "inh-0007", "relation": "child", "deceased": False},
        {"other": "inh-0020", "relation": "sibling", "deceased": False},
    ]
    life = _life(_render(_request(naming=True, family=family))[1])
    ties = [line for line in life if line.startswith("- your ")]
    assert len(ties) == 8
    assert any("inh-0007" in line and "no name yet" in line for line in ties)
    assert sum("your parent" in line for line in ties) == 2 and any(
        "your partner" in line for line in ties
    )
    assert "- and 3 more of your family" in life
