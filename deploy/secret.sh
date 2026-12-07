#!/usr/bin/env bash
# Enters the key of an outside service, hidden, and restarts Life.
#
#   bash /opt/life-net/deploy/secret.sh anthropic   new Anthropic key
#   bash /opt/life-net/deploy/secret.sh whoop       WHOOP client ID and secret (developer.whoop.com)
#   bash /opt/life-net/deploy/secret.sh icloud      Apple ID and app-specific password (appleid.apple.com)

# shellcheck disable=SC2154 # variables set through printf -v
# shellcheck source=deploy/lib.sh
source "$(dirname "$0")/lib.sh"
need_root
[[ -d "$SECRETS_DIR/app" ]] || die "Noch nicht eingerichtet. Erst setup.sh."

case "${1:-}" in
	anthropic)
		ask_secret "Anthropic-Schlüssel" value
		[[ ${#value} -ge 32 ]] || die "Zu kurz. Nichts geändert."
		printf '%s' "$value" | write_secret app anthropic_api_key ;;
	whoop)
		domain="$(grep -m1 '^DOMAIN=' "$DEPLOY_DIR/.env" | cut -d= -f2-)"
		echo "Bei WHOOP als Weiterleitung eintragen: https://$domain/whoop/callback"
		ask_secret "WHOOP Client-ID" client_id
		ask_secret "WHOOP Client-Secret" client_secret
		[[ ${#client_id} -ge 32 && ${#client_secret} -ge 32 ]] || die "Ein Wert ist zu kurz. Nichts geändert."
		printf '%s' "$client_id" | write_secret app whoop_client_id
		printf '%s' "$client_secret" | write_secret app whoop_client_secret
		[[ -f "$SECRETS_DIR/app/whoop_token_key" ]] || random_secret 32 | write_secret app whoop_token_key ;;
	icloud)
		ask_secret "Apple-ID" apple_id
		ask_secret "App-spezifisches Passwort (vier Gruppen à vier Buchstaben)" app_password
		[[ "$apple_id" == *@* && "$app_password" =~ ^[a-z]{4}-[a-z]{4}-[a-z]{4}-[a-z]{4}$ ]] || die "Apple-ID oder Passwort hat nicht die erwartete Form. Nichts geändert."
		printf '%s' "$apple_id" | write_secret app icloud_user
		printf '%s' "$app_password" | write_secret app icloud_app_password ;;
	*) die "Bitte anthropic, whoop oder icloud angeben." ;;
esac
unset value client_id client_secret apple_id app_password
if [[ -n "$(dc ps -q web 2>/dev/null)" ]]; then
	dc up -d --force-recreate web
	wait_for_web
fi
ok "Gespeichert, Life nutzt den neuen Wert"
