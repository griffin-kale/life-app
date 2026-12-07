-- Sign-in with passkeys only. No passwords for people.

create table passkeys (
  credential_id bytea primary key check (octet_length(credential_id) between 1 and 1023),
  user_id uuid not null references users (id) on delete cascade,
  public_key bytea not null,
  name text check (name is null or char_length(name) between 1 and 80),
  sign_count bigint not null default 0,
  transports text[],
  is_user_verified boolean not null,
  is_backup_eligible boolean not null,
  is_backed_up boolean not null,
  attestation_object bytea not null,
  client_data_json bytea not null,
  created_at timestamptz not null default now()
);

create index passkeys_user on passkeys (user_id);

-- One running sign-in or enrolment per browser. The cookie holds 32 random bytes, the table only their hash.
create table passkey_ceremonies (
  id_hash bytea primary key check (octet_length(id_hash) = 32),
  kind text not null check (kind in ('create', 'get')),
  state text not null,
  pending_user_id uuid,
  pending_display_name text check (pending_display_name is null or char_length(pending_display_name) between 1 and 80),
  created_at timestamptz not null default now()
);

-- Whether the first person has been enrolled. Holds no personal data.
create table setup_state (
  id boolean primary key default true check (id),
  claimed_at timestamptz
);
insert into setup_state default values;

-- Counters for rate limits. Keys are hashes of a purpose, never an address or a mail.
create table rate_limits (
  key bytea primary key check (octet_length(key) = 32),
  window_start timestamptz not null,
  hits integer not null
);

alter table passkeys enable row level security;
alter table passkeys force row level security;
alter table passkey_ceremonies enable row level security;
alter table passkey_ceremonies force row level security;
alter table setup_state enable row level security;
alter table setup_state force row level security;
alter table rate_limits enable row level security;
alter table rate_limits force row level security;

create policy passkeys_own on passkeys
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

-- Before the person is known, a passkey is reachable only by its own credential id.
create policy passkeys_by_credential on passkeys for select
  using (credential_id = decode(nullif(current_setting('app.credential_id', true), ''), 'hex'));

create policy ceremonies_own on passkey_ceremonies
  using (id_hash = decode(nullif(current_setting('app.ceremony_hash', true), ''), 'hex'))
  with check (id_hash = decode(nullif(current_setting('app.ceremony_hash', true), ''), 'hex'));

create policy setup_read on setup_state for select using (true);
create policy setup_claim on setup_state for update
  using (claimed_at is null) with check (claimed_at is not null);

create policy rate_limits_own on rate_limits
  using (key = decode(nullif(current_setting('app.rate_key', true), ''), 'hex'))
  with check (key = decode(nullif(current_setting('app.rate_key', true), ''), 'hex'));

grant select, insert, update, delete on passkeys, passkey_ceremonies, rate_limits to life_app;
grant select, update on setup_state to life_app;
