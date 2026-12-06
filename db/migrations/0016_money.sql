-- Money: pots (weekly frames, savings goals, pocket money), spendings, monthly items and the reserve.
-- Amounts in cents. They stay in Life: Claude sees at most the words of a spending, never an amount.

create table money_pots (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  name text not null check (char_length(name) between 1 and 40),
  kind text not null check (kind in ('week', 'savings', 'child')),
  amount_cents integer not null check (amount_cents between 1 and 10000000),
  balance_cents integer not null default 0 check (balance_cents between 0 and 1000000000),
  starts_on date not null,
  position integer not null default 0,
  active boolean not null default true,
  unique (id, user_id)
);

create table money_bookings (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  cents integer not null check (cents between 1 and 10000000),
  text text not null check (char_length(text) between 1 and 120),
  pot_id uuid,
  created_at timestamptz not null default now(),
  foreign key (pot_id, user_id) references money_pots (id, user_id) on delete set null (pot_id)
);
create index money_bookings_user_day on money_bookings (user_id, day desc);

create table money_items (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  kind text not null check (kind in ('income', 'fixed', 'debt')),
  name text not null check (char_length(name) between 1 and 60),
  cents integer not null check (cents between 1 and 100000000)
);

create table money_profile (
  user_id uuid primary key references users (id) on delete cascade,
  reserve_cents bigint not null default 0 check (reserve_cents between 0 and 100000000000),
  savings_rate_cents integer not null default 0 check (savings_rate_cents between 0 and 100000000),
  buffer_months smallint not null default 12 check (buffer_months in (3, 6, 9, 12))
);

alter table money_pots enable row level security;
alter table money_pots force row level security;
alter table money_bookings enable row level security;
alter table money_bookings force row level security;
alter table money_items enable row level security;
alter table money_items force row level security;
alter table money_profile enable row level security;
alter table money_profile force row level security;

create policy money_pots_own on money_pots
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy money_bookings_own on money_bookings
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy money_items_own on money_items
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy money_profile_own on money_profile
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on money_pots, money_bookings, money_items, money_profile to life_app;
