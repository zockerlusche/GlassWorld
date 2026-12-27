"""Fields that were taken out of the contract and still stand in older recordings.

Every model refuses a field it does not know. A recorded request that names a field the contract had
once would then be unreadable, although nobody ever used the field. A type that lost one gets
``DropsRetired`` as its base (``BASE_CLASSES`` in ``contracts/generate_python.py``): the field is
dropped when such a record is read, and never written.
"""

from typing import Any, cast

from pydantic import BaseModel, model_validator

RETIRED: dict[str, frozenset[str]] = {
    # A3317: never sent nor read; every recorded decision names it as null.
    "InhabitantState": frozenset({"vitals"}),
}


class DropsRetired(BaseModel):
    @model_validator(mode="before")
    @classmethod
    def _drop_retired(cls, data: Any) -> Any:
        gone = RETIRED[cls.__name__]
        if not isinstance(data, dict) or gone.isdisjoint(cast(dict[str, Any], data)):
            return data  # pyright: ignore[reportUnknownVariableType]
        return {k: v for k, v in cast(dict[str, Any], data).items() if k not in gone}
