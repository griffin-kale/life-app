-- Challenge, the rest: five small life tasks per day, one per area of life, and the close of the day with one sentence and what slowed it down.

create table challenge_life_tasks (
  challenge_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  area text not null check (area in ('body', 'people', 'rest', 'money', 'time')),
  text text not null check (char_length(text) between 5 and 90),
  done boolean not null default false,
  primary key (challenge_id, day, area),
  foreign key (challenge_id, user_id) references challenges (id, user_id) on delete cascade
);

create table challenge_days (
  challenge_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  note text not null default '' check (char_length(note) <= 300),
  brakes text[] not null default '{}' check (brakes <@ array['appointments', 'energy', 'interruptions', 'plan', 'family', 'nothing']),
  closed_at timestamptz not null default now(),
  primary key (challenge_id, day),
  foreign key (challenge_id, user_id) references challenges (id, user_id) on delete cascade
);

alter table challenge_life_tasks enable row level security;
alter table challenge_life_tasks force row level security;
alter table challenge_days enable row level security;
alter table challenge_days force row level security;

create policy challenge_life_tasks_own on challenge_life_tasks
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy challenge_days_own on challenge_days
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on challenge_life_tasks, challenge_days to life_app;
