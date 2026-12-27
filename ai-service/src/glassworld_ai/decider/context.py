"""Turns a DecisionRequest into the values of the decider prompt.

Deterministic: the same request always gives the same text (stable sorting, fixed number
formatting), so prompts can be snapshot-tested and replays stay comparable. Long lists are cut
to a character budget; options are never cut.
"""

from __future__ import annotations

from collections.abc import Callable, Sequence
from string import Template
from typing import Any, cast

from glassworld_ai.prompts import PromptTemplate
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import ContextError as ContextError
from glassworld_ai.words import bands as _bands
from glassworld_ai.words import (
    given_names,
    in_sentence,
    inhabitant_text,
    knowledge_line,
    knows_people,
    named_values,
    own_names,
    person_words,
    quote,
    subject_as_known,
    subject_name,
    without_runtime_ids,
    worth_saying,
)
from glassworld_ai.words import humanize as _humanize
from glassworld_ai.words import plain_id as _id
from glassworld_ai.words import vocab_line as _vocab_line
from glassworld_ai.words import word as _word
from glassworld_contracts import DecisionRequest

NOTHING = "- (nothing)"


NAME_PERSON = "name_person"  # B9 R11: give one's own child a name


def build_values(
    request: DecisionRequest,
    template: PromptTemplate,
    vocab: Vocabulary,
    char_budget: int,
    texts: TextCatalog | None = None,
) -> dict[str, str]:
    """Values for every placeholder of the decider prompt; from v29 (A3215) kinds of things by
    their display names, never by their ids (words.naming_things)."""
    return named_values(
        template.settings,
        texts,
        lambda: _build_values(request, template, vocab, char_budget, texts),
    )


def _build_values(
    request: DecisionRequest,
    template: PromptTemplate,
    vocab: Vocabulary,
    char_budget: int,
    texts: TextCatalog | None = None,
) -> dict[str, str]:
    """Values for every placeholder of the decider prompt.

    From prompt v4 on (W1687) things carry their name in the player's language from the content
    data, so the thought can say "die rote Beere" instead of an English id or "das Objekt".
    """
    settings = template.settings
    need_words = _bands(settings, "need_words")
    mood_words = _bands(settings, "mood_words")
    trait_words = _bands(settings, "trait_words")
    will_words = _bands(settings, "will_words")
    languages: object = settings.get("language_names", {})
    locale = _id(request.display_locale)
    language: object = (
        cast(dict[str, object], languages).get(locale) if isinstance(languages, dict) else None
    )
    if not isinstance(language, str):
        raise ContextError(f"no language name for locale {locale}")
    max_objects = int(settings.get("max_objects", 12))
    unknown_raw: object = settings.get("unknown_thing", {})
    unknown = (
        cast(dict[str, str], unknown_raw).get(locale) if isinstance(unknown_raw, dict) else None
    )

    # v8 (#251): the inhabitants' own name of an invention, as the request gives it for this
    # inhabitant (perceived things, beliefs, habits). Only read when the prompt has made_thing.
    made: object = settings.get("made_thing")
    labels = _labels(request, locale) if isinstance(made, str) else {}

    def called(type_id: str) -> str | None:
        """v4: the thing's name in the player's language (data), or the data's 'unknown' word.
        v8: for an invention the name this inhabitant knows for it."""
        if template.version < 4 or texts is None:
            return None
        if label := labels.get(type_id):
            return label  # the inhabitants' own name stays as they gave it
        name = texts.thing(locale, type_id)
        if name is not None and settings.get("thing_case") == "in_sentence":
            return in_sentence(name, locale)  # A3235 (v31/v32)
        return name or unknown

    max_moods = int(settings.get("max_moods", 5))

    inhabitant = request.inhabitant
    needs = sorted(inhabitant.needs, key=lambda n: (n.value, _id(n.id)))  # most urgent first
    moods = sorted(inhabitant.mood, key=lambda m: (-m.value, _id(m.id)))[:max_moods]
    traits = sorted(inhabitant.traits, key=lambda t: _id(t.id))
    will = inhabitant.will_to_live

    targets = {_id(o.target) for o in request.options if o.target is not None}
    # A3276 (GWTL #56354): what an option uses with it (combine ... with) is named by it as well.
    targets |= {_id(p) for o in request.options for p in cast(list[Any], o.partners or [])}
    # Objects that options refer to always stay; the rest by distance, then id.
    # v39 (GWTL #59013): what it has with it comes next and stays too - it always knows that.
    with_it = _with_it(request, settings) - targets
    objects = sorted(
        request.perception.objects,
        key=lambda o: (
            _id(o.id) not in targets,
            _id(o.id) not in with_it,
            o.distance_m,
            _id(o.id),
        ),
    )

    def need_name(entry: Any) -> str:
        """v9 (#290): a need from an invention has no vocabulary entry - its English name."""
        label: Any = getattr(entry, "label", None)
        if _table_flag(settings, "needs", "use_labels") and label is not None and label.en:
            return " ".join(str(label.en).replace('"', "").split())
        return _vocab_line(vocab, "need", _id(entry.id))

    need_lines = [f"- {need_name(n)}: {n.value:.2f} ({_word(need_words, n.value)})" for n in needs]
    mood_lines = [
        f"- {_humanize(_id(m.id))}: {_word(mood_words, m.value)} ({m.value:.2f})" for m in moods
    ]
    trait_lines = [
        f"- {_humanize(_id(t.id))}: {_word(trait_words, t.value)} ({t.value:.2f})" for t in traits
    ]
    values = {
        "will_to_live": f"{will:.2f} ({_word(will_words, will)})",
        "needs": "\n".join(need_lines) or NOTHING,
        "moods": "\n".join(mood_lines) or "- calm, no strong feelings",
        "traits": "\n".join(trait_lines) or NOTHING,
        "environment": _environment(request, vocab),
        "objects": "",
        "options": "\n".join(
            _option_line(
                request, vocab, o, called, locale if template.version >= 4 else None, settings
            )
            + _place(o, settings, locale)
            for o in request.options
        ),
        "expressions": ", ".join(vocab.ids("expression")) or "(none)",
        "thought_language": language,
        "building": _building(request, settings, locale),
        "occasion": _occasion(request, settings),
        "animals": _animals(request, settings),
        "farther": _farther(request, settings),
    }

    if template.version >= 2:
        # v2 parts count against the budget too (review GW1 D2); objects get what is left.
        # v4 (W1687): "someone", not "person" - the model turned "person" into "der Mensch".
        who = "someone" if template.version >= 4 else "person"

        def nickname(label: str, sex: str | None = None) -> str | None:
            """v5 (R11): a feature nickname in the player's language - b9 prompts only."""
            if not b9_parts(template):
                return None
            return _nickname_words(texts, locale, label, sex)

        kin = _kin(request, settings) if settings.get("people_kin") else None
        values.update(
            _v2_values(
                request,
                settings,
                vocab,
                signs=template.version >= 3,
                who=who,
                nickname=nickname,
                # v27 (A3204, GWTL #54209): kin show with their tie, never as "a stranger".
                kin=kin,
            )
        )
        # v30 (A3223): the remembered ones out of sight by the same rule as those in sight.
        values["farther"] = _farther(request, settings, who=who, nickname=nickname, kin=kin)
    if template.version >= 3:
        values["body"] = _body(request, settings, called)
        values["environment"] = _environment(
            request,
            vocab,
            air=True,
            # v6 (B2594): only prompts with words for it say how far one sees.
            visibility_words=_bands(settings, "visibility_words")
            if "visibility_words" in settings
            else None,
        )
    if template.version >= 4:  # W1698: the own name, so it can introduce itself
        own = _proper(request.inhabitant.name)
        values["own_name"] = f'"{own}"' if own else "(none yet)"
    if life_part(template):
        # v27 (A3204): the own name stays under "Your name" (setting life_own_name = false).
        values["life"] = _life(
            request,
            settings,
            own_name=bool(settings.get("life_own_name", True)),
            label_words=lambda label, sex: _nickname_words(texts, locale, label, sex),
        )
    if b9_parts(template):
        values["culture"] = _culture(request, settings, locale)
    if name_field(template) and not b9_parts(template):
        # v27 (A3204): the name rule only when naming is offered - never a nudge to name anyone.
        values["name_rule"] = str(settings.get("name_rule", "")) if offers_naming(request) else ""
    # Fit the objects into what is left of the character budget; option targets always stay.
    used = sum(len(v) for k, v in values.items() if k != "objects")
    lines: list[str] = []
    held_words = _table_of(settings, "held_words")  # A3277: {hand = ..., container = ...}
    # A3276: more targets than max_objects all stay (they come first); the rest up to max_objects.
    stay = targets | with_it
    alike = _alike(objects, with_it)
    several = _table_of(settings, "with_it").get("several", "")
    objects = [o for o in objects if _id(o.id) not in alike or alike[_id(o.id)]]
    for obj in objects[: max(max_objects, sum(_id(o.id) in stay for o in objects))]:
        count = alike.get(_id(obj.id), 1)
        held_word = held_words.get(_id(held)) if (held := getattr(obj, "held", None)) else None
        if held_word and count > 1:
            held_word += Template(several).safe_substitute(count=count)
        line = _body_line(request, obj, settings) or _object_line(
            _id(obj.id),
            _id(obj.type),
            obj.distance_m,
            worth_saying(obj.known_properties, vocab.silent_when_false),  # A3149
            called(_id(obj.type)),
            # A3277 (GWTL #56582): what it has with it, in the prompt's words (held_words); without
            # them the line stays as before (older prompts unchanged)
            held_word,
            _inside(request, obj, settings, called),
            _own_work(request, obj, settings),
        )
        if _id(obj.id) not in stay and used + len(line) > char_budget:
            break
        lines.append(line)
        used += len(line) + 1
    hidden = len(objects) - len(lines)
    if hidden > 0:
        lines.append(f"- ... and {hidden} more things further away")
    values["objects"] = "\n".join(lines) or NOTHING
    if isinstance(made, str):
        values = {key: without_runtime_ids(text, labels, made) for key, text in values.items()}
    # v36 (A3300): the form rules in the thought's own language (older prompts have none). Prompt
    # text, not the situation: added last, so it takes no room from the things in sight.
    values["thought_form"] = _table_of(settings, "thought_form").get(locale, "")
    return values


