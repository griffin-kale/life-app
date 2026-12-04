/**
 * Heute gehört Peter (0.37, Peter 4.12.2026): Was er auf Heute setzt, bleibt dort in seiner Reihenfolge,
 * bis er es abzeichnet oder wegschiebt. Claude schlägt nur vor. Ohne Datenbank, damit Tests es direkt prüfen.
 */
export const HEUTE_WEICH = 5;
export const VORSCHLAEGE_MAX = 3;
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Neue Reihenfolge: genau die Aufgaben, die auf Heute stehen, jede einmal. Sonst null. */
export function reihenfolgePruefen(x: unknown, aufHeute: string[]): string[] | null {
  if (!Array.isArray(x) || x.length !== aufHeute.length || x.length > 200) return null;
  if (!x.every((id): id is string => typeof id === 'string' && UUID.test(id))) return null;
  const da = new Set(aufHeute);
  if (new Set(x).size !== x.length || !x.every((id) => da.has(id))) return null;
  return x;
}

/** Weiche Grenze: ab der sechsten Aufgabe ein leiser Satz, nichts wird verschoben. */
export function heuteHinweis(n: number): string | null {
  return n > HEUTE_WEICH ? `${n} Aufgaben stehen auf Heute. An einem Tag werden selten mehr als ${HEUTE_WEICH} fertig.` : null;
}

/** Eine Stelle nach oben oder unten. Am Rand bleibt die Liste, wie sie ist. */
export function ruecken(ids: string[], id: string, um: -1 | 1): string[] {
  const i = ids.indexOf(id); const j = i + um;
  if (i < 0 || j < 0 || j >= ids.length) return ids;
  const neu = [...ids]; [neu[i], neu[j]] = [neu[j], neu[i]];
  return neu;
}

/** Ziehen: eine Aufgabe vor eine andere setzen. */
export function davor(ids: string[], id: string, vorId: string): string[] {
  if (id === vorId || !ids.includes(id) || !ids.includes(vorId)) return ids;
  const ohne = ids.filter((x) => x !== id);
  ohne.splice(ohne.indexOf(vorId), 0, id);
  return ohne;
}
