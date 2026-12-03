import { ensureSchema, getSetting, setSetting, sql } from './db';
import { Hinweis } from './fehler';
import { heuteBerlin } from './zeit';
import {
  BEWERTUNG, MUSIK, TEST_TAGE, laengeOk, naechsteTestMusik, testAuswerten, type Bewertung, type Musik, type TestStand,
} from './fokus-regeln';

/** Fokusblöcke pro Mensch. Die Bewertung bleibt in Life und geht nie an Claude. */

export type Block = {
  id: number; itemId: string | null; bereich: string | null; titel: string; start: string; minuten: number; pause: number; musik: Musik; test: boolean; ende: string | null; bewertung: Bewertung | null;
  /** Stoppuhr ohne festes Ende (0.34), Zeit zählt aufs Projekt der Aufgabe */
  stoppuhr: boolean; pausiert: string | null; pauseSek: number; projektId: number | null;
};
type Zeile = {
  id: number; item_id: string | null; bereich: string | null; titel: string; start: Date; minuten: number; pause: number; musik: Musik; test: boolean; ende: Date | null; bewertung: Bewertung | null;
  stoppuhr: boolean; pausiert: Date | null; pause_sek: number; projekt_id: string | number | null;
};
const block = (z: Zeile): Block => ({
  id: Number(z.id), itemId: z.item_id, bereich: z.bereich ?? null, titel: z.titel, start: z.start.toISOString(), minuten: z.minuten, pause: z.pause, musik: z.musik, test: z.test, ende: z.ende?.toISOString() ?? null, bewertung: z.bewertung,
  stoppuhr: !!z.stoppuhr, pausiert: z.pausiert?.toISOString() ?? null, pauseSek: z.pause_sek ?? 0, projektId: z.projekt_id === null || z.projekt_id === undefined ? null : Number(z.projekt_id),
});
const TEST = (u: string) => `musiktest:${u}`;

/** Der laufende Block: noch nicht beendet und jünger als Fokus plus Pause plus eine Stunde Kulanz. Eine Stoppuhr läuft bis zu 16 Stunden. */
export async function laufend(userId: string): Promise<Block | null> {
  await ensureSchema();
  const [z] = await sql<Zeile[]>`
    select * from fokus_bloecke where user_id = ${userId} and ende is null
      and (case when stoppuhr then start > now() - interval '16 hours' else start > now() - make_interval(mins => minuten + pause + 60) end)
    order by start desc limit 1`;
  return z ? block(z) : null;
}

/** Stoppuhr für eine Aufgabe (Heute, 0.34): ohne festes Ende, die Zeit zählt aufs Projekt der Aufgabe. */
export async function stoppuhrStarten(userId: string, itemId: string): Promise<Block> {
  await ensureSchema();
  if (await laufend(userId)) throw new Hinweis('Es läuft schon ein Fokusblock.');
  const [it] = await sql<{ titel: string | null; schritt: string | null; text: string; projekt_id: string | null }[]>`select titel, schritt, text, projekt_id from items where id = ${itemId} and user_id = ${userId}`;
  if (!it) throw new Hinweis('Diese Aufgabe gibt es nicht.');
  const [z] = await sql<Zeile[]>`
    insert into fokus_bloecke (user_id, item_id, titel, minuten, pause, musik, stoppuhr, projekt_id)
    values (${userId}, ${itemId}, ${(it.schritt || it.titel || it.text).slice(0, 120)}, 0, 0, 'stille', true, ${it.projekt_id}) returning *`;
  return block(z);
}

/** Pause oder weiter. Die Pausenzeit zählt nicht. */
export async function stoppuhrPause(userId: string, id: number, pause: boolean): Promise<boolean> {
  const r = pause
    ? await sql`update fokus_bloecke set pausiert = now() where id = ${id} and user_id = ${userId} and stoppuhr and ende is null and pausiert is null`
    : await sql`update fokus_bloecke set pause_sek = pause_sek + extract(epoch from (now() - pausiert))::int, pausiert = null where id = ${id} and user_id = ${userId} and stoppuhr and ende is null and pausiert is not null`;
  return r.count > 0;
}

/** Stoppuhr anhalten: Ende setzen, echte Minuten festschreiben. Gibt die Minuten zurück. */
export async function stoppuhrEnde(userId: string, id: number): Promise<number | null> {
  const [z] = await sql<{ minuten: number }[]>`
    update fokus_bloecke set ende = coalesce(pausiert, now()),
      minuten = greatest(0, round((extract(epoch from (coalesce(pausiert, now()) - start)) - pause_sek) / 60))::int, pausiert = null
    where id = ${id} and user_id = ${userId} and stoppuhr and ende is null returning minuten`;
  return z ? z.minuten : null;
}

export async function testStart(userId: string): Promise<string | null> {
  const t = await getSetting(TEST(userId));
  return /^\d{4}-\d{2}-\d{2}$/.test(t) ? t : null;
}

