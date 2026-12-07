-- Calendar: the iCloud access on the server belongs to the person who set Life up, nobody else.
alter table setup_state add column owner_id uuid references users (id) on delete set null deferrable initially deferred;
-- Existing installs: the first person is the owner. Row security is lifted only for this one statement.
alter table users no force row level security;
alter table setup_state no force row level security;
update setup_state set owner_id = (select id from users order by created_at, id limit 1) where claimed_at is not null and owner_id is null;
alter table users force row level security;
alter table setup_state force row level security;

create table calendars (
  user_id uuid not null references users (id) on delete cascade,
  href text not null check (char_length(href) between 10 and 500),
  name text not null check (char_length(name) between 1 and 80),
  color text not null default '' check (char_length(color) <= 9),
  shown boolean not null default true,
  kind text not null check (kind in ('private', 'family', 'work')),
  primary key (user_id, href)
);

create table appointments (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null,
  calendar_href text not null,
  uid text not null check (char_length(uid) <= 200),
  starts_at timestamptz not null,
  ends_at timestamptz not null,
  all_day boolean not null,
  title text not null check (char_length(title) <= 200),
  foreign key (user_id, calendar_href) references calendars (user_id, href) on delete cascade,
  unique (user_id, calendar_href, uid, starts_at)
);
create index appointments_user_time on appointments (user_id, starts_at);

create table calendar_sync (
  user_id uuid primary key references users (id) on delete cascade,
  synced_at timestamptz,
  error text check (error is null or char_length(error) <= 200)
);

alter table calendars enable row level security;
alter table calendars force row level security;
alter table appointments enable row level security;
alter table appointments force row level security;
alter table calendar_sync enable row level security;
alter table calendar_sync force row level security;
create policy calendars_own on calendars
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy appointments_own on appointments
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy calendar_sync_own on calendar_sync
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
grant select, insert, update, delete on calendars, appointments, calendar_sync to life_app;
