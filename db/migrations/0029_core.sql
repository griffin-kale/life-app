-- The core for 2027 (Peter, 26.12.2026): three things a day, sport at noon, an evening routine, one hour on Sunday, everything else rests.
-- 0028 belongs to the open branch "familie-heute". Nothing here changes existing entries.

-- One of the three things of a week, named by its Monday. A past week's thing that stayed open is back on the Ponyhof list by itself.
alter table items add column week_of date check (week_of is null or extract(isodow from week_of) = 1);
create index items_week on items (user_id, week_of) where week_of is not null;

alter table push_settings
  add column sport boolean not null default true,
  add column sport_at smallint not null default 750 check (sport_at between 0 and 1439);
alter table push_sent drop constraint push_sent_key_check;
alter table push_sent add constraint push_sent_key_check check (key in ('morning', 'evening', 'warning', 'afternoon', 'weekstart', 'sport'));

-- The hour on Sunday, one per planned week. It remembers the step, so a break does not start it over.
create table sunday_hours (
  user_id uuid not null references users (id) on delete cascade,
  monday date not null check (extract(isodow from monday) = 1),
  step smallint not null default 1 check (step between 1 and 5),
  neglected text check (neglected in ('time', 'people', 'rest', 'body', 'money')),
  started_at timestamptz not null default now(),
  finished_at timestamptz,
  primary key (user_id, monday)
);
alter table sunday_hours enable row level security;
alter table sunday_hours force row level security;
create policy sunday_hours_own on sunday_hours
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
grant select, insert, update, delete on sunday_hours to life_app;
