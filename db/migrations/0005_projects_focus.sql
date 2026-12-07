-- Fewer things at once: at most three active projects per person, each with hours per week as its goal.
-- The stopwatch measures real time per task; the time counts for the task's project.

create table projects (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  name text not null check (char_length(name) between 2 and 60),
  area text not null default 'work' check (area in ('work', 'body', 'rest', 'people', 'money', 'time')),
  status text not null default 'active' check (status in ('active', 'parked', 'handed_over', 'done')),
  next_step text not null default '' check (char_length(next_step) <= 140),
  hours_per_week numeric(4, 1) not null default 4 check (hours_per_week between 0.5 and 40),
  percent integer check (percent between 0 and 100),
  eighty_asked boolean not null default false,
  handed_to text check (handed_to is null or char_length(handed_to) <= 60),
  moved_at timestamptz not null default now(),
  created_at timestamptz not null default now(),
  done_at timestamptz
);
create index projects_user on projects (user_id, status);

-- The limit is hard. The app checks it first to answer kindly; this trigger holds even if a code path forgets.
create function projects_enforce_limit() returns trigger language plpgsql as $$
begin
  if new.status = 'active' and (tg_op = 'INSERT' or old.status <> 'active') then
    perform pg_advisory_xact_lock(4712, hashtext(new.user_id::text));
    if (select count(*) from projects where user_id = new.user_id and status = 'active' and id <> new.id) >= 3 then
      raise exception 'at most three active projects' using errcode = 'LF001';
    end if;
  end if;
  return new;
end $$;
create trigger projects_limit before insert or update of status on projects
  for each row execute function projects_enforce_limit();

alter table items add column project_id uuid references projects (id) on delete set null;
create index items_project on items (project_id) where project_id is not null;

create table focus_blocks (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  item_id uuid references items (id) on delete set null,
  project_id uuid references projects (id) on delete set null,
  title text not null check (char_length(title) between 1 and 120),
  started_at timestamptz not null,
  ended_at timestamptz,
  paused_at timestamptz,
  pause_seconds integer not null default 0 check (pause_seconds >= 0),
  minutes integer check (minutes >= 0)
);
create index focus_blocks_user on focus_blocks (user_id, started_at desc);
-- One running block per person, held by the database.
create unique index focus_blocks_one_running on focus_blocks (user_id) where ended_at is null;

alter table projects enable row level security;
alter table projects force row level security;
alter table focus_blocks enable row level security;
alter table focus_blocks force row level security;

create policy projects_own on projects
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy focus_blocks_own on focus_blocks
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on projects, focus_blocks to life_app;
