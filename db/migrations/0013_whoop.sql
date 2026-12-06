-- WHOOP: the link with encrypted tokens, the one-time states of the sign-in at WHOOP, and the body values per day.
-- Body values stay in Life and never go to Claude.

create table whoop_links (
  user_id uuid primary key references users (id) on delete cascade,
  access_token bytea not null,
  refresh_token bytea not null,
  expires_at timestamptz not null,
  synced_at timestamptz,
  sync_error text check (sync_error is null or char_length(sync_error) <= 200),
  linked_at timestamptz not null default now()
);

-- The return from WHOOP arrives from another site, so the strict session cookie does not come with it.
-- The state, stored only as SHA-256, says whose return it is. It works once and for ten minutes.
create table oauth_states (
  state_hash bytea primary key check (octet_length(state_hash) = 32),
  user_id uuid not null references users (id) on delete cascade,
  provider text not null check (provider in ('whoop')),
  created_at timestamptz not null default now()
);

create table body_days (
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  sleep_minutes integer check (sleep_minutes between 0 and 1440),
  sleep_performance smallint check (sleep_performance between 0 and 100),
  recovery smallint check (recovery between 0 and 100),
  hrv numeric(6, 1) check (hrv between 0 and 500),
  resting_hr smallint check (resting_hr between 20 and 250),
  strain numeric(4, 1) check (strain between 0 and 21),
  updated_at timestamptz not null default now(),
  primary key (user_id, day)
);

alter table workouts add column strain numeric(4, 1) check (strain between 0 and 21);
alter table workouts add column sport text check (sport is null or char_length(sport) <= 60);

alter table whoop_links enable row level security;
alter table whoop_links force row level security;
alter table oauth_states enable row level security;
alter table oauth_states force row level security;
alter table body_days enable row level security;
alter table body_days force row level security;

create policy whoop_links_own on whoop_links
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
-- The background sync sees only who is linked, nothing else.
create policy whoop_links_worker on whoop_links for select
  using (current_setting('app.worker', true) = 'whoop');
create policy oauth_states_own on oauth_states
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
-- On return only the row whose hash the request brings is visible, and it can only be deleted.
create policy oauth_states_return_read on oauth_states for select
  using (state_hash = decode(nullif(current_setting('app.oauth_state', true), ''), 'hex'));
create policy oauth_states_return_delete on oauth_states for delete
  using (state_hash = decode(nullif(current_setting('app.oauth_state', true), ''), 'hex'));
create policy body_days_own on body_days
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on whoop_links, oauth_states, body_days to life_app;
