/**
 * Einrichten (0.39, Peter 4.12.2026): einmal alles aufsetzen, danach einmal im Jahr die Lebenslinie prüfen.
 * Rein, ohne Datenbank: Oberfläche und Server nutzen dieselben Listen.
 */

// Regel-Dateien führen die Bereichsnamen ohne Import (tests/unit/bereiche.test.ts prüft die Gleichheit mit lib/bereiche.ts)
export const BEREICHE = ['geschaeft', 'koerper', 'mental', 'sozial', 'geld', 'zeit'] as const;
export type Bereich = (typeof BEREICHE)[number];
export const LEBENSBEREICHE = ['koerper', 'mental', 'sozial', 'geld', 'zeit'] as const;
export type Lebensbereich = (typeof LEBENSBEREICHE)[number];
export const BEREICH_NAME: Record<Bereich, string> = { geschaeft: 'Arbeit', koerper: 'Körper', mental: 'Ruhe', sozial: 'Menschen', geld: 'Geld', zeit: 'Zeit' };
const tageZwischen = (von: string, bis: string) => Math.round((Date.parse(bis + 'T12:00:00Z') - Date.parse(von + 'T12:00:00Z')) / 864e5);

export type Zustand = { fertig?: string };
export const JAEHRLICH_TAGE = 365;

export function zustandAus(roh: string): Zustand {
  try {
    const z = JSON.parse(roh || '{}');
    return z && typeof z.fertig === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(z.fertig) ? { fertig: z.fertig } : {};
  } catch { return {}; }
}

/** Neu, wenn Peter noch nie eingerichtet hat. Jährlich, wenn das letzte Mal ein Jahr her ist. */
export function faellig(z: Zustand, heute: string): 'neu' | 'jaehrlich' | null {
  if (!z.fertig) return 'neu';
  return tageZwischen(z.fertig, heute) >= JAEHRLICH_TAGE ? 'jaehrlich' : null;
}

/** Fünf Stufen zum Antippen, gespeichert auf der Skala 1 bis 10 wie der Standort-Check. */
export const STANDORT_SKALA: { wert: number; name: string }[] = [
  { wert: 2, name: 'Sehr schwach' }, { wert: 4, name: 'Schwach' }, { wert: 6, name: 'Geht so' }, { wert: 8, name: 'Gut' }, { wert: 10, name: 'Sehr gut' },
];
const ERLAUBTE_WERTE = new Set(STANDORT_SKALA.map((s) => s.wert));

// Der Standort-Check speichert die Lebensbereiche unter diesen Schlüsseln
export type Konto = Lebensbereich;
export const STANDORT_BEREICHE: { id: Konto; name: string }[] = LEBENSBEREICHE.map((id) => ({ id, name: BEREICH_NAME[id] }));

export type StandortEingabe = { werte: Partial<Record<Konto, number>>; engpass: { bereich: Bereich; text: string } | null };

// eslint-disable-next-line no-control-regex
const klar = (x: unknown, max: number) => (typeof x === 'string' ? x.replace(/[\u0000-\u001f\u007f]/g, ' ').replace(/\s+/g, ' ').trim().slice(0, max) : '');

/** Prüft Standort und Engpass aus dem Browser. Unbekannte Bereiche und Werte fallen weg. */
export function pruefeStandort(roh: unknown): StandortEingabe {
  const r = (roh ?? {}) as Record<string, unknown>;
  const w = (r.werte ?? {}) as Record<string, unknown>;
  const werte: Partial<Record<Konto, number>> = {};
  for (const { id } of STANDORT_BEREICHE) if (typeof w[id] === 'number' && ERLAUBTE_WERTE.has(w[id] as number)) werte[id] = w[id] as number;
  const e = (r.engpass ?? null) as Record<string, unknown> | null;
  const bereich = e && typeof e.bereich === 'string' && (BEREICHE as readonly string[]).includes(e.bereich) ? (e.bereich as Bereich) : null;
  return { werte, engpass: bereich ? { bereich, text: klar(e?.text, 140) } : null };
}

/** Die Zeile für den Kontext: „Körper: zu wenig Schlaf“ oder nur „Körper“. */
export const engpassZeile = (e: { bereich: Bereich; text: string }) => (e.text ? `${BEREICH_NAME[e.bereich]}: ${e.text}` : BEREICH_NAME[e.bereich]);
