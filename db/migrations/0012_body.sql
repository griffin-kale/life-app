-- Body: the training plan, every unit of training, meals with protein, body weight for the protein goal, and a cache of foods per person.
-- Body values stay in Life. Only meal sentences go to Claude, and only the barcode number to Open Food Facts.

create table training_plans (
  user_id uuid primary key references users (id) on delete cascade,
  block_start date not null check (extract(isodow from block_start) = 1),
  sessions_per_week smallint not null default 3 check (sessions_per_week between 2 and 4),
  volume jsonb not null check (jsonb_typeof(volume) = 'object'),
  choice jsonb not null check (jsonb_typeof(choice) = 'object'),
  reps jsonb not null default '{}' check (jsonb_typeof(reps) = 'object'),
  session_number integer not null default 0 check (session_number >= 0),
  updated_at timestamptz not null default now()
);

create table workouts (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  source text not null default 'life' check (source in ('life', 'whoop')),
  external_id text not null check (char_length(external_id) between 1 and 100),
  day date not null,
  kind text not null check (kind in ('strength', 'zone2', 'intervals', 'mobility', 'other')),
  minutes integer not null check (minutes between 1 and 600),
  zone2_minutes integer check (zone2_minutes between 0 and 600),
  sets jsonb check (sets is null or jsonb_typeof(sets) = 'array'),
  feedback jsonb check (feedback is null or jsonb_typeof(feedback) = 'object'),
  note text not null default '' check (char_length(note) <= 1500),
  created_at timestamptz not null default now(),
  unique (user_id, source, external_id)
);
create index workouts_user_day on workouts (user_id, day);

create table body_settings (
  user_id uuid primary key references users (id) on delete cascade,
  weight_kg numeric(4, 1) check (weight_kg between 30 and 250)
);

create table foods (
  user_id uuid not null references users (id) on delete cascade,
  ean text not null check (ean ~ '^(\d{8}|\d{12,14})$'),
  name text not null check (char_length(name) between 1 and 160),
  brand text check (brand is null or char_length(brand) <= 80),
  kcal numeric(6, 1), protein numeric(5, 1), carbs numeric(5, 1), fat numeric(5, 1), portion_grams numeric(6, 1),
  updated_at timestamptz not null default now(),
  primary key (user_id, ean)
);

create table meals (
  id uuid primary key default gen_random_uuid(),
  user_id uuid not null references users (id) on delete cascade,
  day date not null,
  meal text not null check (meal in ('breakfast', 'lunch', 'dinner', 'snack')),
  source text not null check (source in ('barcode', 'text')),
  name text not null check (char_length(name) between 1 and 160),
  grams numeric(6, 0) check (grams > 0 and grams <= 3000),
  kcal numeric(6, 1), kcal_to numeric(6, 1),
  protein numeric(5, 1), protein_to numeric(5, 1),
  carbs numeric(5, 1), fat numeric(5, 1),
  vegetables boolean not null default false,
  created_at timestamptz not null default now(),
  check (kcal_to is null or kcal is null or kcal_to >= kcal),
  check (protein_to is null or protein is null or protein_to >= protein)
);
create index meals_user_day on meals (user_id, day);

alter table training_plans enable row level security;
alter table training_plans force row level security;
alter table workouts enable row level security;
alter table workouts force row level security;
alter table body_settings enable row level security;
alter table body_settings force row level security;
alter table foods enable row level security;
alter table foods force row level security;
alter table meals enable row level security;
alter table meals force row level security;

create policy training_plans_own on training_plans
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy workouts_own on workouts
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy body_settings_own on body_settings
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy foods_own on foods
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
create policy meals_own on meals
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);

grant select, insert, update, delete on training_plans, workouts, body_settings, foods, meals to life_app;
