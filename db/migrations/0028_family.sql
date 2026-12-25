-- Family time on Heute (Peter, 25.12.2026): one tick per day for ten minutes alone with each child. Only the date is stored, no names.
create table family_days (
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  created_at timestamptz not null default now(),
  primary key (user_id, day)
);
alter table family_days enable row level security;
alter table family_days force row level security;
create policy family_days_own on family_days
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
grant select, insert, update, delete on family_days to life_app;
