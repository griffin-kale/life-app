-- The schema of the old Life (Next.js) as its last version left it, for the move tests only.
-- Copied from lib/db.ts and lib/migrationen.ts of the old app. Test data in it is invented.
create table haushalte (id text primary key, name text not null, created_at timestamptz not null default now());
create table nutzer (id text primary key, haushalt_id text not null references haushalte(id), name text not null, rolle text not null default 'erwachsen',
  created_at timestamptz not null default now(), gewicht_kg numeric);
create table settings (key text primary key, value text not null);
create table projekte (id bigserial primary key, user_id text not null, name text not null, bereich text not null default 'geschaeft',
  status text not null default 'aktiv', schritt text not null default '', stunden numeric(4,1) not null default 4, prozent int,
  achtzig_gefragt boolean not null default false, abgegeben_an text, bewegt timestamptz not null default now(), erstellt timestamptz not null default now(), fertig_am timestamptz);
create table items (
  id uuid primary key default gen_random_uuid(), created_at timestamptz not null default now(), updated_at timestamptz not null default now(),
  status text not null default 'neu', typ text not null default 'gedanke', text text not null, roh text, url text, titel text, quelle text, kategorie text,
  art text, schritt text, begruendung text, kern text, frage text, parken_bis timestamptz, fehler text, ziel text, hebel smallint, aufwand_min integer,
  frist date, wer text, delegieren_an text, stapel text, rang integer, grund text, sortiert_am timestamptz, zeit text, zeit_tag date, erledigt_at timestamptz,
  merged_into uuid, manuell_tag date, manuell_stapel text, user_id text not null default 'peter', wenn text, energie smallint, an_coach boolean not null default false,
  projekt_id bigint references projekte(id), titel_fest boolean not null default false, notiz text, heute_fest boolean not null default false);
create table korrekturen (id bigserial primary key, created_at timestamptz not null default now(), item_id uuid not null references items(id), von text, zu text not null,
  user_id text not null default 'peter');
create table credentials (id text primary key, public_key bytea not null, counter bigint not null default 0, transports text, created_at timestamptz not null default now(),
  user_id text not null default 'peter');
create table checkins (id bigserial primary key, user_id text not null, art text not null, tag date not null, antworten jsonb not null, created_at timestamptz not null default now());
create table koerper_tage (user_id text not null, tag date not null, schlaf_min integer, schlaf_leistung integer, erholung integer, hrv numeric, ruhepuls integer,
  belastung numeric, updated_at timestamptz not null default now(), primary key (user_id, tag));
create table trainings (id bigserial primary key, user_id text not null, quelle text not null, extern_id text not null, tag date not null, start timestamptz,
  dauer_min integer, art text not null, sport text, belastung numeric, zone2_min integer, zone45_min integer, saetze jsonb, feedback jsonb,
  created_at timestamptz not null default now());
create table training_stand (user_id text primary key, stand jsonb not null, updated_at timestamptz not null default now());
create table lebensmittel (ean text primary key, name text not null, marke text, kcal numeric, protein numeric, kh numeric, fett numeric, portion_g numeric,
  updated_at timestamptz not null default now());
create table mahlzeiten (id bigserial primary key, user_id text not null, tag date not null, created_at timestamptz not null default now(), mahlzeit text not null,
  quelle text not null, name text not null, gramm numeric, kcal numeric, kcal_bis numeric, protein numeric, protein_bis numeric, kh numeric, fett numeric, gemuese boolean);
create table ruhe (id bigserial primary key, user_id text not null, tag date not null, art text not null, dauer_sek integer not null, created_at timestamptz not null default now());
create table geld_toepfe (id bigserial primary key, haushalt_id text not null, name text not null, art text not null, betrag_cent integer not null default 0,
  stand_cent integer not null default 0, start date not null default current_date, sortierung integer not null default 0, aktiv boolean not null default true,
  created_at timestamptz not null default now());
create table geld_buchungen (id bigserial primary key, haushalt_id text not null, user_id text not null, tag date not null, cent integer not null,
  topf_id bigint references geld_toepfe(id), was text not null, quelle text not null, created_at timestamptz not null default now());
