-- Notifications by Web Push. A subscription belongs to one person; its keys only encrypt for that device.
create table push_subscriptions (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  endpoint text not null unique check (char_length(endpoint) between 10 and 1000),
  p256dh text not null check (char_length(p256dh) between 80 and 100),
  auth text not null check (char_length(auth) between 20 and 30),
  created_at timestamptz not null default now()
);
create index push_subscriptions_user on push_subscriptions (user_id);

create table push_settings (
  user_id uuid primary key references users (id) on delete cascade,
  morning boolean not null default true,
  evening boolean not null default true,
  warning boolean not null default true,
  afternoon boolean not null default true,
  week_start boolean not null default true,
  morning_at smallint not null default 420 check (morning_at between 0 and 1439),
  evening_at smallint not null default 1230 check (evening_at between 0 and 1439)
);

-- Each kind at most once a day: the row is written before sending.
create table push_sent (
  user_id uuid not null references users (id) on delete cascade,
  key text not null check (key in ('morning', 'evening', 'warning', 'afternoon', 'weekstart')),
  day date not null,
  primary key (user_id, key, day)
);

alter table push_subscriptions enable row level security;
alter table push_subscriptions force row level security;
alter table push_settings enable row level security;
alter table push_settings force row level security;
alter table push_sent enable row level security;
alter table push_sent force row level security;

create policy push_subscriptions_own on push_subscriptions
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy push_settings_own on push_settings
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy push_sent_own on push_sent
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
-- The sender may see who has a device, nothing else.
create policy push_subscriptions_sender on push_subscriptions for select
  using (current_setting('app.worker', true) = 'push');

grant select, insert, update, delete on push_subscriptions, push_settings, push_sent to life_app;
