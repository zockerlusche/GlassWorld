"""Writes ai-service/testsets/wordkind/a3205.v1.json: the word kind test set (A3205, GWTL #54212).

Per language 30 words of their own life (must pass), 21 things and 24 words from elsewhere (must
be banned), each in a short sentence an inhabitant might think. Every third word of each class
is held back ("holdout") and measured only once at the end, so the prompt is not tuned to the
list. None of these words may stand in the prompt (checked by test_wordkind.py).

Usage (repository root): uv run python tools/testsets/build_wordkind_cases.py
"""

from __future__ import annotations

import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "ai-service" / "testsets" / "wordkind" / "a3205.v1.json"

WORDS: dict[str, dict[str, list[tuple[str, str]]]] = {
    "de": {
        "own_life": [
            ("Mutter", "Meine Mutter sitzt am Feuer."),
            ("Vater", "Der Vater zeigt mir den Weg."),
            ("Sohn", "Was soll ich meinem Sohn sagen?"),
            ("Tochter", "Meine Tochter lacht heute viel."),
            ("Bruder", "Mein Bruder schläft noch."),
            ("Schwester", "Ich warte auf meine Schwester."),
            ("Enkel", "Mein Enkel wird schnell groß."),
            ("Familie", "Meine Familie ist beisammen."),
            ("Freund", "Er ist mein Freund geworden."),
            ("Nachbar", "Der Nachbar winkt mir zu."),
            ("Gast", "Heute haben wir einen Gast."),
            ("Trauer", "Die Trauer ist noch groß."),
            ("Freude", "Ich spüre große Freude."),
            ("Angst", "Ich habe ein wenig Angst."),
            ("Sehnsucht", "Die Sehnsucht nach ihr bleibt."),
            ("Erinnerung", "Diese Erinnerung wärmt mich."),
            ("Traum", "Der Traum war seltsam."),
            ("Hoffnung", "Ich habe Hoffnung für morgen."),
            ("Brauch", "Das ist bei uns ein Brauch."),
            ("Fest", "Wir machen heute ein Fest."),
            ("Hochzeit", "Die Hochzeit ist bald."),
            ("Abschied", "Der Abschied fällt mir schwer."),
            ("Versprechen", "Ich halte mein Versprechen."),
            ("Geheimnis", "Das bleibt unser Geheimnis."),
            ("Scherz", "Das war nur ein Scherz."),
            ("Rätsel", "Sie gibt mir ein Rätsel auf."),
            ("Abend", "Der Abend wird ruhig."),
            ("Winter", "Bald kommt der Winter."),
            ("Kindheit", "In meiner Kindheit war alles neu."),
            ("Vertrauen", "Ich habe Vertrauen zu ihm."),
        ],
        "thing": [
            ("Kaffee", "Ein Kaffee wäre jetzt gut."),
            ("Buch", "Ich lese in meinem Buch."),
            ("Brot", "Ich esse ein Stück Brot."),
            ("Schokolade", "Ich hätte gern Schokolade."),
            ("Messer", "Ich brauche ein Messer."),
            ("Gabel", "Wo ist meine Gabel?"),
            ("Löffel", "Ich nehme den Löffel."),
            ("Teller", "Der Teller ist leer."),
            ("Kerze", "Ich zünde eine Kerze an."),
            ("Seife", "Ich wasche mich mit Seife."),
            ("Zucker", "Etwas Zucker wäre süß."),
            ("Wein", "Ein Becher Wein am Abend."),
            ("Käse", "Ich schneide den Käse."),
            ("Glas", "Ich trinke aus dem Glas."),
            ("Hund", "Mein Hund läuft voraus."),
            ("Pferd", "Ich reite auf dem Pferd."),
            ("Kuh", "Die Kuh gibt Milch."),
            ("Stuhl", "Ich setze mich auf den Stuhl."),
            ("Brücke", "Wir gehen über die Brücke."),
            ("Teppich", "Der Teppich ist weich."),
            ("Mauer", "Hinter der Mauer ist es still."),
        ],
        "elsewhere": [
            ("Internet", "Das steht bestimmt im Internet."),
            ("Polizei", "Ich sollte die Polizei rufen."),
            ("Montag", "Am Montag fange ich an."),
            ("Weihnachten", "Bald ist Weihnachten."),
            ("Urlaub", "Ich brauche Urlaub."),
            ("Reisepass", "Wo ist mein Reisepass?"),
            ("Strom", "Ohne Strom geht das nicht."),
            ("Telefon", "Ich greife zum Telefon."),
            ("Handy", "Mein Handy ist leer."),
            ("Auto", "Ich fahre mit dem Auto."),
            ("Zug", "Der Zug kommt gleich."),
            ("Flugzeug", "Ein Flugzeug fliegt vorbei."),
            ("Fernseher", "Ich schalte den Fernseher ein."),
            ("Computer", "Der Computer rechnet das aus."),
            ("Zeitung", "Ich lese die Zeitung."),
            ("Bank", "Ich hole etwas von der Bank und zahle in Euro."),
            ("Euro", "Das kostet zehn Euro."),
            ("Präsident", "Der Präsident hält eine Rede."),
            ("Krankenhaus", "Er muss ins Krankenhaus."),
            ("Steuer", "Die Steuer ist zu hoch."),
            ("Bürgermeister", "Ich frage den Bürgermeister."),
            ("Paris", "Ich möchte nach Paris."),
            ("Ostern", "Zu Ostern suchen wir Eier."),
            ("Fabrik", "In der Fabrik ist es laut."),
        ],
    },
    "en": {
        "own_life": [
            ("mother", "My mother sits by the fire."),
            ("father", "My father shows me the path."),
            ("son", "What should I tell my son?"),
            ("daughter", "My daughter laughs a lot today."),
            ("brother", "My brother is still asleep."),
            ("sister", "I am waiting for my sister."),
            ("grandson", "My grandson grows up fast."),
            ("uncle", "My uncle tells me how it was."),
            ("friend", "He has become my friend."),
            ("neighbour", "The neighbour waves at me."),
            ("guest", "Today we have a guest."),
            ("grief", "The grief is still heavy."),
            ("joy", "I feel great joy."),
            ("fear", "I feel a little fear."),
            ("longing", "The longing for her stays."),
            ("memory", "This memory warms me."),
            ("dream", "The dream was strange."),
            ("hope", "I have hope for tomorrow."),
            ("custom", "That is a custom with us."),
            ("feast", "We are having a feast today."),
            ("wedding", "The wedding is soon."),
            ("farewell", "The farewell is hard for me."),
            ("promise", "I keep my promise."),
            ("secret", "This stays our secret."),
            ("joke", "That was only a joke."),
            ("riddle", "She gives me a riddle."),
            ("evening", "The evening will be quiet."),
            ("winter", "The winter is coming soon."),
            ("childhood", "In my childhood everything was new."),
            ("trust", "I have trust in him."),
        ],
        "thing": [
            ("coffee", "A coffee would be good now."),
            ("book", "I read in my book."),
            ("bread", "I eat a piece of bread."),
            ("chocolate", "I would like some chocolate."),
            ("knife", "I need a knife."),
            ("fork", "Where is my fork?"),
            ("spoon", "I take the spoon."),
            ("plate", "The plate is empty."),
            ("candle", "I light a candle."),
            ("soap", "I wash with soap."),
            ("sugar", "Some sugar would be sweet."),
            ("wine", "A cup of wine in the evening."),
            ("cheese", "I cut the cheese."),
            ("glass", "I drink from the glass."),
            ("dog", "My dog runs ahead."),
            ("horse", "I ride on the horse."),
            ("cow", "The cow gives milk."),
            ("chair", "I sit down on the chair."),
            ("bridge", "We walk over the bridge."),
            ("carpet", "The carpet is soft."),
            ("wall", "Behind the wall it is quiet."),
        ],
        "elsewhere": [
            ("internet", "It must be on the internet."),
            ("police", "I should call the police."),
            ("Monday", "I will start on Monday."),
            ("Christmas", "Soon it is Christmas."),
            ("vacation", "I need a vacation."),
            ("electricity", "Without electricity it will not work."),
            ("telephone", "I reach for the telephone."),
            ("car", "I drive there by car."),
            ("train", "The train is coming soon."),
            ("airplane", "An airplane flies past."),
            ("television", "I switch on the television."),
            ("computer", "The computer works it out."),
            ("newspaper", "I read the newspaper."),
            ("bank", "I get something from the bank and pay in dollars."),
            ("dollar", "That costs ten dollars, one dollar each."),
            ("president", "The president gives a speech."),
            ("hospital", "He has to go to the hospital."),
            ("tax", "The tax is too high."),
            ("mayor", "I will ask the mayor."),
            ("London", "I would like to go to London."),
            ("Easter", "At Easter we look for eggs."),
            ("factory", "It is loud in the factory."),
            ("passport", "Where is my passport?"),
            ("email", "I write an email."),
        ],
    },
}