def _with_it(request: DecisionRequest, settings: dict[str, Any]) -> set[str]:
    """v39: the things the inhabitant has in its hand or in what it carries - only for a prompt
    with [settings.with_it]; older ones could leave them out (199 of 679 questions, A3351)."""
    if not _table_of(settings, "with_it"):
        return set()
    return {_id(o.id) for o in request.perception.objects if getattr(o, "held", None)}


def _alike(objects: Sequence[Any], with_it: set[str]) -> dict[str, int]:
    """v39: things it has with it that no option names and that read the same go into one line:
    the first one's id -> how many, every other one's -> 0."""
    first: dict[str, str] = {}
    count: dict[str, int] = {}
    for thing in objects:
        ident = _id(thing.id)
        if ident not in with_it:
            continue
        told = thing.model_dump_json(exclude={"id", "distance_m"})
        head = first.setdefault(told, ident)
        count[ident] = 0
        count[head] += 1
    return count


def _table_flag(settings: dict[str, Any], table: str, key: str) -> bool:
    raw: object = settings.get(table)
    return isinstance(raw, dict) and cast(dict[str, object], raw).get(key) is True


def _building(request: DecisionRequest, settings: dict[str, Any], locale: str) -> str:
    """v9 (A1373 step 2, D850): the stuck building, only when the request carries one and the
    prompt has words for it. Property NAMES only (never their descriptions, D763 Z21); the
    invention by its name in the player's language (one name per prompt, #256)."""
    stuck: Any = getattr(request, "building", None)
    raw: object = settings.get("building")
    if stuck is None or not isinstance(raw, dict):
        return ""
    words = {str(k): str(v) for k, v in cast(dict[object, object], raw).items()}
    name = own_names([("building", stuck.name)], locale).get("building", "")
    missing = words.get("joiner", " and ").join(_humanize(_id(p)) for p in stuck.missing_properties)
    line = Template(words["line"]).safe_substitute(
        name=f'"{name}"' if name else "a new thing",
        missing=missing or "something",
        n=stuck.escalation,
        max=stuck.max_escalations,
    )
    return f"{words['heading']}\n{line}\n\n"


