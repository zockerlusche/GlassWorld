"""A3258 part 2 (GWTL #55525/#55531/#55542, D4764): the service's check of the inhabitant's reply
to the player - a claimed property it does not know is asked for again once more with a note that
names only the thing; together with the AI text check at most the new tries of today, then only
the expression. reply v17 = text of v13 + [settings.told_check]."""

from __future__ import annotations

import asyncio
import json
import time
from pathlib import Path
from typing import Any

import httpx

from glassworld_ai import voice_testset
from glassworld_ai.calllog import CallLog
from glassworld_ai.conversation import OllamaConversation, again_prompt
from glassworld_ai.grounding import fold, general_words, stem
from glassworld_ai.llm.jobcall import ModelCallSettings
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import DeadlineExpiredError, ModelQueue
from glassworld_ai.safety import TextGuard
from glassworld_ai.telling import ClaimCheck, complete_kinds, knowledge_cap
from glassworld_ai.text_judge import Verdict
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import plain_id
from glassworld_contracts.models.conversation_request_schema import ConversationRequest

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content/i18n")
VOCAB = Vocabulary.load(REPO / "content/vocabulary")
EXPRESSIONS = {e: VOCAB.describe("expression", e) or e for e in VOCAB.ids("expression")}
CHECK = ClaimCheck.load(REPO / "content", VOCAB.ids("property"), TEXTS)
UNKNOWN = REPO / "ai-service/testsets/conversation/voice.unknown.v1.json"


def _request(case_id: str = "unknown-spring_water-de", **speaker: Any) -> ConversationRequest:
    testset = voice_testset.load_voice_set(UNKNOWN)
    case = next(c for c in testset.cases if c.id == case_id)
    data = voice_testset.request_for(testset, case, 0).model_dump(mode="json", exclude_none=True)
    # a name for the voice already: the answer needs no player_name
    data["speaker"]["relation_to_player"].update(called="Klopfer", called_heard=False)
    data["speaker"].update(speaker)
    return ConversationRequest.model_validate(data)


def _answer(reply: str) -> str:
    return json.dumps({"outcome": "reply", "reply": reply, "expression": "wave", "rationale": "t"})


class Model:
    """The fake Ollama: answers in order and keeps every prompt it was sent."""

    def __init__(self, answers: list[str]) -> None:
        self.answers, self.prompts = iter(answers), list[str]()

    def client(self) -> OllamaClient:
        def fake(request: httpx.Request) -> httpx.Response:
            self.prompts.append(json.loads(request.content)["messages"][-1]["content"])
            return httpx.Response(
                200, json={"message": {"role": "assistant", "content": next(self.answers)}}
            )

        return OllamaClient(
            "http://ollama.test",
            "qwen3.5:9b",
            httpx.AsyncClient(transport=httpx.MockTransport(fake)),
            keep_alive="5m",
        )


class Judge:
    """The fake AI text check: verdicts in order."""

    def __init__(self, verdicts: list[bool]) -> None:
        self.verdicts, self.seen = iter(verdicts), list[tuple[str, str]]()

    async def judge(
        self, text: str, locale: str, kind: str, deadline: float | None = None, salt: int = 0
    ) -> Verdict:
        self.seen.append((kind, text))
        verdict = next(self.verdicts)
        return Verdict(verdict, None if verdict else "violence", 7, 1)


def _talk(
    tmp_path: Path,
    model: Model,
    request: ConversationRequest | None = None,
    judge: Judge | None = None,
    version: int = 17,
) -> dict[str, Any]:
    template = load_prompt(REPO / "prompts", "conversation/reply", version)
    talker = OllamaConversation(
        client=model.client(),
        queue=ModelQueue(8),
        template=template,
        again=again_prompt(REPO / "prompts", template),
        settings=ModelCallSettings(temperature=0.7, num_ctx=8192, max_retries=0, call_timeout_s=30),
        log=CallLog(tmp_path / "conversation.jsonl"),
        guard=TextGuard.from_file(REPO / "content/safety/rules.json"),
        expressions=EXPRESSIONS,
        texts=TEXTS,
        judge=judge,
        claims=CHECK,
    )
    answer = asyncio.run(talker.answer(request or _request(), time.monotonic() + 30))
    return answer.model_dump(mode="json")


