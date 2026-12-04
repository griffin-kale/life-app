import { NextResponse, after, type NextRequest } from 'next/server';
import { begrenzt } from '@/lib/ratelimit';
import { ensureSchema, getSetting, sql, type Item, proNutzer } from '@/lib/db';
import { AKTIV, engpassAus, heuteBerlin, heuteListe, laeuftGerade, liste, offene, sortiere, tagesStartNoetig } from '@/lib/priorisieren';
import { reihenfolgePruefen } from '@/lib/heute-regeln';
import { mitNutzer } from '@/lib/sitzung';
import { zieleText as saisonZieleText } from '@/lib/saison';
import { DAUER, projekte } from '@/lib/projekte';
import { laufend } from '@/lib/fokus';

/** Alles für Heute und Woche: offene Stapel, heute Erledigtes, Ziele mit Fortschritt dieser Woche. */
export async function GET() {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  await ensureSchema();
  const neuerTag = await tagesStartNoetig(uid);
  if (neuerTag) after(() => sortiere('tag', uid));
  const tag = heuteBerlin();
  const [items, erledigt, zuletzt, kontext, zieleText, sortAm, fehler, laeuft, wartet] = await Promise.all([
    offene(uid),
    sql<Item[]>`select * from items where user_id = ${uid} and status = 'erledigt' and erledigt_at >= date_trunc('week', now() at time zone 'Europe/Berlin') at time zone 'Europe/Berlin' order by erledigt_at desc`,
    // Was heute festgehalten wurde, für die Spur im Coach-Gespräch
    sql<Item[]>`select * from items where user_id = ${uid} and status <> 'archiv' and created_at >= date_trunc('day', now() at time zone 'Europe/Berlin') at time zone 'Europe/Berlin' order by created_at desc limit 50`,
    getSetting(proNutzer('kontext', uid)), saisonZieleText(uid), getSetting(proNutzer('sort_am', uid)), getSetting(proNutzer('sort_fehler', uid)), laeuftGerade(uid),
    sql<{ n: number }[]>`select count(*)::int as n from items where user_id = ${uid} and status = 'neu' and fehler is null and created_at > now() - interval '5 minutes'`,
  ]);
  // Weniger gleichzeitig (0.34): aktive Projekte mit Stunden, laufende Stoppuhr, Fokuszeit pro Aufgabe heute
  const dauer = () => sql.unsafe(DAUER);
  const [meine, ps, block, zeitenRoh, [ph]] = await Promise.all([
    heuteListe(uid),
    projekte(uid).catch(() => []),
    laufend(uid).catch(() => null),
    sql<{ item_id: string; min: number }[]>`select item_id, sum(${dauer()})::int as min from fokus_bloecke where user_id = ${uid} and item_id is not null
      and start >= date_trunc('day', now() at time zone 'Europe/Berlin') at time zone 'Europe/Berlin' group by item_id`,
    sql<{ min: number }[]>`select coalesce(sum(${dauer()}), 0)::int as min from fokus_bloecke where user_id = ${uid} and projekt_id is not null
      and start >= date_trunc('day', now() at time zone 'Europe/Berlin') at time zone 'Europe/Berlin'`,
  ]);
  const ziele = liste(zieleText);
  const zielStand = ziele.map((z) => ({
    ziel: z,
    offen: items.filter((i) => i.ziel === z && i.stapel !== 'streichen').length,
    erledigt: erledigt.filter((i) => i.ziel === z).length,
  }));
  return NextResponse.json({
    tag,
    items: items.map((i) => ({ ...(i.zeit_tag === tag ? i : { ...i, zeit: null }), projekt_id: i.projekt_id ? Number(i.projekt_id) : null })),
    // Peters Liste für heute in seiner Reihenfolge (0.37). `items` mit stapel „jetzt“ ohne heute_fest sind Claudes Vorschläge
    heute: meine.map((i) => ({ ...i, projekt_id: i.projekt_id ? Number(i.projekt_id) : null })),
    projekte: ps.filter((p) => p.status === 'aktiv').map((p) => ({ id: p.id, name: p.name, stunden: p.stunden, minWoche: p.minWoche })),
    block, jetzt: Date.now(),
    zeiten: Object.fromEntries(zeitenRoh.map((z) => [z.item_id, z.min])),
    projektHeuteMin: ph.min,
    erledigtHeute: erledigt.filter((i) => heuteBerlin(new Date(i.erledigt_at!)) === tag),
    erledigtWoche: erledigt.length,
    zuletzt,
    engpass: engpassAus(kontext),
    ziele: zielStand,
    sortiertAm: sortAm || null,
    fehler: fehler || null,
    laeuft: neuerTag || laeuft || wartet[0].n > 0,
    aktiv: AKTIV,
    // Energie-Bilanz der Woche: was Kraft gab und was sie kostete
    kraft: {
      gab: erledigt.filter((i) => i.energie === 1).map((i) => i.schritt || i.titel || i.text.slice(0, 60)).slice(0, 8),
      kostete: erledigt.filter((i) => i.energie === -1).map((i) => i.schritt || i.titel || i.text.slice(0, 60)).slice(0, 8),
    },
  });
}

/** Neu sortieren auf Knopfdruck. */
export async function POST(req: NextRequest) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const zuViel = begrenzt(req, 'sortieren'); if (zuViel) return zuViel;
  await ensureSchema();
  after(() => sortiere('tag', uid));
  return NextResponse.json({ ok: true });
}

/** Peters Reihenfolge für Heute (0.37): die Liste kommt vollständig, geprüft gegen das, was auf Heute steht. */
export async function PUT(req: NextRequest) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const zuViel = begrenzt(req, 'schreiben'); if (zuViel) return zuViel;
  const b = await req.json().catch(() => ({}));
  const da = await heuteListe(uid);
  const ids = reihenfolgePruefen(b.reihenfolge, da.map((i) => i.id));
  if (!ids) return NextResponse.json({ error: 'Die Liste hat sich geändert. Lad Heute neu.' }, { status: 409 });
  await sql.begin(async (tx) => {
    for (const [n, id] of ids.entries()) await tx`update items set rang = ${n + 1} where id = ${id} and user_id = ${uid} and heute_fest`;
  });
  return NextResponse.json({ ok: true });
}
