-- Milestones of the compass: reached once, never lost. And the season goals the coach proposed, waiting for the person's choice.
create table milestones (
  user_id uuid not null references users (id) on delete cascade,
  code text not null check (code ~ '^[a-z0-9]{2,20}$'),
  reached_on date not null,
  primary key (user_id, code)
);

create table coach_season_ideas (
  user_id uuid not null references users (id) on delete cascade,
  area text not null check (area in ('work', 'body', 'rest', 'people', 'money', 'time')),
  title text not null check (char_length(title) between 3 and 80),
  created_at timestamptz not null default now(),
  primary key (user_id, area)
);

alter table milestones enable row level security;
alter table milestones force row level security;
alter table coach_season_ideas enable row level security;
alter table coach_season_ideas force row level security;
create policy milestones_own on milestones
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy coach_season_ideas_own on coach_season_ideas
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
grant select, insert, update, delete on milestones, coach_season_ideas to life_app;
