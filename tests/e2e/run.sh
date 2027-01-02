#!/usr/bin/env bash
# Prepares everything for the browser run and starts it: a fresh database with an owner role,
# invented secrets, the migrations, the app on https://localhost:5443. Cleans up afterwards.
#
#   PGHOST=… PGUSER=… PGPASSWORD=… bash tests/e2e/run.sh [Debug|Release] [screenshot folder]
#
# The PG* variables are an admin login to a local test PostgreSQL. Needs Chrome, Node and a built solution.
set -euo pipefail
cd "$(dirname "$0")/../.."
config="${1:-Debug}"
shots="${2:-}"
db="life_e2e_$(openssl rand -hex 4)"
work="$(mktemp -d)"
owner_pw="$(openssl rand -hex 24)"
app_pw="$(openssl rand -hex 24)"
app_pid=""

cleanup() {
	if [[ -n "$app_pid" ]]; then kill "$app_pid" 2>/dev/null || true; fi
	psql -q -c "drop database if exists $db with (force)" -c "drop role if exists ${db}_owner" >/dev/null 2>&1 || true
	rm -rf "$work"
}
trap cleanup EXIT

# Role and database names come from this script only; passwords go in through standard input.
psql -v ON_ERROR_STOP=1 -q <<SQL
create role ${db}_owner login password '$owner_pw';
do \$\$ begin if not exists (select 1 from pg_roles where rolname = 'life_app') then create role life_app login nobypassrls; end if; end \$\$;
alter role life_app password '$app_pw';
create database $db owner ${db}_owner;
SQL

host="${PGHOST:-localhost}"
mkdir -m 700 "$work/secrets"
printf 'Host=%s;Database=%s;Username=%s_owner;Password=%s' "$host" "$db" "$db" "$owner_pw" > "$work/secrets/db_owner_connection"
printf 'Host=%s;Database=%s;Username=life_app;Password=%s' "$host" "$db" "$app_pw" > "$work/secrets/db_app_connection"
openssl rand -hex 24 > "$work/secrets/enrollment_code"
printf 'e2e-only-not-a-real-key-%s' "$(openssl rand -hex 16)" > "$work/secrets/anthropic_api_key"
# Mail settings so the sign-in by code shows. The token is made up: Cloudflare refuses it, no mail leaves.
openssl rand -hex 16 > "$work/secrets/cloudflare_account_id"
printf 'e2e-only-mail-token-%s' "$(openssl rand -hex 16)" > "$work/secrets/cloudflare_mail_token"
printf 'life@beispiel.invalid' > "$work/secrets/mail_from"

dotnet run --no-build -c "$config" --project src/Life.Migrator -- "$work/secrets" db/migrations
dotnet run --no-build -c "$config" --project src/Life.Migrator -- --new-push-key "$work/secrets" >/dev/null

# HTTPS with a certificate made for this run only; Chrome is told to accept it. Only Development allows
# the origin with a port, and only for localhost. Background work that would call outside services is off.
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 1 -subj "/CN=localhost" \
	-addext "subjectAltName=DNS:localhost" -keyout "$work/tls.key" -out "$work/tls.crt" 2>/dev/null
# Invented weather and appointments around today for the page "Wir".
mkdir "$work/together"
node tests/e2e/together.mjs "$work/together"
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS="https://localhost:5443;http://localhost:5080" \
Kestrel__Certificates__Default__Path="$work/tls.crt" Kestrel__Certificates__Default__KeyPath="$work/tls.key" \
Life__SecretsDirectory="$work/secrets" Life__Domain=localhost Life__DevelopmentOrigin=https://localhost:5443 \
Life__Sorter=off Life__Coach=off Life__Push=off Life__Whoop=off Life__Calendar=off \
Life__TogetherFolder="$work/together" \
	dotnet run --no-build -c "$config" --project src/Life.Web > "$work/app.log" 2>&1 &
app_pid=$!
for _ in $(seq 1 60); do
	curl -fs http://localhost:5080/health >/dev/null 2>&1 && break
	sleep 1
done
curl -fs http://localhost:5080/health >/dev/null || { cat "$work/app.log"; exit 1; }

[[ -n "$shots" ]] && mkdir -p "$shots"
# The log helps finding a fault; it holds only invented data.
node tests/e2e/run.mjs https://localhost:5443 "$(cat "$work/secrets/enrollment_code")" "$shots" \
	|| { grep -E "fail|Exception" -A6 "$work/app.log" | head -60; exit 1; }
