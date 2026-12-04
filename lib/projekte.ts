import { askJson, MODEL } from './claude';
import { ensureSchema, getSetting, proNutzer, sql } from './db';
import { Hinweis } from './fehler';
import { engpassAus, liste } from './priorisieren';
import { heuteBerlin } from './zeit';
import {
  GRENZE, achtzigFaellig, muster, pruefeProjekt, stillstand, stockt, tauschPruefen, wechselPruefen,
  type MusterEingabe, type PBereich, type Status,
} from './projekte-regeln';

/** Projekte pro Mensch (0.34). Höchstens drei aktiv, die Grenze prüft jede Schreibfunktion hier. Nichts wird gelöscht. */

export type Projekt = {
  id: number; name: string; bereich: PBereich; status: Status; schritt: string; stunden: number; prozent: number | null;
  achtzigGefragt: boolean; abgegebenAn: string | null; bewegt: string; erstellt: string; fertigAm: string | null;
  /** Fokusminuten diese Woche (ab Montag) und letzte Woche */
  minWoche: number; minVorwoche: number; offen: number;
};
type Zeile = {
  id: number; name: string; bereich: PBereich; status: Status; schritt: string; stunden: string; prozent: number | null;
  achtzig_gefragt: boolean; abgegeben_an: string | null; bewegt: string; erstellt: string; fertig_am: string | null;
  min_woche: number; min_vorwoche: number; offen: number;
};

/** Dauer eines Blocks in Minuten: Stoppuhr ohne Pausen, sonst höchstens die geplante Länge. */
export const DAUER = `(case when stoppuhr then greatest(0, extract(epoch from (coalesce(ende, pausiert, now()) - start)) - pause_sek) / 60
  else least(minuten, extract(epoch from (coalesce(ende, now()) - start)) / 60) end)`;
// Als Funktion: jedes Fragment gehört zu genau einer Abfrage
const dauer = () => sql.unsafe(DAUER);
const montag = () => sql.unsafe(`date_trunc('week', now() at time zone 'Europe/Berlin') at time zone 'Europe/Berlin'`);

export async function projekte(userId: string): Promise<Projekt[]> {
  await ensureSchema();
  const z = await sql<Zeile[]>`
    select p.id::int as id, p.name, p.bereich, p.status, p.schritt, p.stunden::text as stunden, p.prozent, p.achtzig_gefragt, p.abgegeben_an,
      to_char(p.bewegt at time zone 'Europe/Berlin', 'YYYY-MM-DD') as bewegt, to_char(p.erstellt at time zone 'Europe/Berlin', 'YYYY-MM-DD') as erstellt,
      to_char(p.fertig_am at time zone 'Europe/Berlin', 'YYYY-MM-DD') as fertig_am,
      coalesce((select sum(${dauer()}) from fokus_bloecke f where f.user_id = ${userId} and f.projekt_id = p.id and f.start >= ${montag()}), 0)::int as min_woche,
      coalesce((select sum(${dauer()}) from fokus_bloecke f where f.user_id = ${userId} and f.projekt_id = p.id and f.start >= ${montag()} - interval '7 days' and f.start < ${montag()}), 0)::int as min_vorwoche,
      (select count(*)::int from items i where i.user_id = ${userId} and i.projekt_id = p.id and i.status = 'sortiert' and i.merged_into is null) as offen
    from projekte p where p.user_id = ${userId}
    order by (p.status = 'aktiv') desc, p.bewegt desc`;
  return z.map((x) => ({
    id: x.id, name: x.name, bereich: x.bereich, status: x.status, schritt: x.schritt, stunden: Number(x.stunden), prozent: x.prozent,
    achtzigGefragt: x.achtzig_gefragt, abgegebenAn: x.abgegeben_an, bewegt: x.bewegt, erstellt: x.erstellt, fertigAm: x.fertig_am,
    minWoche: x.min_woche, minVorwoche: x.min_vorwoche, offen: x.offen,
  }));
}

