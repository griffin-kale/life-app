# Life (.NET)

Life is Peter's personal app of Griffin & Kale GmbH. This branch is the rebuild on .NET 10 after the EB standard for .NET projects (skill `eb-dotnet-standard`, template `griffin-kale/eb-portal`, branch `dotnet`). The Next.js app on `main` stays live until this one covers everything.

## Layout

- `src/Life.Web` – ASP.NET Core Razor Pages, rendered on the server, forms work without JavaScript
- `src/Life.Migrator` – applies `db/migrations/*.sql` with the owner role, separate from the app
- `tests/Life.Tests` – xUnit against a real PostgreSQL, the app starts as a whole
- `docs/GLOSSARY.md` – German interface words and their English names

## Commands

```sh
dotnet build                 # 0 warnings, warnings are errors
dotnet test                  # needs a local PostgreSQL; set LIFE_TEST_ADMIN_CONNECTION, there is no default
node --test tests/js/*.test.mjs   # vault crypto against a vector of the old app, plan rules
dotnet list package --vulnerable --include-transitive
```

## What exists

- Foundation: secrets from files, security headers with a nonce CSP, sessions (2 h idle, 12 h total), row level security with FORCE on every table, two database roles, migrator with checksums
- Sign-in with passkeys only, through the passkey handler of ASP.NET Core Identity in .NET 10, with our own tables and user verification required
- First person: `/setup` works once, with the enrolment code from the server plus a new passkey. After that the page is gone
- Sign-out by POST with CSRF token (`/logout`). No button leads there yet
- Today, thinned out to three things: date, the person's own list, one line "n erledigt" that opens on tap
- Capture puts a new item at the end of Today
- Claude sorts each item in the background (type, category, title, next step, effort, deadline). Every prompt passes the pseudonymizer; prompts name only the weekday; the answer is checked against fixed lists
- Piles and the sort run: Claude puts open items on piles (week, delegate, parked, maybe drop) and suggests at most three for today. The person's own list for today is never moved, ranked or merged. Moves by hand are corrections the run learns from
- Projects: at most three active per person, held by the app and by a database trigger. A fourth starts parked and comes in by swapping. Hours per week as the goal, next step, progress
- Focus: a stopwatch per task on its own, almost black screen. One runs at a time, pauses do not count, the time counts for the task's project. `wwwroot/js/stopwatch.js` only lets the display tick
- Fixed focus blocks (`/focus`, linked from Plan): 25 + 5, 50 + 10 or 90 + 20 minutes, music Klassik, Fokus-Welle (16 Hz volume wave), brown noise or silence, then a rating (zäh, okay, im Fluss). A forgotten block closes an hour after its break. The music test alternates Klassik, Fokus-Welle and Stille for 14 days and names a winner only with 3 rated blocks per kind and 10 points ahead. A block can count for a focus standard of the running challenge: from 45 minutes of focus it is a phase, one phase is half, two are full, plus phases marked by hand. Ten CC0 recordings in `wwwroot/music` (sources and checksums in `docs/MUSIK-QUELLEN.md`, a test checks the SHA-256). `wwwroot/js/block.js` counts down, rings a gong made in the browser and plays the music after a tap (browsers allow sound only from a tap)
- Lifeline: five levels from twenty years down to the week, one question per screen. Claude suggests a level only from the levels above; a suggestion counts when the person saves it
- Compass: five areas of life to tap (stay in Life, never go to Claude) and the one bottleneck. Bottleneck and the goals of year, season and week feed both sorters as "Was gerade zählt"
- Leben page and onboarding by tapping steps, once and then yearly
- Season: twelve weeks from a Monday, at most three goals, one per area of life, each with an optional number to count, an if-then plan and at most three routines that get one rating per week. Seasons of one person never overlap
- Challenge: 30, 66 or 100 days with one to three daily standards to tick (empty, half, full) and five small life tasks, one per area of life. A day counts when every standard has its half and all five life tasks are done. Jokers move the end by a day; for the running day only until ten. One challenge is open at a time
- The life tasks are prescribed once per challenge day on the first look: Claude gets the day number, the weekday and the last days' tasks (masked), nothing else. Each answer is checked per area; a missing, long, marked-up or unresolved placeholder text is replaced by a fixed task for exactly that area
- The evening closes a challenge day with one sentence and what slowed it down (fixed list). The challenge page shows counters: days that count, full days, days per standard, life tasks done, brakes
- Claude suggests up to three routines and a then-sentence per season goal. Nothing is saved until the person takes a routine over or saves the goal
- The limits of three (goals, routines, standards), the overlap and the single open challenge are held by the database. Children carry the person in their foreign key, so nobody can hang a row on a foreign parent
- Check-ins: in the morning how rested, in the evening how the day was, what cost strength and three good things. Both list the open tasks of Today so the person keeps each or hands it back to the week or the parked pile; the morning also asks what comes first. One per kind and day, a second one replaces the first
- Week start: last week in numbers (tasks done, focus time, time per active project against its hours), five statements on the areas of life, how the bottleneck moved, every two weeks the WHO-5, and the goal of the week, which lands on the lifeline. Check-in answers stay in Life and go to no prompt
- Location assessment in three stages (where you stand, where to, what slows you down), about twelve minutes each, answers by tapping and in the person's own words. Stage one sets the self-ratings of the five areas; the old ones move into a history. Claude gets the words, never the ratings, and suggests; each suggestion is checked against the kinds the stage allows. Taking one over reads it from the stored evaluation by its place, never from the form: focus, values and what stays aside land in the bearings, year and week on the lifeline, the bottleneck in the compass, a season goal in the season. If Claude is down, the answers stay and the evaluation can be asked for again
- Compass: one ring per area of life for this week and the seven before, drawn as SVG on the server. A ring is the mean of its parts, each at most 100 percent; parts without data fall away. A full ring is 100 points a week; levels grow with the square. So far the parts are tasks done, focus time against the projects' hours, check-ins, tasks for people and the life tasks of a challenge; the week start's answers show next to each ring
- Plan offers the check-in that fits the hour (morning before noon, evening from five) until it is done, and the week start until the week is started
- A running challenge, or without one the running season, joins "Was gerade zählt" for both sorters: only week and day number, never a date
- Links: when an item carries a web address, the sorter reads title, source and an excerpt through `WebLinkReader` and gives them to Claude, the page text marked as foreign. The reader takes only https on port 443, no credentials, follows at most three redirects one by one, resolves DNS itself at connect time and refuses as soon as one address is internal (loopback, private, link local and cloud metadata, carrier NAT, multicast, documentation ranges, IPv6 unique local, IPv4 inside IPv6); no cookies, at most 1.5 MB in 8 seconds, only HTML. For YouTube only the video id goes to the fixed oEmbed address. The item page shows the source as a link, and only an https address ever becomes one
- Today can be reordered by dragging the grip of a row (`wwwroot/js/reorder.js`, a plain form post with the page's CSRF token). Only a complete list of exactly the open items on Today counts. Without script the item page keeps "Nach oben" and "Nach unten"
- Body: a strength plan after the model of RP Hypertrophy for home (kettlebell, TRX, bands), blocks of five weeks with a deload; after each session reps, pump, soreness and joints adjust sets and exercises, pain swaps the exercise. Cardio (zone 2, intervals, mobility) by minutes. Missed planned sessions in a row are named
- Food: a meal as a sentence (Claude estimates ranges, the sentence goes masked) or by barcode, read with the camera or typed in (only the number goes to Open Food Facts at its fixed address, through the guarded reader; a cache per person for 90 days). The camera reader is `wwwroot/js/barcode.js` with the pinned decoder `wwwroot/js/vendor/zxing-browser-0.2.1.min.js` (see `vendor/README.md`), loaded on the first tap with the page nonce; the camera is allowed only on `/food`, the picture never leaves the device. Protein against 1.6 g per kilo of body weight; weight stays in Life. Strength, zone 2, intervals and days with the protein goal are parts of the body ring
- WHOOP (optional): linked from the body page through WHOOP's sign-in (OAuth 2). The return from WHOOP comes from another site without the session cookie, so a one-time state (stored only as SHA-256, ten minutes, used once) says whose return it is. Tokens sealed with AES-256-GCM, key from `whoop_token_key`, the person's id bound in; renewed under a row lock. Every three hours Life fetches sleep, recovery, cycles, workouts and weight from `api.prod.whoop.com` only, through the guarded connect step, no redirects. Values stay in Life and never go to Claude. Workouts become strength, zone 2, intervals or other; nights with seven hours are a part of the rest ring; three nights under 6.5 hours bring a warning on the body page
- Rest (`/rest`, linked from Körper): silence, Atem-Meditation, NSDR, Wim-Hof-Atmung (starts only after ticking three safety rules) and Runterfahren with cyclic sighing and a link to the evening questions. `wwwroot/js/rest.js` runs the session in the browser (gong made there, cues spoken by the device's voice, breathing circle, Wim Hof rounds on taps, screen kept awake) and sends kind and seconds at the end as a plain form; under a minute nothing is kept. The cues come from `RestRules` as JSON in the page. Without script a session can be entered afterwards. Minutes per week are a part of the rest ring (goal 60)
- Money (`/money`, linked from Leben): a spending as one line ("12,50 Bäcker"), weekly pots with a frame, carry of at most one week and from Friday only a range, pocket money credited each Monday, savings goals (`/money/pots`), a seven-step plan with income, fixed costs, consumer debts, reserve, monthly savings and buffer (`/money/plan`). Amounts in cents, per person. Without a chosen pot Life takes the only weekly pot or asks Claude with the words of the spending and the weekly pot names, never an amount; pocket money pots carry a child's name and are only chosen by hand. Weekly pots within their frame are a part of the money ring
- People (`/people`, linked from Leben): circles Familie, Freunde, Team, Netzwerk und Kunden with a contact rhythm, birthdays in the next two weeks, who is due, contacts in one tap (meet 1 or 3 hours, call, message), friendship hours after Hall 2018. A person's name becomes a protected name, so it reaches Claude only as a placeholder. A known name in a new entry counts as a contact, matched in Life without Claude. Names the sorter learned appear as suggestions. Time with people and people contacted are parts of the people ring
- Calendar (`/calendar`, linked from Leben): reads the iCloud calendar of the person who set Life up (`setup_state.owner_id`), every 30 minutes between 6 and 22 o'clock and on a tap, yesterday to nine days ahead. Read-only CalDAV only to `caldav.icloud.com` and `pNN-caldav.icloud.com` over https, through the guarded connect step, redirects checked hop by hop, XML without DTD, at most 5 MB. iCalendar is read in `ICalendar` without a package (time zones, all-day, DURATION, RRULE with INTERVAL, COUNT, UNTIL, BYDAY, BYMONTHDAY, EXDATE, RECURRENCE-ID, cancelled). Today between 8 and 19 o'clock with free gaps; calendars as Privat, Familie or Arbeit, each can be hidden. `CalendarRules.CoachLines` is what Claude may later learn: no date, family only as „Familie“, sensitive titles as „Termin privat“, unknown names as „jemandem“
- Week (`/days`, linked from Plan): seven days as tabs with appointments and free time between 8 and 19 o'clock (only with the calendar), then the rhythms Erledigt, Bewegung, Ruhe, Menschen and Geld with a dot per day. Rhythms count the week; an empty day is no gap
- Vault (`/vault`, no menu entry; a long press on the title of Leben opens it, `wwwroot/js/vault-door.js`): encrypted end to end in the browser with the format of Life 0.40, so old blocks stay readable (`wwwroot/js/vault-crypto.js`: a random content key, AES-GCM, wrapped with a key from the passphrase by PBKDF2-SHA-256 with 600,000 rounds and with a printed recovery key in Crockford Base32). A fresh passkey of the same person opens the lock of this session on the server for five minutes from the last use; the passphrase opens the content key, which lives only in the page and is gone when the page goes to the background, after two minutes without input or on "Sperren". The server keeps salt, wrapped keys and opaque blocks, checks only their form (at most 2,000 blocks) and never caches an answer. Inside (`wwwroot/js/vault.js`, `vault-plan.js`): the living plan read from a JSON file with versions and a diff before taking a new one, today's habits and the evening question, week habits, week tasks and the week review, milestones, year goals and phases, assumptions each quarter, the year rating, thoughts, an encrypted export and a plain plan download. Heute shows the neutral line "Eine Frage ist noch offen" from 18 o'clock until the question is answered; only the date is stored. Passphrase and recovery key both lost: "LÖSCHEN" typed deletes everything. The page needs JavaScript, because the crypto runs in the browser
- Plan page: suggestions for today with "Auf Heute", then the piles
- Item page one level below Today: own title, note (never sent to Claude), order on Today, not today, sort again

## Settings

- `Life:Domain` (configuration, not secret): the host name, also the passkey relying party, e.g. `life.example`
- Secret files in `/run/secrets` (or `Life:SecretsDirectory`), each at least 32 characters, generated on the server:
  `db_app_connection`, `enrollment_code`, for the migrator `db_owner_connection`; entered by hand: `anthropic_api_key`
- WHOOP, optional, all three or none (with only some the app refuses to start): `whoop_client_id` and `whoop_client_secret` from the WHOOP developer dashboard, entered by hand; `whoop_token_key` generated on the server. Redirect address at WHOOP: `https://<Life:Domain>/whoop/callback`. Without the files Life hides WHOOP
- `Life:ProxyNetwork` (e.g. the Docker network of Caddy): only this network may say that a request came in over HTTPS. Without it the app answers only to direct HTTPS
- iCloud calendar, optional, both or none: `icloud_user` (Apple ID) and `icloud_app_password` (app-specific password from appleid.apple.com, four groups of four letters), entered by hand. Without them Life hides the calendar
- `Life:Sorter=off` stops the background sorter, `Life:Whoop=off` the WHOOP sync, `Life:Calendar=off` the calendar sync, `Claude:ModelFast`, `Claude:Model`, `Claude:ModelDeep` name the models

## What is missing

Everything else of Life 0.40: milestones of the compass, meal photos, an app icon (`/favicon.ico` answers 404), the person's context and goals in the sort run, repeating items, project suggestions and patterns for the coach, the three things of the week and the parked pile in the week start, a household shared by two people for money, receipt photos, coach, notifications, settings (including more passkeys and the sign-out button), export, the one-time data move from the old database, Docker image and CI.

Seen in headless Chrome at 390 px, light and dark: Today, Capture, the item page and the sign-in page. Not checked yet: `wwwroot/js/passkey.js` with a real passkey on a real device. The tests prove the server side with a software passkey. Sign-in has no rate limit yet, because a global one would let strangers lock the owner out and one per address needs the proxy setup. Until both are done this branch must not be deployed.

## Deviations from the EB standard

- Browser code from outside: `@zxing/browser` 0.2.1 (with `@zxing/library` 0.23.0) as one pinned file under `wwwroot/js/vendor`, approved by Peter on 6.12.2026. A test checks its SHA-256.
- `xunit.runner.visualstudio` is referenced so `dotnet test` finds the tests. It belongs to xUnit but is not named in the package list of the standard.

## Decisions (Peter, 6.12.2026)

- Razor Pages, no Blazor. New English schema, the old database stays untouched as a backup. Sessions as in the standard. Peter deploys, Claude has no server access.
- Passwords and one-time codes are gone, only passkeys. Secrets are files. Claude is called over plain HTTP, without an extra package.
