/**
 * Lebenslinie (0.39, Peter 4.12.2026): vom Ziel in 20 Jahren bis zur Woche. Jede Stufe trägt die nächste.
 * Pro Stufe ein Ziel und optional, was die Arbeit dazu beiträgt. Rein, ohne Datenbank: Oberfläche und Server prüfen gleich.
 */

export const STUFEN = ['zwanzig', 'fuenf', 'jahr', 'saison', 'woche'] as const;
export type StufeId = (typeof STUFEN)[number];

export const STUFE: Record<StufeId, { name: string; frage: string; hilfe: string; zeitraum: string }> = {
  zwanzig: { name: '20 Jahre', frage: 'Wie sieht dein Leben in 20 Jahren aus?', hilfe: 'Ein, zwei Sätze. Wo wohnst du, wie verbringst du deine Tage, wer ist um dich?', zeitraum: 'in zwanzig Jahren' },
  fuenf: { name: '5 Jahre', frage: 'Was steht in fünf Jahren, damit das möglich wird?', hilfe: 'Das Fundament: Geld, Ort, Können, Menschen.', zeitraum: 'in fünf Jahren' },
  jahr: { name: 'Dieses Jahr', frage: 'Was schaffst du in den nächsten zwölf Monaten?', hilfe: 'Ein Ergebnis, das du am Jahresende abhaken kannst.', zeitraum: 'in zwölf Monaten' },
  saison: { name: 'Saison', frage: 'Was schaffst du in den nächsten zwölf Wochen?', hilfe: 'Höchstens drei Dinge. Eins reicht.', zeitraum: 'in zwölf Wochen' },
  woche: { name: 'Woche', frage: 'Was machst du diese Woche dafür?', hilfe: 'So konkret, dass du am Montag anfangen kannst.', zeitraum: 'in dieser Woche' },
};

export type Stufe = { stufe: StufeId; ziel: string; arbeit: string };
export const ZIEL_MAX = 300;
export const ARBEIT_MAX = 200;

export const istStufe = (x: unknown): x is StufeId => typeof x === 'string' && (STUFEN as readonly string[]).includes(x);

// eslint-disable-next-line no-control-regex
const klar = (x: unknown, max: number) => (typeof x === 'string' ? x.replace(/[\u0000-\u001f\u007f]/g, ' ').replace(/\s+/g, ' ').trim().slice(0, max) : '');

/** Prüft eine Stufe aus dem Browser. Ein leeres Ziel ist erlaubt: so löscht Peter eine Stufe. */
export function pruefeStufe(roh: unknown): Stufe | { fehler: string } {
  const r = (roh ?? {}) as Record<string, unknown>;
  if (!istStufe(r.stufe)) return { fehler: 'Diese Stufe gibt es nicht.' };
  return { stufe: r.stufe, ziel: klar(r.ziel, ZIEL_MAX), arbeit: klar(r.arbeit, ARBEIT_MAX) };
}

/** Alle fünf Stufen in fester Reihenfolge, fehlende leer. Unbekannte Zeilen fallen weg. */
export function linieAus(zeilen: { stufe: string; ziel: string; arbeit: string }[]): Stufe[] {
  return STUFEN.map((s) => {
    const z = zeilen.find((x) => x.stufe === s);
    return { stufe: s, ziel: klar(z?.ziel, ZIEL_MAX), arbeit: klar(z?.arbeit, ARBEIT_MAX) };
  });
}

/** Die Stufe davor, also die, aus der Claude die nächste ableitet. */
export function darueber(s: StufeId): StufeId | null {
  const i = STUFEN.indexOf(s);
  return i > 0 ? STUFEN[i - 1] : null;
}

/** Antwort von Claude: nur ein Satz Ziel, nichts sonst. */
export function pruefeVorschlag(roh: unknown): string {
  const r = (roh ?? {}) as Record<string, unknown>;
  const z = klar(r.ziel, ZIEL_MAX);
  return z.length >= 3 ? z : '';
}
