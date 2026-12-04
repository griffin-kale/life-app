# Life – Regeln für die Arbeit am Projekt

Stand, Entscheidungen und Fahrplan stehen in `docs/UEBERGABE.md`. Die Datei bei jeder Stufe aktuell halten.

Life ist eine App der Griffin & Kale GmbH, gebaut zuerst für Peter persönlich: Gedanken, Aufgaben, Zitate, Videos und Bücher festhalten, von Claude einordnen und priorisieren lassen, daraus lernen. Ein Nutzer, Bedienung vor allem auf dem iPhone. Später eine Familienversion und vielleicht ein Produkt.

## Feste Grenzen (nie verhandeln)

1. **Daten bleiben in Deutschland, Claude bekommt nur Pseudonyme.** Server bei Hetzner (Nürnberg/Falkenstein). Claude läuft über die Anthropic-API (Entscheidung Peter, 25.10.2026, statt Bedrock). Jeder Aufruf geht durch `askJson` in `lib/claude.ts` und damit durch `lib/pseudonym.ts`: Namen von Personen, Firmen und Orten, E-Mails, Telefonnummern und IBANs gehen nur als Platzhalter raus. Gesundheitswerte (Schlaf, Puls, Training) gehen nur zusammengefasst raus, ohne Datum und Uhrzeit. Prompts nennen nur den Wochentag, Fristen relativ („morgen“, „in 3 Tagen“, `fristRelativ` in `lib/zeit.ts`). Kalendertitel laufen durch `schutzTitel` (`lib/kalender-regeln.ts`): Gesundheit, Behörden, Geld werden „Termin privat“, unbekannte Namen nach „mit/bei“ werden „jemandem“. Bons schneidet Peter im Browser zu, bevor sie rausgehen (`app/bon-zuschnitt.tsx`). Nie direkt am Pseudonymisieren vorbei aufrufen. Keine weiteren Dienste, die Einträge sehen. Open Food Facts bekommt nur Barcode-Nummern.
2. **Keine externen Ressourcen.** Keine Fonts, Skripte, Bilder, Analytics oder CDNs von außen, keine Links nach außen in der Oberfläche (außer der Quelle eines Eintrags, die Peter selbst festgehalten hat). Schriften liegen im Projekt.
3. **Life gehört der Griffin & Kale GmbH.** Repo (`griffin-kale/life-app`), Server und Verträge mit Hetzner und Anthropic laufen über die Firma, damit Life später auch als Produkt vertrieben werden kann. Life ist trotzdem keine EHRENBEHÖRDE-Marke: Die Farben folgen ab 0.38 Peters Farbtyp „kalter Sommer“ mit weichem Navy als Schrift und einem kühlen Lamy-Rot als einzigem Akzent (siehe Design unten), das EB-Royalblau `#3338CC` kommt nicht vor.
4. **Peters Einträge sind privat.** Sie liegen nur in der Datenbank auf dem Server, nie im Repo, in Tests, Logs, Screenshots im Pull Request oder Fehlermeldungen. Testdaten sind erfunden.
5. **Geheimnisse nie ins Repo und nie in den Chat.** Schlüssel trägt Peter selbst auf dem Server in `/opt/life/deploy/.env` ein. `.env` ist in `.gitignore`. Ausnahme ab 0.34.1 (Peter, 4.12.2026): den Claude-Schlüssel trägt Peter unter Einstellungen ein, nur mit Passwort plus Code oder frischer Bestätigung; Life prüft ihn bei Anthropic und speichert ihn mit `ENCRYPTION_KEY` verschlüsselt (`lib/claude-schluessel.ts`). Er geht nie zurück an den Browser, nur die letzten vier Zeichen. Der Schlüssel aus Life gilt vor dem aus der `.env`.
6. **Darstellung folgt dem Gerät (ab 0.38, Peter 4.12.2026).** Standard ist „Wie das iPhone“, Hell und Dunkel wählt man in den Einstellungen (Cookie `life-thema`, `lib/thema.ts`). Farben nur über die Tokens in `app/globals.css`, nie als feste Werte in Komponenten. Die gültigen Werte stehen im Block „0.38 Kalter Sommer“ am Ende der Datei und überschreiben die älteren Sätze oben. Ausnahme: Verlaufskarten (Coach, Ruhe), die laufende Ruhe-Sitzung und Deep Work bleiben in beiden Modi dunkel.