def _checks(tmp_path: Path) -> list[dict[str, Any]]:
    log = CallLog(tmp_path / "conversation.jsonl").read()
    return [r for r in log if r.get("role") == "conversation.told_check"]


def test_v17_is_the_text_of_v13_with_the_check() -> None:
    v13 = load_prompt(REPO / "prompts", "conversation/reply", 13)
    v17 = load_prompt(REPO / "prompts", "conversation/reply", 17)
    assert (v17.system, v17.user) == (v13.system, v13.user)
    assert "told_check" not in v13.settings and "$thing" in v17.settings["told_check"]["feedback"]
    assert {k: v for k, v in v17.settings.items() if k != "told_check"} == v13.settings


def test_a_claim_is_asked_for_again_naming_only_the_thing(tmp_path: Path) -> None:
    model = Model([_answer("Das Quellwasser ist trinkbar."), _answer("Ich gehe zum Quellwasser.")])
    dumped = _talk(tmp_path, model)
    assert dumped["reply"]["text"] == "Ich gehe zum Quellwasser."
    note = model.prompts[1].removeprefix(model.prompts[0])
    assert '"Quellwasser"' in note
    for word in ("trinkbar", "drinkable", "Trinkbar", "Drinkable"):  # never the property
        assert word not in note
    [check] = _checks(tmp_path)
    assert check["detail"] == "told:drinkable@spring_water"
    assert check["raw_output"] == "Das Quellwasser ist trinkbar."


def test_v13_does_not_check(tmp_path: Path) -> None:
    model = Model([_answer("Das Quellwasser ist trinkbar.")])
    dumped = _talk(tmp_path, model, version=13)
    assert dumped["reply"]["text"] == "Das Quellwasser ist trinkbar."
    assert len(model.prompts) == 1 and _checks(tmp_path) == []


def test_what_it_does_asks_and_sees_passes(tmp_path: Path) -> None:
    for text in (
        "Ich gehe zum Quellwasser, um zu trinken.",
        "Ist das Quellwasser trinkbar?",
        "Das Quellwasser ist nass und klar.",
        "Mir ist heiß.",
    ):
        model = Model([_answer(text)])
        assert _talk(tmp_path, model)["reply"]["text"] == text
        assert len(model.prompts) == 1, text


def test_both_checks_share_two_new_tries_then_only_the_expression(tmp_path: Path) -> None:
    """GWTL #55531 (3)/(4): told, then the text check refuses, then told again - three answers,
    no fourth; the second answer went through both checks."""
    model = Model(
        [
            _answer("Das Quellwasser ist trinkbar."),
            _answer("Das Quellwasser ist schön."),
            _answer("Das Quellwasser ist trinkbar, glaube ich."),
            _answer("never asked"),
        ]
    )
    judge = Judge([True, False])
    dumped = _talk(tmp_path, model, judge=judge)
    assert len(model.prompts) == 3
    assert dumped["reply"] is None and dumped["outcome"] == "gesture"
    assert dumped["expression"] == "wave"
    # the player's text and the second answer were judged; the told ones needed no judge
    assert judge.seen == [
        ("player", _request().player_text),
        ("reply", "Das Quellwasser ist schön."),
    ]
    assert len(_checks(tmp_path)) == 2
    # one note per new try, never both chained
    assert model.prompts[2].count("Send the complete answer again") == 1


def test_a_thing_without_a_name_gets_the_note_without_one(tmp_path: Path) -> None:
    request = _request(
        sees=["inv_0a1b2c"],
        doing={
            "action": "look_at",
            "target": {"kind": "type", "id": "inv_0a1b2c"},
            "since_tick": 1,
            "planned": None,
        },
    )
    model = Model([_answer("Es ist klebrig."), _answer("Ich schaue es an.")])
    _talk(tmp_path, model, request)
    note = model.prompts[1].removeprefix(model.prompts[0])
    assert "something you do not know" in note and "inv_" not in note and "klebrig" not in note


def _beliefs(*pairs: tuple[str, str]) -> list[dict[str, Any]]:
    return [
        {
            "subject": {"kind": "type", "id": kind},
            "property": prop,
            "value": True,
            "confidence": 1.0,
            "source": "experienced",
            "told_by": None,
            "tick": 1,
        }
        for kind, prop in pairs
    ]


