/**
 * Claude-Schlüssel aus Life (0.34.1, Peter 4.12.2026): Peter trägt den Schlüssel unter Einstellungen ein, statt per SSH in die .env.
 * Reine Regeln ohne Datenbank, damit testbar.
 */

/** Form eines Anthropic-Schlüssels. Life prüft danach zusätzlich mit einer Probeanfrage bei Anthropic. */
export const schluesselForm = (s: unknown): s is string => typeof s === 'string' && /^sk-ant-[A-Za-z0-9_-]{20,250}$/.test(s);

/** Der Schlüssel aus Life gilt vor dem aus der .env: Peter trägt ihn bewusst neu ein, meist weil der alte nicht mehr gilt. */
export function welcherSchluessel(life: string | null, env: string | undefined): { schluessel: string | null; quelle: 'life' | 'server' | null } {
  if (life) return { schluessel: life, quelle: 'life' };
  if (env) return { schluessel: env, quelle: 'server' };
  return { schluessel: null, quelle: null };
}

/** Was Life zeigt: nur die letzten vier Zeichen, nie mehr. */
export const schluesselEnde = (s: string | null) => (s && s.length > 8 ? s.slice(-4) : null);