create table geld_posten (id bigserial primary key, haushalt_id text not null, art text not null, name text not null, cent integer not null, created_at timestamptz not null default now());
create table geld_profil (haushalt_id text primary key, ruecklage_cent integer not null default 0, sparrate_cent integer not null default 0, puffer_monate integer not null default 12,
  updated_at timestamptz not null default now());
create table personen (id bigserial primary key, user_id text not null, name text not null, kreis text not null, geburtstag date, takt_tage integer not null default 21,
  notiz text, created_at timestamptz not null default now());
create table kontakte (id bigserial primary key, user_id text not null, person_id bigint not null references personen(id), tag date not null, art text not null,
  minuten integer, item_id uuid, created_at timestamptz not null default now());
create table zeit_kaufen (id bigserial primary key, user_id text not null, was text not null, stunden_monat numeric not null, kosten_cent integer,
  status text not null default 'idee', created_at timestamptz not null default now());
create table coach_chat (id bigserial primary key, user_id text not null, tag date not null, rolle text not null, text text not null,
  created_at timestamptz not null default now(), experte boolean not null default false);
create table standort (id bigserial primary key, user_id text not null, etappe smallint not null, antworten jsonb not null, auswertung jsonb, created_at timestamptz not null default now());
create table kalender (user_id text not null, href text not null, name text not null, farbe text not null default '', an boolean not null default true,
  art text not null default 'privat', primary key (user_id, href));
create table rueckmeldungen (id bigserial primary key, user_id text not null, art text not null, bereich text not null, gewicht text not null, text text,
  seite text, version text, geraet text, status text not null default 'neu', github_nr integer, created_at timestamptz not null default now());
create table saisons (id bigserial primary key, user_id text not null, start date not null, ende date not null, leitsatz text not null default '', erstellt timestamptz not null default now());
create table saison_ziele (id bigserial primary key, saison_id bigint not null references saisons(id), user_id text not null, bereich text not null, titel text not null,
  zielwert int, stand int not null default 0, wenn text not null default '', dann text not null default '');
create table hebel (id bigserial primary key, ziel_id bigint not null references saison_ziele(id), user_id text not null, titel text not null, art text not null default 'kalender',
  pos int not null default 0);
create table hebel_wochen (hebel_id bigint not null references hebel(id), user_id text not null, montag date not null, bewertung text not null, primary key (hebel_id, montag));
create table fokus_bloecke (id bigserial primary key, user_id text not null, item_id uuid, titel text not null default '', start timestamptz not null default now(),
  minuten int not null, pause int not null, musik text not null, test boolean not null default false, ende timestamptz, bewertung text, bereich text,
  projekt_id bigint, stoppuhr boolean not null default false, pausiert timestamptz, pause_sek int not null default 0);
create table coach_merken (id bigserial primary key, user_id text not null, text text not null, erstellt timestamptz not null default now());
create table ablage (user_id text primary key, salz text not null, iterationen int not null, pass_block text not null, wieder_block text not null,
  erstellt timestamptz not null default now(), zuletzt date);
create table ablage_bloecke (id uuid primary key default gen_random_uuid(), user_id text not null, block text not null, erstellt timestamptz not null default now(),
  geaendert timestamptz not null default now());
create table hunderter (id bigserial primary key, user_id text not null, start date not null, erstellt timestamptz not null default now(),
  name text not null default 'Die Hunderter', tage int not null default 100, joker int not null default 10, standards jsonb, beendet date);
create table hunderter_joker (hunderter_id bigint not null references hunderter(id), user_id text not null, tag date not null, primary key (hunderter_id, tag));
create table hunderter_tage (hunderter_id bigint not null references hunderter(id), user_id text not null, tag date not null, content int not null default 0,
  hand jsonb not null default '{}'::jsonb, leben jsonb, fazit text not null default '', bremsen text[] not null default '{}', abgeschlossen boolean not null default false,
  primary key (hunderter_id, tag));
create table lebenslinie (user_id text not null, stufe text not null, ziel text not null default '', arbeit text not null default '', geaendert timestamptz not null default now(),
  primary key (user_id, stufe));