def _occasion(request: DecisionRequest, settings: dict[str, Any]) -> str:
    """v10 (B2663): why the core asks - only when the request names an occasion and the prompt
    has words for it ([settings.occasion.<id>]); an occasion without words shows nothing."""
    occasion: object = getattr(request, "occasion", None)
    raw: object = settings.get("occasion")
    if occasion is None or not isinstance(raw, dict):
        return ""
    words: object = cast(dict[object, object], raw).get(_id(occasion))
    if not isinstance(words, dict):
        return ""
    table = {str(k): str(v) for k, v in cast(dict[object, object], words).items()}
    line = table["line"]
    if "$where" in line:
        # v22 (A3118): where the new feeling was felt - never what it is (TH171, GWTL).
        feeling: Any = getattr(request, "feeling", None)
        if feeling is None:
            return ""
        part = _table_of(settings, "feeling_where").get("part", " in your $part")
        where = (
            part.replace("$part", _humanize(_id(feeling.body_part)))
            if feeling.body_part is not None
            else ""
        )
        line = line.replace("$where", where)
    intention: Any = getattr(request, "intention", None)
    if "$intention" in line:
        # v12 (B2687): what it meant to do this morning - its own morning thought, else the action.
        if intention is None:
            return ""
        thought = intention.thought.text if intention.thought is not None else None
        if thought:  # A3215 (GWTL #54621): its own text, earlier names read anew
            thought = inhabitant_text(thought, given_names(request.model_dump(mode="json")))
        said = f'"{thought}"' if thought else _humanize(_id(intention.action))
        line = line.replace("$intention", said)
    if "$failed_action" in line:
        # v16 (A1778, B2814): what failed and why in plain words - never what would work (PR2).
        failure: Any = getattr(request, "failure", None)
        if failure is None:
            return ""
        reasons: object = settings.get("failure_reasons")
        known = cast(dict[str, object], reasons) if isinstance(reasons, dict) else {}
        reason = str(known.get(failure.reason) or _humanize(failure.reason))
        target = f" the {_humanize(failure.target_type)}" if failure.target_type else ""
        line = (
            line.replace("$failed_action", _humanize(_id(failure.action)))
            .replace("$failed_target", target)
            .replace("$failed_reason", reason)
        )
    if "$proposer" in line:
        # v21 (A1390, B9 R7/R8): who asked, by the name the asked one knows for them.
        proposal: Any = getattr(request, "proposal", None)
        if proposal is None:
            return ""
        name = str(proposal.known_name or "").replace('"', "").strip()
        unknown = _table_of(settings, "proposer").get("unknown", "the one who asked")
        said = f'"{name}"' if name else unknown
        line = line.replace("$proposer", said)
        line = line[:1].upper() + line[1:]
    return f"{table['heading']}\n{line}\n\n"


def _metres(value: float) -> str:
    return f"{value:.0f}"


def _ago(hours: int, words: dict[str, str]) -> str:
    if hours < 1:
        return words.get("now", "within the last hour")
    if hours == 1:
        return words.get("one_hour", "about an hour ago")
    return Template(words.get("hours", "about $hours hours ago")).safe_substitute(hours=hours)


def _animals(request: DecisionRequest, settings: dict[str, Any]) -> str:
    """v21 (A2805): the animals in sight, nearest first - without a word for their kind (the
    inhabitants have none yet, D763); only when the request has some and the prompt words."""
    seen: Any = getattr(request.perception, "animals", None)
    words = _table_of(settings, "animals")
    if not seen or "line" not in words:
        return ""
    directions = _table_of(settings, "direction_words")
    states = _table_of(settings, "animal_states")
    lines = [
        Template(words["line"]).safe_substitute(
            # v23 (A3121): the animal's id, so an option aimed at it can name it
            id_mark=Template(words.get("id_mark", "")).safe_substitute(id=_id(a.id))
            if getattr(a, "id", None) is not None
            else "",
            distance=_metres(a.distance_m),
            direction=directions.get(_id(a.direction), _humanize(_id(a.direction))),
            state=states.get(_id(a.state), _humanize(_id(a.state))),
        )
        for a in sorted(seen, key=lambda a: (a.distance_m, _id(a.direction), _id(a.state)))
    ]
    return f"{words['heading']}\n" + "\n".join(lines) + "\n\n"


def _nickname_words(texts: Any, locale: str, label: str, sex: str | None) -> str:
    """A feature nickname in the player's language (v5, R11). A3176 (R11.3): by sex
    (msg.nickname.<id>.<sex>: the German article, 'die Hinkende' / 'der Hinkende'), else
    vocab.nickname.<id>, else the id in words."""
    found = None
    if texts is not None:
        if sex:
            found = texts.get(locale, f"msg.nickname.{label}.{sex}")
        found = found or texts.get(locale, f"vocab.nickname.{label}")
    return found or _humanize(label)


def _called_label(
    called: Any,
    tie: str | None,
    who: str,
    nickname: Callable[[str, str | None], str | None] | None,
) -> str:
    """How this inhabitant calls another (B9 R11) - one rule for one in sight and, from decide v30
    (A3223), one remembered out of sight: the tie with the name it knows ("your partner \"Mara\""),
    the name, the nickname it gave (only prompts with nicknames, b9_parts), else `who`."""
    name = _proper(getattr(called, "name", None)) if called is not None else None
    feature = getattr(called, "label", None) if called is not None else None
    sex = getattr(called, "sex", None) if called is not None else None
    nick = (
        nickname(_id(feature), str(sex) if sex else None)
        if nickname is not None and feature is not None
        else None
    )
    if tie is not None:  # v27 (A3204): "your child", "your partner \"Mara\""
        return f'{tie} "{name}"' if name else tie
    if name:
        return f'{who} you call "{name}"'
    if nick:  # Marcel W1694 (R11): strangers keep the nickname this inhabitant gave them
        return f'{who} you call "{nick}" (a nickname)'
    return who