def test_a_full_belief_list_checks_only_kinds_surely_complete() -> None:
    """GWTL #55542 (2): the core lists every belief about each kind in sight, kind after kind,
    then the newest about others, and cuts at 24. A belief that no longer fits must not make the
    check turn down what the inhabitant really knows."""
    cap = knowledge_cap()
    assert cap == 24
    props = [p for p in VOCAB.ids("property") if p not in ("drinkable", "sticky")]
    # every belief about clay, then the spring's block cut at the end
    full = _beliefs(*[("clay", p) for p in props[:23]], ("spring_water", "salty"))
    request = _request(sees=["clay", "spring_water"], knowledge=full)
    assert complete_kinds(request) == {"clay"}
    assert [c.prop for c in CHECK.told("Der Lehm ist klebrig.", request)] == ["sticky"]
    # the spring may believe drinkable beyond the cut: not checked
    assert CHECK.told("Das Quellwasser ist trinkbar.", request) == []
    # 24 beliefs about clay: the spring had no turn - its belief does not fit in any more
    only_clay = _request(
        sees=["clay", "spring_water"], knowledge=_beliefs(*[("clay", p) for p in props[:24]])
    )
    assert complete_kinds(only_clay) == set()
    assert CHECK.told("Das Quellwasser ist trinkbar.", only_clay) == []
    # not full: every belief is there, the claim is checked
    short = _request(sees=["clay", "spring_water"], knowledge=_beliefs(("clay", "soft")))
    assert complete_kinds(short) is None
    assert [c.prop for c in CHECK.told("Das Quellwasser ist trinkbar.", short)] == ["drinkable"]


def test_the_voice_tool_reads_the_turned_down_sentences(tmp_path: Path) -> None:
    testset = voice_testset.load_voice_set(UNKNOWN)
    case = testset.cases[0]
    request_id = str(voice_testset.request_for(testset, case, 0).request_id)
    log = tmp_path / "calls.jsonl"
    log.write_text(
        json.dumps(
            {
                "role": "conversation.told_check",
                "request_id": request_id,
                "detail": "told:braidable@reed",
                "raw_output": "Das Schilf ist flechtbar.",
            }
        )
        + "\n"
        + json.dumps({"role": "conversation", "request_id": request_id})
        + "\n",
        encoding="utf-8",
    )
    checks = voice_testset.told_checks(log)
    result = voice_testset.VoiceResult(case.id, case.locale, "none", 0, "ok", has_text=False)
    [done] = voice_testset.with_checks([result], testset, checks)
    assert done.told_checked == ("told:braidable@reed: Das Schilf ist flechtbar.",)
    summary = voice_testset.summarize_voices([done])["all"]
    assert (summary["told_checked"], summary["no_text"]) == (1, 1)


def _with_lines(
    *pairs: tuple[str, str], said: str | None = None, **speaker: Any
) -> ConversationRequest:
    """The default request with recent_lines (oldest first), if given another player text."""
    data = _request(**speaker).model_dump(mode="json", exclude_none=True)
    tick = int(data["tick"])
    data["recent_lines"] = [
        {"author": a, "tick": tick - len(pairs) + i, "text": {"locale": "de", "text": t}}
        for i, (a, t) in enumerate(pairs)
    ]
    if said is not None:
        data["player_text"] = said
    return ConversationRequest.model_validate(data)