## Skills, die bei der Arbeit gelten

| Wann | Skill |
|---|---|
| Jede Änderung am Code | `git-workflow-and-versioning` |
| Eingaben, Anmeldung, Datenbank, Links abrufen, Claude-Aufrufe, neue Abhängigkeiten, personenbezogene Daten | `security-and-hardening` |
| CI ändern, Release, Deployment | `ci-cd-and-launch` |
| Oberfläche | `apple-design`, `frontend-design` |
| Immer | `karpathy-guidelines` – mit einer Ausnahme: Sicherheitslücken im angefassten Code werden behoben, auch wenn sie „daneben“ liegen |

## Ablauf jeder Änderung

1. Eigener Zweig von `main`: `feature/…`, `fix/…`, `chore/…`.
2. Kleine Commits, Nachricht im Format `typ: kurz und warum` (feat, fix, refactor, test, docs, chore, ci).
3. Vor jedem Commit: `npm run typecheck`, `npm run test:unit`. Vor dem Pull Request zusätzlich `npm run build && npm run test:e2e`.
4. Pull Request mit Screenshots auf 390 px Breite, Eintrag in `CHANGELOG.md` im selben PR, Version in `package.json` nach SemVer.
5. CI muss grün sein. Peter gibt mit „Merge“ frei.
6. Release: Tag `vX.Y.Z` auf `main`. GitHub baut das Paket. Aufspielen mit `bash deploy/deploy.sh <server-ip> vX.Y.Z`, zurück mit der vorherigen Version.

## Technische Regeln