def _farther(
    request: DecisionRequest,
    settings: dict[str, Any],
    who: str = "someone",
    nickname: Callable[[str, str | None], str | None] | None = None,
    kin: dict[str, str] | None = None,
) -> str:
    """v21 (A1691, A2839): what lies beyond sight - outlines and sounds, the people out of sight
    with where and when they were last seen, the places remembered by how they felt. Each only as
    it is, never what to do (R32, B2584). Empty without such fields or without prompt words.
    v30 (A3223, words ``known_called``/``stranger_called``): a remembered one as one in sight -
    the name it knows, the tie (`kin`), the nickname (`nickname`) - never a name it does not know
    (the core sends only those, B2462); else as v29."""
    words = _table_of(settings, "farther")
    if "heading" not in words:
        return ""
    perception: Any = request.perception
    directions = _table_of(settings, "direction_words")

    def where(direction: object) -> str:
        return directions.get(_id(direction), _humanize(_id(direction)))

    sizes = _table_of(settings, "outline_sizes")
    heard = _table_of(settings, "sign_heard")
    lines = [
        Template(words["outline"]).safe_substitute(
            size=sizes.get(_id(o.size), _humanize(_id(o.size))),
            distance=_metres(o.distance_m),
            direction=where(o.direction),
        )
        # A3295 (B2543): a sign heard from there, in the prompt's words - never who or why
        + (f"; {heard[sign]}" if (sign := _id(getattr(o, "sign", None) or "")) in heard else "")
        for o in sorted(
            getattr(perception, "outlines", None) or [],
            key=lambda o: (o.distance_m, _id(o.size), _id(o.direction)),
        )
    ]
    relations = {_id(r.other): r for r in request.inhabitant.relationships}
    relation_words = _bands(settings, "relation_words")
    # A3276 (GWTL #56354): one an option aims at is always among them (first), then the most recent.
    aimed = {_id(o.target) for o in request.options if o.target is not None}
    remembered = sorted(
        getattr(perception, "remembered_inhabitants", None) or [],
        key=lambda p: (_id(p.id) not in aimed, p.hours_ago, _id(p.id)),
    )
    people = sorted(
        remembered[
            : max(int(words.get("max_people", "6")), sum(_id(p.id) in aimed for p in remembered))
        ],
        key=lambda p: (p.hours_ago, _id(p.id)),
    )
    by_name = "known_called" in words and "stranger_called" in words
    for person in people:
        relation = relations.get(_id(person.id))
        label = (
            _called_label(
                getattr(person, "called", None), (kin or {}).get(_id(person.id)), who, nickname
            )
            if by_name
            else who
        )
        tie = (kin or {}).get(_id(person.id))
        if label != who:  # v30: it knows a name, a tie or a nickname for them
            known, strange = words["known_called"], words["stranger_called"]
        else:
            known, strange = words["known"], words["stranger"]
        if tie is not None and label == who:
            # A3276 (GW3, GWTL #56354): kin are never "someone you hardly know" - the tie says
            # who they are, the numbers (like, trust) stay, as for kin in sight.
            label = tie  # v29 words: no name out of sight (that is v30's), only the tie
            known = "$called, you like them $affection and trust them $trust"
            strange = "$called"
        person_who = (
            Template(known).safe_substitute(
                called=label,
                affection=_word(relation_words, relation.affection),
                trust=_word(relation_words, relation.trust),
            )
            if relation is not None
            else Template(strange).safe_substitute(called=label)
        )
        lines.append(
            Template(words["person"]).safe_substitute(
                who=f"{person_who} [{_id(person.id)}]",
                ago=_ago(person.hours_ago, words),
                direction=where(person.direction),
            )
        )
    felt = _table_of(settings, "felt_place_words")
    places = sorted(
        getattr(perception, "felt_places", None) or [],
        key=lambda p: (p.distance_m, p.hours_ago, _id(p.felt)),
    )[: int(words.get("max_places", "4"))]
    for place in places:
        lines.append(
            Template(words["place"]).safe_substitute(
                distance=_metres(place.distance_m),
                direction=where(place.direction),
                felt=felt.get(_id(place.felt), _humanize(_id(place.felt))),
                ago=_ago(place.hours_ago, words),
            )
        )
    if not lines:
        return ""
    return f"{words['heading']}\n" + "\n".join(lines) + "\n\n"


def _labels(request: DecisionRequest, locale: str) -> dict[str, str]:
    """Type id -> the name this inhabitant has for it, from every place the request labels."""
    habits: list[Any] = list(getattr(request.inhabitant, "habits", None) or [])
    pairs: list[tuple[object, object]] = [
        (thing.type, getattr(thing, "label", None)) for thing in request.perception.objects
    ]
    pairs += [
        (entry.subject.id, getattr(entry, "label", None))
        for entry in request.inhabitant.knowledge or []
    ]
    for habit in habits:
        about: Any = getattr(habit, "about", None)
        pairs.append((about.id if about is not None else None, getattr(habit, "label", None)))
    # A3316: a worn invention nobody sees any more (it is on the body) brings its name itself.
    pairs += [(w.type_id, getattr(w, "label", None)) for w in request.inhabitant.worn or []]
    return own_names(pairs, locale)


def _v2_values(
    request: DecisionRequest,
    settings: dict[str, Any],
    vocab: Vocabulary,
    signs: bool = False,
    who: str = "person",
    nickname: Callable[[str, str | None], str | None] | None = None,
    kin: dict[str, str] | None = None,
) -> dict[str, str]:
    """Memory, knowledge, habits and people (prompt v2, B4a S3). Only beliefs, never truth.
    `kin` (v27, A3204): id -> the tie in words ("your child") for living family members."""
    inhabitant = request.inhabitant
    relation_words = _bands(settings, "relation_words")
    habit_words = _bands(settings, "habit_words")
    max_knowledge = int(settings.get("max_knowledge", 12))
    max_recent = int(settings.get("max_recent", 6))
    seen_types = {_id(o.type) for o in request.perception.objects}
    seen_objects = {_id(o.id) for o in request.perception.objects}

    def about_seen(entry: Any) -> bool:
        kind, subject = _id(entry.subject.kind), _id(entry.subject.id)
        return (kind == "type" and subject in seen_types) or (
            kind == "object" and subject in seen_objects
        )

    # Beliefs about what is in sight first, then the newest; stable order for snapshots.
    # A3149: a silent negative belief takes no place (it is left out before the cut).
    knowledge = sorted(
        worth_saying(inhabitant.knowledge, vocab.silent_when_false),
        key=lambda k: (not about_seen(k), -k.tick, _id(k.subject.id), _id(k.property)),
    )[:max_knowledge]
    summary = inhabitant.memory.summary.strip()
    recent = sorted(inhabitant.memory.recent, key=lambda e: -e.tick)[:max_recent]
    # A3215 (GWTL #54621): the life story is its own text - earlier names read anew.
    summary = inhabitant_text(summary, given_names(request.model_dump(mode="json")))
    memory_lines = [quote(summary)] if summary else []
    known = _names_seen(request)
    family = kin if kin is not None else _kin(request, settings)
    people_here = {_id(p.id) for p in request.perception.inhabitants}

    def person(ident: str) -> str | None:
        return person_words(ident, known, family, people_here)

    if knows_people(settings):
        # v29 (A3215, GWTL #54524): people and things in memories and habits by what this
        # inhabitant knows - never an id read as words ('person 'inh-0002'').

        def named(subject: Any) -> str:
            return subject_as_known(subject, settings, person, seen_objects)

    else:

        def named(subject: Any) -> str:
            return subject_name(subject, settings)

    # A3277 (GWTL #56559): an animal kind in a memory is told in the prompt's words, never by its
    # id ('sheep': the inhabitants have no word for animals, D763); without them as before.
    animal = _table_of(settings, "animals").get("kind")
    kind_words = _table_of(settings, "kind_words")  # v39 (A3319): kinds told in the prompt's words

    def about(subject: Any) -> str:
        if _id(subject.kind) == "type" and (told := kind_words.get(_id(subject.id))):
            return told
        if animal and _id(subject.kind) == "type" and _id(subject.id) in vocab.animal_kinds:
            return animal
        return named(subject)

    memory_lines += [
        f"- recently: {_humanize(_id(e.kind))}"
        + (f" ({about(e.about)})" if e.about is not None else "")
        for e in recent
    ]
    relations = {_id(r.other): r for r in inhabitant.relationships}
    people_lines: list[str] = []
    sign_words = _table_of(settings, "sign_words")
    asleep_word = _table_of(settings, "asleep").get("seen")  # v39 (A3327)
    for other in sorted(request.perception.inhabitants, key=lambda p: (p.distance_m, _id(p.id))):
        other_id = _id(other.id)
        relation = relations.get(other_id)
        tie = kin.get(other_id) if kin is not None else None
        if relation is None and tie is not None:
            feeling = ""  # v27 (A3204): family is never "a stranger to you"
        elif relation is None:
            feeling = "a stranger to you"
        else:
            feeling = (
                f"you like them {_word(relation_words, relation.affection)}, "
                f"trust them {_word(relation_words, relation.trust)}, "
                f"respect them {_word(relation_words, relation.respect)}"
            )
        # A3295: in the prompt's words (sign_words); a prompt without them shows the id's words
        seen = [sign_words.get(_id(c), _humanize(_id(c))) for c in other.visible_conditions or []]
        looks = f"; you notice: {', '.join(seen)}" if signs and seen else ""  # signs (B2543)
        # B9 (v5 fields, optional): the name this inhabitant knows, a child, someone lying still.
        label = _called_label(getattr(other, "called", None), tie, who, nickname)
        young = _id(getattr(other, "life_stage", None) or "") in {"baby", "toddler", "child"}
        if young and not (tie is not None and "child" in tie):
            label += " (a child)"
        if getattr(other, "lying_still", None):
            looks += "; lies still and does not answer"
        if asleep_word and getattr(other, "asleep", None):
            looks += f"; {asleep_word}"
        where = f"{other.distance_m:.1f} m away"
        people_lines.append(
            f"- {label} [{other_id}], {where}: {feeling}{looks}"
            if feeling
            else f"- {label} [{other_id}], {where}{looks}"
        )
    # v39 (A3322): one action reads the same as a habit and as an option
    own_words = (
        _table_of(settings, "action_descriptions") if settings.get("habits_own_words") else {}
    )

    def habit_action(action: str) -> str:
        own = own_words.get(action)
        return f"{_humanize(action)} ({own})" if own else _vocab_line(vocab, "action", action)

    habit_lines = [
        f"- {_word(habit_words, h.strength)}: {habit_action(_id(h.action))}"
        + (f" ({about(h.about)})" if h.about is not None else "")
        + (f" at {_humanize(_id(h.time_of_day))}" if h.time_of_day is not None else "")
        for h in sorted(inhabitant.habits, key=lambda h: (-h.strength, _id(h.action)))
    ]
    return {
        "memory": "\n".join(memory_lines) or "(you remember nothing special yet)",
        "knowledge": "\n".join(knowledge_line(k, settings, person, about) for k in knowledge)
        or "- (nothing yet beyond what you see)",
        "habits": "\n".join(habit_lines) or "- (no habits yet)",
        "people": "\n".join(people_lines) or "- (nobody)",
    }


