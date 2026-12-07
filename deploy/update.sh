#!/usr/bin/env bash
# Brings a new version onto the server: backup, build, migrate, restart.
# deploy.sh on the Mac copies the code and calls this.
#
#   bash /opt/life-net/deploy/update.sh            new version, base images stay as they are
#   bash /opt/life-net/deploy/update.sh --images   also move the base images to their newest state

# shellcheck source=deploy/lib.sh
source "$(dirname "$0")/lib.sh"
need_root
[[ -d "$SECRETS_DIR" ]] || die "Noch nicht eingerichtet. Erst setup.sh."
[[ -f "$DEPLOY_DIR/.env" ]] || die "deploy/.env fehlt."

if [[ "${1:-}" == "--images" ]]; then
	step "Basis-Images erneuern"
	pin_images
fi
step "Bauen"
dc build web
step "Sichern"
bash "$DEPLOY_DIR/backup.sh"
step "Migrationen"
run_migrations
step "Neu starten"
if old_running; then
	# Before switch.sh only the database runs; the app waits for the switch.
	ok "Das alte Life läuft noch. Neue Version gebaut und migriert, gestartet wird mit switch.sh."
	exit 0
fi
dc up -d --remove-orphans
wait_for_web
ok "Die neue Version läuft"
