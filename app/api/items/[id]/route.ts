import { NextResponse, after, type NextRequest } from 'next/server';
import { ensureSchema, sql, type Item, proNutzer } from '@/lib/db';
import { ARTEN, KATEGORIEN, TYPEN, enrich } from '@/lib/enrich';
import { AKTIV, STAPEL, heuteBerlin, liste, sortiere } from '@/lib/priorisieren';
import { getSetting } from '@/lib/db';
import { begrenzt } from '@/lib/ratelimit';
import { mitNutzer } from '@/lib/sitzung';
import { zieleText } from '@/lib/saison';
import { DAUER, bewegen, zuordnen } from '@/lib/projekte';
import { oeffentlich } from '@/lib/fehler';
import { notizAus, titelAus } from '@/lib/aufgabe-regeln';

type Ctx = { params: Promise<{ id: string }> };
const UUID = /^[0-9a-f-]{36}$/i;
const naechsterRang = async (uid: string, ohne: string) => {
  const [r] = await sql<{ n: number }[]>`select coalesce(max(rang), 0)::int + 1 as n from items where user_id = ${uid} and heute_fest and status in ('neu', 'sortiert') and id <> ${ohne}`;
  return r.n;
};

export async function GET(_req: NextRequest, { params }: Ctx) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const { id } = await params; if (!UUID.test(id)) return NextResponse.json({ error: 'nicht gefunden' }, { status: 404 });
  await ensureSchema();
  const [item] = await sql<Item[]>`select * from items where id = ${id} and user_id = ${uid}`;
  if (!item) return NextResponse.json({ error: 'nicht gefunden' }, { status: 404 });
  // Erfasste Zeit (0.35): Summe aller Fokusblöcke und Stoppuhren dieser Aufgabe
  const [z] = await sql<{ min: number }[]>`select coalesce(sum(${sql.unsafe(DAUER)}), 0)::int as min from fokus_bloecke where user_id = ${uid} and item_id = ${id}`;
  return NextResponse.json({ ...item, projekt_id: item.projekt_id ? Number(item.projekt_id) : null, zeit_min: z?.min ?? 0 });
}