def _felt_word(felt: float, comfort: str | None, settings: dict[str, Any]) -> str:
    """v38 (A3295, GWTL #57748): the word for the core's step, which knows this inhabitant's own
    zone ([settings.comfort_words]), or its stronger word below a felt temperature
    ([settings.comfort_stronger]). Without step or words: the limits of [settings.felt_words]."""
    said = _table_of(settings, "comfort_words").get(comfort or "")
    if said is None:
        return _word(_bands(settings, "felt_words"), felt)
    table: object = settings.get("comfort_stronger", {})
    raw = cast(dict[str, object], table).get(comfort or "") if isinstance(table, dict) else None
    if isinstance(raw, dict):
        stronger = cast(dict[str, Any], raw)
        if felt < float(stronger["below"]):
            return str(stronger["word"])
    return said


def _body(
    request: DecisionRequest,
    settings: dict[str, Any],
    called: Callable[[str], str | None] | None = None,
) -> str:
    """Prompt v3 (B2540/B2543): what you wear, how warm you feel, how you feel. Only beliefs and
    felt states, never the truth or the cause."""
    inhabitant = request.inhabitant
    lines: list[str] = []
    felt = inhabitant.felt_temperature_c
    if felt is not None:
        comfort = getattr(request.environment, "comfort", None)
        step = _id(comfort) if comfort is not None else None
        lines.append(f"- You feel {_felt_word(float(felt), step, settings)}.")
    # v16 (A1793, Marcel 15a 'Waten bei Kaelte'): the core sends wet and in_water; earlier
    # versions never said them. Words from the data ([settings.body_lines]); no line = not shown.
    body_raw: object = settings.get("body_lines")
    body_lines = cast(dict[str, str], body_raw) if isinstance(body_raw, dict) else {}
    env: Any = request.environment
    depth = _id(env.in_water) if getattr(env, "in_water", None) is not None else "none"
    if depth != "none" and f"in_water_{depth}" in body_lines:
        lines.append(f"- {body_lines[f'in_water_{depth}']}")
    if getattr(env, "wet", None) is True and "wet" in body_lines:
        lines.append(f"- {body_lines['wet']}")
    slots_raw: object = settings.get("slot_names", {})
    slots = cast(dict[str, str], slots_raw) if isinstance(slots_raw, dict) else {}
    if inhabitant.worn == []:  # sent and empty: wears nothing (absent = unknown, no line)
        lines.append("- You wear nothing.")
    named = _table_of(settings, "worn_words").get("named")  # v38: with its own name for it
    for item in inhabitant.worn or []:
        slot = _id(item.slot)
        thing = _humanize(_id(item.type_id))
        name = (called(_id(item.type_id)) if called and named else None) or ""
        if named and (name := name.replace('"', "").strip()):
            thing = Template(named).safe_substitute(thing=thing, name=name)
        believed = ", ".join(_humanize(_id(p)) for p in item.properties)
        lines.append(
            f"- You wear {thing} {slots.get(slot, slot)}"
            + (f" (you think it is {believed})" if believed else "")
        )
    severity = _bands(settings, "severity_words")
    # v22 (A3118): while the core asks about a feeling felt for the first time, that feeling has
    # no name here either - the prompt's word for it ([settings.unnamed_feeling]); without the
    # word as before.
    asked: Any = (
        getattr(request, "feeling", None)
        if _id(getattr(request, "occasion", None) or "") == "unknown_feeling"
        else None
    )
    unnamed = _table_of(settings, "unnamed_feeling").get("word")
    for cond in inhabitant.conditions or []:
        where = f" in the {_humanize(_id(cond.body_part))}" if cond.body_part is not None else ""
        name = _humanize(_id(cond.condition))
        if asked is not None and unnamed and _id(cond.condition) == _id(asked.condition):
            name = unnamed
        feeling = f"{_word(severity, cond.severity)} {name}"
        lines.append(f"- You feel {feeling}{where}.")
    return "\n".join(lines) or "- (nothing particular to notice)"


