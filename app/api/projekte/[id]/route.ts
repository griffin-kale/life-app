import { NextResponse, type NextRequest } from 'next/server';
import { oeffentlich } from '@/lib/fehler';
import { begrenzt } from '@/lib/ratelimit';
import { mitNutzer } from '@/lib/sitzung';
import { aendern } from '@/lib/projekte';

type Ctx = { params: Promise<{ id: string }> };

/** Ein Projekt ändern: Status (Grenze geprüft), nächster Schritt, Stunden, Fortschritt, 80-%-Frage, abgegeben an. */
export async function PATCH(req: NextRequest, { params }: Ctx) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const zuViel = begrenzt(req, 'schreiben'); if (zuViel) return zuViel;
  const id = Number((await params).id);
  if (!Number.isSafeInteger(id) || id < 1) return NextResponse.json({ error: 'nicht gefunden' }, { status: 404 });
  const b = await req.json().catch(() => ({}));
  try {
    await aendern(id, { status: b.status, schritt: b.schritt, stunden: b.stunden, prozent: b.prozent, achtzigGefragt: b.achtzigGefragt, abgegebenAn: b.abgegebenAn, name: b.name }, uid);
    return NextResponse.json({ ok: true });
  } catch (e) {
    return NextResponse.json({ error: oeffentlich(e, 'Das hat nicht geklappt.', 'projekte') }, { status: 409 });
  }
}
