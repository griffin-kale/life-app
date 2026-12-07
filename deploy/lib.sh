# Shared helpers for the scripts in this folder. Source it, do not run it.
# Messages are German because the person at the terminal is.

set -euo pipefail
umask 077

LIFE_ETC="${LIFE_ETC:-/etc/life}"
SECRETS_DIR="$LIFE_ETC/secrets"
DEPLOY_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BACKUP_DIR="${BACKUP_DIR:-/var/backups/life}"
# The old Life (Next.js), kept as it is. Its compose file and data stay untouched.
OLD_DEPLOY="${OLD_DEPLOY:-/opt/life/deploy}"
# Users inside the containers: the app (see Dockerfile) and PostgreSQL.
APP_UID=1654
PG_UID=999

blue=$'\e[1;34m'; green=$'\e[1;32m'; red=$'\e[1;31m'; off=$'\e[0m'
step() { printf '\n%s▸ %s%s\n' "$blue" "$*" "$off"; }
ok()   { printf '%s✓ %s%s\n' "$green" "$*" "$off"; }
die()  { printf '%s✗ %s%s\n' "$red" "$*" "$off" >&2; exit 1; }

need_root() { [[ $EUID -eq 0 ]] || die "Bitte als root starten."; }

# Random value without special characters, so nothing needs escaping anywhere.
random_secret() { openssl rand -hex "${1:-32}"; }

dc() { (cd "$DEPLOY_DIR" && docker compose "$@"); }
old_dc() { (cd "$OLD_DEPLOY" && docker compose "$@"); }

# Set one line in deploy/.env without touching the others.
env_set() { # env_set <name> <value>
	local file="$DEPLOY_DIR/.env"
	touch "$file"
	if grep -q "^$1=" "$file"; then sed -i "s#^$1=.*#$1=$2#" "$file"; else echo "$1=$2" >> "$file"; fi
	chmod 600 "$file"
}

# Write one secret file into one container's folder. The value comes from stdin, never from an
# argument (process list). Only the container user that reads it can.
write_secret() { # write_secret <folder: db|app|owner> <name>   < value on stdin
	local dir="$SECRETS_DIR/$1" owner file
	case "$1" in db) owner=$PG_UID ;; app|owner) owner=$APP_UID ;; *) die "Unbekannter Ordner $1" ;; esac
	file="$dir/$2"
	install -d -m 500 -o "$owner" -g 0 "$dir"
	( umask 277; tr -d '\n' > "$file.new" )
	[[ -s "$file.new" ]] || { rm -f "$file.new"; die "Leerer Wert für $2. Nichts geändert."; }
	chown "$owner:0" "$file.new"
	mv -f "$file.new" "$file"
}

# Hidden input: not shown on screen, never in the process list.
ask_secret() { # ask_secret <prompt> <variable>
	local value
	read -rsp "$1: " value; echo
	[[ -n "$value" ]] || die "Leer. Abgebrochen, nichts geändert."
	printf -v "$2" '%s' "$value"
}

wait_for_db() {
	for _ in $(seq 1 60); do
		dc exec -T db pg_isready -U postgres -q && return 0
		sleep 2
	done
	die "Die Datenbank startet nicht. Prüfen mit: docker compose -f $DEPLOY_DIR/docker-compose.yml logs db"
}

wait_for_web() {
	for _ in $(seq 1 45); do
		[[ "$(docker inspect --format '{{.State.Health.Status}}' "$(dc ps -q web)" 2>/dev/null)" == "healthy" ]] && return 0
		sleep 2
	done
	die "Life meldet sich nicht gesund. Prüfen mit: docker compose -f $DEPLOY_DIR/docker-compose.yml logs web"
}

# psql as superuser inside the database container, over the local socket.
psql_super() { dc exec -T -u root db psql -U postgres -v ON_ERROR_STOP=1 -q "$@"; }

run_migrations() { dc --profile tools run --rm migrate; }

# Pin the base images to their current digest. After that they change only through
# "update.sh --images", never silently during a rebuild.
pin_images() {
	local pair name ref
	for pair in POSTGRES_IMAGE=postgres:16 CADDY_IMAGE=caddy:2 \
	            SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0 \
	            RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra; do
		name="${pair%%=*}"; ref="${pair#*=}"
		docker pull -q "$ref" >/dev/null
		env_set "$name" "$(docker image inspect --format '{{index .RepoDigests 0}}' "$ref")"
	done
}

# The old Life holds ports 80 and 443 while it runs.
old_running() { [[ -f "$OLD_DEPLOY/docker-compose.yml" ]] && [[ -n "$(old_dc ps -q caddy 2>/dev/null)" ]]; }