export async function aktiveIds(userId: string): Promise<number[]> {
  await ensureSchema();
  return (await sql<{ id: number }[]>`select id::int as id from projekte where user_id = ${userId} and status = 'aktiv'`).map((x) => x.id);
}

/** Legt ein Projekt an. Aktiv nur unter der Grenze, sonst geparkt (`aktiv: false`) oder Fehler. */
export async function anlegen(roh: unknown, userId: string, aktiv = true, ausItem: string | null = null): Promise<number> {
  const p = pruefeProjekt(roh);
  if ('fehler' in p) throw new Hinweis(p.fehler);
  await ensureSchema();
  return sql.begin(async (tx) => {
    // Sperre pro Mensch, damit zwei gleichzeitige Anfragen die Grenze nicht überspringen
    await tx`select pg_advisory_xact_lock(4712, hashtext(${userId}))`;
    if (aktiv) {
      const [{ n }] = await tx<{ n: number }[]>`select count(*)::int as n from projekte where user_id = ${userId} and status = 'aktiv'`;
      if (n >= GRENZE) throw new Hinweis('Drei Projekte sind aktiv. Park oder gib zuerst eines ab.');
    }
    const [r] = await tx<{ id: number }[]>`insert into projekte (user_id, name, bereich, status, schritt, stunden)
      values (${userId}, ${p.name}, ${p.bereich}, ${aktiv ? 'aktiv' : 'geparkt'}, ${p.schritt}, ${p.stunden}) returning id::int as id`;
    if (ausItem) await tx`update items set projekt_id = ${r.id} where id = ${ausItem} and user_id = ${userId}`;
    return r.id;
  });
}

/** Aufgaben eines Projekts, das nicht mehr aktiv ist, verschwinden aus Jetzt und Woche. Kommt es zurück, landen sie in der Woche. */
async function stapelNachStatus(tx: typeof sql, id: number, status: Status, userId: string): Promise<void> {
  if (status === 'aktiv') await tx`update items set stapel = 'woche', rang = 0 where projekt_id = ${id} and user_id = ${userId} and status = 'sortiert' and stapel = 'geparkt'`;
  else if (status === 'abgegeben') await tx`update items set stapel = 'delegieren' where projekt_id = ${id} and user_id = ${userId} and status = 'sortiert'`;
  else await tx`update items set stapel = 'geparkt' where projekt_id = ${id} and user_id = ${userId} and status = 'sortiert' and stapel in ('jetzt', 'woche')`;
}

export type Aenderung = { status?: unknown; schritt?: unknown; stunden?: unknown; prozent?: unknown; achtzigGefragt?: unknown; abgegebenAn?: unknown; name?: unknown };

