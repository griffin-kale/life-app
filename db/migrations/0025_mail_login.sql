-- Sign-in with a code by mail, next to the passkey (Peter, 7.12.2026).
-- The address is needed to send the code. Before the person is known it is found only by its hash.
alter table users add column email text
  check (email is null or (char_length(email) between 3 and 254 and email = lower(email) and email like '%_@_%'));
alter table users add column email_lookup bytea unique check (email_lookup is null or octet_length(email_lookup) = 32);
alter table users add constraint users_email_pair check ((email is null) = (email_lookup is null));

create policy users_by_email on users for select
  using (email_lookup = decode(nullif(current_setting('app.login_email', true), ''), 'hex'));

-- One code per sign-in. The browser holds a random flow token in a cookie; the database holds only its hash
-- and an HMAC of token and code with a server key. 10 minutes, 5 attempts, once.
create table login_codes (
  flow_hash bytea primary key check (octet_length(flow_hash) = 32),
  user_id uuid not null references users(id) on delete cascade,
  purpose text not null check (purpose in ('login', 'confirm')),
  code_hash bytea not null check (octet_length(code_hash) = 32),
  expires_at timestamptz not null,
  attempts smallint not null default 0 check (attempts between 0 and 5),
  used_at timestamptz,
  created_at timestamptz not null default now()
);
create index login_codes_user on login_codes (user_id);

alter table login_codes enable row level security;
alter table login_codes force row level security;

create policy login_codes_own on login_codes
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

-- Before the person is known, a code is reachable only through the hash of its own flow token.
create policy login_codes_by_flow on login_codes
  using (flow_hash = decode(nullif(current_setting('app.login_flow', true), ''), 'hex'))
  with check (flow_hash = decode(nullif(current_setting('app.login_flow', true), ''), 'hex'));

grant select, insert, update, delete on login_codes to life_app;
