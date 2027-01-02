#!/usr/bin/env bash
# Enters the key of an outside service, hidden, and restarts Life.
#
#   bash /opt/life-net/deploy/secret.sh anthropic   new Anthropic key
#   bash /opt/life-net/deploy/secret.sh whoop       WHOOP client ID and secret (developer.whoop.com)
#   bash /opt/life-net/deploy/secret.sh icloud      Apple ID and app-specific password (appleid.apple.com)
#   bash /opt/life-net/deploy/secret.sh wir         page "Wir": link of the shared iCloud calendar, place of the forecast
#   bash /opt/life-net/deploy/secret.sh mail        sign-in codes by mail: Cloudflare account id, send-only token, sender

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
	mail)
		echo "Versand über Cloudflare Email Sending. Der Token darf nur Mails senden (Berechtigung Email Sending: Edit)."
		read -rp "Cloudflare Account-ID (32 Zeichen, steht rechts in der Übersicht der Domain): " account_id
		ask_secret "API-Token für Email Sending" mail_token
		read -rp "Absender (z. B. life@gneuss.xyz): " mail_from
		[[ "$account_id" =~ ^[0-9a-f]{32}$ && "$mail_from" == *@* && ${#mail_token} -ge 32 ]] || die "Ein Wert hat nicht die erwartete Form. Nichts geändert."
		printf '%s' "$account_id" | write_secret app cloudflare_account_id
		printf '%s' "$mail_token" | write_secret app cloudflare_mail_token
		printf '%s' "$mail_from" | write_secret app mail_from ;;
	wir)
		echo 'Den Link gibt es in der Kalender-App: beim gemeinsamen Kalender „Öffentlicher Kalender“ einschalten, dann „Link teilen“.'
		echo "Wer den Link kennt, kann den Kalender lesen. Er bleibt hier auf dem Server."
		ask_secret "Link des Kalenders" link
		[[ "$link" =~ ^(webcal|https)://(p[0-9]{1,3}-)?caldav\.icloud\.com/published/[A-Za-z0-9/_-]{20,400}$ ]] || die "Das ist kein öffentlicher iCloud-Kalenderlink. Nichts geändert."
		read -rp "Ort für das Wetter als Breite,Länge mit Punkt (z. B. 52.52,13.40): " place
		[[ "$place" =~ ^[0-9]{1,2}(\.[0-9]{1,2})?,[0-9]{1,3}(\.[0-9]{1,2})?$ ]] || die "Der Ort hat nicht die erwartete Form. Nichts geändert."
		printf '%s' "$link" | write_secret app shared_calendar
		printf '%s' "$place" | write_secret app weather_place ;;
	*) die "Bitte anthropic, whoop, icloud, wir oder mail angeben." ;;
esac
unset value client_id client_secret apple_id app_password link mail_token
if [[ -n "$(dc ps -q web 2>/dev/null)" ]]; then
	dc up -d --force-recreate web
	wait_for_web
fi
ok "Gespeichert, Life nutzt den neuen Wert"
