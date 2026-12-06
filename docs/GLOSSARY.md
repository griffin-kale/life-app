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