export async function PATCH(req: NextRequest, { params }: Ctx) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const zuViel = begrenzt(req, 'schreiben'); if (zuViel) return zuViel;
  const { id } = await params; if (!UUID.test(id)) return NextResponse.json({ error: 'nicht gefunden' }, { status: 404 });
  const b = await req.json().catch(() => ({}));
  await ensureSchema();
  if (b.neuSortieren) {
    const r = await sql`update items set status = 'neu', fehler = null where id = ${id} and user_id = ${uid} returning id`;
    if (!r.length) return NextResponse.json({ error: 'nicht gefunden' }, { status: 404 });
    after(() => enrich(id));
    return NextResponse.json({ ok: true });
  }
  const [vorher] = await sql<Item[]>`select * from items where id = ${id} and user_id = ${uid}`;
  if (!vorher) return NextResponse.json({ error: 'nicht gefunden' }, { status: 404 });
  const tag = heuteBerlin();
  const set: Record<string, unknown> = {};
  const verdraengt: string | null = null;
  // Verschieben zwischen Stapeln. Jede Verschiebung ist eine Korrektur, aus der Claude lernt.
  if ((STAPEL as readonly string[]).includes(b.stapel) && b.stapel !== vorher.stapel) {
    set.stapel = b.stapel; set.manuell_tag = tag; set.manuell_stapel = b.stapel;
    if (vorher.status === 'erledigt' || vorher.status === 'archiv') set.status = 'sortiert';
    // Heute gehört Peter (0.37): „jetzt“ heißt auf seine Liste, ans Ende. Nichts wird dafür verdrängt.
    if (b.stapel === 'jetzt') { set.heute_fest = true; set.rang = await naechsterRang(uid, id); }
    else set.heute_fest = false;
    // Rückgängig innerhalb von zwei Minuten löscht die Korrektur, statt eine Gegenkorrektur zu lernen.
    const [letzte] = await sql<{ id: number; von: string | null; zu: string }[]>`select id, von, zu from korrekturen where item_id = ${id} and created_at > now() - interval '2 minutes' order by id desc limit 1`;
    if (letzte && letzte.zu === vorher.stapel && letzte.von === b.stapel) await sql`delete from korrekturen where id = ${letzte.id}`;
    else await sql`insert into korrekturen (user_id, item_id, von, zu) values (${uid}, ${id}, ${vorher.stapel}, ${b.stapel})`;
  }
  // Zur einen Sache machen: Rang 1 in „jetzt“, die anderen rücken nach. Zählt als Korrektur, aus der Claude lernt.
  if (b.eineSache === true && (vorher.stapel === 'jetzt' || set.stapel === 'jetzt') && ['sortiert', 'erledigt'].includes(vorher.status)) {
    await sql`update items set rang = coalesce(rang, 1) + 1 where user_id = ${uid} and stapel = 'jetzt' and status = 'sortiert' and id <> ${id}`;
    set.rang = 1; set.manuell_tag = tag; set.manuell_stapel = 'jetzt';
    await sql`insert into korrekturen (user_id, item_id, von, zu) values (${uid}, ${id}, 'jetzt', 'eine-sache')`;
  }
  // Einen Vorschlag von Claude auf Heute nehmen
  if (b.heute === true && !vorher.heute_fest && ['neu', 'sortiert'].includes(vorher.status)) {
    set.stapel = 'jetzt'; set.heute_fest = true; set.rang = await naechsterRang(uid, id); set.manuell_tag = tag; set.manuell_stapel = 'jetzt';
    if (vorher.stapel !== 'jetzt') await sql`insert into korrekturen (user_id, item_id, von, zu) values (${uid}, ${id}, ${vorher.stapel}, 'jetzt')`;
  }
  if (b.erledigt === true && vorher.status !== 'erledigt') { set.status = 'erledigt'; set.erledigt_at = new Date(); }
  if (b.erledigt === false && vorher.status === 'erledigt') { set.status = 'sortiert'; set.erledigt_at = null; }
  if (typeof b.zeit === 'string' && (b.zeit === '' || /^\d{2}:\d{2}$/.test(b.zeit))) { set.zeit = b.zeit || null; set.zeit_tag = b.zeit ? tag : null; }
  if (typeof b.ziel === 'string') {
    const ziele = liste(await zieleText(uid));
    if (b.ziel === '' || ziele.includes(b.ziel)) set.ziel = b.ziel || null;
  }
  if (typeof b.text === 'string' && b.text.trim()) set.text = b.text.trim().slice(0, 8000);
  // Eigener Titel und Notiz (0.36): geprüft in lib/aufgabe-regeln.ts. Ein eigener Titel bleibt beim Neu-Einordnen stehen.
  const titel = titelAus(b.titel);
  // Zeilen, Fokus und Coach zeigen den nächsten Schritt. Gibt es einen, trägt er ab jetzt Peters Worte.
  if (titel) { set.titel = titel; set.titel_fest = true; if (vorher.schritt) set.schritt = titel; }
  const notiz = notizAus(b.notiz);
  if (notiz !== undefined) set.notiz = notiz;
  if (typeof b.wenn === 'string') set.wenn = b.wenn.trim().slice(0, 300) || null;
  if ([-1, 0, 1].includes(b.energie)) set.energie = b.energie;
  if ((KATEGORIEN as readonly string[]).includes(b.kategorie)) { set.kategorie = b.kategorie; set.status = 'sortiert'; set.parken_bis = b.kategorie === 'idee' ? new Date(Date.now() + 72 * 3600_000) : null; }
  if ((ARTEN as readonly string[]).includes(b.art)) set.art = b.art;
  if ((TYPEN as readonly string[]).includes(b.typ)) set.typ = b.typ;
  if (b.status === 'archiv' || b.status === 'sortiert') {
    set.status = b.status;
    if (b.status === 'archiv') set.heute_fest = false;
    if (b.status === 'sortiert' && vorher.status === 'archiv') await sql`delete from korrekturen where item_id = ${id} and zu = 'archiv' and created_at > now() - interval '2 minutes'`;
    if (b.status === 'archiv' && vorher.stapel === 'streichen') await sql`insert into korrekturen (user_id, item_id, von, zu) values (${uid}, ${id}, 'streichen', 'archiv')`;
  }
  // Projekt zuordnen oder lösen (0.34). Aufgaben geparkter Projekte wandern aus Jetzt und Woche.
  let projektGeaendert = false;
  if (b.projekt === null || (Number.isSafeInteger(b.projekt) && b.projekt > 0)) {
    try { await zuordnen(id, b.projekt, uid); projektGeaendert = true; }
    catch (e) { return NextResponse.json({ error: oeffentlich(e, 'Das hat nicht geklappt.', 'projekt') }, { status: 400 }); }
  }
  if (set.status === 'erledigt') await bewegen(vorher.projekt_id, uid);
  if (!Object.keys(set).length) {
    if (projektGeaendert) { const [it] = await sql<Item[]>`select * from items where id = ${id} and user_id = ${uid}`; return NextResponse.json({ ...it, verdraengt: null }); }
    return NextResponse.json({ error: 'nichts zu ändern' }, { status: 400 });
  }
  set.updated_at = new Date();
  const [item] = await sql<Item[]>`update items set ${sql(set)} where id = ${id} and user_id = ${uid} returning *`;
  // Wird etwas neu zur Aufgabe, sortiert Claude es ein.
  if (set.kategorie && (AKTIV as readonly string[]).includes(String(set.kategorie)) && vorher.kategorie !== set.kategorie) after(() => sortiere('nachtrag', uid));
  return NextResponse.json({ ...item, verdraengt });
}

export async function DELETE(_req: NextRequest, { params }: Ctx) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const { id } = await params; if (!UUID.test(id)) return NextResponse.json({ error: 'nicht gefunden' }, { status: 404 });
  await ensureSchema();
  await sql`delete from items where id = ${id} and user_id = ${uid}`;
  return NextResponse.json({ ok: true });
}
