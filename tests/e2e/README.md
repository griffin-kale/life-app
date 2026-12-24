# Browser run

`run.mjs` drives a real Chrome against the running app at 390 px: enrolment with a passkey (Chrome's
virtual authenticator), capture, Today, item, project, season with a goal, challenge, morning and evening
check-in, weight, rest, a money pot and a spending, a person, a protected name, feedback, the logbook
search, then every page in light and dark, then sign-out and sign-in with the passkey. Every view is
checked with axe-core (WCAG 2.2 AA), for console errors (which include CSP violations) and for being
wider than the screen. Invented data only.

`run.sh` makes a fresh database with its own owner role, invented secrets, a TLS certificate for this run,
applies the migrations, starts the app in Development on https://localhost:5443 and cleans up afterwards.
Only Development allows the origin with a port (`Life:DevelopmentOrigin`), and only for localhost.

    npm ci --prefix tests/e2e --ignore-scripts
    dotnet build
    PGHOST=localhost PGUSER=postgres PGPASSWORD=… bash tests/e2e/run.sh Debug [screenshot folder]

CI runs it on every push. Last run: 24.12.2026, 151 views, no accessibility violations, no console errors.