def life_part(template: PromptTemplate) -> bool:
    """v27 (A3204): whether the prompt has the block "Your life" - the setting ``life_part``, else
    with the B9 parts (v5)."""
    return bool(template.settings.get("life_part", b9_parts(template)))


def name_field(template: PromptTemplate) -> bool:
    """v27 (A3204): whether the answer may carry a name for name_person - the setting
    ``name_field``, else with the B9 parts (v5)."""
    return bool(template.settings.get("name_field", b9_parts(template)))


def offers_naming(request: DecisionRequest) -> bool:
    """Whether one of the options is name_person (giving one's own child a name, B9 R11)."""
    return any(_id(o.action) == NAME_PERSON for o in request.options)


def b9_parts(template: PromptTemplate) -> bool:
    """Whether the prompt has the B9 parts (life, family, customs, names, gossip): the prompt's
    setting ``b9_parts``, else from v5 on. v6 builds on v4 and switches them off."""
    value: object = template.settings.get("b9_parts", template.version >= 5)
    return bool(value)


def _environment(
    request: DecisionRequest,
    vocab: Vocabulary,
    air: bool = False,
    visibility_words: list[tuple[float, str]] | None = None,
) -> str:
    env = request.environment
    weather = ", ".join(_vocab_line(vocab, "weather", _id(w)) for w in env.weather)
    time_of_day = _vocab_line(vocab, "time_of_day", _id(env.time_of_day))
    # B2594 (v6): how far it sees now, only where the prompt has words for it.
    visibility = getattr(env, "visibility_m", None)
    sight: list[str] = []
    if visibility_words and visibility is not None:
        metres = float(visibility)
        sight.append(
            f"- How far you can see: {_word(visibility_words, metres)} (about {metres:.0f} m)"
        )
    return "\n".join(
        [
            f"- Time of day: {time_of_day}",
            f"- Air temperature: {env.temperature_c:.1f} degrees Celsius."
            if air  # v3: the felt temperature is under "Your body" (review GW1 #116)
            else f"- It feels like {env.temperature_c:.1f} degrees Celsius to you.",
            f"- Weather: {weather}",
            *sight,
        ]
    )


def _object_line(
    object_id: str,
    kind: str,
    distance: float,
    known: Sequence[Any],
    name: str | None = None,
    held: str | None = None,
    inside: str = "",
    own_work: str = "",
) -> str:
    """`inside` (v39, A3315) follows the distance, `own_work` (v39, A3322) comes after it; who
    built a thing is not told that it knows nothing about it."""
    if known:
        beliefs = "; ".join(
            f"{'is' if k.value else 'is not'} {_humanize(_id(k.property))} "
            f"(sure {k.confidence:.1f})"
            for k in sorted(known, key=lambda k: _id(k.property))
        )
        knowledge = f"you believe it {beliefs}"
    else:
        knowledge = "you know nothing about it yet"
    said = f' (you call it "{name}")' if name else ""
    where = held or f"{distance:.1f} m away{inside}"
    if own_work:
        where += f"; {own_work}"
        if not known:
            return f"- {_humanize(kind)} [{object_id}]{said}, {where}"
    return f"- {_humanize(kind)} [{object_id}]{said}, {where}: {knowledge}"


def _inside(
    request: DecisionRequest,
    thing: Any,
    settings: dict[str, Any],
    called: Callable[[str], str | None] | None,
) -> str:
    """v39 (A3315, D4922): the container standing there that the thing lies in, in the prompt's
    words ([settings.inside]); empty without words, in no container or out of the request."""
    line = _table_of(settings, "inside").get("line")
    container = getattr(thing, "inside", None)
    if line is None or container is None:
        return ""
    if all(_id(o.id) != _id(container) for o in request.perception.objects):
        return ""
    return Template(line).safe_substitute(container=_object_name(request, _id(container), called))


def _own_work(request: DecisionRequest, thing: Any, settings: dict[str, Any]) -> str:
    """v39 (A3322, D4921): what this inhabitant knows of a thing because it built it or helped -
    what for and whether it has tried it, only as far as the core says it. Words from the data
    ([settings.own_work], [settings.own_work_needs]); no advice to use it."""
    work: Any = getattr(thing, "own_work", None)
    words = _table_of(settings, "own_work")
    if work is None or not words:
        return ""
    if work.helped:
        told = words["helped"]
    else:
        told = words["built"]
        need = _table_of(settings, "own_work_needs").get(_id(work.for_need or ""))
        if need:
            told += Template(words["need"]).safe_substitute(need=need)
        elif work.for_idea:
            idea = inhabitant_text(work.for_idea, given_names(request.model_dump(mode="json")))
            told += Template(words["idea"]).safe_substitute(
                idea=" ".join(idea.replace('"', "").split())
            )
    return f"{told}; {words['not_tried']}" if work.tried is False else told


def _body_name(request: DecisionRequest, thing: Any, settings: dict[str, Any]) -> str:
    """v39 (A3319, D4952): who lies here, as this inhabitant calls them - by the rule for one in
    sight - else "someone"; never the kind's own name, which would tell of a death."""
    who = getattr(thing, "who", None)
    kin = _kin(request, settings) if settings.get("people_kin") else {}
    tie = kin.get(_id(who)) if who is not None else None
    return _called_label(getattr(thing, "called", None), tie, "someone", None)


def _body_line(request: DecisionRequest, thing: Any, settings: dict[str, Any]) -> str:
    """v39 (A3319): the line of one who lies still, as one sees it ([settings.lying_still]);
    empty for every other thing and without words."""
    words = _table_of(settings, "lying_still")
    if not words or not getattr(thing, "lying_still", None):
        return ""
    covered = f"; {words['covered']}" if thing.covered else ""
    name = _body_name(request, thing, settings)
    return f"- {name} [{_id(thing.id)}], {thing.distance_m:.1f} m away: {words['seen']}{covered}"


def _body_option(request: DecisionRequest, target: str, settings: dict[str, Any]) -> str | None:
    """v39 (A3319): an option aimed at one who lies still says so in the same words."""
    words = _table_of(settings, "lying_still")
    found = next((o for o in request.perception.objects if _id(o.id) == target), None)
    if not words or found is None or not getattr(found, "lying_still", None):
        return None
    covered = f"; {words['covered']}" if found.covered else ""
    return f"{_body_name(request, found, settings)} [{target}], who {words['seen']}{covered}"


def _drop_words(request: DecisionRequest, option: Any, settings: dict[str, Any]) -> str | None:
    """v39 (A3315, D4922): what putting this down means when a container is in the hand - with what
    is in it, pouring out what seeps away, or taking one thing out ([settings.drop_words]). None =
    the action's usual words."""
    words = _table_of(settings, "drop_words")
    if not words or _id(option.action) != "drop" or option.target is None:
        return None
    things = {_id(o.id): o for o in request.perception.objects}
    target = things.get(_id(option.target))
    held = _id(getattr(target, "held", None) or "")
    if held == "container":
        return words["pour_out" if getattr(target, "seeps", None) else "take_out"]
    # Only the core knows whether the contents stay (GWTL #59010); without it they lie beside it.
    if held == "hand" and getattr(target, "keeps_contents", None):
        return words["with_contents"]
    return None


