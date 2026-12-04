'use client';
import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { useCallback, useEffect, useState } from 'react';
import { api, Icon, useToast } from '../ui';
import { Darstellung } from '../darstellung';
import { Mitteilungen } from '../mitteilungen';
import { STUFE, STUFEN, ZIEL_MAX, ARBEIT_MAX, type Stufe, type StufeId } from '@/lib/lebenslinie-regeln';
import { BEREICHE, BEREICH_NAME, STANDORT_BEREICHE, STANDORT_SKALA, type Bereich, type Konto } from '@/lib/einrichten-regeln';
import { GRENZE, PROJEKT_BEREICHE, PROJEKT_BEREICH_NAME, STUNDEN, type PBereich } from '@/lib/projekte-regeln';

/**
 * Life einrichten (0.39, Peter 4.12.2026): einmal alles aufsetzen, eine Frage pro Bildschirm, alles zum Antippen.
 * Lebenslinie von 20 Jahren bis zur Woche, Standort und Engpass, private Projekte, Verbindungen. Was Peter einträgt,
 * ist sofort gespeichert. „Später“ führt zu Heute, die Zeile „Life einrichten“ bleibt dort, bis er fertig ist.
 */

type Daten = {
  faellig: 'neu' | 'jaehrlich' | null; linie: Stufe[]; werte: Partial<Record<Konto, number>>; engpass: string;
  projekte: { id: number; name: string; stunden: number }[];
  claude: boolean; mitteilungen: boolean; kalender: boolean; whoop: { bereit: boolean; verbunden: boolean };
};
type Schritt = { art: 'start' } | { art: 'stufe'; stufe: StufeId } | { art: 'standort' } | { art: 'engpass' } | { art: 'projekte' } | { art: 'verbinden' } | { art: 'fertig' };
const SCHRITTE: Schritt[] = [
  { art: 'start' }, ...STUFEN.map((stufe) => ({ art: 'stufe' as const, stufe })),
  { art: 'standort' }, { art: 'engpass' }, { art: 'projekte' }, { art: 'verbinden' }, { art: 'fertig' },
];

