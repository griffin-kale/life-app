#!/usr/bin/env bash
# Moves Peter's data from the old Life into the new one, once, after he enrolled his passkey.
#   1. copies the old database into the new database server as "life_old" (the original stays as it is)
#   2. dry run: counts per table, nothing saved
#   3. after "UMZIEHEN": the real move
#
#   bash /opt/life-net/deploy/move.sh

# shellcheck source=deploy/lib.sh
source "$(dirname "$0")/lib.sh"
need_root
[[ -d "$SECRETS_DIR" ]] || die "Noch nicht vorbereitet. Erst setup.sh."
[[ "$(psql_super -d life -tAc "select claimed_at is not null from setup_state")" == "t" ]] \
	|| die "Noch kein Passkey angelegt. Erst https://<Domain>/setup, dann move.sh."

step "1/3 Kopie der alten Datenbank"
if [[ "$(psql_super -tAc "select count(*) from pg_database where datname = 'life_old'")" == "1" ]]; then
	ok "Kopie liegt schon bereit (Datenbank life_old)"
else
	[[ -f "$OLD_DEPLOY/docker-compose.yml" ]] || die "Das alte Life fehlt unter $OLD_DEPLOY. Nichts geändert."
	[[ -z "$(old_dc ps -q app 2>/dev/null)" ]] || die "Das alte Life läuft noch. Erst switch.sh. Nichts geändert."
	old_dc start db >/dev/null
	reader_pw="$(random_secret 32)"
	psql_super -c "create database life_old"
	old_dc exec -T db pg_dump -U life -d life --no-owner --no-privileges | psql_super -d life_old
	# The move reads with its own login that can only read this copy.
	psql_super -d life_old <<-SQL
		set password_encryption = 'scram-sha-256';
		create role life_old_reader login nosuperuser nocreatedb nocreaterole password '$reader_pw';
		revoke all on database life_old from public;
		grant connect on database life_old to life_old_reader;
		grant usage on schema public to life_old_reader;
		grant select on all tables in schema public to life_old_reader;
	SQL
	printf 'Host=db;Database=life_old;Username=life_old_reader;Password=%s' "$reader_pw" | write_secret owner old_db_connection
	unset reader_pw
	ok "Alte Daten als life_old geladen, nur lesbar für den Umzug"
fi

step "2/3 Probelauf"
dc --profile tools run --rm move || die "Der Probelauf ist abgebrochen. Nichts gespeichert."

cat <<-TEXT

	Oben steht je Tabelle, was übernommen wird und was liegen bleibt. Gespeichert ist noch nichts.
TEXT
read -rp "Passt das? Dann tippe UMZIEHEN: " answer
[[ "$answer" == "UMZIEHEN" ]] || die "Abgebrochen. Nichts gespeichert. move.sh kann jederzeit wieder laufen."

step "3/3 Umzug"
dc --profile tools run --rm move --commit
ok "Umgezogen. Die Kopie life_old und das alte Life bleiben als Sicherung unverändert."
