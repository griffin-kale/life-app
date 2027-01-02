#!/usr/bin/env bash
# From the Mac: copies the code to the server and runs one script there, in one connection.
#
#   bash deploy/deploy.sh life-server            new version (update.sh)
#   bash deploy/deploy.sh life-server setup      once: prepare next to the old Life
#   bash deploy/deploy.sh life-server switch     switch from the old to the new Life
#   bash deploy/deploy.sh life-server move       move the old data, after the passkey
#   bash deploy/deploy.sh life-server back       back to the old Life
#   bash deploy/deploy.sh life-server mail       enter the mail login for sign-in codes
#   bash deploy/deploy.sh life-server wir        enter the shared calendar and the place of the forecast
#
# Touch ID comes twice: once for copying, once for the script.
set -euo pipefail
HOST="${1:?Server fehlt, z. B. life-server}"
ACTION="${2:-update}"
case "$ACTION" in update|setup|switch|move|back|backup|mail|wir) ;; *) echo "Unbekannt: $ACTION" >&2; exit 1 ;; esac
cd "$(dirname "$0")/.."
if [[ "$(git rev-parse --abbrev-ref HEAD)" != "main" ]]; then
	echo "Aufgespielt wird nur main. Erst: git checkout main && git pull" >&2
	exit 1
fi
if ! git diff --quiet || ! git diff --cached --quiet; then
	echo "Es gibt nicht eingecheckte Änderungen. Nichts kopiert." >&2
	exit 1
fi

# Only what is committed: no node_modules, build output or files of an older checkout reach the server.
# The server unpacks into a fresh folder and then mirrors it, so a deleted file goes away there too.
# deploy/.env and the secrets stay on the server.
git archive --format=tar HEAD | ssh -o StrictHostKeyChecking=accept-new "root@$HOST" \
	'set -e; rm -rf /opt/life-net.incoming; mkdir -p /opt/life-net.incoming /opt/life-net; tar -x -C /opt/life-net.incoming; rsync -a --delete --exclude deploy/.env /opt/life-net.incoming/ /opt/life-net/; rm -rf /opt/life-net.incoming'
if [[ "$ACTION" == "mail" || "$ACTION" == "wir" ]]; then
	ssh -t -o StrictHostKeyChecking=accept-new "root@$HOST" "bash /opt/life-net/deploy/secret.sh $ACTION"
else
	ssh -t -o StrictHostKeyChecking=accept-new "root@$HOST" "bash /opt/life-net/deploy/$ACTION.sh"
fi