export default function Einrichten() {
  const router = useRouter();
  const [toast, setToast] = useToast();
  const [d, setD] = useState<Daten | null>(null);
  const [i, setI] = useState(0);
  const [linie, setLinie] = useState<Stufe[]>([]);
  const [vorschlag, setVorschlag] = useState<{ stufe: StufeId; ziel: string } | null>(null);
  const [holt, setHolt] = useState(false);
  const [werte, setWerte] = useState<Partial<Record<Konto, number>>>({});
  const [engpass, setEngpass] = useState<{ bereich: Bereich | null; text: string }>({ bereich: null, text: '' });
  const [pj, setPj] = useState<{ name: string; bereich: PBereich; stunden: number }>({ name: '', bereich: 'koerper', stunden: 2 });
  const [speichert, setSpeichert] = useState(false);

  const laden = useCallback(async () => {
    const r = await api<Daten>('/api/einrichten');
    setD(r); setLinie(r.linie); setWerte(r.werte);
  }, []);
  useEffect(() => { laden().catch(() => setToast('Die Einrichtung lässt sich gerade nicht laden.', 'err')); }, [laden, setToast]);

  const s = SCHRITTE[i];
  const stufe = (id: StufeId) => linie.find((x) => x.stufe === id) ?? { stufe: id, ziel: '', arbeit: '' };
  const setzeStufe = (id: StufeId, teil: Partial<Stufe>) => setLinie((l) => l.map((x) => (x.stufe === id ? { ...x, ...teil } : x)));

  async function speichernUndWeiter() {
    if (speichert) return;
    setSpeichert(true);
    try {
      if (s.art === 'stufe') {
        const x = stufe(s.stufe); const alt = d?.linie.find((y) => y.stufe === s.stufe);
        if (x.ziel !== alt?.ziel || x.arbeit !== alt?.arbeit) await api('/api/lebenslinie', { method: 'PUT', body: JSON.stringify(x) });
        setD((v) => (v ? { ...v, linie: v.linie.map((y) => (y.stufe === x.stufe ? x : y)) } : v));
      }
      if (s.art === 'standort' || s.art === 'engpass') {
        await api('/api/einrichten', { method: 'POST', body: JSON.stringify({ aktion: 'standort', werte, engpass: s.art === 'engpass' && engpass.bereich ? engpass : null }) });
      }
      if (s.art === 'fertig') {
        await api('/api/einrichten', { method: 'POST', body: JSON.stringify({ aktion: 'fertig' }) });
        router.push('/');
        return;
      }
      setVorschlag(null);
      setI((k) => Math.min(SCHRITTE.length - 1, k + 1));
      window.scrollTo(0, 0);
    } catch (e) {
      setToast(e instanceof Error ? e.message : 'Das ließ sich nicht speichern.', 'err');
    } finally { setSpeichert(false); }
  }

  async function vorschlagHolen(id: StufeId) {
    setHolt(true);
    try {
      const r = await api<{ ziel: string }>('/api/lebenslinie', { method: 'POST', body: JSON.stringify({ stufe: id }) });
      setVorschlag({ stufe: id, ziel: r.ziel });
    } catch (e) { setToast(e instanceof Error ? e.message : 'Claude hat gerade keinen Vorschlag.', 'err'); }
    finally { setHolt(false); }
  }

  async function projektAnlegen() {
    if (pj.name.trim().length < 2) { setToast('Gib dem Projekt einen Namen.', 'err'); return; }
    try {
      await api('/api/projekte', { method: 'POST', body: JSON.stringify({ aktion: 'neu', name: pj.name, bereich: pj.bereich, stunden: pj.stunden, schritt: '' }) });
      setPj({ name: '', bereich: pj.bereich, stunden: pj.stunden });
      await laden();
    } catch (e) { setToast(e instanceof Error ? e.message : 'Das Projekt ließ sich nicht anlegen.', 'err'); }
  }

  if (!d) return <main className="wrap ein"><p className="ein-laden">Einen Moment …</p>{toast}</main>;

  const kopf = (
    <div className="ein-kopf">
      <div className="ein-fortschritt" role="progressbar" aria-label="Fortschritt" aria-valuemin={1} aria-valuemax={SCHRITTE.length} aria-valuenow={i + 1}>
        <i style={{ width: `${((i + 1) / SCHRITTE.length) * 100}%` }} />
      </div>
      <Link href="/" className="ein-spaeter">Später</Link>
    </div>
  );

  let inhalt: React.ReactNode = null;
  let knopf = 'Weiter';
  if (s.art === 'start') {
    knopf = 'Los';
    inhalt = <>
      <p className="ein-vor">{d.faellig === 'jaehrlich' ? 'Ein Jahr ist um' : 'Willkommen'}</p>
      <h1 className="ein-titel">{d.faellig === 'jaehrlich' ? 'Prüf deine Lebenslinie' : 'Life einrichten'}</h1>
      <p className="ein-text">In etwa 15 Minuten stehen deine Lebenslinie, dein Standort, deine Projekte und alles, was Life von dir braucht. Was du einträgst, ist sofort gespeichert. Du kannst jederzeit aufhören.</p>
      <ol className="ein-plan">
        <li><b>Lebenslinie</b><span>Von 20 Jahren bis zu dieser Woche</span></li>
        <li><b>Standort</b><span>Wo du stehst und was dich bremst</span></li>
        <li><b>Projekte</b><span>Höchstens drei, privat</span></li>
        <li><b>Verbinden</b><span>Darstellung, Mitteilungen, Claude, Kalender</span></li>
      </ol>
    </>;
  }
  if (s.art === 'stufe') {
    const x = stufe(s.stufe); const k = STUFEN.indexOf(s.stufe);
    const oben = k > 0 ? stufe(STUFEN[k - 1]) : null;
    inhalt = <>
      <p className="ein-vor">Lebenslinie · {STUFE[s.stufe].name}</p>
      <h1 className="ein-titel">{STUFE[s.stufe].frage}</h1>
      {oben?.ziel ? <p className="ein-oben"><span>{STUFE[oben.stufe].name}</span>{oben.ziel}</p> : null}
      <label className="ein-label" htmlFor="ein-ziel">Ziel</label>
      <textarea id="ein-ziel" className="ein-ta" value={x.ziel} maxLength={ZIEL_MAX} placeholder={STUFE[s.stufe].hilfe} onChange={(e) => setzeStufe(s.stufe, { ziel: e.target.value })} />
      {k > 0 ? (
        vorschlag?.stufe === s.stufe
          ? <div className="ein-vorschlag">
              <p>{vorschlag.ziel}</p>
              <div className="ein-reihe">
                <button type="button" className="chipbtn" onClick={() => { setzeStufe(s.stufe, { ziel: vorschlag.ziel }); setVorschlag(null); }}>Übernehmen</button>
                <button type="button" className="chipbtn" onClick={() => setVorschlag(null)}>Verwerfen</button>
              </div>
            </div>
          : <button type="button" className="ein-claude" onClick={() => vorschlagHolen(s.stufe)} disabled={holt || !oben?.ziel || !d.claude}>
              <svg viewBox="0 0 16 16" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinejoin="round" aria-hidden="true"><path d="M8 1.5l1.6 4.9 4.9 1.6-4.9 1.6L8 14.5l-1.6-4.9L1.5 8l4.9-1.6z" /></svg>
              {holt ? 'Claude denkt nach …' : !d.claude ? 'Vorschlag braucht den Claude-Schlüssel' : !oben?.ziel ? 'Erst die Stufe darüber, dann ein Vorschlag' : 'Vorschlag von Claude'}
            </button>
      ) : null}
      <label className="ein-label" htmlFor="ein-arbeit">Und die Arbeit?</label>
      <input id="ein-arbeit" className="ein-feld" value={x.arbeit} maxLength={ARBEIT_MAX} placeholder="Was die Arbeit dazu beiträgt, wenn du magst" onChange={(e) => setzeStufe(s.stufe, { arbeit: e.target.value })} />
    </>;
  }
  if (s.art === 'standort') {
    inhalt = <>
      <p className="ein-vor">Standort</p>
      <h1 className="ein-titel">Wo stehst du gerade?</h1>
      <p className="ein-text">Aus dem Bauch, für jeden Bereich ein Tipp.</p>
      <div className="ein-skalen">
        {STANDORT_BEREICHE.map((b) => (
          <div key={b.id} className="ein-skala">
            <span className="ein-skala-name" id={`sk-${b.id}`}>{b.name}</span>
            <div className="ein-skala-wahl" role="radiogroup" aria-labelledby={`sk-${b.id}`}>
              {STANDORT_SKALA.map((o) => (
                <button key={o.wert} type="button" role="radio" aria-checked={werte[b.id] === o.wert} aria-label={o.name} title={o.name} onClick={() => setWerte((w) => ({ ...w, [b.id]: o.wert }))}><i style={{ height: `${o.wert * 2 + 4}px` }} /></button>
              ))}
            </div>
            <span className="ein-skala-wert">{STANDORT_SKALA.find((o) => o.wert === werte[b.id])?.name ?? ''}</span>
          </div>
        ))}
      </div>
    </>;
  }
  if (s.art === 'engpass') {
    inhalt = <>
      <p className="ein-vor">Standort</p>
      <h1 className="ein-titel">Was bremst dich gerade am meisten?</h1>
      {d.engpass ? <p className="ein-oben"><span>Bisher</span>{d.engpass}</p> : null}
      <div className="ein-chips" role="radiogroup" aria-label="Bereich">
        {BEREICHE.map((b) => <button key={b} type="button" role="radio" aria-checked={engpass.bereich === b} className="ein-chip" onClick={() => setEngpass((e) => ({ ...e, bereich: b }))}>{BEREICH_NAME[b]}</button>)}
      </div>
      <label className="ein-label" htmlFor="ein-engpass">Etwas dazu sagen</label>
      <input id="ein-engpass" className="ein-feld" value={engpass.text} maxLength={140} placeholder="In einem Satz, wenn du magst" onChange={(e) => setEngpass((x) => ({ ...x, text: e.target.value }))} />
    </>;
  }
  if (s.art === 'projekte') {
    const voll = d.projekte.length >= GRENZE;
    inhalt = <>
      <p className="ein-vor">Projekte</p>
      <h1 className="ein-titel">Woran arbeitest du privat?</h1>
      <p className="ein-text">Höchstens drei gleichzeitig. Jedes bekommt Stunden pro Woche.</p>
      {d.projekte.length ? <ul className="ein-liste">{d.projekte.map((p) => <li key={p.id}><span>{p.name}</span><span>{String(p.stunden).replace('.', ',')} h pro Woche</span></li>)}</ul> : null}
      {voll ? <p className="ein-text">Drei laufen schon. Tauschen kannst du später unter Plan → Projekte.</p> : <div className="ein-neu">
        <label className="ein-label" htmlFor="ein-pj">Neues Projekt</label>
        <input id="ein-pj" className="ein-feld" value={pj.name} maxLength={60} placeholder="Zum Beispiel: Garten naturnah" onChange={(e) => setPj((x) => ({ ...x, name: e.target.value }))} />
        <div className="ein-chips" role="radiogroup" aria-label="Bereich des Projekts">
          {PROJEKT_BEREICHE.map((b) => <button key={b} type="button" role="radio" aria-checked={pj.bereich === b} className="ein-chip" onClick={() => setPj((x) => ({ ...x, bereich: b }))}>{PROJEKT_BEREICH_NAME[b]}</button>)}
        </div>
        <div className="ein-chips" role="radiogroup" aria-label="Stunden pro Woche">
          {STUNDEN.map((h) => <button key={h} type="button" role="radio" aria-checked={pj.stunden === h} className="ein-chip" onClick={() => setPj((x) => ({ ...x, stunden: h }))}>{h} h</button>)}
        </div>
        <button type="button" className="chipbtn" onClick={projektAnlegen}>Projekt anlegen</button>
      </div>}
    </>;
  }
  if (s.art === 'verbinden') {
    const zeile = (name: string, an: boolean, href: string, weg: string) => (
      <Link className="ein-status" href={href}><span>{name}</span><span className={an ? 'an' : ''}>{an ? 'Verbunden' : weg}</span>{Icon.chevronRight}</Link>
    );
    inhalt = <>
      <p className="ein-vor">Verbinden</p>
      <h1 className="ein-titel">Life an dich anpassen</h1>
      <Darstellung />
      <Mitteilungen onToast={(t, k) => setToast(t, k)} />
      <section className="gsec" aria-label="Verbindungen">
        <h2 className="glabel">Verbindungen</h2>
        <div className="ein-stati">
          {zeile('Claude', d.claude, '/einstellungen', 'Schlüssel eintragen')}
          {zeile('Kalender', d.kalender, '/einstellungen?tab=alltag', 'Einrichten')}
          {d.whoop.bereit ? zeile('WHOOP', d.whoop.verbunden, '/koerper', 'Verbinden') : null}
          <Link className="ein-status" href="/einstellungen"><span>Geschützte Namen</span><span>Prüfen</span>{Icon.chevronRight}</Link>
        </div>
      </section>
    </>;
  }
  if (s.art === 'fertig') {
    knopf = 'Zu Heute';
    const oben = linie.find((x) => x.stufe === 'zwanzig')?.ziel;
    const woche = linie.find((x) => x.stufe === 'woche')?.ziel;
    inhalt = <>
      <p className="ein-vor">Fertig</p>
      <h1 className="ein-titel">Deine Linie steht.</h1>
      {oben ? <blockquote className="ein-zitat">{oben}</blockquote> : <p className="ein-text">Die Lebenslinie ist noch leer. Du kannst sie jederzeit unter Einstellungen → Daten neu einrichten.</p>}
      <ul className="ein-liste">
        {woche ? <li><span>Diese Woche</span><span>{woche}</span></li> : null}
        <li><span>Projekte</span><span>{d.projekte.length} von {GRENZE}</span></li>
        <li><span>In einem Jahr</span><span>prüft Life die Linie mit dir</span></li>
      </ul>
    </>;
  }

  return (
    <main className="wrap ein">
      {kopf}
      <div className="ein-inhalt">{inhalt}</div>
      <div className="ein-fuss">
        {i > 0 ? <button type="button" className="chipbtn" onClick={() => { setVorschlag(null); setI(i - 1); }}>Zurück</button> : <span />}
        <button type="button" className="ein-weiter" onClick={speichernUndWeiter} disabled={speichert}>{knopf}</button>
      </div>
      {toast}
    </main>
  );
}
