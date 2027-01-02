# Glossary

Every German word of the interface maps to exactly one English name in the code. A new term means a new row in the same pull request.

| Oberfläche (Deutsch) | Code (English) | Stored value |
|---|---|---|
| Heute | Today | |
| Festhalten | Capture | |
| Eintrag, Aufgabe | Item | |
| Abzeichnen | MarkDone | |
| erledigt | Done | `done` |
| neu (noch nicht eingeordnet) | New | `new` |
| eingeordnet | Sorted | `sorted` |
| archiviert | Archived | `archived` |
| auf Heute | OnToday | `on_today` |
| Reihenfolge auf Heute | TodayRank | `today_rank` |
| Mensch | User | |
| Sitzung | Session | |
| Anmelden | SignIn (`/login`) | |
| Einrichten (erster Mensch) | Setup (`/setup`) | |
| Einrichtungscode | EnrollmentCode | secret file `enrollment_code` |
| Passkey | Passkey | |
| Abmelden | SignOut (`/logout`) | |
| Anmeldevorgang | Ceremony | `create`, `get` |
| Einordnen | Sort (ItemSorter) | |
| Neu einordnen | SortAgain | |
| Typ: Gedanke, Zitat, Video, Buch, Link | Type | `thought`, `quote`, `video`, `book`, `link` |
| Kategorie: Engpass, Entscheidung, Aufgabe, Projekt, Privat, Notiz, Idee, Wissen | Category | `bottleneck`, `decision`, `task`, `project`, `private`, `note`, `idea`, `knowledge` |
| Art von Wohlstand: Zeit, Menschen, Ruhe, Körper, Geld | WealthKind | `time`, `social`, `mental`, `body`, `money` |
| Titel | Title | |
| Notiz | Note | |
| nächster Schritt | NextStep | |
| Frist | DueOn | |
| Nicht heute | TakeOffToday | |
| Auf Heute | PutOnToday | |
| geschützter Name | ProtectedName | `person`, `company`, `place`; origin `self`, `manual`, `learned` |
| Plan | Plan (`/plan`) | |
| Stapel: Vorschläge für heute, Diese Woche, Delegieren, Geparkt, Vielleicht streichen | Pile | `now`, `week`, `delegate`, `parked`, `drop` |
| Sortierlauf (neuer Tag, Nachtrag) | PileSorter, SortMode | `day`, `addendum` |
| Korrektur | Correction | |
| Streichen | Archive | `archived` |
| Verschieben | MoveToPile | |
| Projekt | Project | status `active`, `parked`, `handed_over`, `done` |
| Lebensbereich: Arbeit, Körper, Ruhe, Menschen, Geld, Zeit | Area | `work`, `body`, `rest`, `people`, `money`, `time` |
| Stunden pro Woche | HoursPerWeek | |
| Parken, Abgeben, Fertig, Aktivieren, Tauschen | ChangeAsync, SwapAsync | |
| Nebenbei (Aufgabe ohne Projekt) | item without project | |
| Fokus | Focus (`/focus`) | |
| Stoppuhr | FocusBlock, stopwatch | |
| Pause, Weiter, Stopp | PauseAsync, StopAsync | |
| Leben | Leben page (`/leben`) | |
| Lebenslinie: 20 Jahre, 5 Jahre, Dieses Jahr, Saison, Woche | Lifeline, LifelineLevel | `twenty`, `five`, `year`, `season`, `week` |
| Standort (Lebensbereiche einschätzen) | AreaRating | values 2, 4, 6, 8, 10 |
| Engpass | Bottleneck | area code plus sentence |
| Was gerade zählt | ContextLines | |
| Life einrichten | Onboarding (`/onboarding`) | |
| Vorschlag von Claude | Suggestion | |
| Saison (zwölf Wochen) | Season (`/season`) | |
| Leitsatz | Motto | |
| Ziel der Saison | SeasonGoal (`/goal/{id}`) | |
| Zahl zum Zählen, Stand | Target, Progress | |
| voraus, im Plan, dahinter | Pace | |
| Wenn-dann-Plan | IfText, ThenText | |
| Routine (früher Hebel): Termin im Kalender, Ritual | Routine, Kind | `calendar`, `ritual` |
| Wochenbewertung: Auf Kurs, Anpassen, Daneben | Rating (routine_weeks) | `on_course`, `adjust`, `off` |
| Challenge (früher Die Hunderter) | Challenge (`/challenge`) | days `30`, `66`, `100` |
| Standard | Standard | kind `check`, `focus` |
| Leer, Hälfte, Voll | Mark | no row, `1`, `2` |
| Der Tag zählt | DayRating.Counts | |
| Joker | Joker (challenge_jokers) | |
| Raster der Tage | Grid, GridCell | `full`, `counts`, `missed`, `today`, `open` |
| Check-in: Morgen, Abend, Woche | Checkin, Kind | `morning`, `evening`, `week` |
| Wie erholt fühlst du dich? | Recovery | `1` to `5` |
| Wie war der Tag? | Day | `1` to `5` |
| Was hat Kraft gekostet? | Drains | `appointments`, `customers`, `team`, `family`, `sleep`, `body`, `brooding`, `screen`, `nothing` |
| Drei gute Dinge | Good | |
| Womit fängst du an? | PutFirst | |
| Wochenstart | WeekStart (`/week`) | |
| Letzte Woche | WeekReview | |
| Der Engpass ist: gelöst, kleiner geworden, gleich geblieben, größer geworden | BottleneckChange | `solved`, `smaller`, `same`, `bigger` |
| Wohlbefinden (WHO-5) | Who5 | `who1` to `who5`, each `0` to `5` |
| Leben-Aufgaben (fünf kleine Dinge fürs Leben) | LifeTask (challenge_life_tasks) | areas `body`, `people`, `rest`, `money`, `time` |
| Verordnen | PrescribeAsync | |
| fester Ersatz | FallbackFor | |
| Tagesabschluss: Der Tag in einem Satz | DayClose, Note (challenge_days) | |
| Was hat gebremst: Termine, Energie, Störungen, Plan unklar, Familie, Nichts | Brakes | `appointments`, `energy`, `interruptions`, `plan`, `family`, `nothing` |
| Übersicht der Challenge | ChallengeOverview | |
| Vorschlag für Routinen und Dann-Satz | RoutineSuggestion | |
| Standortbestimmung | Bearings (`/bearings`) | |
| Etappe: Wo du stehst, Wohin, Was dich bremst | Stage (`/bearings/{number}`) | `1`, `2`, `3` |
| Antworten einer Etappe, Auswertung | Assessment, Evaluation | |
| Vorschlag: Persönlicher Fokus, Werte, Dieses Jahr, Ziel der Saison, Bewusst liegen lassen, Engpass, Diese Woche | BearingSuggestion, Kind | `focus`, `values`, `year`, `season`, `aside`, `bottleneck`, `week` |
| Übernehmen | TakeOverAsync | |
| Herleitung des Engpasses | Derivation | |
| frühere Einschätzungen | area_rating_history | |
| Kompass (Ringe) | Rings (`/rings`) | |
| Ring, Teilziel | Ring, RingPart | |
| Level, Punkte | Level | |
| Link lesen | ILinkReader, WebLinkReader | |
| Quelle (Seite, YouTube · Kanal) | Source (items.source) | |
| Reihenfolge ziehen | reorder.js, OrderTodayAsync | |
| Griff zum Ziehen | grip | |
| Körper | Body (`/body`) | |
| Kraft, Trainingsplan, Block, Entlastung | Training (`/training`), TrainingPlan, block week 5 = deload | |
| Muskelgruppe: Beine, Hüfte und Beinrückseite, Brust und Drücken, Rücken, Schultern, Arme, Rumpf | Muscle | `legs`, `hips`, `push`, `pull`, `shoulders`, `arms`, `core` |
| Pump: wenig, mittel, stark | Pump | `low`, `medium`, `high` |
| Muskelkater: kein, war da, noch da | Soreness | `none`, `gone`, `still` |
| Gelenke: gut, zieht, schmerzt | Joints | `fine`, `pulls`, `hurts` |
| Einheit (Kraft, Zone 2, Intervalle, Beweglichkeit) | Workout, Kind | `strength`, `zone2`, `intervals`, `mobility`, `other` |
| Essen, Mahlzeit: Frühstück, Mittag, Abend, Snack | Food (`/food`), Meal | `breakfast`, `lunch`, `dinner`, `snack` |
| Barcode-Nummer | Ean | 8, 12, 13 or 14 digits |
| Protein-Ziel | ProteinGoal | 1.6 g per kg |
| WHOOP verbinden, trennen | WhoopLink (`/whoop/start`, `/whoop/callback`) | `whoop_links` |
| Schlaf, Erholung, HRV, Ruhepuls, Belastung | BodyDay | `body_days` (sleep_minutes, recovery, hrv, resting_hr, strain) |
| Nächte mit 7 Stunden | GoodNights | part of the rest ring, goal 5 |
| Schlafwarnung | SleepWarning | three nights under 390 minutes |
| Barcode mit der Kamera | Scanner (`barcode.js`) | EAN-13, EAN-8, UPC-A, UPC-E |
| Fokus-Block: Fokus und Pause | Block (`/focus`), PlannedMinutes, BreakMinutes | `focus_blocks.kind = 'block'`; 25 + 5, 50 + 10, 90 + 20 |
| Stoppuhr | Stopwatch | `focus_blocks.kind = 'stopwatch'` |
| Musik: Klassik, Fokus-Welle, Rauschen, Stille | Music | `classic`, `wave`, `noise`, `silence` |
| Wie lief es: zäh, okay, im Fluss | Rating | `stuck`, `okay`, `flow` |
| Musiktest | MusicTest | `music_tests`, 14 days |
| Phase (Fokus-Standard) | Phase | block with at least 45 minutes of focus |
| Standard über Fokus-Blöcke | Standard, Kind | `challenge_standards.kind = 'focus'` |
| Ruhe: Stille, Atem-Meditation, NSDR, Wim-Hof-Atmung, Runterfahren | RestSession (`/rest`), Kind | `silence`, `breath`, `nsdr`, `wimhof`, `winddown` |
| Hinweis (gesprochen) | Cue | second from start and text |
| Atemtakt: einatmen, nachatmen, ausatmen | Pace, Breath | `in`, `after`, `out` |
| Geld: Ausgabe | Booking | `money_bookings`, cents |
| Topf: Wochentopf, Sparziel, Taschengeld | Pot, Kind | `week`, `savings`, `child` |
| Rahmen, Übertrag | Frame, Carry | carry at most one weekly amount |
| Einnahmen, feste Kosten, Konsumschulden | MoneyItem, Kind | `income`, `fixed`, `debt` |
| Rücklage, Sparrate, Puffer | Reserve, SavingsRate, BufferMonths | `money_profile` |
| Stufenplan | MoneyStep | seven steps |
| Töpfe im Rahmen | Pots, PotsWithin | part of the money ring |
| Menschen: Kreis Familie, Freunde, Team, Netzwerk und Kunden | Person (`/people`), Circle | `family`, `friends`, `team`, `network` |
| Wie oft Kontakt | RhythmDays | 7, 14, 21, 30, 60, 90 |
| Kontakt: Treffen, Telefoniert, Nachricht, Eintrag | Contact, Kind | `meet`, `call`, `message`, `item` |
| Länger nichts gehört | Due | |
| Freundschaftsstufe | Friendship | Bekannte, lockerer Freund, Freund, enger Freund |
| Kalender: Privat, Familie, Arbeit | Calendar, Kind | `private`, `family`, `work` |
| Termin, ganztägig | Appointment, AllDay | `appointments` |
| frei (Lücke ab 30 Minuten) | Slot, Kind `free` | between 8 and 19 o'clock |
| Abgleich | Sync | `calendar_sync` |
| Inhaberin, Inhaber (wer Life eingerichtet hat) | Owner | `setup_state.owner_id` |
| Woche (Tage mit Terminen und freier Zeit) | WeekView (`/days`), WeekDay | not the week start (`/week`) |
| Rhythmen: Erledigt, Bewegung, Ruhe, Menschen, Geld | Rhythm | a dot per day |
| Ablage | Vault (`/vault`), VaultBlock | encrypted in the browser |
| Riegel (Passkey-Bestätigung, fünf Minuten) | vault lock, `vault_open_until` | per session |
| Wiederherstellungsschlüssel | recovery key | printed once |
| Abendfrage | evening question | only the date reaches the server |
| Coach | Coach (`/coach`), CoachRepository | |
| Satz des Tages, Kleine Geste | sentence of the day (`coach_days`), gesture | after the check-in |
| Was der Coach weiß (Merkzettel) | coach notes (`coach_notes`) | at most 60 |
| Warnsignale | warnings | computed by Life |
| Muster (Brillen) | patterns | at most three |
| Expertenmeinung | expert opinion | strongest model |
| Mitteilungen | notifications, Web Push (`/notifications`), PushRepository | |
| Gerät (angemeldet) | push subscription (`push_subscriptions`) | at most ten per person |
| Probe | test notification | |
| Meilensteine | milestones (`milestones`), MilestoneRules | never taken back |
| Zum Anfangen (erste Projekte) | project suggestions, ProjectSuggestions | only without any project |
| Vorschläge des Coachs (Saison) | season ideas (`coach_season_ideas`) | one per area |
| Einstellungen | settings (`/settings`), SettingsRepository | |
| Darstellung: Wie das Gerät, Hell, Dunkel | theme (`__Host-life-theme`) | per device |
| Mit Passkey bestätigen | confirmation (`sessions.confirmed_until`) | five minutes |
| Auf allen Geräten abmelden | end all sessions | |
| Export | export (`life.export.v1`) | JSON |
| Logbuch, Suche | logbook (`/log`), LogRepository | |
| Rückmeldung: Fehler, Verbesserung, Idee | feedback (`feedback`) | `bug`, `improvement`, `idea` |
| Umzug (alte Datenbank) | data move (`Life.Migrator --move`), Mover, MoveRules | dry run without `--commit` |
| Probelauf | dry run | rolls back |
| Umschalten | switch (`deploy/switch.sh`) | old Life stops, new one starts |
| Zurück zum alten Life | back (`deploy/back.sh`) | nothing is deleted |
| Sicherung | backup (`deploy/backup.sh`) | newest 30 kept |
| Code per Mail | mail code, `MailLogin` | 8 digits, 10 minutes |
| Code-Generator | authenticator (TOTP), `TotpLogin` | 6 digits, 30 seconds |
| Seitenleiste | sidebar (`.side`, `Navigation.Groups`) | from 768 px, every area |
| Bereiche · Richtung · Mehr | groups of `Navigation` | same order in the sidebar and on Leben |
| Als Nächstes | next appointments (`IndexModel.Next`) | Heute, only from 1100 px and only with appointments |
| Kern | core (`Life.Web.Core`) | what "Ruhig" shows since 26.12.2026 |
| Ding (für heute) | thing, an item on Today | at most three open |
| Sport | sport (`/sport`) | `strength` without sets, key `sport` |
| Abendroutine | evening routine (`/routine`) | `made`, `closed` in the evening check-in |
| Sonntagsstunde | the hour on Sunday (`/sunday`, `sunday_hours`) | steps 1 to 5 |
| Zu kurz gekommen | neglected | `time`, `people`, `rest`, `body`, `money` |
| Drei Dinge der Woche | the week's things (`items.week_of`) | the Monday of the week |
| Wir | together (`Life.Web.Together`, `/`) | weather, clothes, shared calendar |
| Ich | the person's own side (`/?show=things`) | the three things |
| Demnächst | soon (`TogetherRules.Soon`) | the next two single dates, 14 days |
| Ponyhof | someday list (`/ponyhof`, `SundayRepository.SomedayAsync`) | everything open outside Today and the week |
