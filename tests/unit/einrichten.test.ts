// Einrichten und Lebenslinie (0.39): Prüfungen ohne Datenbank. Nur erfundene Daten.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { STUFEN, darueber, linieAus, pruefeStufe, pruefeVorschlag, ZIEL_MAX } from '../../lib/lebenslinie-regeln.ts';
import { JAEHRLICH_TAGE, engpassZeile, faellig, pruefeStandort, zustandAus } from '../../lib/einrichten-regeln.ts';

test('Lebenslinie: fünf Stufen in fester Reihenfolge, fehlende leer', () => {
  assert.deepEqual([...STUFEN], ['zwanzig', 'fuenf', 'jahr', 'saison', 'woche']);
  const l = linieAus([{ stufe: 'jahr', ziel: ' Erfundenes   Jahresziel ', arbeit: '' }, { stufe: 'unsinn', ziel: 'x', arbeit: '' }]);
  assert.equal(l.length, 5);
  assert.equal(l[2].ziel, 'Erfundenes Jahresziel');
  assert.equal(l[0].ziel, '');
  assert.equal(darueber('zwanzig'), null);
  assert.equal(darueber('woche'), 'saison');
});

test('Lebenslinie: Stufe wird geprüft und gekürzt, unbekannte Stufe abgelehnt', () => {
  assert.deepEqual(pruefeStufe({ stufe: 'gestern', ziel: 'x' }), { fehler: 'Diese Stufe gibt es nicht.' });
  const s = pruefeStufe({ stufe: 'fuenf', ziel: 'a'.repeat(500), arbeit: 'Zeile\u0000mit\nUmbruch' });
  assert.ok(!('fehler' in s));
  if (!('fehler' in s)) { assert.equal(s.ziel.length, ZIEL_MAX); assert.equal(s.arbeit, 'Zeile mit Umbruch'); }
  assert.deepEqual(pruefeStufe({ stufe: 'woche' }), { stufe: 'woche', ziel: '', arbeit: '' });
});

test('Lebenslinie: Vorschlag von Claude nur als kurzer Text', () => {
  assert.equal(pruefeVorschlag({ ziel: 'Erfundene Rücklage steht.' }), 'Erfundene Rücklage steht.');
  assert.equal(pruefeVorschlag({ ziel: 42 }), '');
  assert.equal(pruefeVorschlag(null), '');
  assert.equal(pruefeVorschlag({ ziel: 'b'.repeat(900) }).length, ZIEL_MAX);
});

test('Einrichten: neu, erledigt, nach einem Jahr wieder fällig', () => {
  assert.equal(faellig(zustandAus(''), '2026-12-04'), 'neu');
  assert.equal(faellig(zustandAus('{"fertig":"kaputt"}'), '2026-12-04'), 'neu');
  assert.equal(faellig(zustandAus('{"fertig":"2026-12-04"}'), '2026-12-05'), null);
  assert.equal(JAEHRLICH_TAGE, 365);
  assert.equal(faellig(zustandAus('{"fertig":"2026-12-04"}'), '2027-12-04'), 'jaehrlich');
});

test('Einrichten: Standort nimmt nur erlaubte Werte, Engpass nur bekannte Bereiche', () => {
  const s = pruefeStandort({ werte: { koerper: 8, mental: 7, geld: 99, geschaeft: 4, zeit: 2 }, engpass: { bereich: 'koerper', text: ' zu  wenig Schlaf ' } });
  assert.deepEqual(s.werte, { koerper: 8, zeit: 2 });
  assert.deepEqual(s.engpass, { bereich: 'koerper', text: 'zu wenig Schlaf' });
  assert.equal(pruefeStandort({ engpass: { bereich: 'drachen' } }).engpass, null);
  assert.equal(engpassZeile({ bereich: 'geld', text: '' }), 'Geld');
  assert.equal(engpassZeile({ bereich: 'koerper', text: 'zu wenig Schlaf' }), 'Körper: zu wenig Schlaf');
});