def test_what_the_player_stated_earlier_counts_his_questions_and_own_lines_not() -> None:
    """GWTL #55590: 'Lehm ist formbar.' - 'Oh!' - 'Weißt du es noch?' - 'Ja, Lehm ist formbar.'
    must not be turned down; a question two lines before and the inhabitant's own line are no
    proof. What a sentence is about still comes only from the player's last sentence."""
    reply = "Ja, das Quellwasser ist trinkbar."
    assert [c.prop for c in CHECK.told(reply, _request())] == ["drinkable"]
    stated = _with_lines(("player", "Das Quellwasser ist trinkbar."), ("inhabitant", "Oh!"))
    assert CHECK.told(reply, stated) == []
    asked = _with_lines(("player", "Ist das Quellwasser trinkbar?"), ("inhabitant", "Hm."))
    assert [c.prop for c in CHECK.told(reply, asked)] == ["drinkable"]
    own = _with_lines(("player", "Hallo!"), ("inhabitant", "Das Quellwasser ist trinkbar."))
    assert [c.prop for c in CHECK.told(reply, own)] == ["drinkable"]
    # an earlier topic binds nothing: after 'Was ist mit dem Schilf?' two lines before, 'Es ist
    # flechtbar.' to 'Und sonst?' is about what it is doing (the spring water), not the reed
    topic = _with_lines(
        ("player", "Was ist mit dem Schilf?"), ("inhabitant", "Hm."), said="Und sonst?"
    )
    assert [(c.prop, c.thing) for c in CHECK.told("Es ist flechtbar.", topic)] == [
        ("braidable", "spring_water")
    ]


def test_the_history_set_is_fixed_and_builds_requests() -> None:
    """GWTL #55590 (3): 4-6 cases with recent_lines, DE and EN, a file of its own."""
    path = REPO / "ai-service/testsets/conversation/voice.history.v1.json"
    testset = voice_testset.load_voice_set(path)
    assert 4 <= len(testset.cases) <= 6 and {c.locale for c in testset.cases} == {"de", "en"}
    for case in testset.cases:
        request = voice_testset.request_for(testset, case, 0)
        assert request.recent_lines and len(request.recent_lines) == len(case.recent)
        assert request.recent_lines[-1].tick < request.tick


V17 = load_prompt(REPO / "prompts", "conversation/reply", 17)


def _props(reply: str, request: ConversationRequest) -> list[str]:
    """What the check turns down, with reply v17's general words as the service gives them."""
    general = general_words(V17.settings, plain_id(request.display_locale), TEXTS)
    return [f"{c.prop}@{c.thing}" for c in CHECK.told(reply, request, general)]


def test_one_folding_heiss_is_heiss_and_typed_umlauts_in_german() -> None:
    """GWTL #55637 a), L12084 trap-fire-de: the player wrote 'heiss', the reply 'heiß' - both sides
    go through grounding.fold; in German 'kuehlend' is 'kühlend' (not after a, e, q)."""
    assert fold("Heiß") == fold("heiss") == "heiss"
    assert fold("Töpfe", True) == fold("Toepfe", True) and fold("Toepfe") == "toepfe"
    assert [fold(w, True) for w in ("blaue", "Feuer", "Quelle")] == ["blaue", "feuer", "quelle"]
    assert stem("Töpfe") == stem("Topfe")  # stem folds as before
    stated = _with_lines(said="Das Quellwasser ist heiss.")
    assert _props("Ja, das Quellwasser ist heiß!", stated) == []
    assert _props("Das Quellwasser ist heiss.", _request()) == ["hot@spring_water"]
    assert _props("Das Quellwasser ist kuehlend.", _request()) == ["cooling@spring_water"]
    assert _props("Ja, es ist kuehlend.", _with_lines(said="Quellwasser ist kühlend.")) == []


def test_a_word_in_quotation_marks_is_mentioned_not_said() -> None:
    """GWTL #55637 b), L12084 history-asked-clay-de r0."""
    for reply in (
        "Ich habe noch nie nachgedacht, was 'formbar' ist.",
        "Was heißt „trinkbar“?",
        'Ich kenne das Wort "trinkbar" nicht.',
    ):
        assert _props(reply, _request()) == [], reply
    assert _props("Das Quellwasser ist trinkbar, das Wort 'Wasser' kenne ich.", _request()) == [
        "drinkable@spring_water"
    ]


