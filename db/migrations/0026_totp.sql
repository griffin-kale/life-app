-- Sign-in with a code from an authenticator app (TOTP, RFC 6238), next to the passkey (Peter, 7.12.2026).
-- The secret is stored encrypted with a server key; the last used time step stops a code from working twice.
alter table users add column totp_secret bytea check (totp_secret is null or octet_length(totp_secret) between 40 and 80);
alter table users add column totp_last_step bigint;
