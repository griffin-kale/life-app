-- Fixed focus blocks next to the stopwatch: focus and break of a fixed length, music or silence, a rating afterwards.
-- A block can count for a focus standard of the running challenge. The music test compares kinds of music over 14 days.

alter table focus_blocks add column kind text not null default 'stopwatch' check (kind in ('stopwatch', 'block'));
alter table focus_blocks add column planned_minutes smallint;
alter table focus_blocks add column break_minutes smallint;
alter table focus_blocks add column music text check (music in ('classic', 'wave', 'noise', 'silence'));
alter table focus_blocks add column music_test boolean not null default false;
alter table focus_blocks add column rating text check (rating in ('stuck', 'okay', 'flow'));
alter table focus_blocks add column standard_id uuid;
-- The person sits in the key, because foreign keys check past row security.
alter table focus_blocks add constraint focus_blocks_standard foreign key (standard_id, user_id)
  references challenge_standards (id, user_id) on delete set null (standard_id);
alter table focus_blocks add constraint focus_blocks_shape check (
  (kind = 'stopwatch' and planned_minutes is null and break_minutes is null and music is null and not music_test and standard_id is null)
  or (kind = 'block' and planned_minutes is not null and break_minutes is not null and music is not null
      and (planned_minutes, break_minutes) in ((25, 5), (50, 10), (90, 20))));
create index focus_blocks_standard on focus_blocks (standard_id) where standard_id is not null;

create table music_tests (
  user_id uuid primary key references users (id) on delete cascade,
  started_on date not null
);
alter table music_tests enable row level security;
alter table music_tests force row level security;
create policy music_tests_own on music_tests
  using (user_id = nullif(current_setting('app.user_id', true), '')::uuid)
  with check (user_id = nullif(current_setting('app.user_id', true), '')::uuid);
grant select, insert, update, delete on music_tests to life_app;
