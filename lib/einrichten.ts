import { getSetting, proNutzer, setSetting } from './db';
import { faellig, engpassZeile, zustandAus, type StandortEingabe } from './einrichten-regeln';
import { baselineSetzen, standAus } from './standort';
import { engpassSetzen } from './tagesregeln';
import { heuteBerlin } from './zeit';
import type { Antwort } from './fragen';

/** Zustand der Einrichtung und das Speichern von Standort und Engpass. */

const KEY = (u: string) => `einrichten:${u}`;

export async function einrichtenFaellig(userId: string) {
  return faellig(zustandAus(await getSetting(KEY(userId))), heuteBerlin());
}

export async function einrichtenFertig(userId: string) {
  await setSetting(KEY(userId), JSON.stringify({ fertig: heuteBerlin() }));
}

/** Standort als neue Baseline (die alte wandert in den Verlauf), Engpass als Zeile im Kontext. */
export async function standortSpeichern(e: StandortEingabe, userId: string) {
  if (Object.keys(e.werte).length) {
    const antworten: Record<string, Antwort> = Object.fromEntries(Object.entries(e.werte).map(([k, wert]) => [k, { wert }]));
    const s = baselineSetzen(standAus(await getSetting(`stand:${userId}`)), antworten, heuteBerlin());
    await setSetting(`stand:${userId}`, JSON.stringify(s).slice(0, 20000));
  }
  if (e.engpass) {
    const k = proNutzer('kontext', userId);
    await setSetting(k, engpassSetzen(await getSetting(k), engpassZeile(e.engpass)).slice(0, 8000));
  }
}
