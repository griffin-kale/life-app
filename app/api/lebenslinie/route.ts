import { NextResponse, type NextRequest } from 'next/server';
import { oeffentlich } from '@/lib/fehler';
import { linieLesen, stufeSpeichern, vorschlagFuer } from '@/lib/lebenslinie';
import { istStufe, pruefeStufe } from '@/lib/lebenslinie-regeln';
import { begrenzt } from '@/lib/ratelimit';
import { mitNutzer } from '@/lib/sitzung';

/** Lebenslinie (0.39): fünf Stufen von 20 Jahren bis zur Woche. */
export async function GET() {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  try { return NextResponse.json({ linie: await linieLesen(uid) }); }
  catch (e) { return NextResponse.json({ error: oeffentlich(e, 'Die Lebenslinie lässt sich gerade nicht laden.', 'lebenslinie') }, { status: 500 }); }
}

/** Eine Stufe speichern. Ein leeres Ziel leert die Stufe. */
export async function PUT(req: NextRequest) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const zuViel = begrenzt(req, 'einrichten_schreiben'); if (zuViel) return zuViel;
  const s = pruefeStufe(await req.json().catch(() => ({})));
  if ('fehler' in s) return NextResponse.json({ error: s.fehler }, { status: 400 });
  try { await stufeSpeichern(s, uid); return NextResponse.json({ ok: true }); }
  catch (e) { return NextResponse.json({ error: oeffentlich(e, 'Die Stufe ließ sich nicht speichern.', 'lebenslinie') }, { status: 500 }); }
}

/** Vorschlag von Claude für eine Stufe, abgeleitet aus den Stufen darüber. */
export async function POST(req: NextRequest) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const zuViel = begrenzt(req, 'linie'); if (zuViel) return zuViel;
  const b = await req.json().catch(() => ({}));
  if (!istStufe(b.stufe)) return NextResponse.json({ error: 'Diese Stufe gibt es nicht.' }, { status: 400 });
  try {
    const ziel = await vorschlagFuer(b.stufe, uid);
    return ziel ? NextResponse.json({ ziel }) : NextResponse.json({ error: 'Schreib zuerst die Stufe darüber, dann kann Claude ableiten.' }, { status: 422 });
  } catch (e) { return NextResponse.json({ error: oeffentlich(e, 'Claude hat gerade keinen Vorschlag.', 'lebenslinie') }, { status: 502 }); }
}
