import { NextResponse, type NextRequest } from 'next/server';
import { oeffentlich } from '@/lib/fehler';
import { begrenzt } from '@/lib/ratelimit';
import { ERSTER_NUTZER, aktuelleSitzung, mitNutzer } from '@/lib/sitzung';
import { bestaetigtUm } from '@/lib/ablage';
import { frischBestaetigt } from '@/lib/ablage-pin';
import { anmelden } from '@/lib/zweifaktor';
import { MODEL_FAST } from '@/lib/claude';
import { schluesselEntfernen, schluesselSetzen, schluesselStand } from '@/lib/claude-schluessel';
import { schluesselForm } from '@/lib/claude-schluessel-regeln';

const OHNE_CACHE = { 'cache-control': 'no-store' };

/** Stand des Claude-Schlüssels: Quelle und letzte vier Zeichen. Nie der Schlüssel selbst. */
export async function GET() {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  return NextResponse.json({ ...(await schluesselStand()), darf: uid === ERSTER_NUTZER }, { headers: OHNE_CACHE });
}

/**
 * Schlüssel setzen oder entfernen (0.34.1, Peter 4.12.2026): nur der erste Mensch im Haushalt, nur mit Passwort plus Code
 * oder einer frischen Bestätigung der Sitzung (höchstens 5 Minuten alt). Falsche Angaben antworten mit 422, nie 401.
 */
async function bestaetigt(req: NextRequest, b: { passwort?: unknown; code?: unknown }, uid: string): Promise<NextResponse | null> {
  if (uid !== ERSTER_NUTZER) return NextResponse.json({ error: 'Den Claude-Schlüssel trägt nur der erste Mensch im Haushalt ein.' }, { status: 403, headers: OHNE_CACHE });
  const s = await aktuelleSitzung();
  if (s && frischBestaetigt(await bestaetigtUm(s.sid))) return null;
  if (typeof b.passwort !== 'string' || !b.passwort || typeof b.code !== 'string' || !b.code) return NextResponse.json({ error: 'Bestätige mit Passwort und Code.' }, { status: 422, headers: OHNE_CACHE });
  // Nur echte Versuche zählen gegen die Grenze für Passwort und Code
  const zuViel = begrenzt(req, 'code'); if (zuViel) return zuViel;
  if (b.passwort.length > 200 || !(await anmelden(b.passwort, b.code))) {
    return NextResponse.json({ error: 'Passwort oder Code stimmt nicht.' }, { status: 422, headers: OHNE_CACHE });
  }
  return null;
}

export async function PUT(req: NextRequest) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const b = await req.json().catch(() => ({}));
  // Form zuerst prüfen, damit ein Tippfehler keinen Versuch mit Passwort und Code kostet
  if (!schluesselForm(typeof b.schluessel === 'string' ? b.schluessel.trim() : '')) return NextResponse.json({ error: 'Das sieht nicht wie ein Claude-Schlüssel aus. Er beginnt mit „sk-ant-“.' }, { status: 422, headers: OHNE_CACHE });
  const nein = await bestaetigt(req, b, uid); if (nein) return nein;
  try {
    await schluesselSetzen(b.schluessel, MODEL_FAST());
    return NextResponse.json(await schluesselStand(), { headers: OHNE_CACHE });
  } catch (e) {
    return NextResponse.json({ error: oeffentlich(e, 'Der Schlüssel ließ sich nicht speichern.', 'claude-schluessel') }, { status: 422, headers: OHNE_CACHE });
  }
}

export async function DELETE(req: NextRequest) {
  const { aus, uid } = await mitNutzer(); if (aus) return aus;
  const b = await req.json().catch(() => ({}));
  const nein = await bestaetigt(req, b, uid); if (nein) return nein;
  await schluesselEntfernen();
  return NextResponse.json(await schluesselStand(), { headers: OHNE_CACHE });
}
