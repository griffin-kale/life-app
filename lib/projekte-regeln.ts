/**
 * Weniger gleichzeitig (0.34, Peter 3.12.2026): höchstens drei aktive Projekte, jedes mit Stunden pro Woche als Ziel.
 * Grundlage: Peters Auftrag „Weniger gleichzeitig“ (ADHS-Muster: Neues zieht, ab etwa 80 % verliert ein Projekt den Reiz),
 * Niklas Steenfatts Prinzipien (Input-Ziele, Zeit messen, eine Aufgabe sichtbar) und das Hick'sche Gesetz.
 * Reine Regeln ohne Datenbank, damit testbar. Die Bereichsnamen stehen ohne Import, bereiche.test.ts prüft die Gleichheit.
 */

export const STATUS = ['aktiv', 'geparkt', 'abgegeben', 'fertig'] as const;
export type Status = (typeof STATUS)[number];
export const STATUS_NAME: Record<Status, string> = { aktiv: 'Aktiv', geparkt: 'Geparkt', abgegeben: 'Abgegeben', fertig: 'Fertig' };

/** Die Grenze ist hart (Peter, 3.12.2026). Ein viertes Projekt geht nur per Tausch. */
export const GRENZE = 3;
/** Stunden pro Woche zum Antippen. */
export const STUNDEN = [1, 2, 4, 6, 8, 10] as const;
export const STUNDEN_MAX = 40;
/** Fortschritt schätzt Peter nur im Wochenrückblick. Ab 80 % fragt Life einmal, wer fertig macht. */
export const PROZENT = [20, 40, 60, 80, 90] as const;
export const ACHTZIG = 80;
/** Ohne Bewegung seit so vielen Tagen meldet der Coach das Projekt. */
export const STILLSTAND_TAGE = 10;
/** Fokus am Stück: ab hier erinnert Life an eine Pause. */
export const FOKUS_LANG_MIN = 120;

export const PROJEKT_BEREICHE = ['geschaeft', 'koerper', 'mental', 'sozial', 'geld', 'zeit'] as const;
export type PBereich = (typeof PROJEKT_BEREICHE)[number];
export const PROJEKT_BEREICH_NAME: Record<PBereich, string> = { geschaeft: 'Arbeit', koerper: 'Körper', mental: 'Ruhe', sozial: 'Menschen', geld: 'Geld', zeit: 'Zeit' };

export type ProjektEingabe = { name: string; bereich: PBereich; stunden: number; schritt: string };

// eslint-disable-next-line no-control-regex
const klar = (x: unknown, max: number) => (typeof x === 'string' ? x.replace(/[\u0000-\u001f\u007f]/g, ' ').replace(/\s+/g, ' ').trim().slice(0, max) : '');

export const stundenOk = (h: unknown): h is number => typeof h === 'number' && Number.isFinite(h) && h >= 0.5 && h <= STUNDEN_MAX;

/** Prüft ein neues Projekt aus dem Browser oder von Claude. */
export function pruefeProjekt(roh: unknown): ProjektEingabe | { fehler: string } {
  const r = (roh ?? {}) as Record<string, unknown>;
  const name = klar(r.name, 60);
  if (name.length < 2) return { fehler: 'Gib dem Projekt einen Namen.' };
  const bereich = (PROJEKT_BEREICHE as readonly string[]).includes(String(r.bereich)) ? (r.bereich as PBereich) : 'geschaeft';
  const stunden = r.stunden === undefined ? 4 : Number(r.stunden);
  if (!stundenOk(stunden)) return { fehler: `Stunden pro Woche: zwischen 0,5 und ${STUNDEN_MAX}.` };
  return { name, bereich, stunden: Math.round(stunden * 2) / 2, schritt: klar(r.schritt, 140) };
}

/**
 * Darf ein Projekt diesen Status bekommen? Aktivieren geht nur unter der Grenze.
 * `aktiveOhne`: wie viele andere Projekte gerade aktiv sind.
 */
export function wechselPruefen(nach: unknown, aktiveOhne: number): { ok: true; status: Status } | { fehler: string } {
  if (!(STATUS as readonly string[]).includes(String(nach))) return { fehler: 'Diesen Status gibt es nicht.' };
  const status = nach as Status;
  if (status === 'aktiv' && aktiveOhne >= GRENZE) return { fehler: `Drei Projekte sind aktiv. Park oder gib zuerst eines ab.` };
  return { ok: true, status };
}

/** Tausch: eines der aktiven geht (parken oder abgeben), das neue wird aktiv. */
export function tauschPruefen(raus: { status: string } | undefined, wohin: unknown): { ok: true; wohin: 'geparkt' | 'abgegeben' } | { fehler: string } {
  if (!raus || raus.status !== 'aktiv') return { fehler: 'Wähle eines der aktiven Projekte.' };
  if (wohin !== 'geparkt' && wohin !== 'abgegeben') return { fehler: 'Parken oder abgeben?' };
  return { ok: true, wohin };
}

/** Ganze Tage zwischen zwei Daten im Format JJJJ-MM-TT. */
export const tageZwischen = (von: string, bis: string) => Math.round((Date.parse(bis + 'T12:00:00Z') - Date.parse(von + 'T12:00:00Z')) / 864e5);

