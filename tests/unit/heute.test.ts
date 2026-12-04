// Heute gehört Peter (0.37): eigene Liste, eigene Reihenfolge, Claude schlägt nur vor. Nur erfundene Daten.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { HEUTE_WEICH, davor, heuteHinweis, reihenfolgePruefen, ruecken } from '../../lib/heute-regeln.ts';

const a = '11111111-1111-4111-8111-111111111111';
const b = '22222222-2222-4222-8222-222222222222';
const c = '33333333-3333-4333-8333-333333333333';

test('Reihenfolge: nur genau die Aufgaben von Heute, jede einmal', () => {
  assert.deepEqual(reihenfolgePruefen([c, a, b], [a, b, c]), [c, a, b]);
  assert.equal(reihenfolgePruefen([a, b], [a, b, c]), null);
  assert.equal(reihenfolgePruefen([a, a, b], [a, b, c]), null);
  assert.equal(reihenfolgePruefen([a, b, 'x; drop table items'], [a, b, c]), null);
  assert.equal(reihenfolgePruefen([a, b, '44444444-4444-4444-8444-444444444444'], [a, b, c]), null);
  assert.equal(reihenfolgePruefen('abc', [a]), null);
});

test('Rücken und Ziehen', () => {
  assert.deepEqual(ruecken([a, b, c], b, -1), [b, a, c]);
  assert.deepEqual(ruecken([a, b, c], c, 1), [a, b, c]);
  assert.deepEqual(davor([a, b, c], c, a), [c, a, b]);
  assert.deepEqual(davor([a, b, c], a, a), [a, b, c]);
});

test('Weiche Grenze bei fünf: Hinweis ab der sechsten, vorher nichts', () => {
  assert.equal(heuteHinweis(HEUTE_WEICH), null);
  assert.match(heuteHinweis(6)!, /^6 Aufgaben/);
});

test('Claude schiebt nichts von Heute weg', () => {
  const p = readFileSync('lib/priorisieren.ts', 'utf8');
  assert.match(p, /heute_fest/);
  assert.match(readFileSync('lib/enrich.ts', 'utf8'), /heute_fest/);
});
