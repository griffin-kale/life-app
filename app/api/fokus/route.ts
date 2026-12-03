import { NextResponse, type NextRequest } from 'next/server';
import { oeffentlich } from '@/lib/fehler';
import { beenden, fokusHeute, laufend, starten, stoppuhrEnde, stoppuhrPause, stoppuhrStarten, testBeenden, testNaechste, testStand, testStarten } from '@/lib/fokus';
import { bewegen } from '@/lib/projekte';
import { sql } from '@/lib/db';
import { BEWERTUNG, MUSIK, type Bewertung, type Musik } from '@/lib/fokus-regeln';
import { mitNutzer } from '@/lib/sitzung';
import { fokusStandards } from '@/lib/hunderter';

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Fokus: laufender Block, heutige Minuten, Stand des Musiktests. */
export async function GET() {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  try {
    const [block, heute, test, naechste, standards] = await Promise.all([laufend(uid), fokusHeute(uid), testStand(uid), testNaechste(uid), fokusStandards(uid).catch(() => [])]);
    return NextResponse.json({ block, heute, test, naechste, standards, jetzt: Date.now() });
  } catch (e) {
    return NextResponse.json({ error: oeffentlich(e, 'Der Fokus lässt sich gerade nicht laden.', 'fokus') }, { status: 500 });
  }
}

/** Aktionen: start, ende (mit Bewertung), test-start, test-ende. */
export async function POST(req: NextRequest) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const b = await req.json().catch(() => ({}));
  try {
    if (b.aktion === 'start') {
      const itemId = typeof b.itemId === 'string' && UUID.test(b.itemId) ? b.itemId : null;
      const musik = b.musik === 'test' ? 'test' : MUSIK.includes(b.musik) ? (b.musik as Musik) : null;
      if (!musik || !Number.isInteger(b.minuten) || !Number.isInteger(b.pause)) return NextResponse.json({ error: 'Ungültige Angaben.' }, { status: 400 });
      // Nur Fokus-Standards der laufenden Challenge, alles andere startet ohne Standard
      const bereich = typeof b.bereich === 'string' ? (await fokusStandards(uid)).find((s) => s.key === b.bereich) ?? null : null;
      return NextResponse.json({ block: await starten(uid, { itemId, bereich, minuten: b.minuten, pause: b.pause, musik }), jetzt: Date.now() });
    }
    if (b.aktion === 'ende') {
      const id = Number(b.id);
      const bewertung = b.bewertung === null || b.bewertung === undefined ? null : BEWERTUNG.includes(b.bewertung) ? (b.bewertung as Bewertung) : undefined;
      if (!Number.isSafeInteger(id) || bewertung === undefined) return NextResponse.json({ error: 'Ungültige Angaben.' }, { status: 400 });
      if (!(await beenden(uid, id, bewertung))) return NextResponse.json({ error: 'Block nicht gefunden.' }, { status: 404 });
      return NextResponse.json({ ok: true });
    }
    // Stoppuhr auf Heute (0.34): starten, Pause, Ende (auf Wunsch mit „erledigt“ für die Aufgabe)
    if (b.aktion === 'uhr-start') {
      if (typeof b.itemId !== 'string' || !UUID.test(b.itemId)) return NextResponse.json({ error: 'Ungültige Angaben.' }, { status: 400 });
      return NextResponse.json({ block: await stoppuhrStarten(uid, b.itemId), jetzt: Date.now() });
    }
    if (b.aktion === 'uhr-pause') {
      const id = Number(b.id);
      if (!Number.isSafeInteger(id) || typeof b.pause !== 'boolean') return NextResponse.json({ error: 'Ungültige Angaben.' }, { status: 400 });
      await stoppuhrPause(uid, id, b.pause);
      return NextResponse.json({ block: await laufend(uid), jetzt: Date.now() });
    }
    if (b.aktion === 'uhr-ende') {
      const id = Number(b.id);
      if (!Number.isSafeInteger(id)) return NextResponse.json({ error: 'Ungültige Angaben.' }, { status: 400 });
      const [bl] = await sql<{ item_id: string | null; projekt_id: string | null }[]>`select item_id, projekt_id from fokus_bloecke where id = ${id} and user_id = ${uid}`;
      const minuten = await stoppuhrEnde(uid, id);
      if (minuten === null || !bl) return NextResponse.json({ error: 'Block nicht gefunden.' }, { status: 404 });
      if (b.erledigt === true && bl.item_id) await sql`update items set status = 'erledigt', erledigt_at = now(), updated_at = now() where id = ${bl.item_id} and user_id = ${uid} and status <> 'erledigt'`;
      await bewegen(bl.projekt_id ? Number(bl.projekt_id) : null, uid);
      return NextResponse.json({ minuten });
    }
    if (b.aktion === 'test-start') { await testStarten(uid); return NextResponse.json({ test: await testStand(uid) }); }
    if (b.aktion === 'test-ende') { await testBeenden(uid); return NextResponse.json({ ok: true }); }
    return NextResponse.json({ error: 'Unbekannte Aktion.' }, { status: 400 });
  } catch (e) {
    return NextResponse.json({ error: oeffentlich(e, 'Das hat nicht geklappt.', 'fokus') }, { status: 409 });
  }
}
