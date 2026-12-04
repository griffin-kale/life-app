import { standAus, standZeilen } from './standort';
import { montagVon } from './tagesregeln';
import { askJson, MODEL } from './claude';
import { ensureSchema, getSetting, proNutzer, setSetting, sql, type Item } from './db';
import { oeffentlich } from './fehler';
import { saisonZeilen, zieleText } from './saison';
import { projektZeilen } from './projekte';

export const STAPEL = ['jetzt', 'woche', 'delegieren', 'geparkt', 'streichen'] as const;
export type Stapel = (typeof STAPEL)[number];
/** Kategorien, aus denen etwas zu tun entsteht. Notizen und Wissen bleiben im Logbuch. */
export const AKTIV = ['engpass', 'entscheidung', 'aufgabe', 'projekt', 'privat'] as const;
export const JETZT_MAX = 3;

import { TZ, fristRelativ, heuteBerlin } from './zeit';
export { heuteBerlin };
// Phase 3: Claude bekommt nur den Wochentag, Fristen relativ zu heute, kein Datum
const wochentag = () => new Intl.DateTimeFormat('de-DE', { timeZone: TZ, weekday: 'long' }).format(new Date());

export const liste = (s: string) => s.split('\n').map((z) => z.replace(/^[-•*\s]+/, '').trim()).filter(Boolean);
export const engpassAus = (kontext: string) => kontext.match(/engpass\s*:\s*(.+)/i)?.[1]?.trim() ?? '';

/** Alles, was gerade offen ist und eine Priorität braucht. Ideen erst nach ihren 72 Stunden. */
/** Peters Heute-Liste (0.37) in seiner Reihenfolge. Frisch Festgehaltenes steht schon dabei, bevor Claude es eingeordnet hat. */
export async function heuteListe(uid: string): Promise<Item[]> {
  await ensureSchema();
  return sql<Item[]>`
    select * from items
    where user_id = ${uid} and heute_fest and status in ('neu', 'sortiert') and merged_into is null
    order by rang nulls last, created_at limit 200`;
}

export async function offene(uid: string): Promise<Item[]> {
  await ensureSchema();
  return sql<Item[]>`
    select * from items
    where user_id = ${uid} and status = 'sortiert' and merged_into is null
      and (kategorie in ${sql([...AKTIV])} or (kategorie = 'idee' and parken_bis < now()))
      -- Aufgaben geparkter, abgegebener oder fertiger Projekte tauchen nicht in Jetzt und Woche auf (0.34)
      and (projekt_id is null or projekt_id in (select id from projekte where user_id = ${uid} and status = 'aktiv'))
    order by created_at desc limit 80`;
}

type Plan = { liste?: { n: number; stapel: string; rang: number; grund: string }[]; doppelt?: { behalten: number; weg: number[] }[] };

const AUFWAND = (m: number | null) => (m ? (m <= 20 ? '15 Min' : m <= 90 ? '1 Std' : 'halber Tag') : '-');
const VERB: Record<string, string> = { jetzt: 'nach Jetzt geholt', woche: 'in die Woche geschoben', delegieren: 'zum Delegieren gelegt', geparkt: 'geparkt', streichen: 'zum Streichen gelegt', archiv: 'gestrichen', 'eine-sache': 'zur einen Sache des Tages gemacht' };

