// Weniger gleichzeitig (0.34): höchstens drei aktive Projekte, Stunden als Ziel, Muster-Melder. Nur erfundene Daten.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  GRENZE, PROJEKT_BEREICH_NAME, achtzigFaellig, dauer, muster, pruefeProjekt, stillstand, stockt, stoppuhrSek, tagesSollMin,
  tauschPruefen, uhrLang, warteschlange, wechselPruefen,
} from '../../lib/projekte-regeln.ts';
import { BEREICH_NAME } from '../../lib/bereiche.ts';
import { PROJEKT_GRENZE, aktionPruefen, aktionenPruefen } from '../../lib/coach-aktion.ts';
import { MAX_STANDARDS, formatAus, pruefeStandards } from '../../lib/hunderter-regeln.ts';
import { ZIELE_MAX, pruefeSaison } from '../../lib/saison-regeln.ts';

test('Projekte: Grenze ist drei, überall gleich', () => {
  assert.equal(GRENZE, 3);
  assert.equal(PROJEKT_GRENZE, GRENZE);
  for (const [k, v] of Object.entries(PROJEKT_BEREICH_NAME)) assert.equal(v, BEREICH_NAME[k as keyof typeof BEREICH_NAME]);
});

test('Projekte: viertes Projekt ohne Tausch abgelehnt', () => {
  assert.ok('fehler' in wechselPruefen('aktiv', 3));
  assert.deepEqual(wechselPruefen('aktiv', 2), { ok: true, status: 'aktiv' });
  assert.deepEqual(wechselPruefen('geparkt', 3), { ok: true, status: 'geparkt' });
  assert.ok('fehler' in wechselPruefen('weg', 0));
});

test('Projekte: Tausch nur gegen ein aktives, nur parken oder abgeben', () => {
  assert.ok('fehler' in tauschPruefen(undefined, 'geparkt'));
  assert.ok('fehler' in tauschPruefen({ status: 'geparkt' }, 'geparkt'));
  assert.ok('fehler' in tauschPruefen({ status: 'aktiv' }, 'fertig'));
  assert.deepEqual(tauschPruefen({ status: 'aktiv' }, 'abgegeben'), { ok: true, wohin: 'abgegeben' });
});

test('Projekte: Eingabe prüfen', () => {
  assert.ok('fehler' in pruefeProjekt({ name: 'x' }));
  assert.ok('fehler' in pruefeProjekt({ name: 'Gartenhaus', stunden: 60 }));
  assert.deepEqual(pruefeProjekt({ name: '  Gartenhaus  bauen ', bereich: 'unbekannt', stunden: 3.3, schritt: 'Plan zeichnen' }),
    { name: 'Gartenhaus bauen', bereich: 'geschaeft', stunden: 3.5, schritt: 'Plan zeichnen' });
  const p = pruefeProjekt({ name: 'Halbmarathon', bereich: 'koerper' });
  assert.ok(!('fehler' in p) && p.stunden === 4 && p.bereich === 'koerper');
});

test('Projekte: 80-%-Frage einmal, Stillstand ab zehn Tagen', () => {
  const p = { status: 'aktiv', prozent: 85, achtzigGefragt: false, bewegt: '2026-11-20' };
  assert.equal(achtzigFaellig(p), true);
  assert.equal(achtzigFaellig({ ...p, achtzigGefragt: true }), false);
  assert.equal(achtzigFaellig({ ...p, prozent: 60 }), false);
  assert.equal(stillstand(p, '2026-12-01'), 11);
  assert.equal(stillstand({ ...p, status: 'geparkt' }, '2026-12-01'), 0);
  assert.equal(stockt({ ...p, prozent: 40 }, '2026-11-25'), false);
  assert.equal(stockt({ ...p, prozent: 40 }, '2026-12-01'), true);
  assert.equal(stockt(p, '2026-11-21'), true);
});

test('Warteschlange: Projektaufgaben vor Nebenbei, laufende Aufgabe vorn', () => {
  const items = [
    { id: 'a', rang: 1, projekt_id: null },
    { id: 'b', rang: 2, projekt_id: 7 },
    { id: 'c', rang: 3, projekt_id: 9 },
    { id: 'd', rang: 4, projekt_id: 8 },
  ];
  assert.deepEqual(warteschlange(items, [7, 8], null).map((i) => i.id), ['b', 'd', 'a', 'c']);
  assert.deepEqual(warteschlange(items, [7, 8], 'a').map((i) => i.id), ['a', 'b', 'd', 'c']);
});