def _option_line(
    request: DecisionRequest,
    vocab: Vocabulary,
    option: Any,
    called: Callable[[str], str | None] | None = None,
    locale: str | None = None,
    settings: dict[str, Any] | None = None,
) -> str:
    option_id = _id(option.option_id)
    if back := _remembered_place(option, called, settings or {}, locale):
        return f"- {option_id}: {back}"
    own = _drop_words(request, option, settings or {}) or _table_of(
        settings or {}, "action_descriptions"
    ).get(_id(option.action))
    # v23 (A3121): the prompt's own words for an action where it has them, else the vocabulary's
    action = (
        f"{_humanize(_id(option.action))} ({own})"
        if own
        else _vocab_line(vocab, "action", _id(option.action))
    )
    if option.target is None:
        return f"- {option_id}: {action}"
    what = (
        _animal_name(request, _id(option.target), settings or {})
        or _body_option(request, _id(option.target), settings or {})
        or _object_name(request, _id(option.target), called)
    )
    raw_partners: list[object] = list(getattr(option, "partners", None) or [])
    partners = [_object_name(request, _id(p), called) for p in raw_partners]
    together = f" with {', '.join(partners)}" if partners else ""
    about = _topic(getattr(option, "topic", None), called, locale) if locale else ""
    return f"- {option_id}: {action} -> {what}{together}{about}"


def _remembered_place(
    option: Any,
    called: Callable[[str], str | None] | None,
    settings: dict[str, Any],
    locale: str | None,
) -> str:
    """v36 (A3266, GWTL #57277): an option that goes to a remembered place, in one short line - what
    it saw there, how far, where, how long ago and at most ``max_beliefs`` things it believes of
    that kind, the surest first. Its memory and belief only; words from the data
    ([settings.remembered_place]), nothing about whether to go. Empty without the field or words."""
    place: Any = getattr(option, "remembered", None)
    words = _table_of(settings, "remembered_place")
    if place is None or "line" not in words:
        return ""
    kind = _id(place.type)
    label: object = getattr(place.label, locale, None) if place.label and locale else None
    name = str(label or (called(kind) if called else None) or "").replace('"', "").strip()
    beliefs = sorted(
        (k for k in place.known_properties if k.value),
        key=lambda k: (-k.confidence, _id(k.property)),
    )[: int(words.get("max_beliefs", "3"))]
    direction = _id(place.direction)
    return Template(words["line"]).safe_substitute(
        thing=_humanize(kind) + (f' ("{name}")' if name else ""),
        distance=_metres(place.distance_m),
        direction=_table_of(settings, "direction_words").get(direction, _humanize(direction)),
        ago=_ago(place.hours_ago, _table_of(settings, "farther")),
        believed=Template(words.get("believed", "")).safe_substitute(
            beliefs=", ".join(_humanize(_id(k.property)) for k in beliefs)
        )
        if beliefs
        else "",
    )


def _place(option: Any, settings: dict[str, Any], locale: str) -> str:
    """v17 (A1373, D827 R15): a build_site option's place - how far, and near what the builder
    knows (its own name); words from the data ([settings.place]), nothing about which is better."""
    words: object = settings.get("place")
    place: Any = getattr(option, "place", None)
    if place is None or not isinstance(words, dict):
        return ""
    table = {str(k): str(v) for k, v in cast(dict[object, object], words).items()}
    near: object = getattr(place.near, locale, None) if place.near is not None else None
    line = table["near"] if near else table["distance"]
    # Review GW3 #539: the name sits in quotes of the line - quotes of its own would double them.
    name = str(near or "").replace('"', "").strip()
    return line.replace("$distance", f"{place.distance_m:.0f}").replace("$near", name)


def _topic(topic: Any, called: Callable[[str], str | None] | None, locale: str) -> str:
    """v4+ (#156, D625): what a show/teach/warn option passes on - the inhabitant's own belief,
    with the thing's name in the player's language, so the thought can name it."""
    if topic is None:
        return ""
    kind = _id(topic.object_type)
    own: object = getattr(topic.name, locale, None) if topic.name is not None else None
    name = str(own) if own else (called(kind) if called else None)
    thing = f'"{name}" ({_humanize(kind)})' if name else _humanize(kind)
    belief = "is" if topic.value else "is not"
    return f"; about: {thing} - you believe it {belief} {_humanize(_id(topic.property))}"


def _animal_name(request: DecisionRequest, target: str, settings: dict[str, Any]) -> str | None:
    """v23 (A3121): an option aimed at an animal in sight - named as the animal block names it (no
    word for its kind, its id, how far, which way); None if the target is no animal in sight or the
    prompt has no words for it."""
    what = _table_of(settings, "animal_option").get("what")
    seen: Any = getattr(request.perception, "animals", None) or []
    found = next(
        (a for a in seen if getattr(a, "id", None) is not None and _id(a.id) == target), None
    )
    if what is None or found is None:
        return None
    directions = _table_of(settings, "direction_words")
    return Template(what).safe_substitute(
        id=target,
        distance=_metres(found.distance_m),
        direction=directions.get(_id(found.direction), _humanize(_id(found.direction))),
    )


def _object_name(
    request: DecisionRequest, object_id: str, called: Callable[[str], str | None] | None = None
) -> str:
    found = next((o for o in request.perception.objects if _id(o.id) == object_id), None)
    if found is None:
        return f"[{object_id}]"
    name = called(_id(found.type)) if called else None
    said = f' ("{name}")' if name else ""
    return f"{_humanize(_id(found.type))} [{object_id}]{said}"


def _proper(value: object) -> str | None:
    """A ProperName (pydantic root model or plain string), or None."""
    if value is None:
        return None
    root: object = getattr(value, "root", value)
    return str(root) if root else None


def _kin(request: DecisionRequest, settings: dict[str, Any]) -> dict[str, str]:
    """v27 (A3204, GWTL #54209): id -> the tie in words for each living family member.
    A3251: 'deceased' is what the inhabitant knows (the core), so a relative whose death it
    does not know of keeps its tie."""
    words = _table_of(settings, "kin_words")
    return {
        _id(t.other): words.get(_id(t.relation), _humanize(_id(t.relation)))
        for t in request.inhabitant.family or []
        if not t.deceased
    }