/** Ein Sortierlauf. "tag" denkt den Tag neu, "nachtrag" ordnet Neues ein und hält die Jetzt-Liste stabil. */
async function lauf(modus: 'tag' | 'nachtrag', uid: string): Promise<void> {
  const items = await offene(uid);
  const tag = heuteBerlin();
  if (!items.length) return;
  const [kontext, ziele, team, fokusRoh, standRoh, wzRoh] = await Promise.all([getSetting(proNutzer('kontext', uid)), zieleText(uid), getSetting(proNutzer('team', uid)), getSetting(proNutzer('fokus', uid)), getSetting(proNutzer('stand', uid)), getSetting(proNutzer('wochenziel', uid))]);
  let wz = ''; try { const w = JSON.parse(wzRoh || '{}'); if (w.montag === montagVon(tag) && typeof w.text === 'string') wz = w.text; } catch { wz = ''; }
  const stand = standZeilen(standAus(standRoh), tag, wz).filter((z) => !z.startsWith('Selbsteinschätzung'));
  // Drei Dinge der Woche aus dem Wochenstart: nur für die laufende Woche
  let fokus: string[] = [];
  try { const f = JSON.parse(fokusRoh || '{}'); if (f.montag === montagVon(tag) && Array.isArray(f.ids)) fokus = f.ids; } catch { fokus = []; }
  const korr = await sql<{ von: string | null; zu: string; text: string; titel: string | null; schritt: string | null }[]>`
    select k.von, k.zu, i.text, i.titel, i.schritt from korrekturen k join items i on i.id = k.item_id
    where i.user_id = ${uid} order by k.created_at desc limit 20`;
  const [abend] = modus === 'tag' ? await sql<{ p: { aufgabe?: string; zeit?: string; notiz?: string } | null }[]>`
    select antworten->'plan' as p from checkins where user_id = ${uid} and art = 'abend' and tag = (${tag}::date - 1)` : [];
  const gestern = abend?.p ? [abend.p.aufgabe, abend.p.notiz].filter(Boolean).join(' / ') : '';
  const alter = (d: string) => Math.max(0, Math.round((Date.now() - new Date(d).getTime()) / 864e5));
  const saison = await saisonZeilen(uid).catch(() => [] as string[]);
  const projektListe = await sql<{ id: string; name: string }[]>`select id::text as id, name from projekte where user_id = ${uid} and status = 'aktiv'`.catch(() => [] as { id: string; name: string }[]);
  const projektName = (id: unknown) => projektListe.find((p) => p.id === String(id))?.name;
  const pz = await projektZeilen(uid).catch(() => [] as string[]);
  const zeilen = items.map((it, n) => {
    const manuell = it.heute_fest ? ' | STEHT AUF PETERS HEUTE-LISTE: jetzt (nicht ändern)' : it.manuell_tag === tag ? ` | HEUTE VON PETER GESETZT: ${it.manuell_stapel} (nicht ändern)` : '';
    return `${n}. ${it.schritt || it.titel || it.text.slice(0, 120)}${fokus.includes(it.id) ? ' | DREI DINGE DER WOCHE (Peter)' : ''} | Eintrag: ${it.text.slice(0, 220).replace(/\n/g, ' ')} | Kategorie: ${it.kategorie} | Projekt: ${projektName(it.projekt_id) ?? 'keins (Nebenbei)'} | Ziel: ${it.ziel || '-'} | Hebel: ${it.hebel ?? '-'} | Aufwand: ${AUFWAND(it.aufwand_min)} | Frist: ${fristRelativ(it.frist, tag)} | Wer: ${it.wer === 'delegieren' ? `delegieren${it.delegieren_an ? ' an ' + it.delegieren_an : ''}` : 'Peter'} | Bisher: ${it.stapel || 'neu'} | Alter: ${alter(it.created_at)} Tage${manuell}`;
  });
  const prompt = [
    'SORTIERLAUF',
    'Du bist Peters Stabschef. Du sortierst seine offenen Einträge so, dass er heute an den richtigen drei Dingen arbeitet. Deutsch, knapp, keine Floskeln.',
    `Heute ist ${wochentag()}.`,
    'Was gerade zählt (von Peter, mit Engpass, Prioritäten, Leitsatz):\n' + (kontext || 'nicht angegeben'),
    'Peters Ziele:\n' + (ziele || 'nicht angegeben'),
    saison.length ? 'Peters Saison (zwölf Wochen, Ziele mit Routinen). Was eine Routine trägt, kommt nach vorn:\n' + saison.join('\n') : '',
    pz.length ? pz.join('\n') : '',
    stand.length ? 'Aus Peters Standortbestimmung (Quartalsziele, Wochenziel, was liegen bleibt):\n' + stand.join('\n') : '',
    team ? 'Wem Peter etwas geben kann:\n' + team : 'Team: nicht angegeben. Schlage "delegieren" nur vor, wenn der Eintrag selbst eine Person nennt.',
    [
      'Regeln:',
      '1. Engpass zuerst. Was den Engpass verkleinert, kommt vor allem anderen. Aufgaben aktiver Projekte kommen vor Aufgaben ohne Projekt; „Nebenbei“ füllt „jetzt“ nur, wenn für die Projekte nichts Sinnvolles offen ist. Hebel 3 heißt: wirkt direkt auf den Engpass. Was Peter als „Drei Dinge der Woche“ gewählt hat, kommt in dieser Woche bevorzugt nach „jetzt“, nie nach „geparkt“ oder „streichen“. Was aufs Wochenziel einzahlt, kommt ebenfalls nach vorn. Was Peter in diesem Quartal bewusst liegen lässt, kommt nach „geparkt“.',
      `2. "jetzt": höchstens ${JETZT_MAX} Einträge für heute. Bevorzuge Frist heute oder morgen, hohen Hebel und Schritte, die andere freischalten. Höchstens ein halber Tag unter den dreien. Am Wochenende nur, was wirklich heute sein muss, gern Privates.`,
      '3. "woche": sinnvoll in dieser Woche. "delegieren": jemand anderes kann es gut. "geparkt": nicht diese Woche, aber behalten. "streichen": zahlt auf kein Ziel ein, ist veraltet oder doppelt erledigt. Streichen sparsam vorschlagen.',
      '4. Was Peter heute selbst gesetzt hat, bleibt genau dort.',
      modus === 'nachtrag'
        ? '5. Nachtrag: Peter arbeitet gerade. Lass die bisherige Jetzt-Liste stehen. Tausche nur, wenn ein neuer Eintrag klar dringender ist (Frist heute oder Hebel 3 und klein).'
        : '5. Neuer Tag: Denk die Jetzt-Liste neu. Was gestern liegen blieb, prüfst du ehrlich: noch wichtig oder in die Woche.',
      '6. Gleiche Sache doppelt festgehalten: in "doppelt" zusammenführen, den klareren Eintrag behalten.',
      '7. "grund": höchstens 10 Wörter, konkret mit Hebel, Frist oder Aufwand. Kein Lob, keine Floskel.',
      '8. Rang 1 in "jetzt" ist die eine Sache des Tages nach Gary Keller (The ONE Thing). Wähle sie mit der Leitfrage: Was ist die eine Sache, durch die alles andere leichter oder unnötig wird? Die anderen in "jetzt" sind die Dominosteine danach. Hat Peter heute selbst eine Sache nach vorn geholt, bleibt sie Rang 1.',
    ].join('\n'),
    gestern ? `Gestern Abend hat Peter als Wichtigstes für heute festgelegt: „${gestern}“${abend?.p?.zeit ? `, ${abend.p.zeit}` : ''}. Setz den passenden offenen Eintrag auf "jetzt", Rang 1.` : '',
    korr.length ? 'So hat Peter zuletzt korrigiert. Lerne daraus, was ihm wichtiger ist als dir:\n' + korr.map((k) => `- „${(k.schritt || k.titel || k.text).slice(0, 90)}“ ${VERB[k.zu] ?? k.zu}${k.von ? ` (war: ${k.von})` : ''}`).join('\n') : '',
    'Offene Einträge:\n' + zeilen.join('\n'),
    'Antworte nur mit JSON: {"liste": [{"n": Nummer, "stapel": "jetzt"|"woche"|"delegieren"|"geparkt"|"streichen", "rang": 1 bis N innerhalb des Stapels, "grund": string}], "doppelt": [{"behalten": Nummer, "weg": [Nummern]}]}. Jeder Eintrag kommt genau einmal in "liste" vor.',
  ].filter(Boolean).join('\n\n');

  const plan = await askJson<Plan>(prompt, MODEL(), 4000);
  const zuordnung = new Map<number, { stapel: Stapel; rang: number; grund: string }>();
  for (const z of plan.liste ?? []) {
    if (!Number.isInteger(z.n) || !items[z.n] || !(STAPEL as readonly string[]).includes(z.stapel)) continue;
    zuordnung.set(z.n, { stapel: z.stapel as Stapel, rang: Number(z.rang) || 99, grund: String(z.grund || '').slice(0, 160) });
  }
  // Peters Entscheidungen von heute gelten, egal was Claude meint.
  items.forEach((it, n) => {
    if (it.manuell_tag === tag && it.manuell_stapel) {
      const z = zuordnung.get(n);
      zuordnung.set(n, { stapel: it.manuell_stapel as Stapel, rang: z?.rang ?? 99, grund: z?.grund ?? it.grund ?? '' });
    }
  });
  // Heute gehört Peter (0.37): Was auf seiner Liste steht, bleibt dort, in seiner Reihenfolge.
  items.forEach((it, n) => { if (it.heute_fest) zuordnung.set(n, { stapel: 'jetzt', rang: it.rang ?? 99, grund: zuordnung.get(n)?.grund ?? it.grund ?? '' }); });
  // Claudes eigene Wahl für „jetzt“ ist nur noch ein Vorschlag: höchstens drei, Peters Liste zählt nicht mit.
  const jetzt = [...zuordnung.entries()].filter(([n, z]) => z.stapel === 'jetzt' && !items[n].heute_fest)
    .sort(([a, x], [b, y]) => Number(items[b].manuell_tag === tag) - Number(items[a].manuell_tag === tag) || x.rang - y.rang);
  jetzt.slice(JETZT_MAX).forEach(([n, z]) => zuordnung.set(n, { ...z, stapel: 'woche', rang: 0 }));

  const weg = new Map<number, number>();
  for (const d of plan.doppelt ?? []) {
    if (!items[d.behalten]) continue;
    for (const w of d.weg ?? []) if (items[w] && w !== d.behalten && items[w].manuell_tag !== tag && !items[w].heute_fest) weg.set(w, d.behalten);
  }

  await sql.begin(async (tx) => {
    for (const [n, z] of zuordnung) {
      if (weg.has(n)) continue;
      // Die Bedingung in der Abfrage schützt auch Aufgaben, die Peter während des Laufs auf Heute gesetzt hat
      await tx`update items set stapel = ${z.stapel}, rang = ${z.rang}, grund = ${z.grund || null}, sortiert_am = now() where id = ${items[n].id} and user_id = ${uid} and not heute_fest`;
      if (items[n].heute_fest) await tx`update items set grund = ${z.grund || null}, sortiert_am = now() where id = ${items[n].id} and user_id = ${uid}`;
    }
    for (const [w, b] of weg) {
      await tx`update items set merged_into = ${items[b].id}, status = 'archiv', stapel = null, updated_at = now() where id = ${items[w].id} and user_id = ${uid}`;
    }
  });
}

