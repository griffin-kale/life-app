#!/usr/bin/env bash
# Backs up the database of the new Life into /var/backups/life (only root can read it).
# Keeps the newest 30 backups of the new Life; older ones of the new Life go. Backups of the
# old Life (old-life-*) are never touched.
#
#   bash /opt/life-net/deploy/backup.sh
# Nightly at 3:17 after: bash /opt/life-net/deploy/backup.sh --install

# shellcheck source=deploy/lib.sh
source "$(dirname "$0")/lib.sh"
need_root

if [[ "${1:-}" == "--install" ]]; then
	printf '17 3 * * * root bash %s/backup.sh >> /var/log/life-backup.log 2>&1\n' "$DEPLOY_DIR" > /etc/cron.d/life-backup
	chmod 644 /etc/cron.d/life-backup
	ok "Jede Nacht um 3:17 Uhr eine Sicherung"
	exit 0
fi

install -d -m 700 "$BACKUP_DIR"
[[ -n "$(dc ps -q db 2>/dev/null)" ]] || { ok "Datenbank läuft nicht, keine Sicherung nötig"; exit 0; }
file="$BACKUP_DIR/life-$(date +%Y%m%d-%H%M%S).dump"
dc exec -T db pg_dump -U postgres -d life -Fc > "$file.new"
[[ -s "$file.new" ]] || { rm -f "$file.new"; die "Die Sicherung ist leer."; }
mv "$file.new" "$file"
find "$BACKUP_DIR" -maxdepth 1 -name 'life-*.dump' -printf '%T@ %p\n' | sort -rn | tail -n +31 | cut -d' ' -f2- | xargs -r rm -f
ok "Sicherung: $file"
