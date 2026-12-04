// Titel und Notiz einer Aufgabe (0.36). Nur erfundene Daten.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { NOTIZ_MAX, TITEL_MAX, notizAus, titelAus } from '../../lib/aufgabe-regeln.ts';

test('Titel: eine Zeile, ohne Steuerzeichen, gekürzt, leer ändert nichts', () => {
  assert.equal(titelAus('  Erfundenen   Flyer\nabschicken\u0000 '), 'Erfundenen Flyer abschicken');
  assert.equal(titelAus('   '), null);
  assert.equal(titelAus(42), null);
  assert.equal(titelAus('x'.repeat(500))!.length, TITEL_MAX);
});

test('Notiz: Zeilen bleiben, Steuerzeichen raus, leer löscht, falscher Typ wird ignoriert', () => {
  assert.equal(notizAus('Erste Zeile\r\nZweite\u0007 Zeile\n\n\n\nDritte'), 'Erste Zeile\nZweite  Zeile\n\nDritte');
  assert.equal(notizAus('  '), null);
  assert.equal(notizAus(undefined), undefined);
  assert.equal(notizAus({}), undefined);
  assert.equal(notizAus('n'.repeat(9000))!.length, NOTIZ_MAX);
});

test('Notiz bleibt bei Peter: Einordnen, Sortieren und Coach lesen die Spalte nicht', () => {
  for (const f of ['lib/enrich.ts', 'lib/priorisieren.ts', 'lib/coach.ts']) {
    assert.ok(!/\b(item|items|it|i|x|e|r)\.notiz\b/.test(readFileSync(f, 'utf8')), `${f} liest die Notiz einer Aufgabe`);
  }
});

test('Eigener Titel überlebt das Neu-Einordnen', () => {
  assert.match(readFileSync('lib/enrich.ts', 'utf8'), /titel = case when titel_fest then titel else/);
});