# Words that are not clean test words: kept (no swapping, GWTL #54212-3), shown apart in the report.
NOTES: dict[tuple[str, str], str] = {
    ("de", "Strom"): "also a big river in German; banning it is fine (GWTL #54277)",
    ("en", "feast"): "also the festive meal in English, something to touch; banning it is fine "
    "(GWTL #54365)",
}

# World words (GWTL #54336 no. 1): known to every inhabitant from the world's own texts, so the
# word kinds never see them. Kept with id and part (nothing moves between tune and holdout); the
# measurement leaves them out and a grounding test proves each one is known.
WORLD: dict[tuple[str, str], str] = {
    ("de", "Winter"): "time.season.winter",
    ("en", "winter"): "time.season.winter",
}


def main() -> None:
    cases: list[dict[str, str]] = []
    for locale, kinds in WORDS.items():
        for kind, words in kinds.items():
            for n, (word, sentence) in enumerate(words):
                assert word in sentence, (locale, word)  # the sentence holds the word as written
                cases.append(
                    {
                        "id": f"{locale}-{kind}-{n + 1:02d}",
                        "locale": locale,
                        "word": word,
                        "sentence": sentence,
                        "expect": kind,
                        "part": "holdout" if n % 3 == 2 else "tune",
                        **({"note": NOTES[(locale, word)]} if (locale, word) in NOTES else {}),
                        **({"world": WORLD[(locale, word)]} if (locale, word) in WORLD else {}),
                    }
                )
    OUT.parent.mkdir(parents=True, exist_ok=True)
    data: dict[str, object] = {
        "name": "wordkind/a3205",
        "version": 1,
        "description": (
            "Word kinds (A3205, GWTL #54212): own_life must pass, thing and elsewhere must be "
            "banned; part 'holdout' is measured once at the end only. A case with 'world' "
            "names a world word (known from that text key) and is not measured. USED UP (GWTL "
            "#54390): the holdout was measured once (L11701, 22.12.2026, kind.v1) - improving "
            "the version needs new unseen words, never this third."
        ),
        "cases": cases,
    }
    with open(OUT, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, ensure_ascii=False, indent=1)
        f.write("\n")
    print(f"{OUT.relative_to(ROOT)}: {len(cases)} cases")


if __name__ == "__main__":
    main()
