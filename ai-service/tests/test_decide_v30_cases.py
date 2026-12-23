"""A3223 (D4740): the decider test set a3223.v1 for decide v29 against v30 - remembered people with
the name the asker knows. Every request is contract-valid, the builder makes the file as checked
in, and v30 differs from v29 exactly where a name or a tie is known (the control stays equal)."""

from __future__ import annotations

import importlib.util
import json
from pathlib import Path

from glassworld_ai.config import load_settings
from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

ROOT = Path(__file__).resolve().parents[2]
CASES = ROOT / "ai-service/testsets/decider/a3223.v1.json"
SETTINGS = load_settings(ROOT / "ai-service/config.toml")
VOCAB = Vocabulary.load(ROOT / "content/vocabulary")
TEXTS = TextCatalog.load(ROOT / "content/i18n")


def _farther(version: int, request: DecisionRequest) -> str:
    template = load_prompt(ROOT / "prompts", "decider/decide", version)
    user = template.render(
        build_values(request, template, VOCAB, SETTINGS.prompt_char_budget, TEXTS)
    ).user
    return user[user.index("## Further away") :].split("\n\n")[0]


def test_the_builder_makes_the_checked_in_set() -> None:
    spec = importlib.util.spec_from_file_location(
        "build_a3223", ROOT / "tools/testsets/build_decider_a3223_cases.py"
    )
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    built = json.loads(json.dumps(module.CASES, ensure_ascii=False))
    assert built == json.loads(CASES.read_text("utf-8"))["cases"]


def test_v30_names_the_known_one_and_only_there_differs_from_v29() -> None:
    cases = json.loads(CASES.read_text("utf-8"))["cases"]
    assert len(cases) == 5
    for case in cases:
        request = DecisionRequest.model_validate(case["request"])
        v29, v30 = _farther(29, request), _farther(30, request)
        named = any(
            r.called is not None and r.called.name
            for r in request.perception.remembered_inhabitants or []
        )
        assert (v29 != v30) == named, case["id"]
        assert ('"Mara"' in v30) == named and '"Mara"' not in v29, case["id"]