export async function testStand(userId: string): Promise<TestStand | null> {
  const start = await testStart(userId);
  if (!start) return null;
  const b = await sql<{ musik: Musik; bewertung: Bewertung | null }[]>`
    select musik, bewertung from fokus_bloecke where user_id = ${userId} and test and start >= ${start}::date`;
  return testAuswerten(b, start, heuteBerlin());
}

/** Welche Musik der Test als Nächstes nimmt. Der Browser startet sie schon beim Tippen, sonst blockt das iPhone den Ton. */
export async function testNaechste(userId: string): Promise<Musik | null> {
  const start = await testStart(userId);
  if (!start || (Date.parse(heuteBerlin() + 'T00:00:00Z') - Date.parse(start + 'T00:00:00Z')) / 86_400_000 >= TEST_TAGE) return null;
  const bisher = await sql<{ musik: Musik }[]>`select musik from fokus_bloecke where user_id = ${userId} and test and start >= ${start}::date`;
  return naechsteTestMusik(bisher.map((b) => b.musik));
}

export async function testStarten(userId: string): Promise<void> { await setSetting(TEST(userId), heuteBerlin()); }
export async function testBeenden(userId: string): Promise<void> { await setSetting(TEST(userId), ''); }

/** Startet einen Block. Im laufenden Test wählt Life die Musik, damit der Vergleich fair bleibt. */
/** bereich: ein Fokus-Standard der laufenden Challenge, von der Route gegen fokusStandards() geprüft. */
export async function starten(userId: string, e: { itemId: string | null; bereich?: { key: string; name: string } | null; minuten: number; pause: number; musik: Musik | 'test' }): Promise<Block> {
  await ensureSchema();
  if (!laengeOk(e.minuten, e.pause)) throw new Hinweis('Diese Länge gibt es nicht.');
  if (await laufend(userId)) throw new Hinweis('Es läuft schon ein Fokusblock.');
  const bereich = e.bereich?.key ?? null;
  let titel = '';
  let projekt: string | null = null;
  if (e.itemId) {
    const [it] = await sql<{ titel: string | null; schritt: string | null; text: string; projekt_id: string | null }[]>`select titel, schritt, text, projekt_id from items where id = ${e.itemId} and user_id = ${userId}`;
    if (!it) throw new Hinweis('Diese Aufgabe gibt es nicht.');
    titel = (it.schritt || it.titel || it.text).slice(0, 120);
    projekt = it.projekt_id;
  }
  if (!titel && e.bereich) titel = e.bereich.name.slice(0, 120);
  const start = await testStart(userId);
  // Der Test läuft vom Starttag an genau 14 Kalendertage, danach wählt wieder Peter
  const imTest = !!start && e.musik === 'test' && (Date.parse(heuteBerlin() + 'T00:00:00Z') - Date.parse(start + 'T00:00:00Z')) / 86_400_000 < TEST_TAGE;
  let musik: Musik = e.musik === 'test' ? 'klassik' : e.musik;
  if (imTest) {
    const bisher = await sql<{ musik: Musik }[]>`select musik from fokus_bloecke where user_id = ${userId} and test and start >= ${start}::date`;
    musik = naechsteTestMusik(bisher.map((b) => b.musik));
  }
  if (!MUSIK.includes(musik)) throw new Hinweis('Diese Musik gibt es nicht.');
  const [z] = await sql<Zeile[]>`
    insert into fokus_bloecke (user_id, item_id, bereich, titel, minuten, pause, musik, test, projekt_id)
    values (${userId}, ${e.itemId}, ${bereich}, ${titel}, ${e.minuten}, ${e.pause}, ${musik}, ${imTest}, ${projekt}) returning *`;
  return block(z);
}

/** Beendet einen Block, auf Wunsch mit Bewertung. Nur eigene Blöcke. */
export async function beenden(userId: string, id: number, bewertung: Bewertung | null): Promise<boolean> {
  if (bewertung !== null && !BEWERTUNG.includes(bewertung)) return false;
  const r = await sql`update fokus_bloecke set ende = coalesce(ende, now()), bewertung = coalesce(${bewertung}, bewertung) where id = ${id} and user_id = ${userId}`;
  return r.count > 0;
}

/** Heute gemachte Fokusminuten, für Liste und Wochenrunde. */
export async function fokusHeute(userId: string): Promise<{ bloecke: number; minuten: number }> {
  const [r] = await sql<{ bloecke: number; minuten: number }[]>`
    select count(*)::int as bloecke, coalesce(sum(case when stoppuhr then greatest(0, extract(epoch from (coalesce(ende, pausiert, now()) - start)) - pause_sek) / 60
      else least(minuten, extract(epoch from (coalesce(ende, now()) - start)) / 60) end), 0)::int as minuten
    from fokus_bloecke where user_id = ${userId} and start >= date_trunc('day', now() at time zone 'Europe/Berlin') at time zone 'Europe/Berlin'`;
  return r;
}
