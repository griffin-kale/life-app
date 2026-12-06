-- The coach: what it remembers (the notes the person sees and can strike), the conversation of each day
-- and the sentence of the day after the morning and the evening check-in.
create table coach_notes (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  text text not null check (char_length(text) between 3 and 200),
  created_at timestamptz not null default now()
);
create index coach_notes_user on coach_notes (user_id, created_at);

create table coach_messages (
  id bigint generated always as identity primary key,
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  role text not null check (role in ('me', 'coach', 'life')),
  text text not null check (char_length(text) between 1 and 4000),
  expert boolean not null default false,
  created_at timestamptz not null default now()
);
create index coach_messages_user on coach_messages (user_id, day, id);

create table coach_days (
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  kind text not null check (kind in ('morning', 'evening')),
  status text not null default 'waiting' check (status in ('waiting', 'done', 'failed')),
  text text check (text is null or char_length(text) <= 400),
  gesture text check (gesture is null or char_length(gesture) <= 200),
  requested_at timestamptz not null default now(),
  primary key (user_id, day, kind)
);

alter table coach_notes enable row level security;
alter table coach_notes force row level security;
alter table coach_messages enable row level security;
alter table coach_messages force row level security;
alter table coach_days enable row level security;
alter table coach_days force row level security;

create policy coach_notes_own on coach_notes
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy coach_messages_own on coach_messages
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy coach_days_own on coach_days
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
-- The coach writer may see who waits for a sentence, nothing else.
create policy coach_days_writer on coach_days for select
  using (current_setting('app.worker', true) = 'coach' and status = 'waiting');

grant select, insert, update, delete on coach_notes, coach_messages, coach_days to life_app;
