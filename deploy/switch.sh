#!/usr/bin/env bash
# Switches from the old Life to the new one on the same address:
#   1. backs up the old database, 2. stops the old app and its Caddy (the old database keeps running
#   for the move, nothing is deleted), 3. starts the new Life, 4. shows the enrolment code once.
#
#   bash /opt/life-net/deploy/switch.sh
#
# Back to the old Life at any time: back.sh

# shellcheck source=deploy/lib.sh
source "$(dirname "$0")/lib.sh"
need_root
[[ -d "$SECRETS_DIR" ]] || die "Noch nicht vorbereitet. Erst setup.sh."

cat <<-TEXT
	${blue}Vom alten auf das neue Life umschalten${off}
	Das alte Life geht aus, seine Daten bleiben unverändert. Zurück geht es mit back.sh.
TEXT
read -rp "Tippe UMSCHALTEN: " answer
[[ "$answer" == "UMSCHALTEN" ]] || die "Abgebrochen. Nichts geändert."

if old_running; then
	step "1/3 Altes Life sichern und anhalten"
	install -d -m 700 "$BACKUP_DIR"
	stamp="$(date +%Y%m%d-%H%M%S)"
	old_dc exec -T db pg_dump -U life -d life | gzip > "$BACKUP_DIR/old-life-$stamp.sql.gz"
	[[ -s "$BACKUP_DIR/old-life-$stamp.sql.gz" ]] || die "Die Sicherung ist leer. Nichts angehalten."
	old_dc stop app caddy
	ok "Sicherung in $BACKUP_DIR/old-life-$stamp.sql.gz, altes Life angehalten, alte Datenbank läuft weiter"
else
	step "1/3 Altes Life läuft nicht, nichts anzuhalten"
fi

step "2/3 Neues Life starten"
# App and Caddy start fresh with the network as the compose file describes it. They hold no data.
dc rm -sf web caddy >/dev/null 2>&1 || true
docker network rm life-net_edge >/dev/null 2>&1 || true
dc up -d --remove-orphans
wait_for_web
ok "Life, Datenbank und Caddy laufen"

step "3/3 Prüfen"
domain="$(grep -m1 '^DOMAIN=' "$DEPLOY_DIR/.env" | cut -d= -f2-)"
claimed="$(psql_super -d life -tAc "select claimed_at is not null from setup_state")"
if [[ "$claimed" == "t" ]]; then
	ok "Schon eingerichtet. Anmelden unter https://$domain"
	exit 0
fi

cat <<-TEXT

	${green}Umgeschaltet.${off}

	${blue}1. Passkey anlegen${off}
	   Auf dem iPhone https://$domain/setup öffnen, deinen vollen Namen eintragen
	   (dann sieht Claude ihn nie) und diesen Einrichtungscode:
	       $(cat "$SECRETS_DIR/app/enrollment_code")

	${blue}2. Daten umziehen${off}
	       bash $DEPLOY_DIR/move.sh

	Danach den Bildschirm leeren, damit der Code nicht stehen bleibt:  clear
TEXT
