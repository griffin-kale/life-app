-- Rest: silence, guided breathing, NSDR, Wim Hof breathing and winding down in the evening. Only the kind and the length are stored.
create table rest_sessions (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  kind text not null check (kind in ('silence', 'breath', 'nsdr', 'wimhof', 'winddown')),
  seconds integer not null check (seconds between 60 and 10800),
  created_at timestamptz not null default now()
);
create index rest_sessions_user_day on rest_sessions (user_id, day);
alter table rest_sessions enable row level security;
alter table rest_sessions force row level security;
create policy rest_sessions_own on rest_sessions
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
grant select, insert, update, delete on rest_sessions to life_app;
