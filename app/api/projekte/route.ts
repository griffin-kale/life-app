import { NextResponse, type NextRequest } from 'next/server';
import { getSetting, proNutzer } from '@/lib/db';
import { oeffentlich } from '@/lib/fehler';
import { liste } from '@/lib/priorisieren';
import { begrenzt } from '@/lib/ratelimit';
import { mitNutzer } from '@/lib/sitzung';
import { anlegen, dreiAusEngpass, ideeEntscheiden, kandidaten, projekte, reifeIdeen, tauschen } from '@/lib/projekte';

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Projekte (0.34): alle Projekte mit Stunden, einmalige Vorschläge, reife Ideen, Team zum Abgeben. */
export async function GET() {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  try {
    const [ps, k, reif, team] = await Promise.all([projekte(uid), kandidaten(uid), reifeIdeen(uid), getSetting(proNutzer('team', uid))]);
    return NextResponse.json({ projekte: ps, kandidaten: k, reif, team: liste(team).map((t) => t.split(/[:,–-]/)[0].trim()).filter(Boolean).slice(0, 12) });
  } catch (e) {
    return NextResponse.json({ error: oeffentlich(e, 'Die Projekte lassen sich gerade nicht laden.', 'projekte') }, { status: 500 });
  }
}

/** Aktionen: neu, tausch, vorschlag (Claude wählt bis zu drei aus dem Engpass), idee (warten, streichen, projekt). */
export async function POST(req: NextRequest) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const zuViel = begrenzt(req, 'schreiben'); if (zuViel) return zuViel;
  const b = await req.json().catch(() => ({}));
  try {
    if (b.aktion === 'neu') {
      const itemId = typeof b.itemId === 'string' && UUID.test(b.itemId) ? b.itemId : null;
      const id = await anlegen({ name: b.name, bereich: b.bereich, stunden: b.stunden, schritt: b.schritt }, uid, b.aktiv !== false, itemId);
      return NextResponse.json({ id });
    }
    if (b.aktion === 'tausch') {
      const neu = Number(b.neuId); const raus = Number(b.rausId);
      if (!Number.isSafeInteger(neu) || !Number.isSafeInteger(raus)) return NextResponse.json({ error: 'Ungültige Angaben.' }, { status: 400 });
      await tauschen(neu, raus, b.wohin, uid);
      return NextResponse.json({ ok: true });
    }
    if (b.aktion === 'vorschlag') {
      const k = await kandidaten(uid);
      return NextResponse.json({ kandidaten: k, drei: await dreiAusEngpass(uid, k) });
    }
    if (b.aktion === 'idee') {
      if (typeof b.id !== 'string' || !UUID.test(b.id) || !['warten', 'streichen'].includes(b.wohin)) return NextResponse.json({ error: 'Ungültige Angaben.' }, { status: 400 });
      await ideeEntscheiden(b.id, b.wohin, uid);
      return NextResponse.json({ ok: true });
    }
    return NextResponse.json({ error: 'Unbekannte Aktion.' }, { status: 400 });
  } catch (e) {
    return NextResponse.json({ error: oeffentlich(e, 'Das hat nicht geklappt.', 'projekte') }, { status: 409 });
  }
}