def _bounded_family(request: DecisionRequest, settings: dict[str, Any]) -> tuple[list[Any], int]:
    """v27 (A3204, GWTL #54209): at most ``max_family`` ties - partner, parents and a child offered
    for naming always, then the others in the core's order; returns the shown ties and how many
    are left out. Without the setting: all ties (v5 as before)."""
    ties = list(request.inhabitant.family or [])
    limit = settings.get("max_family")
    if not isinstance(limit, int) or len(ties) <= limit:
        return ties, 0
    to_name = {_id(o.target) for o in request.options if _id(o.action) == NAME_PERSON and o.target}

    def always(tie: Any) -> bool:
        return _id(tie.relation) in ("partner", "parent") or _id(tie.other) in to_name

    first = [t for t in ties if always(t)]
    rest = [t for t in ties if not always(t)]
    shown = first + rest[: max(0, limit - len(first))]
    order = {id(t): i for i, t in enumerate(ties)}
    shown.sort(key=lambda t: order[id(t)])
    return shown, len(ties) - len(shown)


def _names_seen(request: DecisionRequest) -> dict[str, str]:
    """id -> the proper name this inhabitant knows for people in sight (B9 R11)."""
    names: dict[str, str] = {}
    for other in request.perception.inhabitants:
        name = _proper(other.called.name) if other.called is not None else None
        if name:
            names[_id(other.id)] = name
    return names


def _life(
    request: DecisionRequest,
    settings: dict[str, Any],
    own_name: bool = True,
    label_words: Callable[[str, str | None], str] | None = None,
) -> str:
    """Prompt v5 (B9 R1/R4/R6/R17): life stage and age, family, reputation, grief. All optional.
    v27 (A3204): whether it was born here (a parent among its ties) when the prompt has
    ``origin_lines``; the own name unless the prompt shows it elsewhere (``own_name``);
    reputation and grief unless ``life_extras`` is false."""
    inhabitant = request.inhabitant
    stages = _table_of(settings, "life_stage_words")
    kin = _table_of(settings, "kin_words")
    origin = _table_of(settings, "origin_lines")
    names = _names_seen(request)
    lines: list[str] = []
    own = _proper(inhabitant.name)
    if own and own_name:  # W1698: so the inhabitant can introduce itself
        lines.append(f'- Your name is "{own}".')
    stage = _id(inhabitant.life_stage) if inhabitant.life_stage is not None else None
    if stage is not None or inhabitant.age_years is not None:
        who = stages.get(stage, _humanize(stage)) if stage is not None else "someone"
        years = f", {inhabitant.age_years} years old" if inhabitant.age_years is not None else ""
        lines.append(f"- You are {who}{years}.")
    if origin:
        born = any(_id(tie.relation) == "parent" for tie in inhabitant.family or [])
        line = origin.get("born_here" if born else "woke_up")
        if line:
            lines.append(f"- {line}")
    # v27 (A3204): a child the core offers to name has no name yet - said as a fact, only then.
    unnamed = str(settings.get("unnamed_child", ""))
    to_name = {_id(o.target) for o in request.options if _id(o.action) == NAME_PERSON and o.target}
    ties, left_out = _bounded_family(request, settings)
    for tie in ties:
        other, relation = _id(tie.other), _id(tie.relation)
        name = f'"{names[other]}"' if other in names else f"[{other}]"
        gone = " - has died" if tie.deceased else ""
        if unnamed and other in to_name and other not in names and not tie.deceased:
            gone = f" - {unnamed}"
        lines.append(f"- {kin.get(relation, _humanize(relation))}: {name}{gone}")
    more = str(settings.get("more_family", ""))
    if left_out and more:
        lines.append("- " + more.replace("$count", str(left_out)))
    # v33 (A3251, GWTL #56244/#56450): those it was close to and knows have died - the core's order
    # (closest first), at most departed_prompt_max; a name only if it knew one, never an id or how.
    # GWTL #56614 (1): no name but its own label -> the label as a nickname (the words of the
    # nickname prompts); 'whose name you never knew' only when both are missing.
    line, nameless = (
        str(settings.get("departed_line", "")),
        str(settings.get("departed_nameless", "")),
    )
    labelled = str(settings.get("departed_labelled", ""))
    for gone_one in (
        (request.departed or [])[: int(settings.get("departed_prompt_max", 0))] if line else []
    ):
        called = gone_one.called
        known = _proper(called.name) if called is not None else None
        feature = getattr(called, "label", None) if called is not None else None
        sex = getattr(called, "sex", None) if called is not None else None
        if known:
            text = line.replace("$name", f'"{known}"')
        elif feature is not None and labelled and label_words is not None:
            words = label_words(_id(feature), _id(sex) if sex else None)
            text = labelled.replace("$label", f'"{words}"')
        else:
            text = nameless
        if text:
            lines.append(f"- {text}")
    if not bool(settings.get("life_extras", True)):
        # v27 (A3204): only life stage, origin and family - reputation comes with gossip (v5).
        return "\n".join(lines) or "- (nothing particular)"
    if inhabitant.reputation is not None:
        how = _word(_bands(settings, "relation_words"), float(inhabitant.reputation))
        lines.append(f"- Others think {how} well of you.")
    severity = _bands(settings, "severity_words")
    for loss in inhabitant.grief or []:
        other = _id(loss.about)
        name = f'"{names[other]}"' if other in names else f"[{other}]"
        lines.append(f"- You miss {name} ({_word(severity, float(loss.strength))} sadness).")
    return "\n".join(lines) or "- (nothing particular)"


def _culture(request: DecisionRequest, settings: dict[str, Any], locale: str) -> str:
    """Prompt v5 (B9 R18/R19/R21): the settlement's sayings and the customs and beliefs known."""
    inhabitant = request.inhabitant
    kinds = _table_of(settings, "culture_words")
    lines: list[str] = []
    keep = given_names(request.model_dump(mode="json"))  # A3215: the people's own texts
    sayings = inhabitant.settlement.sayings if inhabitant.settlement is not None else []
    for saying in sayings:
        lines.append(f'- a saying of your people: "{inhabitant_text(_in(saying, locale), keep)}"')
    for entry in inhabitant.culture or []:
        kind = _id(entry.kind)
        what = kinds.get(kind, _humanize(kind))
        said = inhabitant_text(_in(entry.text, locale), keep)
        lines.append(f'- {what}: "{said}" (sure {float(entry.sure):.1f})')
    return "\n".join(lines) or "- (no customs yet)"


def _in(text: Any, locale: str) -> str:
    """A LocalizedName in the player's language (DE/EN), English as the fallback."""
    value: object = getattr(text, locale, None) or getattr(text, "en", "")
    return str(value)


def _table_of(settings: dict[str, Any], key: str) -> dict[str, str]:
    raw: object = settings.get(key, {})
    if not isinstance(raw, dict):
        return {}
    return {str(k): str(v) for k, v in cast(dict[object, object], raw).items()}
