#!/usr/bin/env bash
# Prepares the new Life on the server, next to the old one. Run once:
#
#   bash /opt/life-net/deploy/setup.sh
#
# What a person types (hidden, never shown or logged): the Anthropic key. Everything else the
# server generates itself: database passwords, the enrolment code, the push key. They exist
# nowhere but in /etc/life/secrets. The database starts empty, there is no sample data.
# Nothing goes public here: the old Life keeps running until switch.sh.

# shellcheck disable=SC2154 # variables set through printf -v
# shellcheck source=deploy/lib.sh
source "$(dirname "$0")/lib.sh"
need_root
DOMAIN="${DOMAIN:-life.gneuss.xyz}"

[[ -d "$SECRETS_DIR" ]] && die "Schon eingerichtet ($SECRETS_DIR existiert). Nichts geändert. Neue Version: update.sh"
[[ -f "$DEPLOY_DIR/docker-compose.yml" ]] || die "Bitte aus dem Projektordner starten."
command -v docker >/dev/null || die "Docker fehlt."

cat <<-TEXT
	${blue}Neues Life vorbereiten${off}
	Danach steht alles bereit, öffentlich ist noch nichts. Das alte Life läuft weiter.
TEXT

step "1/5 Eingaben"
ask_secret "Anthropic-Schlüssel (für Claude, wird nicht angezeigt)" anthropic_key
[[ ${#anthropic_key} -ge 32 ]] || die "Der Schlüssel ist zu kurz. Nichts geändert."

step "2/5 Geheimnisse erzeugen und ablegen"
owner_pw="$(random_secret 32)"
app_pw="$(random_secret 32)"
random_secret 32 | write_secret db db_superuser_password
printf '%s' "$owner_pw" | write_secret db db_owner_password
printf '%s' "$app_pw" | write_secret db db_app_password
printf 'Host=db;Database=life;Username=life_owner;Password=%s' "$owner_pw" | write_secret owner db_owner_connection
printf 'Host=db;Database=life;Username=life_app;Password=%s' "$app_pw" | write_secret app db_app_connection
random_secret 24 | write_secret app enrollment_code
printf '%s' "$anthropic_key" | write_secret app anthropic_api_key
unset owner_pw app_pw anthropic_key
env_set DOMAIN "$DOMAIN"
ok "Geheimnisse in $SECRETS_DIR, jedes nur für den Container lesbar, der es braucht"

step "3/5 Basis-Images festlegen und Life bauen (dauert ein paar Minuten)"
pin_images
dc build web
dc run --rm --no-deps caddy caddy validate --config /etc/caddy/Caddyfile >/dev/null 2>&1 \
	|| die "Die Caddy-Konfiguration ist ungültig. Es läuft noch nichts."
ok "Images auf festem Stand, Life gebaut, Caddy-Konfiguration gültig"

step "4/5 Datenbank anlegen"
dc up -d db
wait_for_db
psql_super -f /bootstrap/01_roles.sql
run_migrations
ok "Leere Datenbank mit zwei Rollen und allen Tabellen"

step "5/5 Schlüssel für Mitteilungen"
# The migrator writes the key into a folder only its container user may write to.
key_dir="$(mktemp -d)"
chown "$APP_UID" "$key_dir"
dc --profile tools run --rm --no-deps -v "$key_dir:/out" --entrypoint dotnet migrate migrator/Life.Migrator.dll --new-push-key /out >/dev/null
write_secret app vapid_private_key < "$key_dir/vapid_private_key"
rm -f "$key_dir/vapid_private_key"
rmdir "$key_dir"
ok "Schlüssel für Mitteilungen erzeugt"

cat <<-TEXT

	${green}Vorbereitet.${off} Das alte Life läuft unverändert weiter.

	Nächster Schritt, wenn du umschalten willst:
	    bash $DEPLOY_DIR/switch.sh
TEXT
