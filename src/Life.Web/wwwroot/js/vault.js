// The vault: hidden, end-to-end encrypted. A passkey opens the lock of this session for five minutes on the server,
// the passphrase opens the content key in this page only. The key is gone as soon as the page goes to the background,
// two minutes pass without input or Peter taps "Sperren". No AI, no search, no dictation, no spell check.
// Everything is built with DOM nodes and textContent, never from HTML strings.
(() => {
  'use strict';
  const root = document.getElementById('vault');
  if (!root || !globalThis.VaultCrypto || !globalThis.VaultPlan) return;
  const C = globalThis.VaultCrypto;
  const P = globalThis.VaultPlan;
  const token = document.querySelector('#vault-token input[name="__RequestVerificationToken"]').value;
  const IDLE_MINUTES = 2;
  const WEEK_VALUE = ['Schwach', 'Mau', 'Okay', 'Gut', 'Stark'];
  const ASSUMPTION = [['haelt', 'Hält'], ['wackelt', 'Wackelt'], ['falsch', 'Falsch']];
  const COLUMN = { ist: 'Ist', ziel: 'Ziel', soll: 'Soll' };
  // No dictation, no suggestions, no spell check: these services send text to third parties.
  const PRIVATE = { autocomplete: 'off', autocorrect: 'off', autocapitalize: 'off', spellcheck: false, 'data-1p-ignore': 'true', 'data-lpignore': 'true' };

  const state = {
    phase: 'loading', head: null, key: null, entries: [], tab: 'heute', error: '', note: '', busy: false,
    recovery: '', recoveryRaw: null, confirmed: false, editing: new Set(), drafts: {}, compare: null, openNote: null,
  };
  let idle = null;

  class Closed extends Error {}

  function h(tag, props, ...kids) {
    const el = document.createElement(tag);
    for (const [k, v] of Object.entries(props ?? {})) {
      if (v === null || v === undefined) continue;
      if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
      else if (k === 'class') el.className = v;
      else if (k === 'for') el.htmlFor = v;
      else if (k.includes('-') || !(k in el)) { if (v !== false) el.setAttribute(k, v === true ? '' : String(v)); }
      else el[k] = v;
    }
    for (const kid of kids.flat(Infinity)) {
      if (kid !== null && kid !== undefined && kid !== false) el.append(kid instanceof Node ? kid : String(kid));
    }
    return el;
  }

  /** An input whose text survives re-rendering. */
  function draft(tag, key, fallback, props) {
    const el = h(tag, { ...PRIVATE, ...props });
    el.value = key in state.drafts ? state.drafts[key] : (fallback ?? '');
    el.addEventListener('input', () => { state.drafts[key] = el.value; });
    return el;
  }

  const shortDay = (d) => new Intl.DateTimeFormat('de-DE', { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(d + 'T12:00:00Z'));
  const weekday = (d) => new Intl.DateTimeFormat('de-DE', { weekday: 'short', timeZone: 'UTC' }).format(new Date(d + 'T12:00:00Z'));
  const newId = () => Array.from(C.random(6), (b) => b.toString(36).padStart(2, '0')).join('').slice(0, 8);

  async function api(method, url, body) {
    const init = { method, credentials: 'same-origin', cache: 'no-store', headers: { RequestVerificationToken: token } };
    if (method !== 'GET') {
      init.headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body ?? {});
    }
    const response = await fetch(url, init);
    if (response.status === 403) throw new Closed();
    if (!response.ok) throw new Error('Das hat nicht geklappt.');
    return response.json();
  }

  function forget() {
    state.key = null;
    state.entries = [];
    state.drafts = {};
    state.recovery = '';
    state.confirmed = false;
    state.compare = null;
    state.openNote = null;
    state.editing.clear();
    if (state.recoveryRaw) { state.recoveryRaw.fill(0); state.recoveryRaw = null; }
  }

  function lock(note) {
    forget();
    fetch('/vault/api/close', { method: 'POST', keepalive: true, credentials: 'same-origin', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: '{}' }).catch(() => {});
    state.phase = 'closed';
    state.error = '';
    state.note = note ?? '';
    render();
  }

  function fail(error) {
    if (error instanceof Closed) lock('Fünf Minuten ohne Nutzung. Bitte neu öffnen.');
    else { state.error = error.message || 'Das hat nicht geklappt.'; render(); }
  }

  function restartIdle() {
    clearTimeout(idle);
    if (state.phase === 'loading' || state.phase === 'closed') return;
    idle = setTimeout(() => lock(`Nach ${IDLE_MINUTES} Minuten ohne Eingabe gesperrt.`), IDLE_MINUTES * 60000);
  }
  document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'hidden' && state.phase !== 'closed') lock(); });
  window.addEventListener('pagehide', () => lock());
  for (const name of ['pointerdown', 'keydown']) window.addEventListener(name, restartIdle);

  async function loadHead() {
    const r = await api('GET', '/vault/api/head');
    state.head = r.head ?? null;
    state.phase = !r.open ? 'closed' : r.exists ? 'unlock' : 'setup';
    state.error = '';
    render();
  }

  async function loadEntries(key) {
    const blocks = await api('GET', '/vault/api/blocks');
    const out = [];
    for (const b of blocks) {
      try { out.push({ ...(await C.open(key, b.block)), id: b.id, geaendert: b.changed }); } catch { /* a broken block stays invisible */ }
    }
    state.entries = out;
  }

  async function busy(work) {
    if (state.busy) return;
    state.busy = true;
    state.error = '';
    render();
    try { await work(); } catch (e) { fail(e); } finally { state.busy = false; render(); }
  }

  const confirmWithPasskey = () => busy(async () => {
    if (!window.PublicKeyCredential || !PublicKeyCredential.parseRequestOptionsFromJSON) throw new Error('Dieses Gerät kann keine Passkeys. Aktualisiere iOS oder den Browser.');
    const options = await api('POST', '/vault/confirm/options', {});
    let credential;
    try { credential = await navigator.credentials.get({ publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(options) }); } catch { throw new Error('Passkey abgebrochen.'); }
    await api('POST', '/vault/confirm/finish', credential.toJSON());
    state.note = '';
    await loadHead();
  });

  function twoPassphrases() {
    const a = state.drafts.pass1 ?? '';
    const b = state.drafts.pass2 ?? '';
    if (!C.passphraseOk(a)) throw new Error(`Mindestens ${C.PASSPHRASE_MIN} Zeichen, gern ein ganzer Satz.`);
    if (a !== b) throw new Error('Die beiden Eingaben sind verschieden.');
    return a;
  }

  const setup = () => busy(async () => {
    const passphrase = twoPassphrases();
    const content = C.random(32);
    const recoveryRaw = C.random(32);
    try {
      const salt = C.newSalt();
      const passBlock = await C.wrap(await C.fromPassphrase(passphrase, salt, C.ITERATIONS), content);
      const recoveryBlock = await C.wrap(await C.fromRecovery(recoveryRaw), content);
      await api('POST', '/vault/api/setup', { salt, iterations: C.ITERATIONS, passBlock, recoveryBlock });
      state.key = await C.contentKey(content);
      state.recovery = C.recoveryText(recoveryRaw);
      state.drafts = {};
      state.entries = [];
      state.confirmed = false;
      state.phase = 'showRecovery';
    } finally { content.fill(0); recoveryRaw.fill(0); }
  });

  const unlock = () => busy(async () => {
    const h0 = state.head;
    let key;
    try { key = await C.unwrap(await C.fromPassphrase(state.drafts.pass1 ?? '', h0.salt, h0.iterations), h0.passBlock); } catch { throw new Error('Die Passphrase stimmt nicht.'); }
    await loadEntries(key);
    state.key = key;
    state.drafts = {};
    state.phase = 'open';
  });

  const recover = () => busy(async () => {
    const raw = C.recoveryFromText(state.drafts.recovery ?? '');
    if (!raw) throw new Error('Der Schlüssel hat 52 Zeichen in Vierergruppen. Bitte prüfen.');
    let key;
    try { key = await C.unwrap(await C.fromRecovery(raw), state.head.recoveryBlock); } catch { raw.fill(0); throw new Error('Dieser Wiederherstellungsschlüssel passt nicht.'); }
    state.key = key;
    state.recoveryRaw = raw;
    state.drafts = {};
    state.phase = 'newPassphrase';
  });

  const newPassphrase = () => busy(async () => {
    const passphrase = twoPassphrases();
    const raw = await C.unwrapRaw(await C.fromRecovery(state.recoveryRaw), state.head.recoveryBlock);
    try {
      const salt = C.newSalt();
      const passBlock = await C.wrap(await C.fromPassphrase(passphrase, salt, C.ITERATIONS), raw);
      await api('POST', '/vault/api/passphrase', { salt, iterations: C.ITERATIONS, passBlock });
    } finally { raw.fill(0); }
    state.recoveryRaw.fill(0);
    state.recoveryRaw = null;
    state.drafts = {};
    await loadEntries(state.key);
    state.phase = 'open';
    state.note = 'Neue Passphrase gilt.';
  });

  const clearAll = () => {
    const word = window.prompt('Passphrase und Wiederherstellungsschlüssel verloren? Dann lässt sich nichts retten. Alles wird gelöscht. Tippe LÖSCHEN, um zu bestätigen.');
    if (word !== 'LÖSCHEN') return;
    busy(async () => { await api('POST', '/vault/api/clear', { confirm: word }); forget(); await loadHead(); state.note = 'Gelöscht.'; });
  };

  // Saves run one after another. The id may be a function, read when the save runs: a blur and a tap on the
  // same day then land in one block, never in two.
  let queue = Promise.resolve();
  function save(content, id) {
    queue = queue.then(async () => {
      if (!state.key) return;
      try {
        const target = typeof id === 'function' ? id() : id;
        const block = await C.seal(state.key, content);
        if (target) await api('PUT', `/vault/api/blocks/${target}`, { block });
        else await api('POST', '/vault/api/blocks', { block });
        await loadEntries(state.key);
        render();
      } catch (e) { fail(e); }
    });
    return queue;
  }

  async function remove(entry, ask = true) {
    if (ask && !window.confirm('Diesen Eintrag löschen?')) return;
    try { await api('DELETE', `/vault/api/blocks/${entry.id}`, {}); await loadEntries(state.key); render(); } catch (e) { fail(e); }
  }

  function download(name, text) {
    const url = URL.createObjectURL(new Blob([text], { type: 'application/json' }));
    const a = h('a', { href: url, download: name });
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 2000);
  }

  /** Encrypted export: everything the server holds, readable only with the passphrase or the recovery key. Same format as before. */
  async function exportAll() {
    try {
      const r = await api('GET', '/vault/api/head');
      const blocks = await api('GET', '/vault/api/blocks');
      download(`ablage-${P.dayBerlin()}.json`, JSON.stringify({
        format: 'life.ablage.export.v1', salz: r.head.salt, iterationen: r.head.iterations, pass_block: r.head.passBlock, wieder_block: r.head.recoveryBlock,
        bloecke: blocks.map((b) => ({ id: b.id, block: b.block, geaendert: b.changed })),
      }));
    } catch (e) { fail(e); }
  }

  // ---------- Views ----------

  const byKind = (kind) => state.entries.filter((e) => e.art === kind);
  const plan = () => byKind('plan')[0];
  const changePlan = (f) => { const p = plan(); return p ? save({ art: 'plan', daten: f(structuredClone(p.daten)), haken: p.haken }, p.id) : Promise.resolve(); };

  const errorLine = () => (state.error ? h('p', { class: 'error', role: 'alert' }, state.error) : null);
  const noteLine = () => (state.note ? h('p', { role: 'status', class: 'quiet' }, state.note) : null);
  const button = (label, onclick, cls = 'pill', more = {}) => h('button', { type: 'button', class: cls, onclick, disabled: state.busy, ...more }, label);

  function closedView() {
    return h('section', { class: 'capture' },
      h('p', null, 'Life verschlüsselt alles hier auf deinem Gerät, bevor es zum Server geht. Der Server, Backups, Claude und andere Konten sehen nur Unlesbares.'),
      noteLine(),
      button(state.busy ? 'Prüft …' : 'Mit Passkey öffnen', confirmWithPasskey, 'primary'),
      errorLine());
  }

  function passphraseView(kind) {
    const isSetup = kind === 'setup';
    return h('form', { class: 'capture', onsubmit: (e) => { e.preventDefault(); (isSetup ? setup : newPassphrase)(); } },
      h('p', { class: 'warning' }, isSetup
        ? 'Wichtig: Niemand kann die Passphrase zurücksetzen. Nach dem Einrichten bekommst du einen Wiederherstellungsschlüssel zum Ausdrucken. Ohne beides ist der Inhalt verloren.'
        : 'Der Wiederherstellungsschlüssel passt. Leg jetzt eine neue Passphrase fest.'),
      h('label', { for: 'pass1' }, `Passphrase, mindestens ${C.PASSPHRASE_MIN} Zeichen`),
      draft('input', 'pass1', '', { id: 'pass1', type: 'password', autocomplete: 'new-password' }),
      h('label', { for: 'pass2' }, 'Noch einmal'),
      draft('input', 'pass2', '', { id: 'pass2', type: 'password', autocomplete: 'new-password' }),
      h('button', { type: 'submit', class: 'primary', disabled: state.busy }, state.busy ? 'Schlüssel wird berechnet …' : isSetup ? 'Einrichten' : 'Passphrase speichern'),
      errorLine());
  }

  function recoveryShowView() {
    const box = h('input', { type: 'checkbox', id: 'noted', checked: state.confirmed, onchange: (e) => { state.confirmed = e.target.checked; render(); } });
    return h('section', { class: 'capture' },
      h('p', { class: 'warning' }, 'Einmal ausdrucken oder abschreiben, offline aufbewahren. Life zeigt diesen Schlüssel nie wieder. Mit ihm kommst du hinein, wenn die Passphrase weg ist. Kein Foto, keine Cloud.'),
      h('p', { class: 'recovery-key', 'aria-label': 'Wiederherstellungsschlüssel' }, state.recovery),
      button('Drucken', () => window.print()),
      h('label', { class: 'tick-line', for: 'noted' }, box, ' Ich habe den Schlüssel sicher notiert'),
      h('button', { type: 'button', class: 'primary', disabled: !state.confirmed, onclick: () => { state.recovery = ''; state.phase = 'open'; render(); } }, 'Weiter'));
  }

  function unlockView() {
    const input = draft('input', 'pass1', '', { id: 'pass1', type: 'password', autocomplete: 'current-password' });
    queueMicrotask(() => input.focus());
    return h('form', { class: 'capture', onsubmit: (e) => { e.preventDefault(); unlock(); } },
      noteLine(),
      h('label', { for: 'pass1' }, 'Passphrase'), input,
      h('button', { type: 'submit', class: 'primary', disabled: state.busy }, state.busy ? 'Entsperrt …' : 'Entsperren'),
      errorLine(),
      button('Passphrase vergessen?', () => { state.error = ''; state.phase = 'recovery'; render(); }, 'take'));
  }

  function recoveryEnterView() {
    return h('section', { class: 'capture' },
      h('label', { for: 'recovery' }, 'Wiederherstellungsschlüssel'),
      draft('textarea', 'recovery', '', { id: 'recovery', rows: 3, placeholder: 'XXXX-XXXX-…' }),
      button(state.busy ? 'Prüft …' : 'Öffnen', recover, 'primary'),
      errorLine(),
      button('Zurück zur Passphrase', () => { state.error = ''; delete state.drafts.recovery; state.phase = 'unlock'; render(); }, 'take'),
      button('Beides verloren: alles löschen', clearAll, 'take'));
  }

  /** A list to tick off, with adding and an edit mode for removing. */
  function checklist({ key, title, items, done, toggle, add, drop, placeholder }) {
    const editing = state.editing.has(key);
    const count = items.filter((i) => done.includes(i.id)).length;
    const rows = items.map((i) => h('li', { class: done.includes(i.id) ? 'vault-done' : '' },
      editing && drop
        ? button('Entfernen', () => drop(i.id), 'take', { 'aria-label': `Entfernen: ${i.text}` })
        : h('input', { type: 'checkbox', class: 'vault-tick', checked: done.includes(i.id), 'aria-label': i.text, onchange: () => toggle(i.id) }),
      h('span', { class: 'task-text' }, i.text, i.info ? h('small', null, i.info) : null)));
    if (add) {
      const field = draft('input', `add:${key}`, '', { 'aria-label': `${title}: hinzufügen`, placeholder: placeholder ?? 'Hinzufügen', maxLength: 200 });
      const go = () => { const t = field.value.trim(); if (t) { delete state.drafts[`add:${key}`]; add(t); } };
      field.addEventListener('keydown', (e) => { if (e.key === 'Enter') go(); });
      rows.push(h('li', { class: 'vault-add' }, field, button('Dazu', go, 'take')));
    }
    return h('section', { class: 'pile', 'aria-label': title },
      h('div', { class: 'vault-head' },
        h('h2', null, title + (items.length ? ` · ${count} von ${items.length}` : '')),
        drop && items.length ? button(editing ? 'Fertig' : 'Bearbeiten', () => { if (editing) state.editing.delete(key); else state.editing.add(key); render(); }, 'take') : null),
      h('ul', { class: 'tasks' }, rows));
  }

  function chips(label, options, chosen, pick) {
    return h('div', { class: 'vault-chips', role: 'radiogroup', 'aria-label': label },
      options.map((o, i) => h('button', { type: 'button', role: 'radio', 'aria-checked': String(chosen === (o.value ?? o)), onclick: () => pick(o.value ?? o, i) }, o.label ?? o)));
  }

  function todayView(p, today, monday) {
    const days = byKind('tag');
    const day = days.find((t) => t.datum === today);
    const data = day ?? { art: 'tag', datum: today, erledigt: [] };
    const all = P.habits(p.daten);
    const daily = all.filter((g) => g.rhythm === 'taeglich');
    const q = P.eveningQuestion(p.daten);
    const rate = P.targetRate(p.daten);
    const week = P.weekDays(monday);
    const fulfilledDays = week.filter((d) => P.fulfilled(days.find((t) => t.datum === d)?.antwort, q)).length;
    const milestone = byKind('aufgabe').filter((a) => a.meilenstein && !a.erledigt && a.datum && a.datum >= today).sort((a, b) => a.datum.localeCompare(b.datum))[0];
    const sunday = new Date(today + 'T12:00:00Z').getUTCDay() === 0;
    const reviewDone = !!byKind('woche').find((w) => w.montag === monday)?.blick?.wert;
    const saveDay = (t) => save(t, () => byKind('tag').find((x) => x.datum === t.datum)?.id);
    const noteKey = `daynote:${today}`;
    const note = draft('textarea', noteKey, data.notiz ?? '', { rows: 2, placeholder: 'Etwas dazu sagen', 'aria-label': 'Etwas dazu sagen', maxLength: 2000 });
    note.addEventListener('blur', () => { const v = note.value.trim() || undefined; if (v !== data.notiz) saveDay({ ...data, notiz: v }); });

    return [
      sunday && !reviewDone ? h('p', null, button('Wochenblick: Woche anschauen, nächste setzen', () => { state.tab = 'woche'; render(); }, 'running')) : null,
      h('div', { class: 'vault-week', role: 'img', 'aria-label': `Diese Woche ${fulfilledDays} Tage erfüllt${rate ? `, Ziel ${rate[0]} von ${rate[1]}` : ''}` },
        week.map((d) => {
          const t = days.find((x) => x.datum === d);
          const cls = (P.fulfilled(t?.antwort, q) ? 'on' : t?.antwort ? 'half' : '') + (d === today ? ' today' : '');
          return h('span', { class: cls.trim() }, weekday(d));
        }),
        h('b', null, `${fulfilledDays}${rate ? `/${rate[0]}` : ''}`)),
      checklist({
        key: 'daily', title: 'Heute', items: daily, done: data.erledigt,
        toggle: (id) => saveDay({ ...data, erledigt: data.erledigt.includes(id) ? data.erledigt.filter((x) => x !== id) : [...data.erledigt, id] }),
        add: (t) => changePlan((d) => P.addHabit(d, t, 'täglich', today)),
        drop: (id) => { const g = all.find((x) => x.id === id); if (g) changePlan((d) => P.removeHabit(d, g)); },
        placeholder: 'Tägliche Gewohnheit hinzufügen',
      }),
      h('section', { class: 'pile capture', 'aria-label': 'Abendfrage' },
        h('h2', null, 'Abendfrage'),
        h('p', null, q.question),
        chips(q.question, q.options, data.antwort, async (a) => {
          await saveDay({ ...data, antwort: data.antwort === a ? undefined : a, notiz: note.value.trim() || undefined });
          // A neutral mark for Heute: only the date, no content.
          api('POST', '/vault/api/answered', {}).catch(() => {});
        }),
        note),
      milestone ? h('section', { class: 'pile' }, h('h2', null, 'Nächster Meilenstein'),
        h('p', null, milestone.titel, h('small', { class: 'quiet vault-sub' }, `${P.daysUntil(today, milestone.datum) === 0 ? 'heute' : `in ${P.daysUntil(today, milestone.datum)} Tagen`} · ${shortDay(milestone.datum)}`))) : null,
      day && !data.erledigt.length && !data.antwort && !data.notiz ? button('Leeren Tag entfernen', () => remove(day, false), 'take') : null,
    ];
  }

  function weekView(p, today, monday) {
    const weeks = byKind('woche');
    const w = weeks.find((x) => x.montag === monday);
    const data = w ?? { art: 'woche', montag: monday, erledigt: [], aufgaben: [] };
    const all = P.habits(p.daten);
    const weekly = all.filter((g) => g.rhythm === 'woechentlich');
    const next = P.addDays(monday, 7);
    const saveWeek = (x) => save(x, () => byKind('woche').find((y) => y.montag === x.montag)?.id);
    const carried = draft('textarea', `carried:${monday}`, data.blick?.trug ?? '', { rows: 2, maxLength: 2000, id: 'carried' });
    const counts = draft('textarea', `counts:${monday}`, data.blick?.zaehlt ?? '', { rows: 3, maxLength: 600, id: 'counts' });

    async function saveReview(value) {
      await saveWeek({ ...data, blick: { wert: value ?? data.blick?.wert, trug: carried.value.trim() || undefined, zaehlt: counts.value.trim() || undefined } });
      // What counts next week becomes next week's tasks there (one per line, at most three).
      const lines = counts.value.split('\n').map((z) => z.trim()).filter(Boolean).slice(0, 3);
      if (value === undefined && lines.length) {
        const n = byKind('woche').find((x) => x.montag === next);
        const old = n?.aufgaben ?? [];
        const fresh = lines.filter((z) => !old.some((a) => a.titel === z)).map((titel) => ({ id: newId(), titel }));
        if (fresh.length) await save({ art: 'woche', montag: next, erledigt: n?.erledigt ?? [], aufgaben: [...old, ...fresh], blick: n?.blick }, () => byKind('woche').find((y) => y.montag === next)?.id);
      }
    }

    const past = weeks.filter((x) => x.montag < monday && x.blick?.wert).sort((a, b) => b.montag.localeCompare(a.montag)).slice(0, 6);
    return [
      checklist({
        key: 'weekly', title: 'Diese Woche', items: weekly, done: data.erledigt,
        toggle: (id) => saveWeek({ ...data, erledigt: data.erledigt.includes(id) ? data.erledigt.filter((x) => x !== id) : [...data.erledigt, id] }),
        add: (t) => changePlan((d) => P.addHabit(d, t, 'wöchentlich', today)),
        drop: (id) => { const g = all.find((x) => x.id === id); if (g) changePlan((d) => P.removeHabit(d, g)); },
        placeholder: 'Wöchentliche Gewohnheit hinzufügen',
      }),
      checklist({
        key: 'tasks', title: 'Wochenaufgaben', items: data.aufgaben.map((a) => ({ id: a.id, text: a.titel })), done: data.aufgaben.filter((a) => a.erledigt).map((a) => a.id),
        toggle: (id) => saveWeek({ ...data, aufgaben: data.aufgaben.map((a) => (a.id === id ? { ...a, erledigt: !a.erledigt } : a)) }),
        add: (t) => saveWeek({ ...data, aufgaben: [...data.aufgaben, { id: newId(), titel: t }] }),
        drop: (id) => saveWeek({ ...data, aufgaben: data.aufgaben.filter((a) => a.id !== id) }),
        placeholder: 'Aufgabe für diese Woche',
      }),
      h('section', { class: 'pile capture', 'aria-label': 'Wochenblick' },
        h('h2', null, 'Wochenblick'),
        h('p', null, 'Wie war die Woche für dein Ziel?'),
        chips('Wie war die Woche für dein Ziel?', WEEK_VALUE.map((l, i) => ({ label: l, value: i + 1 })), data.blick?.wert, (v) => saveReview(v)),
        h('label', { for: 'carried' }, 'Was hat getragen?'), carried,
        h('label', { for: 'counts' }, 'Was zählt nächste Woche? Eine Sache pro Zeile, sie landen dort als Wochenaufgaben.'), counts,
        button('Wochenblick speichern', () => saveReview(), 'primary')),
      past.length ? h('section', { class: 'pile' }, h('h2', null, 'Letzte Wochen'),
        h('ul', { class: 'tasks' }, past.map((x) => h('li', null,
          h('span', { class: 'task-text' }, `Woche ab ${shortDay(x.montag)}`, x.blick?.trug ? h('small', null, x.blick.trug) : null),
          h('span', { class: 'quiet' }, WEEK_VALUE[(x.blick.wert ?? 1) - 1]))))) : null,
    ];
  }

  function pathView(p, today) {
    const d = p.daten;
    const milestones = byKind('aufgabe').filter((a) => a.meilenstein || a.datum)
      .sort((a, b) => Number(!!a.erledigt) - Number(!!b.erledigt) || (a.datum ?? '9').localeCompare(b.datum ?? '9'));
    const year = Number(today.slice(0, 4));
    const categories = P.list(d.kategorien).filter(P.isObj);
    const categoryName = (nr) => P.txt(categories.find((k) => k.nr === nr)?.name) || String(nr);
    const goals = P.list(d.jahresziele).filter(P.isObj);
    const targetYear = Math.max(0, ...P.list(d.fokus_wahlen).filter(P.isObj).map((f) => (typeof f.jahr === 'number' ? f.jahr : 0)));
    const rarer = P.habits(d).filter((g) => g.rhythm === 'seltener');
    const phases = P.list(d.phasen).filter(P.isObj);
    const ticks = p.haken;
    const editing = state.editing.has('goals');
    // Ticks from 0.30 hung on the position, later ones on the text. Both count, the next tap keeps only the text.
    const tickKey = (j, z, i) => `${j}|${P.txt(z) || i}`;
    const ticked = (j, z, i) => !!(ticks[tickKey(j, z, i)] || ticks[`${j}|${i}`]);
    const flip = (j, z, i) => { const t = { ...ticks, [tickKey(j, z, i)]: !ticked(j, z, i) }; delete t[`${j}|${i}`]; return save({ art: 'plan', daten: p.daten, haken: t }, p.id); };
    const addGoal = (j, text) => changePlan((x) => {
      const l = P.list(x.jahresziele).filter(P.isObj);
      const i = l.findIndex((y) => P.txt(y.jahr) === j);
      if (i >= 0) l[i] = { ...l[i], ziele: [...P.list(l[i].ziele), { text, kategorien: [] }] }; else l.push({ jahr: j, ziele: [{ text, kategorien: [] }] });
      return { ...x, jahresziele: l.sort((a, b) => P.txt(a.jahr).localeCompare(P.txt(b.jahr))) };
    });
    const dropGoal = (j, idx) => changePlan((x) => ({ ...x, jahresziele: P.list(x.jahresziele).filter(P.isObj).map((y) => (P.txt(y.jahr) === j ? { ...y, ziele: P.list(y.ziele).filter((_, i) => i !== idx) } : y)) }));

    const title = draft('input', 'milestone', '', { placeholder: 'Neuer Meilenstein', 'aria-label': 'Neuer Meilenstein', maxLength: 200 });
    const date = draft('input', 'milestoneDate', '', { type: 'date', 'aria-label': 'Datum des Meilensteins' });
    const addMilestone = () => {
      const t = title.value.trim();
      if (!t) return;
      delete state.drafts.milestone;
      delete state.drafts.milestoneDate;
      save({ art: 'aufgabe', titel: t.slice(0, 200), meilenstein: true, erledigt: false, datum: /^\d{4}-\d{2}-\d{2}$/.test(date.value) ? date.value : undefined });
    };
    const years = [...new Set([String(year), String(year + 1), ...goals.map((j) => P.txt(j.jahr))])].sort();

    return [
      targetYear > year ? h('p', { class: 'quiet' }, h('b', null, String(targetYear - year)), ` Jahre bis ${targetYear}`) : null,
      h('section', { class: 'pile', 'aria-label': 'Meilensteine' }, h('h2', null, 'Meilensteine'),
        h('ul', { class: 'tasks' },
          milestones.map((m) => h('li', { class: m.erledigt ? 'vault-done' : '' },
            h('input', { type: 'checkbox', class: 'vault-tick', checked: !!m.erledigt, 'aria-label': m.titel, onchange: () => save({ art: 'aufgabe', titel: m.titel, meilenstein: true, datum: m.datum, erledigt: !m.erledigt }, m.id) }),
            h('span', { class: 'task-text' }, m.titel, m.datum ? h('small', null, shortDay(m.datum) + (!m.erledigt && m.datum >= today ? ` · in ${P.daysUntil(today, m.datum)} Tagen` : '')) : null),
            button('Löschen', () => remove(m), 'take', { 'aria-label': `Löschen: ${m.titel}` }))),
          h('li', { class: 'vault-add' }, title, date, button('Dazu', addMilestone, 'take')))),
      h('section', { class: 'pile', 'aria-label': 'Jahresziele' },
        h('div', { class: 'vault-head' }, h('h2', null, 'Jahresziele'), button(editing ? 'Fertig' : 'Bearbeiten', () => { if (editing) state.editing.delete('goals'); else state.editing.add('goals'); render(); }, 'take')),
        years.map((j) => {
          const goalsOfYear = P.list(goals.find((x) => P.txt(x.jahr) === j)?.ziele);
          const done = goalsOfYear.filter((z, i) => ticked(j, z, i)).length;
          const field = draft('input', `goal:${j}`, '', { placeholder: 'Jahresziel hinzufügen', 'aria-label': `Jahresziel ${j} hinzufügen`, maxLength: 200 });
          const go = () => { const t = field.value.trim(); if (t) { delete state.drafts[`goal:${j}`]; addGoal(j, t); } };
          field.addEventListener('keydown', (e) => { if (e.key === 'Enter') go(); });
          return h('details', { class: 'vault-details', open: j === String(year) || j === String(year + 1) },
            h('summary', null, j, h('span', { class: 'quiet' }, ` · ${done} von ${goalsOfYear.length}`)),
            h('ul', { class: 'tasks' },
              goalsOfYear.map((z, i) => h('li', null,
                editing ? button('Entfernen', () => dropGoal(j, i), 'take') : h('input', { type: 'checkbox', class: 'vault-tick', checked: ticked(j, z, i), 'aria-label': P.txt(z), onchange: () => flip(j, z, i) }),
                h('span', { class: 'task-text' }, P.txt(z), P.isObj(z) && P.list(z.kategorien).length ? h('small', null, P.list(z.kategorien).map(categoryName).join(', ')) : null))),
              h('li', { class: 'vault-add' }, field, button('Dazu', go, 'take'))));
        })),
      phases.length ? h('section', { class: 'pile', 'aria-label': 'Phasen' }, h('h2', null, 'Phasen'),
        h('ol', { class: 'vault-phases' }, phases.map((ph) => {
          const ys = (P.txt(ph.zeitraum).match(/\d{4}/g) ?? []).map(Number);
          const now = ys.length && year >= Math.min(...ys) && year <= Math.max(...ys);
          return h('li', { class: now ? 'now' : '' }, h('b', null, P.txt(ph.name)), h('small', null, P.txt(ph.zeitraum) + (P.list(ph.kategorien).length ? ` · ${P.list(ph.kategorien).map(categoryName).join(', ')}` : '')));
        }))) : null,
      rarer.length ? h('details', { class: 'vault-details' }, h('summary', null, 'Monatlich und seltener'),
        h('ul', { class: 'tasks' }, rarer.map((g) => h('li', null, h('span', { class: 'task-text' }, g.text, h('small', null, g.info)))))) : null,
    ];
  }

  /** Reads a plan file in the browser. */
  function fileChooser(label, onData) {
    const input = h('input', { type: 'file', accept: 'application/json,.json', class: 'sr' });
    input.addEventListener('change', async () => {
      const f = input.files?.[0];
      if (!f) return;
      try {
        if (f.size > 60000) throw new Error('Die Datei ist zu groß.');
        let data;
        try { data = JSON.parse(await f.text()); } catch { throw new Error('Die Datei lässt sich nicht lesen.'); }
        if (!P.isObj(data) || typeof data.titel !== 'string') throw new Error('Das ist keine Plan-Datei.');
        onData(data);
      } catch (e) { fail(e); } finally { input.value = ''; }
    });
    return h('label', { class: 'pill vault-file' }, label, input);
  }

  function compareView(p, today) {
    const diff = state.compare.diff;
    const take = async () => {
      const next = state.compare.data;
      state.compare = null;
      await save({ art: 'version', daten: p.daten, am: today });
      await save({ art: 'plan', daten: next, haken: p.haken }, p.id);
    };
    return h('section', { class: 'pile capture', 'aria-label': 'Neue Fassung' }, h('h2', null, 'Neue Fassung'),
      diff.length ? diff.map((u) => h('div', { class: 'vault-diff' },
        h('b', null, P.SECTION[u.section] ?? u.section),
        u.added.map((t) => h('span', { class: 'added' }, `+ ${t}`)),
        u.removed.map((t) => h('span', { class: 'removed' }, `− ${t}`)),
        !u.added.length && !u.removed.length ? h('span', { class: 'quiet' }, 'geändert') : null)) : h('p', { class: 'quiet' }, 'Die Datei ist gleich wie dein Plan.'),
      h('p', { class: 'quiet' }, 'Deine Haken, Tage, Wochen und Reflexionen bleiben. Die bisherige Fassung liegt danach im Verlauf.'),
      h('div', { class: 'actions' }, h('button', { type: 'button', class: 'primary', disabled: !diff.length, onclick: take }, 'Übernehmen'), button('Abbrechen', () => { state.compare = null; render(); }, 'take')));
  }

  function compassView(p, today) {
    const d = p.daten;
    const categories = P.list(d.kategorien).filter(P.isObj);
    const columns = [...new Set(categories.flatMap((k) => Object.keys(k).filter((s) => /^(ist|ziel|soll)_\d{4}$/.test(s))))].sort((a, b) => a.slice(-4).localeCompare(b.slice(-4)));
    const number = (x) => (typeof x === 'number' && Number.isFinite(x) ? x : null);
    const max = Math.max(1, ...categories.flatMap((k) => columns.map((s) => number(k[s]) ?? 0)));
    const os = P.isObj(d.betriebssystem) ? d.betriebssystem : {};
    const focus = P.list(d.fokus_wahlen).filter(P.isObj);
    const versions = byKind('version').sort((a, b) => b.am.localeCompare(a.am));
    const columnName = (s) => `${COLUMN[s.split('_')[0]] ?? s} ${s.slice(-4)}`;

    const plain = () => {
      if (!window.confirm('Die Datei ist unverschlüsselt. Jeder, der sie findet, kann sie lesen. Nur herunterladen, wenn du sie gleich weiterbearbeitest und danach löschst.')) return;
      download(`plan-${today}.json`, JSON.stringify(d, null, 2));
    };

    return [
      h('section', { class: 'pile' },
        h('h2', null, P.txt(d.titel)),
        d.ziel ? h('p', { class: 'vault-goal' }, P.txt(d.ziel)) : null,
        d.weg ? h('p', { class: 'quiet' }, P.txt(d.weg)) : null,
        d.stand ? h('p', { class: 'quiet' }, `Stand ${P.txt(d.stand)}`) : null),
      focus.length ? h('details', { class: 'vault-details' }, h('summary', null, 'Entscheidende Wahlen'),
        h('ul', { class: 'tasks' }, focus.map((f) => h('li', null, h('span', { class: 'task-text' }, P.txt(f.jahr) + (f.art ? ` · ${P.txt(f.art)}` : ''),
          h('small', null, (f.alter ? `mit ${P.txt(f.alter)}` : '') + (f.prioritaet ? ` · ${P.txt(f.prioritaet)}` : ''))))))) : null,
      categories.length ? h('details', { class: 'vault-details' }, h('summary', null, 'Kategorien'),
        h('ul', { class: 'tasks' }, categories.map((k) => h('li', { class: 'vault-category' },
          h('span', { class: 'task-text' }, `${P.txt(k.nr)}. ${P.txt(k.name)}`, k.typ ? h('small', null, P.txt(k.typ)) : null),
          h('span', { class: 'vault-bars' }, columns.map((s) => h('label', null, h('small', null, columnName(s)), h('meter', { min: 0, max, value: number(k[s]) ?? 0, title: `${columnName(s)}: ${number(k[s]) ?? '–'}` })))))))) : null,
      [['Prinzipien', os.prinzipien], ['Rote Linien', d.rote_linien]].map(([t, l]) => (P.list(l).length
        ? h('details', { class: 'vault-details' }, h('summary', null, t), h('ul', { class: 'vault-list' }, P.list(l).map((x) => h('li', null, P.txt(x))))) : null)),
      assumptionsView(p, today),
      yearView(categories, today),
      thoughtsView(),
      state.compare ? compareView(p, today) : h('section', { class: 'pile capture', 'aria-label': 'Plan pflegen' },
        h('h2', null, 'Plan pflegen'),
        fileChooser('Neue Fassung einlesen', (x) => { state.compare = { data: x, diff: P.compare(d, x) }; render(); }),
        h('p', { class: 'quiet' }, 'Life zeigt dir zuerst, was neu, geändert oder weg ist. Deine Haken und Reflexionen bleiben.'),
        button('Verschlüsselt exportieren', exportAll),
        h('p', { class: 'quiet' }, 'Alles als Datei, nur mit Passphrase oder Wiederherstellungsschlüssel lesbar.'),
        button('Plan als JSON herunterladen', plain),
        h('p', { class: 'quiet' }, 'Unverschlüsselt, zum Weiterbearbeiten. Danach löschen.'),
        versions.length ? h('details', { class: 'vault-details' }, h('summary', null, `Frühere Fassungen · ${versions.length}`),
          h('ul', { class: 'tasks' }, versions.map((v) => h('li', null,
            h('span', { class: 'task-text' }, `Fassung bis ${v.am}`, h('small', null, Object.keys(v.daten).map((k) => P.SECTION[k] ?? k).slice(0, 4).join(', '))),
            button('Zurückholen', () => { state.compare = { data: v.daten, diff: P.compare(d, v.daten) }; render(); }, 'take'))))) : null),
    ];
  }

  /** Each quarter: check every assumption. What no longer holds is a reason to change the plan. */
  function assumptionsView(p, today) {
    const q = P.quarter(today);
    const assumptions = P.list(p.daten.annahmen).map(P.txt).filter(Boolean);
    if (!assumptions.length) return null;
    const blocks = byKind('quartal');
    const b = blocks.find((x) => x.q === q);
    const data = b ?? { art: 'quartal', q, annahmen: {} };
    const earlier = blocks.filter((x) => x.q < q).sort((a, c) => c.q.localeCompare(a.q))[0];
    const checked = assumptions.filter((a) => data.annahmen[a]).length;
    const quarterId = () => byKind('quartal').find((x) => x.q === q)?.id;
    const note = draft('textarea', `qnote:${q}`, data.notiz ?? '', { rows: 2, placeholder: 'Etwas dazu sagen: Was folgt daraus für den Plan?', 'aria-label': 'Notiz zu den Annahmen', maxLength: 2000 });
    note.addEventListener('blur', () => { if (note.value !== (data.notiz ?? '')) save({ ...data, notiz: note.value.trim() || undefined }, quarterId); });
    return h('details', { class: 'vault-details', open: checked < assumptions.length },
      h('summary', null, `Annahmen prüfen · ${q.replace('-', ' ')}`, h('span', { class: 'quiet' }, ` · ${checked} von ${assumptions.length}`)),
      h('div', { class: 'capture' },
        assumptions.map((a) => h('div', null,
          h('p', null, a),
          chips(a, ASSUMPTION.map(([k, l]) => ({ value: k, label: l })), data.annahmen[a], (k) => save({ ...data, notiz: note.value.trim() || undefined, annahmen: { ...data.annahmen, [a]: k } }, quarterId)),
          earlier?.annahmen[a] ? h('small', { class: 'quiet' }, `Letztes Quartal: ${ASSUMPTION.find(([k]) => k === earlier.annahmen[a])?.[1]}`) : null)),
        note));
  }

  /** Year rating, open in October: one slider per category from 1 to 10, with the earlier years. */
  function yearView(categories, today) {
    if (!categories.length) return null;
    const year = today.slice(0, 4);
    const blocks = byKind('jahr');
    const b = blocks.find((x) => x.jahr === year);
    const earlier = blocks.filter((x) => x.jahr < year).sort((a, c) => c.jahr.localeCompare(a.jahr));
    const october = today.slice(5, 7) === '10';
    const keyOf = (k) => String(k.nr ?? P.txt(k.name));
    const sliders = categories.map((k) => {
      const key = keyOf(k);
      const draftKey = `year:${year}:${key}`;
      const start = draftKey in state.drafts ? Number(state.drafts[draftKey]) : (b?.werte[key] ?? 5);
      const shown = h('b', null, String(start));
      const range = h('input', { type: 'range', min: 1, max: 10, step: 1, value: start, 'aria-label': `${P.txt(k.name)}: 1 bis 10` });
      range.addEventListener('input', () => { state.drafts[draftKey] = range.value; shown.textContent = range.value; });
      const before = earlier[0]?.werte[key];
      return { key, range, row: h('label', { class: 'vault-slider' }, h('span', null, P.txt(k.name), ' ', shown, before !== undefined ? h('small', { class: 'quiet' }, ` · ${earlier[0].jahr}: ${before}`) : null), range) };
    });
    const text = draft('textarea', `yeartext:${year}`, b?.text ?? '', { rows: 3, placeholder: 'Etwas dazu sagen: Was war das Jahr?', 'aria-label': 'Etwas dazu sagen zum Jahr', maxLength: 4000 });
    return h('details', { class: 'vault-details', open: october && !b },
      h('summary', null, `Jahresbewertung ${year}`, b ? h('span', { class: 'quiet' }, ' · erledigt') : october ? h('span', { class: 'quiet' }, ' · jetzt dran') : null),
      h('div', { class: 'capture' }, sliders.map((s) => s.row), text,
        button('Jahresbewertung speichern', () => save({ art: 'jahr', jahr: year, werte: Object.fromEntries(sliders.map((s) => [s.key, Number(s.range.value)])), text: text.value.trim() || undefined }, () => byKind('jahr').find((x) => x.jahr === year)?.id), 'primary')));
  }

  /** Thoughts about the plan: free notes, encrypted. */
  function thoughtsView() {
    const notes = byKind('notiz').sort((a, b) => String(b.geaendert).localeCompare(String(a.geaendert)));
    const title = draft('input', 'noteTitle', '', { placeholder: 'Titel (darf leer bleiben)', 'aria-label': 'Titel', maxLength: 120 });
    const text = draft('textarea', 'noteText', '', { rows: 3, placeholder: 'Gedanke', 'aria-label': 'Gedanke' });
    const add = () => {
      if (!text.value.trim()) return;
      const content = { art: 'notiz', titel: title.value.trim().slice(0, 120), text: text.value.slice(0, 50000) };
      delete state.drafts.noteTitle;
      delete state.drafts.noteText;
      save(content);
    };
    const when = (iso) => new Intl.DateTimeFormat('de-DE', { day: 'numeric', month: 'short' }).format(new Date(iso));
    return h('details', { class: 'vault-details', open: state.openNote !== null || 'noteText' in state.drafts },
      h('summary', null, `Gedanken · ${notes.length}`),
      h('div', { class: 'capture' }, title, text, button('Verschlüsselt speichern', add, 'primary')),
      notes.length ? h('ul', { class: 'tasks' }, notes.map((x) => {
        const open = state.openNote === x.id;
        const row = h('li', { class: 'vault-note' },
          h('button', { type: 'button', class: 'task-text', 'aria-expanded': String(open), onclick: () => { state.openNote = open ? null : x.id; delete state.drafts[`edit:${x.id}`]; render(); } },
            x.titel || x.text.slice(0, 60), h('small', null, when(x.geaendert))));
        if (open) {
          const edit = draft('textarea', `edit:${x.id}`, x.text, { rows: 8, 'aria-label': 'Gedanke bearbeiten' });
          row.append(h('div', { class: 'capture' }, edit, h('div', { class: 'actions' },
            button('Speichern', () => { delete state.drafts[`edit:${x.id}`]; save({ art: 'notiz', titel: x.titel, text: edit.value.slice(0, 50000) }, x.id); }, 'primary'),
            button('Löschen', () => { state.openNote = null; remove(x); }, 'take'))));
        }
        return row;
      })) : null);
  }

  function planStartView() {
    return h('section', { class: 'capture' },
      h('p', null, 'Lies deine Plan-Datei ein oder fang leer an. Life liest die Datei hier im Browser und speichert sie nur verschlüsselt.'),
      fileChooser('Plan-Datei wählen', (daten) => save({ art: 'plan', daten, haken: {} })),
      button('Leer anfangen', () => save({ art: 'plan', daten: { titel: 'Mein Plan' }, haken: {} })),
      errorLine());
  }

  function openView() {
    const p = plan();
    const top = h('div', { class: 'vault-top' },
      p ? h('nav', { class: 'vault-tabs', 'aria-label': 'Ansicht' }, [['heute', 'Heute'], ['woche', 'Woche'], ['weg', 'Weg'], ['kompass', 'Kompass']]
        .map(([k, l]) => h('button', { type: 'button', 'aria-current': state.tab === k ? 'page' : null, onclick: () => { state.tab = k; state.note = ''; state.error = ''; render(); } }, l))) : h('span'),
      button('Sperren', () => lock('Gesperrt.'), 'take'));
    if (!p) return [top, planStartView()];
    const today = P.dayBerlin();
    const monday = P.mondayOf(today);
    const body = state.tab === 'woche' ? weekView(p, today, monday) : state.tab === 'weg' ? pathView(p, today) : state.tab === 'kompass' ? compassView(p, today) : todayView(p, today, monday);
    return [top, noteLine(), errorLine(), body];
  }

  function render() {
    const views = {
      loading: () => h('p', { class: 'quiet' }, 'Lädt …'),
      closed: closedView,
      setup: () => passphraseView('setup'),
      newPassphrase: () => passphraseView('new'),
      showRecovery: recoveryShowView,
      unlock: unlockView,
      recovery: recoveryEnterView,
      open: openView,
    };
    const y = window.scrollY;
    root.replaceChildren(...[views[state.phase]()].flat(Infinity).filter(Boolean));
    window.scrollTo(0, y);
    restartIdle();
  }

  render();
  loadHead().catch(fail);
})();
