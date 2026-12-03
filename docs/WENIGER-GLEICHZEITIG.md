# Life – Auftrag „Weniger gleichzeitig“

3. Dezember 2026, Peter Gneuß. Umgesetzt in 0.34.0.

Life hält zu viele Dinge gleichzeitig offen. Dieser Auftrag baut Life so um, dass höchstens drei Projekte aktiv sind und Life beim Abschließen hilft.

## Worum es geht

Neues zieht Peter stark an, Interesse steuert seine Aufmerksamkeit, und ab etwa 80 % verliert ein Projekt seinen Reiz. Life soll dieses Muster auffangen. Bis 0.33 hat Life es gespiegelt.

Befund im Stand 0.33.1:

- Life selbst ist gewuchert: von 0.6 bis 0.33 in vier Wochen auf 35 Zeilen in „Was läuft“.
- Die Challenge lief mit sechs Standards parallel, dazu fünf Leben-Aufgaben am Tag.
- Die Saison erlaubte ein Ziel pro Bereich, also bis zu sechs Ziele gleichzeitig.
- Projekte kannte Life nur als Kategorie eines Eintrags, ohne Status, Obergrenze oder Übersicht.

Dazu kommen Niklas Steenfatts sechs Prinzipien aus seinem Video zu Quest: nach Tag planen statt nach Stunde und nur die laufende Aufgabe sehen, Zeit messen, Done-Liste statt To-do-Liste, Reflexion als Ritual, Input-Ziele statt Output-Ziele, vertikale Kohärenz. Und das Hick'sche Gesetz: Jede zusätzliche Wahl verlängert die Entscheidung.

## Ziel

Peter öffnet Life und sieht oben den Engpass, darunter höchstens drei aktive Projekte und genau eine Aufgabe. Alles andere steht sichtbar auf „Geparkt“ oder „Irgendwann“. Maßstab: Life sorgt dafür, dass Peter mehr abschließt. Neue Funktionen zählen nur, wenn sie dazu beitragen.

## Feste Regeln

1. Höchstens drei aktive Projekte. Die Grenze ist hart. Ein viertes geht nur per Tausch.
2. Neue Ideen landen in „Irgendwann“. Die 72-Stunden-Sperre bleibt. Aktiviert wird eine Idee nur im Wochenrückblick.
3. Ein Engpass, ein Hauptziel. Die Saison hat ein Hauptziel und höchstens zwei weitere Ziele, die Challenge höchstens drei Standards.
4. Funktionsstopp für neue Bereiche, bis dieser Auftrag fertig ist. Reparaturen und Sicherheit gehen immer.
5. Nichts geht verloren. Geparkte Projekte und alte Daten bleiben in der Datenbank.
6. Fragen in Life sind klickbar, mit einem Feld für eigene Worte.

## Peters Entscheidungen (3.12.2026)

| Frage | Entscheidung |
|---|---|
| Heute | Richtung B „Nur das Jetzt“: eine Aufgabe mit Stoppuhr |
| Ziel pro Projekt | Stunden pro Woche, Prozent nur als Schätzung im Wochenrückblick |
| Laufende Challenge | sofort beenden, Daten bleiben |
| Grenze | hart |
| Welche drei Projekte | aus dem Engpass ableiten, Claude schlägt vor, Peter bestätigt |
| Module | alle bleiben an |
| Vorgehen | alles in einem Update |

## Was gebaut ist (0.34.0)

1. Projekte als eigene Einheit (Tabelle `projekte`, Plan → Projekte, Vorschläge aus dem Engpass).
2. Grenze und Tausch, auch für den Coach (`projekt_parken`, `projekt_aktivieren`).
3. Projekt-Check im Wochenrückblick mit reifen Ideen.
4. Hilfe beim Abschließen: 80-%-Frage, Stillstand nach zehn Tagen, Fertig-Moment.
5. Muster-Melder im Coach: Neue-Idee-Brille, Aufschieben, Zeitblindheit, Hyperfokus.
6. Heute „Nur das Jetzt“ mit Stoppuhr, Warteschlange und Erledigt mit Zeit.

Offen: Schalter pro Modul (Peter will vorerst alles an), Blatt „Neue Idee“ beim Festhalten, Fertig als Eintrag im Kompass.

## Fertig, wenn …

- [x] Life zeigt nie mehr als drei aktive Projekte, auch nicht über den Coach.
- [x] Ein Test prüft, dass ein viertes Projekt ohne Tausch abgelehnt wird.
- [x] Aufgaben geparkter Projekte tauchen in „Jetzt“ und „Diese Woche“ nicht auf.
- [x] Der Wochenrückblick enthält den Projekt-Check und die reifen Ideen aus „Irgendwann“.
- [x] Saison und Challenge lassen höchstens ein Hauptziel plus zwei Ziele beziehungsweise drei Standards zu.
- [x] Heute hat drei Blöcke im Standard.