export type ProjektKern = { status: string; prozent: number | null; achtzigGefragt: boolean; bewegt: string };
export const achtzigFaellig = (p: ProjektKern) => p.status === 'aktiv' && (p.prozent ?? 0) >= ACHTZIG && !p.achtzigGefragt;
export const stillstand = (p: ProjektKern, heute: string) => (p.status === 'aktiv' ? Math.max(0, tageZwischen(p.bewegt, heute)) : 0);
export const stockt = (p: ProjektKern, heute: string) => p.status === 'aktiv' && (stillstand(p, heute) >= STILLSTAND_TAGE || (p.prozent ?? 0) >= ACHTZIG);

/** „3,5 h“, „45 Min“. */
export function dauer(min: number): string {
  const m = Math.max(0, Math.round(min));
  if (m < 60) return `${m} Min`;
  const h = Math.round(m / 30) / 2;
  return `${String(h).replace('.', ',')} h`;
}
/** Stoppuhr: „1:05:09“ oder „5:09“. */
export function uhrLang(sek: number): string {
  const s = Math.max(0, Math.floor(sek));
  const h = Math.floor(s / 3600); const m = Math.floor((s % 3600) / 60); const r = s % 60;
  return h ? `${h}:${String(m).padStart(2, '0')}:${String(r).padStart(2, '0')}` : `${m}:${String(r).padStart(2, '0')}`;
}

/** Soll für heute: ein Fünftel der Wochenstunden aller aktiven Projekte. */
export const tagesSollMin = (stunden: number[]) => Math.round((stunden.reduce((a, b) => a + b, 0) * 60) / 5);

/** Reihenfolge für „Jetzt“: Aufgaben aktiver Projekte zuerst, dann der Rest („Nebenbei“), je nach Rang. */
export function warteschlange<T extends { id: string; rang: number | null; projekt_id?: number | null }>(items: T[], aktive: number[], laufendId: string | null): T[] {
  const p = (i: T) => (i.projekt_id && aktive.includes(i.projekt_id) ? 0 : 1);
  const sortiert = [...items].sort((a, b) => p(a) - p(b) || (a.rang ?? 99) - (b.rang ?? 99));
  if (!laufendId) return sortiert;
  const i = sortiert.findIndex((x) => x.id === laufendId);
  return i > 0 ? [sortiert[i], ...sortiert.slice(0, i), ...sortiert.slice(i + 1)] : sortiert;
}

/** Stoppuhr: Sekunden seit dem Start, ohne Pausen. Läuft auch weiter, wenn die App zu ist. */
export function stoppuhrSek(b: { start: string; pauseSek: number; pausiert: string | null }, jetzt: number): number {
  const bis = b.pausiert ? Date.parse(b.pausiert) : jetzt;
  return Math.max(0, (bis - Date.parse(b.start)) / 1000 - b.pauseSek);
}

/**
 * Muster-Melder (Stufe 5): Life erkennt Muster, der Coach benennt sie freundlich in Peters Brillen-Sprache.
 * Gibt Zeilen für den Coach zurück, höchstens drei.
 */
export type MusterEingabe = {
  /** Neue Ideen der letzten 48 Stunden */
  neueIdeen: number;
  /** Namen aktiver Projekte, die stocken (Stillstand oder ab 80 %) */
  stockend: string[];
  /** Aufgaben, die Peter dreimal oder öfter aus „Jetzt“ geschoben hat */
  verschoben: string[];
  /** Erledigte Aufgaben mit geschätzter und echter Fokuszeit in Minuten */
  schaetzungen: { geschaetzt: number; echt: number }[];
  /** Fokus am Stück in Minuten, falls gerade eine Stoppuhr läuft */
  amStueck: number | null;
};
export function muster(e: MusterEingabe): string[] {
  const aus: string[] = [];
  if (e.neueIdeen > 0 && e.stockend.length) aus.push(`Neue-Idee-Brille: ${e.neueIdeen === 1 ? 'eine neue Idee' : `${e.neueIdeen} neue Ideen`}, während ${e.stockend.slice(0, 2).join(' und ')} stockt. Schlag vor, die Idee nach Irgendwann zu legen und beim stockenden Projekt einen Schritt von fünf Minuten zu machen.`);
  if (e.verschoben.length) aus.push(`Aufschieben: „${e.verschoben[0]}“ ist dreimal oder öfter verschoben. Schlag einen Start von fünf Minuten vor oder einen Termin mit jemandem.`);
  const gross = e.schaetzungen.filter((s) => s.geschaetzt > 0 && s.echt >= 2 * s.geschaetzt);
  if (gross.length >= 2) aus.push(`Zeitblindheit: ${gross.length} Aufgaben haben mindestens doppelt so lange gedauert wie geschätzt. Schlag vor, Schätzungen künftig zu verdoppeln.`);
  if (e.amStueck !== null && e.amStueck >= FOKUS_LANG_MIN) aus.push(`Hyperfokus: Die Stoppuhr läuft seit ${dauer(e.amStueck)} am Stück. Erinner an eine Pause und an den Plan für heute.`);
  return aus.slice(0, 3);
}