- **Zeit:** Datum und Uhrzeit in Berlin nur über `lib/zeit.ts` (`heuteBerlin`, `jetztBerlin`, `tagesbeginn`), nie feste Versätze wie `+01:00` und nie `getDay()` oder `getHours()` auf dem Server.
- **Datenbank:** Änderungen nur additiv. Neues kommt ab 0.24 als nummerierter Schritt ans Ende von `MIGRATIONEN` in `lib/migrationen.ts` (eigene Transaktion, `schema_version`, Sperre gegen zwei Instanzen). Schritte nie ändern oder umnummerieren. Das Grundschema in `lib/db.ts` bleibt stehen. Spalten erst entfernen, wenn eine ältere Version sie nicht mehr braucht, und nie im selben Release.
- **Abruf fremder URLs nur über `lib/safefetch.ts`.** Nie direkt `fetch` mit einer Adresse aus einem Eintrag.
- **Zwei Riegel:** Die Middleware prüft die Signatur der Sitzung und die Herkunft (`Origin`) jeder schreibenden Anfrage. Jede API-Route beginnt zusätzlich mit `const { aus, uid } = await mitNutzer(); if (aus) return aus;` (`lib/sitzung.ts`, prüft gegen die Tabelle `sitzungen` und liefert den Menschen der Sitzung). Routen ohne Bezug zu einem Menschen dürfen `ohneSitzung()` nehmen. `tests/unit/riegel.test.ts` prüft das für jede Route.
- **Neue offene Endpunkte** (ohne Sitzung) bekommen `begrenzt()` aus `lib/ratelimit.ts` und kommen als genauer Pfad (kein Präfix) in `OPEN` in `middleware.ts`, nur nach Rückfrage.
- **Fehlermeldungen:** An die Oberfläche und in die Datenbank gehen nur eigene Texte (`oeffentlich()` und `Hinweis` aus `lib/fehler.ts`), nie Texte aus Bibliotheken oder fremden Diensten.
- **Der Coach ändert nur über geprüfte Aktionen** (`lib/coach-aktion.ts`): feste Liste, Life führt aus und bestätigt selbst. Neue Aktionen nur mit Prüfung und Test, nie freie SQL- oder Feldnamen von Claude. Sein Gedächtnis ist nur der Merkzettel (`coach_merken`, ab 0.29), für Peter unter Einstellungen sichtbar und löschbar, dazu das Gespräch der letzten sieben Tage.
- **Modelle:** Haiku (`MODEL_FAST`) zum Einordnen, Sonnet (`MODEL`) als Standard, Opus (`MODEL_DEEP`, `askJsonTief`) nur für entscheidende Momente und wenn Peter im Coach „Expertenmeinung“ drückt (ab 0.29).
- **Claude-Antworten sind unsichere Eingaben.** Immer gegen feste Listen prüfen (siehe `lib/enrich.ts`, `lib/priorisieren.ts`), nie als HTML ausgeben, kein `dangerouslySetInnerHTML`.
- **Abhängigkeiten:** neue nur nach Prüfung (Herkunft, Pflege, Alter, Installationsskripte). `.npmrc` verbietet Installationsskripte.
- **CSP** in `middleware.ts` (pro Anfrage eine Nonce, `'strict-dynamic'`, kein `'unsafe-inline'` für Skripte) nur verschärfen, nie lockern. Freigegebene Ausnahmen (Peter, 25.10.2026): Kamera für Barcode und Essensfoto (`camera=(self)`), `worker-src 'self'` für den Service Worker der Mitteilungen, `blob:` für Bilder und Video. `/sw.js` ist offen, weil iOS die Datei auch nach Ablauf der Sitzung lädt.
- **Feste Fremddienste** (kein Eintragstext, kein Name): WHOOP (`lib/whoop.ts`, OAuth), Open Food Facts (nur Barcode-Nummer), Push-Dienste von Apple und Co. (Inhalt verschlüsselt), GitHub-Issues für Rückmeldungen (Namen als Platzhalter), iCloud CalDAV nur lesend (`lib/caldav.ts`, nur `caldav.icloud.com`, Zugang aus der .env). YouTube oEmbed nur mit der Video-ID (`lib/youtube.ts`, Peter 26.10.2026), ohne Zeitmarken und Tracking-Parameter.
- **Eine Bereichsliste (ab 0.33):** Arbeit, Körper, Ruhe, Menschen, Geld, Zeit, in dieser Reihenfolge und mit diesen Wörtern, aus `lib/bereiche.ts`. Die Schlüssel bleiben `geschaeft`, `koerper`, `mental`, `sozial`, `geld`, `zeit`. Regel-Dateien ohne Datenbank führen die Namen ohne Import, `tests/unit/bereiche.test.ts` prüft die Gleichheit. Nie wieder „Geschäft“, „Sozial“, „Mental“ oder „Konten“ in der Oberfläche.
- **Saison hat zwei Formate (ab 0.33):** Ziele (zwölf Wochen, Tabellen `saisons`, `saison_ziele`, `saison_hebel`) und Challenge (Tage mit Standards, Tabellen `hunderter*`, Format über `formatAus`/`pruefeFormat` in `lib/hunderter-regeln.ts`). Läuft eine Challenge, liest der Coach sie statt der Ziele. Standards kommen immer aus der Challenge, nie fest aus dem Code.
- **Wörter in der Oberfläche (MAYA, ab 0.33):** Fokus (nicht Deep Work), Routinen (nicht Hebel), Irgendwann (nicht Parkplatz), Morgen-Check-in, Abend-Check-in, Wochenrückblick, Kompass, Standort-Check, „Was der Coach weiß“, Lebensbereiche. Heute zeigt im Standard höchstens fünf Blöcke. Neues kommt eine Ebene tiefer, bevor es auf Heute darf.
- **Weniger gleichzeitig (ab 0.34, `docs/WENIGER-GLEICHZEITIG.md`):** höchstens drei aktive Projekte, die Grenze ist hart und wird in `lib/projekte.ts` in einer Transaktion geprüft (`anlegen`, `aendern`, `tauschen`), nie daran vorbei schreiben. Ziel pro Projekt sind Stunden pro Woche. Ab 0.35 gelten sechs Regeln für die Oberfläche (Peter, 4.12.2026): ein Rahmen (Kopfleiste oben, auf dem iPhone die Leiste unten), Seitentitel links oben (ab 0.38 in der Systemschrift, groß und leicht, Fraunces entfällt), eine Akzentfarbe (`--akzent`), ein gefüllter Knopf pro Bildschirm, dieselbe Aufgabenzeile (`.az` in `app/jetzt.tsx`) überall, Übersicht und Fokus getrennt. Heute ist die Übersicht, der Fokus ein eigener Bildschirm mit Projekt, Aufgabe, Zeit, Pause und Abzeichnen. Neues kommt nie in den Fokus und nicht in den Rahmen. Neue Challenges höchstens drei Standards, neue Saisons höchstens drei Ziele. Kein neues Modul, bevor Peter es freigibt.
- **Design kalter Sommer (ab 0.38, Peter 4.12.2026, Vorlage Artefakt „Life Prototyp“):** Grund kühles Blaugrau (`#E8EBF0`, dunkel `#121621`), Flächen weiches Weiß (`#F7F8FA`, dunkel `#1B202C`) ohne Rahmen und mit großen Radien, Schrift weiches Navy (`#1D2A45`, dunkel `#E3E7EE`). Einziger Akzent ist das kühle Lamy-Rot (`--akzent`, `#D40A3C`, dunkel `#FF3D62`), nur für „Jetzt“, den laufenden Wert und den einen gefüllten Knopf. Keine warmen Töne wie Beige, Creme oder Orange. Systemschrift überall, Zahlen und Titel groß und leicht. Leiste auf dem iPhone: Suche · Kapsel mit Heute, Plan, Leben · Festhalten. Auf iPad und Mac dieselbe Kapsel oben in der Kopfleiste. Das Logbuch hat keinen Tab mehr, es öffnet sich über die Suche. Dunkle Flächen (Coach, Saison, Standort-Check, Hinweise) sind ab 0.40 flaches Navy (`--hero-flaeche`) ohne Verlauf, Schein und Gold, Hervorhebungen darauf in `--hero-glanz`. Der Fokus-Bildschirm ist fast schwarz (`--fokus-grund`). Kleine Überschriften in normaler Schreibung, keine gesperrten Versalien. Nur die Ruhe-Karten behalten ihren kühlen Verlauf.
- **Einrichten und Lebenslinie (ab 0.39, Peter 4.12.2026):** `/einrichten` führt einmal durch alles, eine Frage pro Bildschirm, ohne Leiste: Lebenslinie (20 Jahre, 5 Jahre, Jahr, Saison, Woche, je Ziel und optional Arbeit), Standort (fünf Lebensbereiche, fünf Stufen zum Antippen, gespeichert als Baseline auf 1 bis 10), Engpass (ein Bereich plus Satz, als Zeile im Kontext), private Projekte (Grenze drei), Darstellung, Mitteilungen und Verbindungen. Die Lebenslinie liegt in der Tabelle `lebenslinie` (`lib/lebenslinie.ts`, Prüfung in `lib/lebenslinie-regeln.ts`). Claude schlägt eine Stufe nur aus den Stufen darüber vor, übernommen wird nur auf Tipp. Auf Heute steht „Life einrichten“, bis Peter fertig ist, danach einmal im Jahr „Lebenslinie prüfen“ (`einrichten:uid`, `lib/einrichten-regeln.ts`).
- **Heute gehört Peter (ab 0.37):** Auf Heute steht Peters Liste (`items.heute_fest`, `heuteListe` in `lib/priorisieren.ts`) in seiner Reihenfolge. Claude schiebt nichts von Heute weg, ändert dort keinen Rang und führt solche Aufgaben nicht zusammen. Was Claude für „jetzt“ hält, ist nur ein Vorschlag (höchstens drei). Keine harte Grenze für Aufgaben, ab der sechsten ein Hinweis (`lib/heute-regeln.ts`). Die Reihenfolge läuft über `PUT /api/heute`.
- **Notiz zur Aufgabe (ab 0.36):** `items.notiz` gehört Peter. Sie geht nie an Claude, nicht in Coach, Sortieren, Suche, Mitteilungen oder Rückmeldungen. Titel und Notiz von Hand laufen durch `lib/aufgabe-regeln.ts`. Ein eigener Titel (`titel_fest`) bleibt beim Neu-Einordnen stehen.
- **Ziele kommen aus der Saison (ab 0.26):** Wer Ziele braucht, nimmt `zieleText(uid)` oder `aktuelleSaison(uid)` aus `lib/saison.ts`, nie direkt die Einstellung `ziele`. Ohne laufende Saison liefert `zieleText` die alte Liste.
- **Musik nur mit Freigabe (ab 0.27):** In `public/musik` liegen nur Aufnahmen, die ausdrücklich gemeinfrei oder CC0 sind, jede mit Quelle und Prüfsumme in `public/musik/QUELLEN.md`. Keine Katalogmusik von Diensten wie Artlist, Spotify oder YouTube. Musik wird nie von außen geladen.
- **Ablage (ab 0.30):** Inhalte der Ablage gibt es im Klartext nur im entsperrten Browser (`app/ablage-krypto.ts`). Der Server speichert und prüft nur verschlüsselte Blöcke (`lib/ablage-regeln.ts`). Nie an Claude, nie in Suche, Coach, Mitteilungen, Logs, Rückmeldungen oder Tests mit echten Daten. Kein Menüpunkt, keine sprechenden Namen in Code, Tabellen, Routen oder Texten. Jede Route der Ablage prüft zusätzlich `ablageRiegel(uid)`: offen steht an der Sitzung (`sitzungen.ecke_bis`, 5 Minuten, verlängert sich bei Nutzung). Wege hinein: PIN (`ablage_pin`, nur Hash, Sperre nach 5), Passkey, Passwort plus Code (ab 0.31.2). Falsche Angaben antworten mit 422, nie 401.
- **Fragen an Peter sind klickbar.** In der App gibt es keine Freitext-Pflichtfelder: Antworten zum Antippen (`lib/fragen.ts`, `app/fragebogen.tsx`), dazu immer „Etwas dazu sagen“ für eigene Worte.
- **Mehrere Menschen (ab 0.24):** Der Mensch kommt immer aus der Sitzung (`uid`), nie als fester Name. Bibliotheksfunktionen bekommen `userId` als Pflichtparameter, ohne Standard. Jede Abfrage filtert nach `user_id` (Geld nach `haushalt_id`). Einstellungen pro Mensch heißen `schluessel:uid` (`proNutzer` in `lib/db.ts`). Haushalt-weit bleiben nur die Namen zum Schützen (`namen`, `namen_auto`), damit alle Namen bei allen pseudonymisiert werden. Passwort, Code, Einrichtungscode und Kurzbefehl gehören `ERSTER_NUTZER`. `tests/unit/riegel.test.ts` verbietet `'peter'` in Routen, e2e prüft zwei Menschen. Neue Tabellen bekommen `user_id` von Anfang an.
- **Anmeldung:** Sitzungen gelten 30 Tage ab der letzten Nutzung, höchstens 90 Tage (`lib/ablage-pin.ts`, ab 0.31.2). Passkey ist der bevorzugte Weg. Passwort und Code (`lib/zweifaktor.ts`) sind die Ausweichlösung und fliegen raus, sobald Passkeys auf Peters Geräten gehen. Der Einrichtungscode (`SETUP_TOKEN`) gilt nur, solange weder Passkey noch Passwort existieren. Weitere Geräte richtet man angemeldet ein. Gespeicherte Geheimnisse (Code-Schlüssel, WHOOP, Push) sind mit `ENCRYPTION_KEY` verschlüsselt (`zuschliessen`/`aufschliessen` in `lib/passwort-core.ts`), ohne ihn noch mit `SESSION_SECRET`. `SESSION_SECRET` wechseln beendet nur alle Sitzungen. `ENCRYPTION_KEY` nie entfernen oder wechseln.

