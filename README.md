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
dotnet list package --vulnerable --include-transitive
```

## What exists

- Foundation: secrets from files, security headers with a nonce CSP, sessions (2 h idle, 12 h total), row level security with FORCE on every table, two database roles, migrator with checksums
- Today, thinned out to three things: date, the person's own list, one line "n erledigt" that opens on tap
- Capture puts a new item at the end of Today

## What is missing

Everything else of Life 0.40: sign-in with passkeys, sorting by Claude with pseudonyms, projects and focus, plan, seasons and challenges, body, rest, money, people, calendar, the vault, coach, notifications, settings, export, the one-time data move from the old database, Docker image and CI. `/login` is a placeholder, so this branch must not be deployed.

## Deviations from the EB standard

- `xunit.runner.visualstudio` is referenced so `dotnet test` finds the tests. It belongs to xUnit but is not named in the package list of the standard.

## Decisions (Peter, 6.12.2026)

- Razor Pages, no Blazor. New English schema, the old database stays untouched as a backup. Sessions as in the standard. Peter deploys, Claude has no server access.
- Passwords and one-time codes are gone, only passkeys. Secrets are files. Claude is called over plain HTTP, without an extra package.
