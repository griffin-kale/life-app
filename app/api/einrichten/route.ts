import { NextResponse, type NextRequest } from 'next/server';
import { kalenderBereit } from '@/lib/caldav';
import { claudeBereit } from '@/lib/claude';
import { getSetting, proNutzer } from '@/lib/db';
import { einrichtenFaellig, einrichtenFertig, standortSpeichern } from '@/lib/einrichten';
import { pruefeStandort } from '@/lib/einrichten-regeln';
import { oeffentlich } from '@/lib/fehler';
import { linieLesen } from '@/lib/lebenslinie';
import { engpassAus } from '@/lib/priorisieren';
import { projekte } from '@/lib/projekte';
import { aboAnzahl } from '@/lib/push';
import { begrenzt } from '@/lib/ratelimit';
import { mitNutzer } from '@/lib/sitzung';
import { standAus } from '@/lib/standort';
import { verbunden, whoopBereit } from '@/lib/whoop';

/** Einrichten (0.39): alles, was die Schritte zum Start brauchen, in einem Abruf. */
export async function GET() {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  try {
    const [faellig, linie, stand, kontext, ps, claude, abos, whoop] = await Promise.all([
      einrichtenFaellig(uid), linieLesen(uid), getSetting(`stand:${uid}`), getSetting(proNutzer('kontext', uid)), projekte(uid),
      claudeBereit(), aboAnzahl(uid), verbunden(uid).catch(() => false),
    ]);
    return NextResponse.json({
      faellig, linie,
      werte: standAus(stand).baseline?.werte ?? {},
      engpass: engpassAus(kontext),
      projekte: ps.filter((p) => p.status === 'aktiv').map((p) => ({ id: p.id, name: p.name, stunden: p.stunden })),
      claude, mitteilungen: abos > 0, kalender: kalenderBereit(), whoop: { bereit: whoopBereit(), verbunden: whoop },
    });
  } catch (e) {
    return NextResponse.json({ error: oeffentlich(e, 'Die Einrichtung lässt sich gerade nicht laden.', 'einrichten') }, { status: 500 });
  }
}

/** standort: Baseline und Engpass speichern. fertig: Einrichtung abschließen, in einem Jahr wieder fällig. */
export async function POST(req: NextRequest) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const zuViel = begrenzt(req, 'einrichten_schreiben'); if (zuViel) return zuViel;
  const b = await req.json().catch(() => ({}));
  try {
    if (b.aktion === 'standort') { await standortSpeichern(pruefeStandort(b), uid); return NextResponse.json({ ok: true }); }
    if (b.aktion === 'fertig') { await einrichtenFertig(uid); return NextResponse.json({ ok: true }); }
    return NextResponse.json({ error: 'Unbekannte Aktion.' }, { status: 400 });
  } catch (e) {
    return NextResponse.json({ error: oeffentlich(e, 'Das ließ sich nicht speichern.', 'einrichten') }, { status: 500 });
  }
}