## Texte in der App

Deutsch, du-Form. Peters Schreibregeln: aktiv mit konkreten Subjekten, kurze und lange Sätze mischen, keine Substantivierungen, keine rhetorischen Fragen, kein „nicht X, sondern Y“, keine leeren Floskeln. Knöpfe sagen, was passiert („Festhalten“, „Nicht heute“).

## Befehle

```sh
npm ci                 # ohne Installationsskripte, siehe .npmrc
npm run dev            # lokal, braucht DATABASE_URL in .env.local
npm run typecheck
npm run test:unit
npm run build && npm run test:e2e   # braucht Postgres, siehe playwright.config.ts
```

## Offene Punkte

- Ausbau in Stufen, jede einzeln live: 1 Fundament (0.6), 2 Körper (0.7) mit WHOOP, Training wie RP für zu Hause, Barcode-Ernährung, 3 Ruhe (0.8) mit NSDR, Wim Hof und Stille, 4 Geld für die Familie (0.9), 5 Menschen und Zeit (0.11), dazu Kompass (0.10). Konzept: Artefakte „Life 1.0 Konzept“ und „Life Bauplan-Fragen“.
- YouTube-Transkripte für Wissenseinträge.
- Kalender: iCloud privat und Familie lesen ist gebaut (0.15). Offen: Arbeitskalender (Microsoft 365) lesend, Blöcke für „Jetzt dran“ eintragen.
- Familienversion, danach Produkt: mehrere Nutzer mit sauber getrennten Daten pro Nutzer (jede Abfrage nach Nutzer filtern), Export und Löschen pro Nutzer.
- Auftragsverarbeitungsverträge mit Hetzner und Anthropic (in der Console annehmen) über Griffin & Kale abschließen.
