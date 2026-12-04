/** Titel und Notiz einer Aufgabe (0.36): was Peter selbst schreibt, geprüft und gekürzt. Ohne Datenbank, damit Tests es direkt prüfen. */
export const TITEL_MAX = 200;
export const NOTIZ_MAX = 4000;

/** Eine Zeile ohne Steuerzeichen. Leer heißt: nichts ändern (null). */
export function titelAus(x: unknown): string | null {
  if (typeof x !== 'string') return null;
  // eslint-disable-next-line no-control-regex
  const t = x.replace(/[\u0000-\u001f\u007f]/g, ' ').replace(/\s+/g, ' ').trim().slice(0, TITEL_MAX).trim();
  return t || null;
}

/** Mehrere Zeilen, Zeilenumbrüche bleiben. `undefined` heißt: kein gültiger Wert, `null` heißt: Notiz leeren. */
export function notizAus(x: unknown): string | null | undefined {
  if (typeof x !== 'string') return undefined;
  // eslint-disable-next-line no-control-regex
  const n = x.replace(/\r\n?/g, '\n').replace(/[\u0000-\u0009\u000b-\u001f\u007f]/g, ' ').replace(/\n{3,}/g, '\n\n').trim().slice(0, NOTIZ_MAX).trim();
  return n || null;
}
