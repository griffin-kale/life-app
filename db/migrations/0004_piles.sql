-- Piles: where Claude's sort run puts open items. Today itself belongs to the person and is never touched by it.

alter table items
  add column pile text check (pile in ('now', 'week', 'delegate', 'parked', 'drop')),
  add column pile_rank integer,
  add column pile_reason text check (pile_reason is null or char_length(pile_reason) <= 160),
  add column piled_at timestamptz,
  add column manual_day date,
  add column manual_pile text check (manual_pile in ('now', 'week', 'delegate', 'parked', 'drop')),
  add column merged_into uuid references items (id) on delete set null,
  add column owner text not null default 'me' check (owner in ('me', 'delegate')),
  add column delegate_to text check (delegate_to is null or char_length(delegate_to) <= 60);

update items set pile = 'now' where on_today;
create index items_pile on items (user_id, pile) where status = 'sorted';

-- Every move by hand is a correction the sort run learns from.
create table corrections (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  item_id uuid not null references items (id) on delete cascade,
  from_pile text,
  to_pile text not null,
  created_at timestamptz not null default now()
);
create index corrections_user on corrections (user_id, created_at desc);

-- One row per person for the sort run: what is asked for, when it last ran, what went wrong.
create table sort_runs (
  user_id uuid primary key references users (id) on delete cascade,
  requested text check (requested in ('day', 'addendum')),
  day date,
  ran_at timestamptz,
  error text check (error is null or char_length(error) <= 200)
);

alter table corrections enable row level security;
alter table corrections force row level security;
alter table sort_runs enable row level security;
alter table sort_runs force row level security;

create policy corrections_own on corrections
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

create policy sort_runs_own on sort_runs
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

-- The sorter may see who asked for a run, nothing else.
create policy sort_runs_sorter on sort_runs for select
  using (current_setting('app.worker', true) = 'sorter' and requested is not null);

grant select, insert, update, delete on corrections, sort_runs to life_app;