test('Stoppuhr: Pausen zählen nicht, Anzeige', () => {
  const start = '2026-12-03T09:00:00.000Z';
  assert.equal(stoppuhrSek({ start, pauseSek: 60, pausiert: null }, Date.parse('2026-12-03T09:10:00.000Z')), 540);
  assert.equal(stoppuhrSek({ start, pauseSek: 0, pausiert: '2026-12-03T09:05:00.000Z' }, Date.parse('2026-12-03T10:00:00.000Z')), 300);
  assert.equal(uhrLang(65), '1:05');
  assert.equal(uhrLang(3725), '1:02:05');
  assert.equal(dauer(45), '45 Min');
  assert.equal(dauer(210), '3,5 h');
  assert.equal(tagesSollMin([4, 6]), 120);
});

test('Muster-Melder: Brillen, Aufschieben, Zeitblindheit, Hyperfokus', () => {
  const leer = { neueIdeen: 0, stockend: [], verschoben: [], schaetzungen: [], amStueck: null };
  assert.deepEqual(muster(leer), []);
  assert.match(muster({ ...leer, neueIdeen: 2, stockend: ['Gartenhaus'] })[0], /Neue-Idee-Brille.*Gartenhaus/);
  assert.deepEqual(muster({ ...leer, neueIdeen: 2 }), []);
  assert.match(muster({ ...leer, verschoben: ['Steuer sortieren'] })[0], /fünf Minuten/);
  assert.deepEqual(muster({ ...leer, schaetzungen: [{ geschaetzt: 15, echt: 40 }] }), []);
  assert.match(muster({ ...leer, schaetzungen: [{ geschaetzt: 15, echt: 40 }, { geschaetzt: 60, echt: 130 }] })[0], /verdoppeln/);
  assert.match(muster({ ...leer, amStueck: 130 })[0], /Pause/);
  assert.equal(muster({ neueIdeen: 1, stockend: ['A'], verschoben: ['B'], schaetzungen: [{ geschaetzt: 1, echt: 3 }, { geschaetzt: 1, echt: 3 }], amStueck: 200 }).length, 3);
});

test('Coach: Projekt parken und aktivieren nur innerhalb der Grenze', () => {
  const projekte = [{ name: 'Gartenhaus', status: 'aktiv' }, { name: 'Halbmarathon', status: 'aktiv' }, { name: 'Buch', status: 'aktiv' }, { name: 'Podcast', status: 'geparkt' }];
  const k = { merkzettel: 0, saisonLaeuft: false, projekte };
  assert.deepEqual(aktionPruefen({ art: 'projekt_parken', name: 'gartenhaus' }, [], k), { art: 'projekt_parken', name: 'Gartenhaus' });
  assert.ok('fehler' in (aktionPruefen({ art: 'projekt_aktivieren', name: 'Podcast' }, [], k) as object));
  assert.ok('fehler' in (aktionPruefen({ art: 'projekt_parken', name: 'Podcast' }, [], k) as object));
  assert.ok('fehler' in (aktionPruefen({ art: 'projekt_aktivieren', name: 'Unbekannt' }, [], k) as object));
  // Erst parken, dann aktivieren: geht in einer Antwort, weil jede Aktion den Stand nach der vorigen sieht
  const zwei = aktionenPruefen({ aktionen: [{ art: 'projekt_parken', name: 'Buch' }, { art: 'projekt_aktivieren', name: 'Podcast' }] }, [], k);
  assert.deepEqual(zwei, [{ art: 'projekt_parken', name: 'Buch' }, { art: 'projekt_aktivieren', name: 'Podcast' }]);
  // Zwei Aktivierungen nach einem Parken: die zweite scheitert an der Grenze
  const drei = aktionenPruefen({ aktionen: [{ art: 'projekt_parken', name: 'Buch' }, { art: 'projekt_aktivieren', name: 'Podcast' }, { art: 'projekt_aktivieren', name: 'Buch' }] }, [], k);
  assert.ok('fehler' in drei[2]);
});

test('Challenge höchstens drei Standards, ältere mit sechs bleiben lesbar', () => {
  assert.equal(MAX_STANDARDS, 3);
  const vier = ['A', 'B', 'C', 'D'].map((n) => ({ name: n + ' Standard' }));
  assert.equal(typeof pruefeStandards(vier), 'string');
  const sechs = ['Eins', 'Zwei', 'Drei', 'Vier', 'Fünf', 'Sechs'].map((name) => ({ name, art: 'fokus' }));
  assert.equal(formatAus({ name: 'Alt', tage: 100, joker: 10, standards: sechs }).standards.length, 6);
});

test('Saison: ein Hauptziel und höchstens zwei weitere', () => {
  assert.equal(ZIELE_MAX, 3);
  const z = (bereich: string) => ({ bereich, titel: 'Ziel für ' + bereich });
  const r = pruefeSaison({ start: '2026-11-30', ziele: ['geschaeft', 'zeit', 'koerper', 'geld'].map(z) }, '2026-11-26');
  assert.equal(r.ok, false);
  assert.equal(pruefeSaison({ start: '2026-11-30', ziele: ['geschaeft', 'zeit', 'koerper'].map(z) }, '2026-11-26').ok, true);
});
