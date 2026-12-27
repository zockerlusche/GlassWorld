"""Contract tests for the generated pydantic models (Python side of the contracts)."""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path
from typing import Any

import pytest
from pydantic import BaseModel, ValidationError

from glassworld_contracts import (
    CONTRACT_VERSION,
    BenchmarkStatus,
    ConversationRequest,
    ConversationResponse,
    DecisionRequest,
    DecisionResponse,
    DiagnosticsReport,
    GenerationJob,
    HealthStatus,
    HelpSuggestionsRequest,
    HelpSuggestionsResponse,
    ImageChoice,
    JobAccepted,
    JobList,
    JobStatus,
    ModelSetupStatus,
    NightItems,
    OllamaSetupStatus,
    PhaseChange,
    PhaseStatus,
    PlayerMessage,
    SelfCheck,
    ServiceError,
    TextCheckRequest,
    TextCheckResponse,
    Vocabulary,
)

CONTRACTS = Path(__file__).resolve().parents[1]
EXAMPLES = CONTRACTS / "examples"
VOCABULARY = CONTRACTS.parent / "content" / "vocabulary"

MODELS: dict[str, type[BaseModel]] = {
    "decision-request": DecisionRequest,
    "decision-response": DecisionResponse,
    "service-error": ServiceError,
    "health-status": HealthStatus,
    "player-message": PlayerMessage,
    "conversation-request": ConversationRequest,
    "conversation-response": ConversationResponse,
    "help-suggestions-request": HelpSuggestionsRequest,
    "help-suggestions-response": HelpSuggestionsResponse,
    "generation-job": GenerationJob,
    "job-accepted": JobAccepted,
    "job-status": JobStatus,
    "job-list": JobList,
    "phase-change": PhaseChange,
    "phase-status": PhaseStatus,
    "night-items": NightItems,
    "benchmark-status": BenchmarkStatus,
    "ollama-setup-status": OllamaSetupStatus,
    "image-choice": ImageChoice,
    "model-setup-status": ModelSetupStatus,
    "self-check": SelfCheck,
    "diagnostics-report": DiagnosticsReport,
    "text-check-request": TextCheckRequest,
    "text-check-response": TextCheckResponse,
}

# Schema rules the generated pydantic models do not enforce. JSON Schema validation
# (jsonschema in the AI service, JsonSchema.Net in C#) is the authority for these.
KNOWN_GENERATOR_GAPS = {
    "decision-request.duplicate-weather.json": "uniqueItems is not enforced by pydantic",
    "decision-request.partners-duplicate.json": "uniqueItems is not enforced by pydantic",
    "generation-job.empty-payload.json": "minProperties is not enforced by pydantic",
    "generation-job.two-payload-parts.json": "maxProperties is not enforced by pydantic",
}


def _load(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8"))


def _model(path: Path) -> type[BaseModel]:
    return MODELS[path.name.split(".", 1)[0]]


@pytest.mark.parametrize("path", sorted((EXAMPLES / "valid").glob("*.json")), ids=lambda p: p.name)
def test_valid_example_round_trips(path: Path) -> None:
    raw = _load(path)
    parsed = _model(path).model_validate(raw)
    assert parsed.model_dump(mode="json", exclude_unset=True) == raw


@pytest.mark.parametrize(
    "path", sorted((EXAMPLES / "invalid").glob("*.json")), ids=lambda p: p.name
)
def test_invalid_example_is_rejected_by_pydantic(path: Path) -> None:
    if path.name in KNOWN_GENERATOR_GAPS:
        pytest.xfail(KNOWN_GENERATOR_GAPS[path.name])
    with pytest.raises(ValidationError):
        _model(path).model_validate(_load(path))


@pytest.mark.parametrize("vitals", [None, [{"id": "air", "value": 1.0}]])
def test_a_recorded_request_with_a_retired_field_is_read_as_if_it_were_not_there(
    vitals: list[dict[str, Any]] | None,
) -> None:
    """A3317: every decision recorded before names ``vitals`` (null); replays have to go on."""
    raw = _load(EXAMPLES / "valid" / "decision-request.b5-cold-wet-night.json")
    old = {**raw, "inhabitant": {**raw["inhabitant"], "vitals": vitals}}
    assert DecisionRequest.model_validate(old) == DecisionRequest.model_validate(raw)
    assert DecisionRequest.model_validate_json(json.dumps(old)) == DecisionRequest.model_validate(
        raw
    )


def test_only_the_retired_field_of_its_own_type_is_dropped() -> None:
    raw = _load(EXAMPLES / "valid" / "decision-request.b5-cold-wet-night.json")
    for wrong in (
        {**raw, "inhabitant": {**raw["inhabitant"], "vital": None}},
        {**raw, "environment": {**raw["environment"], "vitals": None}},
        {**raw, "vitals": None},
    ):
        with pytest.raises(ValidationError):
            DecisionRequest.model_validate(wrong)


def test_a_retired_field_is_in_no_contract_type_any_more() -> None:
    from glassworld_contracts.models import common_schema
    from glassworld_contracts.retired import RETIRED

    for name, fields in RETIRED.items():
        assert fields.isdisjoint(getattr(common_schema, name).model_fields), name


def test_known_gaps_refer_to_existing_examples() -> None:
    names = {p.name for p in (EXAMPLES / "invalid").glob("*.json")}
    assert set(KNOWN_GENERATOR_GAPS) <= names


@pytest.mark.parametrize("path", sorted(VOCABULARY.glob("*.json")), ids=lambda p: p.name)
def test_vocabulary_file_parses(path: Path) -> None:
    Vocabulary.model_validate(_load(path))


def test_contract_version_constant_matches_schema() -> None:
    schema = _load(CONTRACTS / "schemas" / "common.schema.json")
    assert schema["$defs"]["ContractVersion"]["const"] == CONTRACT_VERSION


def test_generated_models_are_up_to_date() -> None:
    result = subprocess.run(
        [sys.executable, str(CONTRACTS / "generate_python.py"), "--check"],
        capture_output=True,
        text=True,
        check=False,
    )
    assert result.returncode == 0, result.stderr
