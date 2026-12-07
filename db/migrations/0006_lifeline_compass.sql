-- Lifeline: from the goal in twenty years down to this week. Compass: where the person stands and what counts right now.

create table lifeline (
  user_id uuid not null references users (id) on delete cascade,
  level text not null check (level in ('twenty', 'five', 'year', 'season', 'week')),
  goal text not null default '' check (char_length(goal) <= 300),
  work text not null default '' check (char_length(work) <= 200),
  changed_at timestamptz not null default now(),
  primary key (user_id, level)
);

create table compass (
  user_id uuid primary key references users (id) on delete cascade,
  bottleneck_area text check (bottleneck_area in ('work', 'body', 'rest', 'people', 'money', 'time')),
  bottleneck_text text not null default '' check (char_length(bottleneck_text) <= 140),
  onboarded_on date
);

-- How the person rates the five areas of life. Stays in Life, never goes to Claude.
create table area_ratings (
  user_id uuid not null references users (id) on delete cascade,
  area text not null check (area in ('body', 'rest', 'people', 'money', 'time')),
  value smallint not null check (value in (2, 4, 6, 8, 10)),
  rated_at timestamptz not null default now(),
  primary key (user_id, area)
);

alter table lifeline enable row level security;
alter table lifeline force row level security;
alter table compass enable row level security;
alter table compass force row level security;
alter table area_ratings enable row level security;
alter table area_ratings force row level security;

create policy lifeline_own on lifeline
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy compass_own on compass
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy area_ratings_own on area_ratings
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on lifeline, compass, area_ratings to life_app;