/**
 * Sortiert, ohne dass zwei Läufe gleichzeitig arbeiten. Kommt währenddessen etwas Neues,
 * läuft direkt danach ein Nachtrag.
 */
export async function sortiere(modus: 'tag' | 'nachtrag', uid: string): Promise<void> {
  const k = (s: string) => proNutzer(s, uid);
  await ensureSchema();
  const conn = await sql.reserve();
  try {
    const [{ ok }] = await conn`select pg_try_advisory_lock(4711, hashtext(${uid})) as ok`;
    if (!ok) { await setSetting(k('sort_nochmal'), '1'); return; }
    try {
      await setSetting(k('sort_laeuft'), new Date().toISOString());
      let m = modus;
      for (let i = 0; i < 3; i++) {
        await setSetting(k('sort_nochmal'), '');
        try { await lauf(m, uid); await setSetting(k('sort_fehler'), ''); }
        catch (e) { await setSetting(k('sort_fehler'), oeffentlich(e, 'Claude hat einen Fehler gemeldet. Versuch es später noch einmal.', 'sortieren')); }
        if ((await getSetting(k('sort_nochmal'))) !== '1') break;
        m = 'nachtrag';
      }
      await setSetting(k('sort_am'), new Date().toISOString());
    } finally {
      await setSetting(k('sort_laeuft'), '');
      await conn`select pg_advisory_unlock(4711, hashtext(${uid}))`;
    }
  } finally { conn.release(); }
}

/** Beim ersten Öffnen des Tages einmal neu denken. Gibt true zurück, wenn ein Lauf ansteht. */
export async function tagesStartNoetig(uid: string): Promise<boolean> {
  const tag = heuteBerlin();
  if ((await getSetting(proNutzer('sort_tag', uid))) === tag) return false;
  await setSetting(proNutzer('sort_tag', uid), tag);
  return true;
}

/** Ein Lauf gilt nach 3 Minuten als hängengeblieben. */
export async function laeuftGerade(uid: string): Promise<boolean> {
  const t = await getSetting(proNutzer('sort_laeuft', uid));
  return !!t && Date.now() - new Date(t).getTime() < 180_000;
}
