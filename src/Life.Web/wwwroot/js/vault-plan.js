// Rules for the living plan in the vault. Runs only in the browser on decrypted data. Same rules as the old app.
// Pure functions, no DOM, so Node can test them.
(() => {
  'use strict';
  const isObj = (x) => !!x && typeof x === 'object' && !Array.isArray(x);
  const list = (x) => (Array.isArray(x) ? x : []);

  /** A value as readable text: text stays text, an object shows text, name, title or question, otherwise its plain values. */
  function txt(x) {
    if (typeof x === 'string') return x;
    if (typeof x === 'number' || typeof x === 'boolean') return String(x);
    if (isObj(x)) {
      for (const k of ['text', 'name', 'titel', 'frage']) if (typeof x[k] === 'string') return x[k];
      return Object.values(x).filter((v) => typeof v === 'string' || typeof v === 'number').join(' · ');
    }
    return '';
  }

  /** Rhythm from free text: daily, weekly or rarer. */
  function rhythmOf(...fields) {
    const s = fields.map(txt).join(' ').toLowerCase();
    if (/(t[äa]glich|\btag\b|daily|morgens|abends|jeden tag)/.test(s)) return 'taeglich';
    if (/(w[öo]chentlich|\bwoche\b|weekly|sonntag|montag|dienstag|mittwoch|donnerstag|freitag|samstag|jede woche)/.test(s)) return 'woechentlich';
    return 'seltener';
  }

  /** Everything recurring in the plan. The id is the text, so ticks survive new versions. */
  function habits(plan) {
    const out = [];
    for (const g of list(plan.dividenden_gewohnheiten).filter(isObj)) {
      const text = txt(g.text);
      if (!text) continue;
      out.push({ id: 'g:' + text, text, rhythm: rhythmOf(g.rhythmus, g.ebene), source: 'gewohnheit', info: [txt(g.rhythmus), txt(g.ebene)].filter(Boolean).join(' · ') });
    }
    const os = isObj(plan.betriebssystem) ? plan.betriebssystem : {};
    for (const r of list(os.rhythmen).filter(isObj)) {
      const text = txt(r.name);
      if (!text) continue;
      out.push({ id: 'r:' + text, text, rhythm: rhythmOf(r.ebene, r.name), source: 'rhythmus', info: [r.dauer_min ? `${txt(r.dauer_min)} Min.` : '', txt(r.inhalt)].filter(Boolean).join(' · ') });
    }
    const seen = new Set();
    return out.filter((g) => (seen.has(g.id) ? false : (seen.add(g.id), true)));
  }

  /** The evening question from the first daily rhythm, otherwise a neutral one. */
  function eveningQuestion(plan) {
    const os = isObj(plan.betriebssystem) ? plan.betriebssystem : {};
    const rh = list(os.rhythmen).filter(isObj);
    const r = rh.find((x) => isObj(x.abendfrage) && rhythmOf(x.ebene, x.name) === 'taeglich') ?? rh.find((x) => isObj(x.abendfrage));
    const f = r && isObj(r.abendfrage) ? r.abendfrage : null;
    const options = f ? list(f.optionen).map(txt).filter(Boolean).slice(0, 6) : [];
    return f && txt(f.frage)
      ? { question: txt(f.frage), options: options.length ? options : ['Ja', 'Teilweise', 'Nein'] }
      : { question: 'Hast du heute etwas für dein Ziel getan?', options: ['Ja', 'Teilweise', 'Nein'] };
  }

  /** The first option counts as a full yes. */
  const fulfilled = (answer, q) => !!answer && answer === q.options[0];

  /** Target rate like 4/5 from the plan, otherwise null. */
  function targetRate(plan) {
    const os = isObj(plan.betriebssystem) ? plan.betriebssystem : {};
    for (const r of list(os.rhythmen).filter(isObj)) {
      const m = /^(\d)\s*\/\s*(\d)$/.exec(txt(r.zielquote).trim());
      if (m && Number(m[1]) <= Number(m[2])) return [Number(m[1]), Number(m[2])];
    }
    return null;
  }

  const dayBerlin = (d = new Date()) => new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Berlin', year: 'numeric', month: '2-digit', day: '2-digit' }).format(d);
  function mondayOf(day) {
    const d = new Date(day + 'T12:00:00Z');
    d.setUTCDate(d.getUTCDate() - ((d.getUTCDay() + 6) % 7));
    return d.toISOString().slice(0, 10);
  }
  function addDays(day, n) {
    const d = new Date(day + 'T12:00:00Z');
    d.setUTCDate(d.getUTCDate() + n);
    return d.toISOString().slice(0, 10);
  }
  const weekDays = (monday) => Array.from({ length: 7 }, (_, i) => addDays(monday, i));
  const quarter = (day) => `${day.slice(0, 4)}-Q${Math.floor((Number(day.slice(5, 7)) - 1) / 3) + 1}`;
  const daysUntil = (from, to) => Math.round((Date.parse(to + 'T12:00:00Z') - Date.parse(from + 'T12:00:00Z')) / 864e5);

  function entryText(x) {
    if (isObj(x) && x.jahr !== undefined && Array.isArray(x.ziele)) return `${txt(x.jahr)}: ${x.ziele.length} Ziele`;
    return txt(x).slice(0, 120);
  }

  /** What changed between two versions of the plan, per section: new, removed, changed (compared by text). */
  function compare(before, after) {
    const keys = [...new Set([...Object.keys(before), ...Object.keys(after)])];
    const out = [];
    for (const k of keys) {
      const a = before[k];
      const n = after[k];
      if (JSON.stringify(a) === JSON.stringify(n)) continue;
      if (Array.isArray(a) || Array.isArray(n)) {
        const ta = list(a).map(entryText).filter(Boolean);
        const tn = list(n).map(entryText).filter(Boolean);
        out.push({ section: k, added: tn.filter((t) => !ta.includes(t)), removed: ta.filter((t) => !tn.includes(t)) });
      } else {
        out.push({ section: k, added: [], removed: [] });
      }
    }
    return out;
  }

  const SECTION = {
    titel: 'Titel', ziel: 'Ziel', weg: 'Weg', stand: 'Stand', fokus_wahlen: 'Entscheidende Wahlen', annahmen: 'Annahmen', kategorien: 'Kategorien',
    phasen: 'Phasen', jahresziele: 'Jahresziele', dividenden_gewohnheiten: 'Gewohnheiten', rote_linien: 'Rote Linien', betriebssystem: 'Prinzipien und Rhythmen',
  };

  /** Adds a habit to the plan. Habits live in dividenden_gewohnheiten. */
  function addHabit(plan, text, rhythm, today) {
    return { ...plan, dividenden_gewohnheiten: [...list(plan.dividenden_gewohnheiten), { ebene: rhythm === 'täglich' ? 'Tag' : 'Woche', text, rhythmus: rhythm, start: today.slice(0, 7), kategorien: [] }] };
  }

  /** Removes a habit or a rhythm from the plan. */
  function removeHabit(plan, habit) {
    if (habit.source === 'gewohnheit') {
      return { ...plan, dividenden_gewohnheiten: list(plan.dividenden_gewohnheiten).filter((x) => !(isObj(x) && txt(x.text) === habit.text)) };
    }
    const os = isObj(plan.betriebssystem) ? plan.betriebssystem : {};
    return { ...plan, betriebssystem: { ...os, rhythmen: list(os.rhythmen).filter((x) => !(isObj(x) && txt(x.name) === habit.text)) } };
  }

  globalThis.VaultPlan = Object.freeze({
    isObj, list, txt, rhythmOf, habits, eveningQuestion, fulfilled, targetRate, dayBerlin, mondayOf, addDays, weekDays, quarter, daysUntil, compare, SECTION, addHabit, removeHabit,
  });
})();
