// Runs with: node --test tests/js/*.test.mjs
// Checks that the vault scripts read what the old app wrote, and the pure plan rules.
// The vector was made once with the old app's code (app/ablage-krypto.ts) and only invented data.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const here = (p) => fileURLToPath(new URL(p, import.meta.url));
for (const file of ['../../src/Life.Web/wwwroot/js/vault-crypto.js', '../../src/Life.Web/wwwroot/js/vault-plan.js']) {
  vm.runInThisContext(readFileSync(here(file), 'utf8'), { filename: file });
}
const C = globalThis.VaultCrypto;
const P = globalThis.VaultPlan;
const old = JSON.parse(readFileSync(here('./old-vault-vector.json'), 'utf8'));

test('an old block opens with the old passphrase', async () => {
  const key = await C.unwrap(await C.fromPassphrase(old.passphrase, old.salz, old.iterationen), old.pass_block);
  assert.deepEqual(await C.open(key, old.block), old.eintrag);
});

test('an old block opens with the old printed recovery key, typed sloppily', async () => {
  const typed = old.wieder.toLowerCase().replace(/0/g, 'o').replace(/1/g, 'l').replace(/-/g, ' ');
  const raw = C.recoveryFromText(typed);
  assert.ok(raw);
  assert.equal(C.recoveryText(raw), old.wieder);
  const key = await C.unwrap(await C.fromRecovery(raw), old.wieder_block);
  assert.deepEqual(await C.open(key, old.block), old.eintrag);
});

test('a wrong passphrase fails at the tag', async () => {
  await assert.rejects(async () => C.unwrap(await C.fromPassphrase(old.passphrase + '!', old.salz, old.iterations ?? old.iterationen), old.pass_block));
});

test('a new passphrase wraps the same content key, old blocks stay readable', async () => {
  const recovery = C.recoveryFromText(old.wieder);
  const raw = await C.unwrapRaw(await C.fromRecovery(recovery), old.wieder_block);
  const salt = C.newSalt();
  const passBlock = await C.wrap(await C.fromPassphrase('Eine neue erfundene Passphrase', salt, C.ITERATIONS), raw);
  raw.fill(0);
  const key = await C.unwrap(await C.fromPassphrase('Eine neue erfundene Passphrase', salt, C.ITERATIONS), passBlock);
  assert.deepEqual(await C.open(key, old.block), old.eintrag);
});

test('new blocks have the old shape: base64 of 12 bytes IV, ciphertext and 16 bytes tag', async () => {
  const key = await C.contentKey(C.random(32));
  const block = await C.seal(key, { art: 'notiz', titel: '', text: 'x' });
  assert.match(block, /^[A-Za-z0-9+/]+={0,2}$/);
  assert.equal(Buffer.from(block, 'base64').length, 12 + JSON.stringify({ art: 'notiz', titel: '', text: 'x' }).length + 16);
  assert.equal(C.newSalt().length, 24);
});

test('a broken recovery key is refused', () => {
  assert.equal(C.recoveryFromText('ABCD-EFGH'), null);
  assert.equal(C.recoveryFromText(old.wieder.replace(/.$/, 'U')), null);
});

test('passphrases need twelve characters and five different ones', () => {
  assert.equal(C.passphraseOk('aaaaaaaaaaaa'), false);
  assert.equal(C.passphraseOk('kurz und gu'), false);
  assert.equal(C.passphraseOk('ein ganzer Satz'), true);
});

const plan = {
  titel: 'Erfundener Plan',
  dividenden_gewohnheiten: [{ text: 'Lesen', rhythmus: 'täglich', ebene: 'Tag' }, { text: 'Laufen', rhythmus: 'wöchentlich' }, { text: 'Lesen', rhythmus: 'täglich' }],
  betriebssystem: { rhythmen: [{ name: 'Abendrunde', ebene: 'Tag', zielquote: '4/5', abendfrage: { frage: 'Erfundene Frage?', optionen: ['Voll', 'Halb', 'Nein'] } }, { name: 'Quartalsblick', ebene: 'Quartal' }] },
};

test('habits come from habits and rhythms, once each, with their rhythm', () => {
  const h = P.habits(plan);
  assert.deepEqual(h.map((x) => [x.id, x.rhythm]), [['g:Lesen', 'taeglich'], ['g:Laufen', 'woechentlich'], ['r:Abendrunde', 'taeglich'], ['r:Quartalsblick', 'seltener']]);
  const without = P.removeHabit(plan, h[0]);
  assert.equal(P.habits(without).some((x) => x.id === 'g:Lesen'), false);
  const added = P.addHabit(plan, 'Neu', 'wöchentlich', '2026-12-06');
  assert.equal(P.habits(added).find((x) => x.text === 'Neu').rhythm, 'woechentlich');
});

test('the evening question, its full yes and the target rate come from the plan', () => {
  const q = P.eveningQuestion(plan);
  assert.equal(q.question, 'Erfundene Frage?');
  assert.equal(P.fulfilled('Voll', q), true);
  assert.equal(P.fulfilled('Halb', q), false);
  assert.deepEqual(P.targetRate(plan), [4, 5]);
  assert.deepEqual(P.eveningQuestion({ titel: 'x' }).options, ['Ja', 'Teilweise', 'Nein']);
});

test('dates: Monday, week, quarter, days until, Berlin day', () => {
  assert.equal(P.mondayOf('2026-12-06'), '2026-11-30');
  assert.equal(P.weekDays('2026-11-30')[6], '2026-12-06');
  assert.equal(P.quarter('2026-12-06'), '2026-Q4');
  assert.equal(P.daysUntil('2026-12-06', '2026-12-24'), 18);
  assert.equal(P.dayBerlin(new Date('2026-12-06T23:30:00Z')), '2026-12-07');
});

test('compare shows what is new and what is gone per section', () => {
  const diff = P.compare(plan, { ...plan, titel: 'Anders', dividenden_gewohnheiten: [{ text: 'Lesen' }, { text: 'Schwimmen' }] });
  const habits = diff.find((d) => d.section === 'dividenden_gewohnheiten');
  assert.deepEqual(habits.added, ['Schwimmen']);
  assert.deepEqual(habits.removed, ['Laufen']);
  assert.ok(diff.find((d) => d.section === 'titel'));
  assert.equal(diff.some((d) => d.section === 'betriebssystem'), false);
});
