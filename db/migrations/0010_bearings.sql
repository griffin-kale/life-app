-- The big location assessment in three stages, about twelve minutes each: where the person stands, where they want to go, what slows them down.
-- Answers and Claude's evaluation are kept per round; only what the person takes over lands in their bearings.

create table assessments (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  stage smallint not null check (stage between 1 and 3),
  answers jsonb not null check (jsonb_typeof(answers) = 'object' and pg_column_size(answers) <= 32000),
  summary text not null default '' check (char_length(summary) <= 600),
  suggestions jsonb not null default '[]' check (jsonb_typeof(suggestions) = 'array' and jsonb_array_length(suggestions) <= 6),
  evaluated boolean not null default false,
  created_at timestamptz not null default now()
);
create index assessments_user on assessments (user_id, stage, created_at desc);

-- What the person took over: a personal focus in one area of life, values, what stays aside this season, and how the bottleneck was derived.
create table bearings (
  user_id uuid primary key references users (id) on delete cascade,
  focus_area text check (focus_area in ('body', 'rest', 'people', 'money', 'time')),
  focus_text text not null default '' check (char_length(focus_text) <= 300),
  values_text text not null default '' check (char_length(values_text) <= 300),
  aside_text text not null default '' check (char_length(aside_text) <= 300),
  derivation text not null default '' check (char_length(derivation) <= 500)
);

-- Earlier self-ratings, so Life can compare later. The current one stays in area_ratings.
create table area_rating_history (
  user_id uuid not null references users (id) on delete cascade,
  rated_on date not null,
  area text not null check (area in ('body', 'rest', 'people', 'money', 'time')),
  value smallint not null check (value in (2, 4, 6, 8, 10)),
  primary key (user_id, rated_on, area)
);

alter table assessments enable row level security;
alter table assessments force row level security;
alter table bearings enable row level security;
alter table bearings force row level security;
alter table area_rating_history enable row level security;
alter table area_rating_history force row level security;

create policy assessments_own on assessments
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy bearings_own on bearings
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy area_rating_history_own on area_rating_history
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on assessments, bearings, area_rating_history to life_app;