/** Ändert ein Projekt. Status-Wechsel prüft die Grenze. */
export async function aendern(id: number, a: Aenderung, userId: string): Promise<void> {
  await ensureSchema();
  await sql.begin(async (tx) => {
    await tx`select pg_advisory_xact_lock(4712, hashtext(${userId}))`;
    const [p] = await tx<{ status: Status }[]>`select status from projekte where id = ${id} and user_id = ${userId} for update`;
    if (!p) throw new Hinweis('Dieses Projekt gibt es nicht.');
    const set: Record<string, unknown> = {};
    if (a.status !== undefined && a.status !== p.status) {
      const [{ n }] = await tx<{ n: number }[]>`select count(*)::int as n from projekte where user_id = ${userId} and status = 'aktiv' and id <> ${id}`;
      const w = wechselPruefen(a.status, n);
      if ('fehler' in w) throw new Hinweis(w.fehler);
      set.status = w.status;
      if (w.status === 'fertig') set.fertig_am = new Date();
      if (w.status === 'aktiv') set.bewegt = new Date();
      await stapelNachStatus(tx as unknown as typeof sql, id, w.status, userId);
    }
    if (typeof a.schritt === 'string') { set.schritt = a.schritt.replace(/\s+/g, ' ').trim().slice(0, 140); set.bewegt = new Date(); }
    if (typeof a.name === 'string' && a.name.trim().length >= 2) set.name = a.name.replace(/\s+/g, ' ').trim().slice(0, 60);
    if (a.stunden !== undefined) {
      const h = Number(a.stunden);
      if (!Number.isFinite(h) || h < 0.5 || h > 40) throw new Hinweis('Stunden pro Woche: zwischen 0,5 und 40.');
      set.stunden = Math.round(h * 2) / 2;
    }
    if (a.prozent !== undefined) {
      const pz = a.prozent === null ? null : Number(a.prozent);
      if (pz !== null && (!Number.isInteger(pz) || pz < 0 || pz > 100)) throw new Hinweis('Fortschritt zwischen 0 und 100 Prozent.');
      set.prozent = pz;
    }
    if (a.achtzigGefragt === true) set.achtzig_gefragt = true;
    if (typeof a.abgegebenAn === 'string') set.abgegeben_an = a.abgegebenAn.replace(/\s+/g, ' ').trim().slice(0, 60) || null;
    if (!Object.keys(set).length) return;
    await tx`update projekte set ${tx(set)} where id = ${id} and user_id = ${userId}`;
  });
}

/** Tausch für ein viertes Projekt: eines der aktiven geht, das gewünschte wird aktiv. In einer Transaktion. */
export async function tauschen(neuId: number, rausId: number, wohin: unknown, userId: string): Promise<void> {
  await ensureSchema();
  await sql.begin(async (tx) => {
    await tx`select pg_advisory_xact_lock(4712, hashtext(${userId}))`;
    const [raus] = await tx<{ status: string }[]>`select status from projekte where id = ${rausId} and user_id = ${userId} for update`;
    const t = tauschPruefen(raus, wohin);
    if ('fehler' in t) throw new Hinweis(t.fehler);
    const [neu] = await tx<{ status: string }[]>`select status from projekte where id = ${neuId} and user_id = ${userId} for update`;
    if (!neu || neu.status === 'aktiv') throw new Hinweis('Dieses Projekt lässt sich nicht aktivieren.');
    await tx`update projekte set status = ${t.wohin} where id = ${rausId} and user_id = ${userId}`;
    await stapelNachStatus(tx as unknown as typeof sql, rausId, t.wohin, userId);
    const [{ n }] = await tx<{ n: number }[]>`select count(*)::int as n from projekte where user_id = ${userId} and status = 'aktiv'`;
    if (n >= GRENZE) throw new Hinweis('Drei Projekte sind aktiv. Park oder gib zuerst eines ab.');
    await tx`update projekte set status = 'aktiv', bewegt = now() where id = ${neuId} and user_id = ${userId}`;
    await stapelNachStatus(tx as unknown as typeof sql, neuId, 'aktiv', userId);
  });
}

/** Bewegung: eine Aufgabe erledigt oder Fokuszeit auf dem Projekt. Hält den Stillstand-Zähler aktuell. */
export async function bewegen(projektId: number | null | undefined, userId: string): Promise<void> {
  if (!projektId) return;
  await sql`update projekte set bewegt = now() where id = ${projektId} and user_id = ${userId}`;
}

/** Ordnet eine Aufgabe einem eigenen Projekt zu oder löst sie. */
export async function zuordnen(itemId: string, projektId: number | null, userId: string): Promise<void> {
  if (projektId !== null) {
    const [p] = await sql<{ status: string }[]>`select status from projekte where id = ${projektId} and user_id = ${userId}`;
    if (!p) throw new Hinweis('Dieses Projekt gibt es nicht.');
    await sql`update items set projekt_id = ${projektId}, stapel = case when ${p.status} = 'aktiv' or stapel is null or stapel not in ('jetzt', 'woche') then stapel else 'geparkt' end where id = ${itemId} and user_id = ${userId}`;
    return;
  }
  await sql`update items set projekt_id = null where id = ${itemId} and user_id = ${userId}`;
}

