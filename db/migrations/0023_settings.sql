-- A fresh passkey confirmation of this session, for changes to sign-in (adding or removing a passkey). Five minutes.
alter table sessions add column confirmed_until timestamptz;
-- When a passkey was last used, so the settings can show which device is which.
alter table passkeys add column last_used_at timestamptz;
-- Adding a passkey for a signed-in person is its own kind of ceremony, never mixed up with the first enrolment.
alter table passkey_ceremonies drop constraint passkey_ceremonies_kind_check;
alter table passkey_ceremonies add constraint passkey_ceremonies_kind_check check (kind in ('create', 'get', 'add'));
