-- Foundation: people, sessions and captured items.
-- Every table has row level security with FORCE. The app role sees nothing without a transaction context.

create table users (
  id uuid primary key default gen_random_uuid(),
  display_name text not null check (char_length(display_name) between 1 and 80),
  created_at timestamptz not null default now()
);

create table sessions (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  token_hash bytea not null unique check (octet_length(token_hash) = 32),
  created_at timestamptz not null default now(),
  last_seen_at timestamptz not null default now()
);

create table items (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  text text not null check (char_length(text) between 1 and 4000),
  status text not null default 'new' check (status in ('new', 'sorted', 'done', 'archived')),
  on_today boolean not null default false,
  today_rank integer,
  created_at timestamptz not null default now(),
  done_at timestamptz
);

create index items_on_today on items (user_id) where on_today;
create index items_done on items (user_id, done_at) where status = 'done';

alter table users enable row level security;
alter table users force row level security;
alter table sessions enable row level security;
alter table sessions force row level security;
alter table items enable row level security;
alter table items force row level security;

create policy users_own on users
  using (id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (id = nullif(current_setting('app.user_id', true), '')::uuid);

create policy items_own on items
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

-- A session is reachable by its own token hash (before the person is known) or by its owner.
create policy sessions_read on sessions for select
  using (token_hash = decode(nullif(current_setting('app.session_token_hash', true), ''), 'hex')
      or user_id = nullif(current_setting('app.user_id', true), '')::uuid);

create policy sessions_touch on sessions for update
  using (token_hash = decode(nullif(current_setting('app.session_token_hash', true), ''), 'hex'))
  with check (token_hash = decode(nullif(current_setting('app.session_token_hash', true), ''), 'hex'));

create policy sessions_end on sessions for delete
  using (token_hash = decode(nullif(current_setting('app.session_token_hash', true), ''), 'hex')
      or user_id = nullif(current_setting('app.user_id', true), '')::uuid);

create policy sessions_start on sessions for insert
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on users, sessions, items to life_app;
