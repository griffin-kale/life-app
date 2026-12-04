// Claude-Schlüssel aus Life (0.34.1). Nur erfundene Schlüssel.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { schluesselEnde, schluesselForm, welcherSchluessel } from '../../lib/claude-schluessel-regeln.ts';

test('Claude-Schlüssel: Form, Vorrang aus Life, nur vier Zeichen sichtbar', () => {
  assert.equal(schluesselForm('sk-ant-api03-' + 'a'.repeat(40)), true);
  assert.equal(schluesselForm('sk-ant-kurz'), false);
  assert.equal(schluesselForm('sk-ant-' + 'a'.repeat(30) + ' leer'), false);
  assert.equal(schluesselForm(42), false);
  assert.deepEqual(welcherSchluessel('aus-life', 'aus-env'), { schluessel: 'aus-life', quelle: 'life' });
  assert.deepEqual(welcherSchluessel(null, 'aus-env'), { schluessel: 'aus-env', quelle: 'server' });
  assert.deepEqual(welcherSchluessel(null, ''), { schluessel: null, quelle: null });
  assert.equal(schluesselEnde('sk-ant-erfunden-Wxyz'), 'Wxyz');
  assert.equal(schluesselEnde('kurz'), null);
});