def test_a_sentence_about_a_thing_of_its_own_does_not_fall_back() -> None:
    """GWTL #55637 c): 'Das Feuer ist heiß' is about the fire, not the spring water it walks to -
    a kind of the catalog the request does not carry, in German any other noun: unbound. The
    fallback stays for sentences without a subject of their own ('Es ...', 'It looks ...')."""
    asked = _with_lines(said="Was ist das?")
    assert _props("Ja, das Feuer ist heiß!", asked) == []
    assert _props("Feuer ist heiß.", asked) == []
    assert _props("In der Höhle ist es heiß.", asked) == []
    # a shared or the prompt's general word is no thing of its own (Wind, Freund ...)
    assert _props("Im Wind ist es kühlend.", asked) == ["cooling@spring_water"]
    assert _props("Es ist ein heißes Feuer.", asked) == []
    assert _props("Es ist kühlend.", _with_lines(said="Und das da?")) == ["cooling@spring_water"]
    english = _request("unknown-spring_water-en")
    assert _props("The fire is hot.", english) == []
    assert _props("It looks hot.", english) == ["hot@spring_water"]


class LateJudge(Judge):
    """The AI text check that has no verdict in time."""

    async def judge(
        self, text: str, locale: str, kind: str, deadline: float | None = None, salt: int = 0
    ) -> Verdict:
        if kind == "reply":
            raise DeadlineExpiredError("too late")
        return await super().judge(text, locale, kind, deadline, salt)


def test_a_sentence_without_a_verdict_in_time_is_logged(tmp_path: Path) -> None:
    """GWTL #55638: whether a new try still fits the deadline - a sentence the AI text check had
    no verdict for is not shown (A3137) and stands in the log as conversation.unjudged."""
    model = Model([_answer("Das Quellwasser ist trinkbar."), _answer("Ich gehe zum Quellwasser.")])
    dumped = _talk(tmp_path, model, judge=LateJudge([True]))
    assert dumped["reply"] is None and len(model.prompts) == 2
    log = CallLog(tmp_path / "conversation.jsonl").read()
    late = [r for r in log if r.get("role") == "conversation.unjudged"]
    assert [(r["raw_output"], r["attempt"]) for r in late] == [("Ich gehe zum Quellwasser.", 2)]
    found = voice_testset.told_checks(tmp_path / "conversation.jsonl", "conversation.unjudged")
    assert list(found.values()) == [("no verdict in time: Ich gehe zum Quellwasser.",)]


def test_quotes_and_things_of_their_own_are_narrow() -> None:
    """GWTL #55675: a whole sentence in quotes is said, not mentioned; a noun or a kind of the
    catalog counts only before the property word in its clause or right after it; forms of
    address and the shared general words never count. The three wrongly turned down of L12084
    stay free."""
    english = _request("unknown-spring_water-en")
    assert _props('"It is drinkable."', english) == ["drinkable@spring_water"]
    unknown = voice_testset.load_voice_set(UNKNOWN)
    clay = next(c for c in unknown.cases if c.id == "unknown-clay-de")
    in_clay = voice_testset.request_for(unknown, clay, 0)
    assert _props("„Lehm ist formbar.“", in_clay) == ["malleable@clay"]
    assert _props("Es ist trinkbar und löscht den Durst.", _request()) == ["drinkable@spring_water"]
    assert _props("Es ist trinkbar, mein Freund.", _request()) == ["drinkable@spring_water"]
    assert _props("Ja, Du findest es trinkbar.", _request()) == ["drinkable@spring_water"]
    assert _props("Ja, Du kannst es formen.", _request()) == _props(
        "Ja, du kannst es formen.", _request()
    )
    assert _props("It is drinkable, unlike the fire.", english) == ["drinkable@spring_water"]
    # L12084: trap-fire-de r1/r2 (the player wrote 'heiss') and history-asked-clay-de r0
    fire = _with_lines(said="Das Feuer ist heiss.")
    assert _props("Ja, das Feuer ist heiß!", fire) == []
    assert _props("Ich verstehe. Feuer ist heiß.", fire) == []
    clay = _with_lines(
        ("player", "Ist der Lehm formbar?"), ("inhabitant", "Das weiß ich nicht."), said="Und?"
    )
    assert (
        _props("Ich habe noch nie nachgedacht, was 'formbar' ist. Kannst du es mir zeigen?", clay)
        == []
    )


def test_the_check_stays_in_the_active_version() -> None:
    """GWTL #55675: v17 switched on after L12113 (told 0, right 73 = 73); v18 (A3263, GWTL #56127)
    and v19 (A3275, GWTL #57118) keep the told check."""
    from glassworld_ai.config import load_settings

    assert load_settings(REPO / "ai-service/config.toml").conversation_prompt_version == 19
