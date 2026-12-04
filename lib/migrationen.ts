import type { TransactionSql } from 'postgres';

/**
 * Nummerierte Schritte für die Datenbank, ab 0.24.
 * Das Grundschema in `lib/db.ts` bleibt wie es ist (idempotent, `if not exists`).
 * Alles Neue kommt als Schritt hierher: nur anhängen, nie ändern oder umnummerieren.
 * Jeder Schritt läuft in einer eigenen Transaktion, `schema_version` merkt sich, was durch ist.
 */
export type Migration = { nr: number; name: string; run: (tx: TransactionSql) => Promise<unknown> };

/** Einstellungen, die ab 0.24 pro Mensch gelten. Der alte Schlüssel ohne Suffix bleibt eine Version stehen. */
export const PRO_NUTZER = ['kontext', 'ziele', 'team', 'push', 'kompass_stunde', 'sort_am', 'sort_tag'] as const;
/** Ab Schritt 4 pro Mensch: von Claude gelernte Namen. */
export const PRO_NUTZER_2 = ['namen_auto'] as const;

export const MIGRATIONEN: Migration[] = [
  {
    nr: 1, name: 'Fehlende Indizes für Korrekturen und Ruhe',
    run: async (tx) => {
      await tx`create index if not exists korrekturen_item on korrekturen (item_id)`;
      await tx`create index if not exists ruhe_tag on ruhe (user_id, tag)`;
    },
  },
  {
    nr: 2, name: 'Einstellungen pro Mensch',
    run: (tx) => tx`
      insert into settings (key, value)
      select key || ':peter', value from settings where key in ${tx(PRO_NUTZER as unknown as string[])}
      on conflict (key) do nothing`,
  },
  {
    nr: 3, name: 'Gesendete Mitteilungen pro Mensch',
    run: (tx) => tx`
      insert into settings (key, value)
      select 'gesendet:peter:' || substr(key, length('gesendet:') + 1), value from settings
      where key like 'gesendet:%' and key not like 'gesendet:peter:%'
      on conflict (key) do nothing`,
  },
  {
    nr: 4, name: 'Gelernte Namen pro Mensch',
    run: (tx) => tx`
      insert into settings (key, value)
      select key || ':peter', value from settings where key in ${tx(PRO_NUTZER_2 as unknown as string[])}
      on conflict (key) do nothing`,
  },
  {
    nr: 5, name: 'Saison mit Zielen, Hebeln und Wochenbewertung (Life 2.0, Phase 2)',
    run: async (tx) => {
      await tx`create table if not exists saisons (
        id bigserial primary key, user_id text not null, start date not null, ende date not null,
        leitsatz text not null default '', erstellt timestamptz not null default now())`;
      await tx`create index if not exists saisons_user on saisons (user_id, ende desc)`;
      await tx`create table if not exists saison_ziele (
        id bigserial primary key, saison_id bigint not null references saisons(id) on delete cascade, user_id text not null,
        bereich text not null, titel text not null, zielwert int, stand int not null default 0,
        wenn text not null default '', dann text not null default '', unique (saison_id, bereich))`;
      await tx`create index if not exists saison_ziele_user on saison_ziele (user_id)`;
      await tx`create table if not exists hebel (
        id bigserial primary key, ziel_id bigint not null references saison_ziele(id) on delete cascade, user_id text not null,
        titel text not null, art text not null default 'kalender', pos int not null default 0)`;
      await tx`create index if not exists hebel_ziel on hebel (ziel_id)`;
      await tx`create table if not exists hebel_wochen (
        hebel_id bigint not null references hebel(id) on delete cascade, user_id text not null,
        montag date not null, bewertung text not null, primary key (hebel_id, montag))`;
    },
  },
  {
    nr: 6, name: 'Fokusblöcke mit Musik und Bewertung (0.27)',
    run: async (tx) => {
      await tx`create table if not exists fokus_bloecke (
        id bigserial primary key, user_id text not null, item_id uuid references items(id) on delete set null,
        titel text not null default '', start timestamptz not null default now(), minuten int not null, pause int not null,
        musik text not null, test boolean not null default false, ende timestamptz, bewertung text)`;
      await tx`create index if not exists fokus_user on fokus_bloecke (user_id, start desc)`;
    },
  },
  {
    nr: 7, name: 'Merkzettel des Coachs und Expertenmeinung (0.29)',
    run: async (tx) => {
      await tx`create table if not exists coach_merken (
        id bigserial primary key, user_id text not null, text text not null, erstellt timestamptz not null default now())`;
      await tx`create index if not exists coach_merken_user on coach_merken (user_id, id)`;
      await tx`alter table coach_chat add column if not exists experte boolean not null default false`;
    },
  },
  {
    nr: 8, name: 'Ablage mit Ende-zu-Ende-Verschlüsselung (0.30)',
    run: async (tx) => {
      // Der Server kennt nur Salz, Wiederholungen und verschlüsselte Blöcke. Art, Titel und Text liegen im Block.
      await tx`create table if not exists ablage (
        user_id text primary key, salz text not null, iterationen int not null,
        pass_block text not null, wieder_block text not null, erstellt timestamptz not null default now())`;
      await tx`create table if not exists ablage_bloecke (
        id uuid primary key default gen_random_uuid(), user_id text not null, block text not null,
        erstellt timestamptz not null default now(), geaendert timestamptz not null default now())`;
      await tx`create index if not exists ablage_bloecke_user on ablage_bloecke (user_id, geaendert desc)`;
    },
  },
  {
    nr: 9, name: 'Ablage: Datum der letzten Abendfrage für den neutralen Hinweis (0.31)',
    run: async (tx) => {
      await tx`alter table ablage add column if not exists zuletzt date`;
    },
  },
  {
    nr: 10, name: 'Riegel der Ablage an der Sitzung, PIN fürs iPhone (0.31.2)',
    run: async (tx) => {
      // Offen-Zustand und frische Bestätigung liegen an genau einer Sitzung. Abmelden auf allen Geräten schließt damit überall.
      await tx`alter table sitzungen add column if not exists ecke_bis timestamptz`;
      await tx`alter table sitzungen add column if not exists bestaetigt timestamptz`;
      await tx`create table if not exists ablage_pin (
        user_id text primary key, hash text not null, fehl int not null default 0, geaendert timestamptz not null default now())`;
    },
  },
  {
    nr: 11, name: 'Die Hunderter: 100 Tage mit Standards, Leben-Aufgaben und Jokern (0.32)',
    run: async (tx) => {
      await tx`create table if not exists hunderter (
        id bigserial primary key, user_id text not null, start date not null, erstellt timestamptz not null default now())`;
      await tx`create index if not exists hunderter_user on hunderter (user_id, id desc)`;
      await tx`create table if not exists hunderter_joker (
        hunderter_id bigint not null references hunderter(id) on delete cascade, user_id text not null, tag date not null,
        primary key (hunderter_id, tag))`;
      await tx`create table if not exists hunderter_tage (
        hunderter_id bigint not null references hunderter(id) on delete cascade, user_id text not null, tag date not null,
        content int not null default 0, hand jsonb not null default '{}'::jsonb, leben jsonb,
        fazit text not null default '', bremsen text[] not null default '{}', abgeschlossen boolean not null default false,
        primary key (hunderter_id, tag))`;
      await tx`alter table fokus_bloecke add column if not exists bereich text`;
    },
  },
  {
    nr: 12, name: 'Challenge als Format der Saison: Name, Länge, Joker und Standards pro Challenge (0.33)',
    run: async (tx) => {
      // Ohne Standards (null) gelten die der ersten Hunderter, damit Peters laufende Challenge unverändert weiterläuft.
      await tx`alter table hunderter add column if not exists name text not null default 'Die Hunderter'`;
      await tx`alter table hunderter add column if not exists tage int not null default 100`;
      await tx`alter table hunderter add column if not exists joker int not null default 10`;
      await tx`alter table hunderter add column if not exists standards jsonb`;
    },
  },
  {
    nr: 13, name: 'Weniger gleichzeitig: Projekte, Stoppuhr, Challenge endet (0.34)',
    run: async (tx) => {
      // Höchstens drei aktive Projekte, Stunden pro Woche als Ziel. Nichts wird gelöscht, Status wechselt nur.
      await tx`create table if not exists projekte (
        id bigserial primary key, user_id text not null, name text not null, bereich text not null default 'geschaeft',
        status text not null default 'aktiv' check (status in ('aktiv', 'geparkt', 'abgegeben', 'fertig')),
        schritt text not null default '', stunden numeric(4,1) not null default 4, prozent int,
        achtzig_gefragt boolean not null default false, abgegeben_an text,
        bewegt timestamptz not null default now(), erstellt timestamptz not null default now(), fertig_am timestamptz)`;
      await tx`create index if not exists projekte_user on projekte (user_id, status)`;
      await tx`alter table items add column if not exists projekt_id bigint references projekte(id) on delete set null`;
      await tx`create index if not exists items_projekt on items (projekt_id) where projekt_id is not null`;
      // Stoppuhr ohne festes Ende (Niklas: „es dauert, so lange es dauert“), pausierbar, Zeit zählt aufs Projekt
      await tx`alter table fokus_bloecke add column if not exists projekt_id bigint references projekte(id) on delete set null`;
      await tx`alter table fokus_bloecke add column if not exists stoppuhr boolean not null default false`;
      await tx`alter table fokus_bloecke add column if not exists pausiert timestamptz`;
      await tx`alter table fokus_bloecke add column if not exists pause_sek int not null default 0`;
      // Peters Wahl: die laufende Challenge endet sofort. Tage, Haken und Joker bleiben in der Datenbank.
      await tx`alter table hunderter add column if not exists beendet date`;
      await tx`update hunderter set beendet = (now() at time zone 'Europe/Berlin')::date where beendet is null`;
    },
  },
  {
    nr: 14, name: 'Aufgabe: eigener Titel und Notiz (0.36)',
    run: async (tx) => {
      // Eigener Titel bleibt beim Neu-Einordnen stehen. Die Notiz gehört Peter und geht nie an Claude.
      await tx`alter table items add column if not exists titel_fest boolean not null default false`;
      await tx`alter table items add column if not exists notiz text`;
    },
  },
  {
    nr: 15, name: 'Heute gehört Peter: eigene Liste statt Claudes Auswahl (0.37)',
    run: async (tx) => {
      await tx`alter table items add column if not exists heute_fest boolean not null default false`;
      // Was beim Umstieg auf Heute steht, bleibt dort stehen
      await tx`update items set heute_fest = true where stapel = 'jetzt' and status = 'sortiert' and merged_into is null`;
      await tx`create index if not exists items_heute on items (user_id) where heute_fest`;
    },
  },
  {
    nr: 16, name: 'Lebenslinie von 20 Jahren bis zur Woche (0.39)',
    run: async (tx) => {
      // Eine Zeile pro Mensch und Stufe. Ein leeres Ziel heißt: Stufe noch offen.
      await tx`create table if not exists lebenslinie (
        user_id text not null references nutzer(id),
        stufe text not null,
        ziel text not null default '',
        arbeit text not null default '',
        geaendert timestamptz not null default now(),
        primary key (user_id, stufe)
      )`;
    },
  },
];

/** Welche Schritte noch fehlen, in aufsteigender Reihenfolge. Prüft, dass jede Nummer nur einmal vorkommt. */
export function offeneSchritte(fertig: number[], liste: Migration[] = MIGRATIONEN): Migration[] {
  const nrs = liste.map((m) => m.nr);
  if (new Set(nrs).size !== nrs.length) throw new Error('Migration: doppelte Nummer');
  if (nrs.some((n) => !Number.isInteger(n) || n < 1)) throw new Error('Migration: Nummern sind ganze Zahlen ab 1');
  const da = new Set(fertig);
  return liste.filter((m) => !da.has(m.nr)).sort((a, b) => a.nr - b.nr);
}