export type Kandidat = { titel: string; quelle: 'eintrag' | 'standard'; itemId: string | null; schritt: string };

/** Einmalige Vorschläge: Einträge mit Kategorie „projekt“ und die Standards der letzten Challenge. Nur solange es noch kein Projekt gibt. */
export async function kandidaten(userId: string): Promise<Kandidat[]> {
  await ensureSchema();
  const [{ n }] = await sql<{ n: number }[]>`select count(*)::int as n from projekte where user_id = ${userId}`;
  if (n > 0) return [];
  const items = await sql<{ id: string; titel: string | null; text: string; schritt: string | null }[]>`
    select id, titel, text, schritt from items where user_id = ${userId} and kategorie = 'projekt' and status = 'sortiert' and merged_into is null and projekt_id is null
    order by coalesce(hebel, 0) desc, created_at desc limit 12`;
  const [h] = await sql<{ standards: { name?: string; key?: string }[] | null }[]>`select standards from hunderter where user_id = ${userId} order by id desc limit 1`;
  const aus: Kandidat[] = items.map((i) => ({ titel: (i.titel || i.text).slice(0, 60), quelle: 'eintrag' as const, itemId: i.id, schritt: (i.schritt || '').slice(0, 140) }));
  for (const s of h?.standards ?? []) {
    const t = typeof s?.name === 'string' ? s.name.trim() : '';
    if (t.length >= 2 && s.key !== 'content' && !aus.some((a) => a.titel.toLowerCase() === t.toLowerCase())) aus.push({ titel: t, quelle: 'standard', itemId: null, schritt: '' });
  }
  return aus.slice(0, 15);
}

/** Aus dem Engpass ableiten (Peters Wahl): Claude wählt bis zu drei Kandidaten, pseudonymisiert. Ohne Claude: die ersten drei. */
export async function dreiAusEngpass(userId: string, k: Kandidat[]): Promise<number[]> {
  if (!k.length) return [];
  const [kontext, team] = await Promise.all([getSetting(proNutzer('kontext', userId)), getSetting(proNutzer('team', userId))]);
  const engpass = engpassAus(kontext);
  try {
    const a = await askJson<{ drei?: unknown }>([
      'PROJEKTE VORSCHLAG',
      'Peter will höchstens drei Projekte gleichzeitig aktiv haben. Wähl aus den Kandidaten die drei, die seinen Engpass am stärksten verkleinern. Weniger als drei, wenn nur so wenige passen.',
      'Engpass: ' + (engpass || 'nicht festgelegt'),
      team ? `Team (kann abgeben): ${liste(team).length} Personen` : '',
      'Kandidaten:\n' + k.map((x, i) => `${i}. ${x.titel}${x.schritt ? ` | nächster Schritt: ${x.schritt}` : ''}`).join('\n'),
      'Antworte nur mit JSON: {"drei": [Nummern, wichtigste zuerst]}',
    ].filter(Boolean).join('\n\n'), MODEL(), 300);
    const nrs = (Array.isArray(a.drei) ? a.drei : []).map(Number).filter((n, i, all) => Number.isInteger(n) && n >= 0 && n < k.length && all.indexOf(n) === i);
    if (nrs.length) return nrs.slice(0, GRENZE);
  } catch { /* Ohne Claude die ersten drei */ }
  return k.slice(0, GRENZE).map((_, i) => i);
}

