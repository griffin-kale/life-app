-- People in the person's life and the contacts with them. Names here are also protected names, so they never reach Claude in clear text.
create table people (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  name text not null check (char_length(name) between 2 and 60),
  circle text not null check (circle in ('family', 'friends', 'team', 'network')),
  birthday date,
  rhythm_days smallint not null check (rhythm_days in (7, 14, 21, 30, 60, 90)),
  created_at timestamptz not null default now(),
  unique (id, user_id)
);
create unique index people_user_name on people (user_id, lower(name));

create table contacts (
  id uuid primary key default gen_random_uuid(),
  person_id uuid not null,
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  kind text not null check (kind in ('meet', 'call', 'message', 'item')),
  minutes integer check (minutes between 1 and 1440),
  item_id uuid references items (id) on delete set null,
  created_at timestamptz not null default now(),
  foreign key (person_id, user_id) references people (id, user_id) on delete cascade
);
create index contacts_person_day on contacts (person_id, day desc);
create unique index contacts_item on contacts (person_id, item_id) where item_id is not null;

alter table people enable row level security;
alter table people force row level security;
alter table contacts enable row level security;
alter table contacts force row level security;
create policy people_own on people
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy contacts_own on contacts
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
grant select, insert, update, delete on people, contacts to life_app;
