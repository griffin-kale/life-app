import { askJson, MODEL } from './claude';
import { ensureSchema, sql } from './db';
import { STUFE, darueber, linieAus, pruefeVorschlag, type Stufe, type StufeId } from './lebenslinie-regeln';

/** Lebenslinie lesen, speichern und die nächste Stufe vorschlagen lassen. Claude bekommt nur die Ziele, pseudonymisiert über askJson, ohne Datum. */

export async function linieLesen(userId: string): Promise<Stufe[]> {
  await ensureSchema();
  return linieAus(await sql<{ stufe: string; ziel: string; arbeit: string }[]>`select stufe, ziel, arbeit from lebenslinie where user_id = ${userId}`);
}

export async function stufeSpeichern(s: Stufe, userId: string) {
  await ensureSchema();
  await sql`insert into lebenslinie (user_id, stufe, ziel, arbeit) values (${userId}, ${s.stufe}, ${s.ziel}, ${s.arbeit})
    on conflict (user_id, stufe) do update set ziel = excluded.ziel, arbeit = excluded.arbeit, geaendert = now()`;
}

/** Schlägt das Ziel für eine Stufe vor, abgeleitet aus den Stufen darüber. Ohne Ziel darüber gibt es keinen Vorschlag. */
export async function vorschlagFuer(stufe: StufeId, userId: string): Promise<string> {
  const oben = darueber(stufe);
  if (!oben) return '';
  const linie = await linieLesen(userId);
  const bis = linie.findIndex((s) => s.stufe === stufe);
  const kontext = linie.slice(0, bis).filter((s) => s.ziel).map((s) => `- ${STUFE[s.stufe].name}: ${s.ziel}${s.arbeit ? ` (Arbeit: ${s.arbeit})` : ''}`);
  if (!kontext.length) return '';
  const prompt = [
    'LEBENSLINIE',
    'Du hilfst Peter, sein Lebensziel herunterzubrechen. Jede Stufe macht die darüber möglich.',
    'Seine Linie bisher:', ...kontext,
    `Schlage das Ziel für die Stufe „${STUFE[stufe].name}“ vor, also was ${STUFE[stufe].zeitraum} erreicht sein muss.`,
    'Ein Satz, höchstens zwei. Konkret und prüfbar, mit seinen Worten. Erfinde keine Zahlen, die er nicht genannt hat.',
    'Schreibregeln: Du-Form vermeiden, als Zustand formulieren („Die Rücklage reicht für zwölf Monate.“). Keine Floskeln.',
    'Antworte nur als JSON: {"ziel": "…"}',
  ].join('\n');
  return pruefeVorschlag(await askJson<unknown>(prompt, MODEL(), 300));
}
