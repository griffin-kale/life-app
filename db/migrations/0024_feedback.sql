-- Feedback about Life itself: what it is, where, how much it hurts, in the person's own words.
create table feedback (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  kind text not null check (kind in ('bug', 'improvement', 'idea')),
  area text not null check (char_length(area) between 2 and 30),
  weight text not null check (weight in ('minor', 'annoying', 'blocking')),
  text text check (text is null or char_length(text) <= 2000),
  status text not null default 'new' check (status in ('new', 'planned', 'done', 'declined')),
  created_at timestamptz not null default now()
);
create index feedback_user on feedback (user_id, created_at desc);
alter table feedback enable row level security;
alter table feedback force row level security;
create policy feedback_own on feedback
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
grant select, insert, update, delete on feedback to life_app;
