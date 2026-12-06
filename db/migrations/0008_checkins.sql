-- Check-ins: a few answers to tap in the morning, in the evening and once a week. One per kind and day; the weekly one sits on the Monday.
-- The answers stay in Life. Week starts remember that the person went through the review of a week.

create table checkins (
  user_id uuid not null references users (id) on delete cascade,
  kind text not null check (kind in ('morning', 'evening', 'week')),
  day date not null,
  answers jsonb not null check (jsonb_typeof(answers) = 'object' and pg_column_size(answers) <= 8000),
  created_at timestamptz not null default now(),
  primary key (user_id, kind, day),
  check (kind <> 'week' or extract(isodow from day) = 1)
);

create table week_starts (
  user_id uuid not null references users (id) on delete cascade,
  monday date not null check (extract(isodow from monday) = 1),
  done_at timestamptz not null default now(),
  primary key (user_id, monday)
);

alter table checkins enable row level security;
alter table checkins force row level security;
alter table week_starts enable row level security;
alter table week_starts force row level security;

create policy checkins_own on checkins
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy week_starts_own on week_starts
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on checkins, week_starts to life_app;
