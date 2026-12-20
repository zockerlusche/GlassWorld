"""B9 R26 (GW3 #25889): a reserved word is in the vocabulary, but no prompt lists it."""

from __future__ import annotations

from pathlib import Path

from glassworld_ai.vocabulary import Vocabulary

REPO = Path(__file__).resolve().parents[2]


def test_reserved_family_words_are_never_listed_in_a_prompt() -> None:
    vocab = Vocabulary.load(REPO / "content/vocabulary")
    general = vocab.general_ids("action")
    for word in ("quarrel", "court"):
        assert word in vocab.ids("action")
        assert word not in general
    assert "eat" in general


def test_partnership_words_are_offered_but_never_an_inventions_purpose() -> None:
    # A1390 PR2 (B2732): proposing and parting exist in the world (the decider may be offered them),
    # but nothing is made for them - purpose lists leave the no_invention words out.
    vocab = Vocabulary.load(REPO / "content/vocabulary")
    general = vocab.general_ids("action")
    purpose = vocab.purpose_ids("action")
    # A1393 PR2b (B9 R23): crossing the water too - the craft comes from its base
    # function, never from a purpose.
    # A1393 PR4 (B9 R21): founding and joining a settlement too - no thing is made for them.
    for word in (
        "propose_partnership",
        "end_partnership",
        "wish_child",
        "sail",
        "found_settlement",
        "join_settlement",
    ):
        assert word in general
        assert word not in purpose
    assert "eat" in purpose
