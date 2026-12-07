#!/usr/bin/env bash
# From the Mac: copies the code to the server and runs one script there, in one connection.
#
#   bash deploy/deploy.sh life-server            new version (update.sh)
#   bash deploy/deploy.sh life-server setup      once: prepare next to the old Life
#   bash deploy/deploy.sh life-server switch     switch from the old to the new Life
#   bash deploy/deploy.sh life-server move       move the old data, after the passkey
#   bash deploy/deploy.sh life-server back       back to the old Life
#
# Touch ID comes twice: once for copying, once for the script.
set -euo pipefail
HOST="${1:?Server fehlt, z. B. life-server}"
ACTION="${2:-update}"
case "$ACTION" in update|setup|switch|move|back|backup) ;; *) echo "Unbekannt: $ACTION" >&2; exit 1 ;; esac
cd "$(dirname "$0")/.."
if ! git diff --quiet || ! git diff --cached --quiet; then
	echo "Es gibt nicht eingecheckte Änderungen. Nichts kopiert." >&2
	exit 1
fi

# Only the code. deploy/.env stays on the server; secrets never leave it.
rsync -az --delete --exclude .git/ --exclude 'bin/' --exclude 'obj/' --exclude tests/ --exclude deploy/.env \
	./ "root@$HOST:/opt/life-net/"
ssh -t -o StrictHostKeyChecking=accept-new "root@$HOST" "bash /opt/life-net/deploy/$ACTION.sh"
