#!/usr/bin/env bash
# Back to the old Life: stops the new app and its Caddy, starts the old ones again.
# Nothing is deleted. What was entered in the new Life meanwhile stays only there.
#
#   bash /opt/life-net/deploy/back.sh

# shellcheck source=deploy/lib.sh
source "$(dirname "$0")/lib.sh"
need_root
[[ -f "$OLD_DEPLOY/docker-compose.yml" ]] || die "Das alte Life fehlt unter $OLD_DEPLOY."
read -rp "Zurück auf das alte Life? Dann tippe ZURUECK: " answer
[[ "$answer" == "ZURUECK" ]] || die "Abgebrochen. Nichts geändert."
dc stop web caddy
old_dc start db app caddy
ok "Das alte Life läuft wieder. Das neue ist angehalten, seine Daten bleiben."
