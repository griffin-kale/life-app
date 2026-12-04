import Anthropic from '@anthropic-ai/sdk';
import { getSetting, setSetting } from './db';
import { Hinweis } from './fehler';
import { aufschliessen, zuschliessen } from './passwort-core';
import { schluesselEnde, schluesselForm, welcherSchluessel } from './claude-schluessel-regeln';

/**
 * Claude-Schlüssel (0.34.1): verschlüsselt mit ENCRYPTION_KEY in den Einstellungen (Zweck „claude“), wie die WHOOP-Zugänge.
 * Nie im Klartext gespeichert, nie zurück an den Browser, nie ins Log. Der Schlüssel aus Life gilt vor dem aus der .env.
 */
const SETTING = 'claude_schluessel';
let cache: { wert: string | null; bis: number } | null = null;

async function ausLife(): Promise<string | null> {
  if (cache && cache.bis > Date.now()) return cache.wert;
  let wert: string | null = null;
  try { const box = await getSetting(SETTING); wert = box ? aufschliessen(box, 'claude') : null; }
  catch { console.warn('[claude] gespeicherter Schlüssel nicht lesbar'); wert = null; }
  cache = { wert, bis: Date.now() + 60_000 };
  return wert;
}

/** Der Schlüssel, mit dem Life gerade fragt. */
export async function aktuellerSchluessel(): Promise<string | null> {
  return welcherSchluessel(await ausLife(), process.env.ANTHROPIC_API_KEY).schluessel;
}

/** Stand für die Einstellungen: woher der Schlüssel kommt und seine letzten vier Zeichen. */
export async function schluesselStand(): Promise<{ quelle: 'life' | 'server' | null; ende: string | null }> {
  const w = welcherSchluessel(await ausLife(), process.env.ANTHROPIC_API_KEY);
  return { quelle: w.quelle, ende: schluesselEnde(w.schluessel) };
}

/** Prüft den Schlüssel mit einer winzigen Probeanfrage bei Anthropic (Inhalt „ok“, keine Daten) und speichert ihn nur, wenn er gilt. */
export async function schluesselSetzen(roh: unknown, modell: string): Promise<void> {
  const s = typeof roh === 'string' ? roh.trim() : '';
  if (!schluesselForm(s)) throw new Hinweis('Das sieht nicht wie ein Claude-Schlüssel aus. Er beginnt mit „sk-ant-“.');
  try {
    await new Anthropic({ apiKey: s, maxRetries: 1, timeout: 20_000 }).messages.create({ model: modell, max_tokens: 1, messages: [{ role: 'user', content: 'ok' }] });
  } catch (e) {
    const status = (e as { status?: unknown })?.status;
    console.warn('[claude] Probeanfrage mit neuem Schlüssel', typeof status === 'number' ? status : 'ohne Status');
    if (status === 401 || status === 403) throw new Hinweis('Anthropic lehnt diesen Schlüssel ab. Prüf, ob du ihn ganz kopiert hast.');
    if (status === 400 || status === 402) throw new Hinweis('Der Schlüssel gilt, aber Anthropic nimmt gerade keine Anfragen an. Prüf in der Console Guthaben und Ausgabengrenze.');
    throw new Hinweis('Anthropic ist gerade nicht erreichbar. Versuch es gleich noch einmal.');
  }
  await setSetting(SETTING, zuschliessen(s, 'claude'));
  cache = { wert: s, bis: Date.now() + 60_000 };
}

/** Schlüssel aus Life entfernen. Danach gilt wieder der aus der .env, falls es einen gibt. */
export async function schluesselEntfernen(): Promise<void> {
  await setSetting(SETTING, '');
  cache = null;
}
