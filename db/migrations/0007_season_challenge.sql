-- Season: twelve weeks, at most three goals, each with at most three routines that get a rating per week.
-- Challenge: a fixed number of days with at most three daily standards and a few jokers.

create table seasons (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  starts_on date not null check (extract(isodow from starts_on) = 1),
  ends_on date not null,
  motto text not null default '' check (char_length(motto) <= 140),
  created_at timestamptz not null default now(),
  check (ends_on = starts_on + 83),
  unique (id, user_id)
);

-- Seasons of one person never overlap, so there is always at most one running.
create function seasons_no_overlap() returns trigger language plpgsql as $$
begin
  perform pg_advisory_xact_lock(4714, hashtext(new.user_id::text));
  if exists (select 1 from seasons where user_id = new.user_id and id <> new.id and starts_on <= new.ends_on and ends_on >= new.starts_on) then
    raise exception 'seasons overlap' using errcode = 'LF003';
  end if;
  return new;
end $$;
create trigger seasons_overlap before insert or update of starts_on, ends_on on seasons
  for each row execute function seasons_no_overlap();

create table season_goals (
  id uuid primary key default gen_random_uuid(),
  season_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  area text not null check (area in ('work', 'body', 'rest', 'people', 'money', 'time')),
  title text not null check (char_length(title) between 3 and 140),
  target integer check (target between 1 and 100000),
  progress integer not null default 0 check (progress between 0 and 100000),
  if_text text not null default '' check (char_length(if_text) <= 100),
  then_text text not null default '' check (char_length(then_text) <= 140),
  created_at timestamptz not null default now(),
  unique (season_id, area),
  unique (id, user_id),
  -- A child always belongs to the same person as its parent. Foreign keys do not see row level security.
  foreign key (season_id, user_id) references seasons (id, user_id) on delete cascade
);
create index season_goals_user on season_goals (user_id);

create table routines (
  id uuid primary key default gen_random_uuid(),
  goal_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  title text not null check (char_length(title) between 3 and 100),
  kind text not null default 'calendar' check (kind in ('calendar', 'ritual')),
  position integer not null default 0,
  unique (id, user_id),
  foreign key (goal_id, user_id) references season_goals (id, user_id) on delete cascade
);
create index routines_goal on routines (goal_id);

create table routine_weeks (
  routine_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  monday date not null check (extract(isodow from monday) = 1),
  rating text not null check (rating in ('on_course', 'adjust', 'off')),
  primary key (routine_id, monday),
  foreign key (routine_id, user_id) references routines (id, user_id) on delete cascade
);

create table challenges (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  name text not null check (char_length(name) between 2 and 40),
  starts_on date not null,
  days integer not null check (days in (30, 66, 100)),
  jokers integer not null check (jokers between 0 and 20),
  ended_on date,
  created_at timestamptz not null default now(),
  unique (id, user_id)
);
-- One open challenge per person, held by the database.
create unique index challenges_one_open on challenges (user_id) where ended_on is null;

create table challenge_standards (
  id uuid primary key default gen_random_uuid(),
  challenge_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  name text not null check (char_length(name) between 2 and 24),
  kind text not null default 'check' check (kind in ('check', 'focus')),
  position integer not null default 0,
  unique (id, user_id),
  foreign key (challenge_id, user_id) references challenges (id, user_id) on delete cascade
);
create index challenge_standards_challenge on challenge_standards (challenge_id);

-- 1 is half, 2 is full. No row means nothing done.
create table challenge_marks (
  standard_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  value smallint not null check (value in (1, 2)),
  primary key (standard_id, day),
  foreign key (standard_id, user_id) references challenge_standards (id, user_id) on delete cascade
);

create table challenge_jokers (
  challenge_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  primary key (challenge_id, day),
  foreign key (challenge_id, user_id) references challenges (id, user_id) on delete cascade
);

-- Fewer things at once. The app checks first to answer kindly; these triggers hold even if a code path forgets.
create function enforce_three_children() returns trigger language plpgsql as $$
declare
  parent uuid;
  amount integer;
begin
  if tg_table_name = 'season_goals' then
    parent := new.season_id;
    perform pg_advisory_xact_lock(4713, hashtext(parent::text));
    select count(*) into amount from season_goals where season_id = parent;
  elsif tg_table_name = 'routines' then
    parent := new.goal_id;
    perform pg_advisory_xact_lock(4713, hashtext(parent::text));
    select count(*) into amount from routines where goal_id = parent;
  else
    parent := new.challenge_id;
    perform pg_advisory_xact_lock(4713, hashtext(parent::text));
    select count(*) into amount from challenge_standards where challenge_id = parent;
  end if;
  if amount >= 3 then
    raise exception 'at most three per parent' using errcode = 'LF002';
  end if;
  return new;
end $$;
create trigger season_goals_limit before insert on season_goals for each row execute function enforce_three_children();
create trigger routines_limit before insert on routines for each row execute function enforce_three_children();
create trigger challenge_standards_limit before insert on challenge_standards for each row execute function enforce_three_children();

alter table seasons enable row level security;
alter table seasons force row level security;
alter table season_goals enable row level security;
alter table season_goals force row level security;
alter table routines enable row level security;
alter table routines force row level security;
alter table routine_weeks enable row level security;
alter table routine_weeks force row level security;
alter table challenges enable row level security;
alter table challenges force row level security;
alter table challenge_standards enable row level security;
alter table challenge_standards force row level security;
alter table challenge_marks enable row level security;
alter table challenge_marks force row level security;
alter table challenge_jokers enable row level security;
alter table challenge_jokers force row level security;

create policy seasons_own on seasons
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy season_goals_own on season_goals
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy routines_own on routines
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy routine_weeks_own on routine_weeks
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy challenges_own on challenges
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy challenge_standards_own on challenge_standards
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy challenge_marks_own on challenge_marks
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy challenge_jokers_own on challenge_jokers
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on seasons, season_goals, routines, routine_weeks,
  challenges, challenge_standards, challenge_marks, challenge_jokers to life_app;
