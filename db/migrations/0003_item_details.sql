-- What Claude adds when it sorts an item, what the person writes themselves, and the names Claude never sees.

alter table items
  add column raw_text text,
  add column url text,
  add column type text not null default 'thought' check (type in ('thought', 'quote', 'video', 'book', 'link')),
  add column category text check (category in ('bottleneck', 'decision', 'task', 'project', 'private', 'note', 'idea', 'knowledge')),
  add column wealth_kind text check (wealth_kind in ('time', 'social', 'mental', 'body', 'money')),
  add column title text check (title is null or char_length(title) between 1 and 200),
  add column title_locked boolean not null default false,
  add column next_step text check (next_step is null or char_length(next_step) <= 300),
  add column reason text check (reason is null or char_length(reason) <= 200),
  add column core_idea text check (core_idea is null or char_length(core_idea) <= 1200),
  add column question text check (question is null or char_length(question) <= 400),
  add column parked_until timestamptz,
  add column leverage smallint check (leverage between 0 and 3),
  add column effort_minutes integer check (effort_minutes in (15, 60, 240)),
  add column due_on date,
  add column note text check (note is null or char_length(note) <= 4000),
  add column sort_error text check (sort_error is null or char_length(sort_error) <= 200),
  add column sort_attempts smallint not null default 0,
  add column updated_at timestamptz not null default now();

alter table items drop constraint items_text_check;
alter table items add constraint items_text_check check (char_length(text) between 1 and 8000);

-- The sorter runs without a person. It may only see items that still wait, and nothing else.
create policy items_sorter on items for select
  using (current_setting('app.worker', true) = 'sorter' and status = 'new');

create table protected_names (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  name text not null check (char_length(name) between 2 and 80),
  kind text not null check (kind in ('person', 'company', 'place')),
  origin text not null check (origin in ('self', 'manual', 'learned')),
  created_at timestamptz not null default now(),
  unique (user_id, name)
);

alter table protected_names enable row level security;
alter table protected_names force row level security;

-- Names protect everyone in the household: every signed-in person's calls mask all of them.
create policy protected_names_read on protected_names for select
  using (nullif(current_setting('app.user_id', true), '') is not null);
create policy protected_names_add on protected_names for insert
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy protected_names_change on protected_names for update
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy protected_names_remove on protected_names for delete
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on protected_names to life_app;
