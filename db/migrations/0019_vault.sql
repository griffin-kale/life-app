-- The vault: encrypted in the browser. The server holds only the wrapped content key and opaque blocks.
-- Nothing here can be read on the server, neither by Life nor by anyone with the database.
create table vaults (
  user_id uuid primary key references users (id) on delete cascade,
  salt text not null check (char_length(salt) = 24),
  iterations integer not null check (iterations between 600000 and 5000000),
  pass_block text not null check (char_length(pass_block) between 40 and 200),
  recovery_block text not null check (char_length(recovery_block) between 40 and 200),
  last_answered date,
  created_at timestamptz not null default now()
);

create table vault_blocks (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references vaults (user_id) on delete cascade,
  block text not null check (char_length(block) between 40 and 96000),
  changed_at timestamptz not null default now()
);
create index vault_blocks_user on vault_blocks (user_id, changed_at desc);

-- The lock: open for one session only, five minutes from the last use.
alter table sessions add column vault_open_until timestamptz;

alter table vaults enable row level security;
alter table vaults force row level security;
alter table vault_blocks enable row level security;
alter table vault_blocks force row level security;
create policy vaults_own on vaults
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy vault_blocks_own on vault_blocks
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
grant select, insert, update, delete on vaults, vault_blocks to life_app;