/** Ideen, deren 72 Stunden um sind: der Wochenrückblick fragt, was aus ihnen wird. */
export async function reifeIdeen(userId: string): Promise<{ id: string; titel: string }[]> {
  await ensureSchema();
  const z = await sql<{ id: string; titel: string | null; text: string }[]>`
    select id, titel, text from items where user_id = ${userId} and kategorie = 'idee' and status = 'sortiert' and merged_into is null
      and parken_bis < now() and projekt_id is null order by parken_bis limit 8`;
  return z.map((i) => ({ id: i.id, titel: (i.titel || i.text).slice(0, 80) }));
}
/** Idee weiter warten lassen (sieben Tage) oder streichen. */
export async function ideeEntscheiden(id: string, wohin: 'warten' | 'streichen', userId: string): Promise<void> {
  if (wohin === 'warten') await sql`update items set parken_bis = now() + interval '7 days' where id = ${id} and user_id = ${userId} and kategorie = 'idee'`;
  else await sql`update items set status = 'archiv', stapel = null where id = ${id} and user_id = ${userId} and kategorie = 'idee'`;
}

/** Zeilen für Coach und Sortierlauf: aktive Projekte mit Stunden, Stillstand und 80-%-Frage. Namen gehen pseudonymisiert raus. */
export async function projektZeilen(userId: string): Promise<string[]> {
  const ps = (await projekte(userId).catch(() => [] as Projekt[])).filter((p) => p.status === 'aktiv');
  if (!ps.length) return [];
  const heute = heuteBerlin();
  return ['Peters aktive Projekte (höchstens drei, Ziel in Stunden pro Woche; was darauf einzahlt, kommt vor allem anderen):',
    ...ps.map((p) => {
      const still = stillstand(p, heute);
      return `- ${p.name}: ${Math.round(p.minWoche / 6) / 10} von ${p.stunden} Stunden diese Woche${p.schritt ? ` | nächster Schritt: ${p.schritt}` : ''}${p.prozent !== null ? ` | Peter schätzt ${p.prozent} % fertig` : ''}${still >= 10 ? ` | seit ${still} Tagen keine Bewegung: schlag einen Schritt von fünf Minuten vor` : ''}${achtzigFaellig(p) ? ' | kurz vor dem Ende: frag, wer es fertig macht' : ''}`;
    })];
}

/** Muster für den Coach (Stufe 5). */
export async function musterZeilen(userId: string): Promise<string[]> {
  await ensureSchema();
  const heute = heuteBerlin();
  const [ps, [ideen], verschoben, schaetz, [lauf]] = await Promise.all([
    projekte(userId).catch(() => [] as Projekt[]),
    sql<{ n: number }[]>`select count(*)::int as n from items where user_id = ${userId} and kategorie = 'idee' and created_at > now() - interval '48 hours'`,
    sql<{ titel: string }[]>`select coalesce(i.schritt, i.titel, left(i.text, 60)) as titel from korrekturen k join items i on i.id = k.item_id
      where k.user_id = ${userId} and k.von = 'jetzt' and k.zu = 'woche' and i.status = 'sortiert' and k.created_at > now() - interval '21 days'
      group by i.id, 1 having count(*) >= 3 limit 3`,
    sql<{ geschaetzt: number; echt: number }[]>`select i.aufwand_min::int as geschaetzt, coalesce(sum(${dauer()}), 0)::int as echt
      from items i join fokus_bloecke f on f.item_id = i.id and f.user_id = ${userId}
      where i.user_id = ${userId} and i.status = 'erledigt' and i.aufwand_min > 0 and i.erledigt_at > now() - interval '14 days' group by i.id, i.aufwand_min`,
    sql<{ min: number }[]>`select ${dauer()}::int as min from fokus_bloecke where user_id = ${userId} and stoppuhr and ende is null and pausiert is null order by start desc limit 1`,
  ]);
  const e: MusterEingabe = {
    neueIdeen: ideen.n,
    stockend: ps.filter((p) => stockt(p, heute)).map((p) => p.name),
    verschoben: verschoben.map((v) => v.titel),
    schaetzungen: schaetz,
    amStueck: lauf ? lauf.min : null,
  };
  const m = muster(e);
  return m.length ? ['Muster, die Life erkannt hat (sprich höchstens eines an, freundlich, in Peters Brillen-Sprache: „Das ist die …-Brille“):', ...m.map((x) => '- ' + x)] : [];
}
