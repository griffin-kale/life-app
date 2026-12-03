'use client';
import Link from 'next/link';
import { useCallback, useEffect, useState } from 'react';
import { Icon, TabBar, TopBar, api, useToast } from '../ui';
import { PlanUmschalter } from '../plan-umschalter';
import type { Kandidat, Projekt } from '@/lib/projekte';
import {
  GRENZE, PROJEKT_BEREICHE, PROJEKT_BEREICH_NAME, STUNDEN, achtzigFaellig, dauer, type PBereich,
} from '@/lib/projekte-regeln';
import { ProjektFertig, PROJEKT_FARBE } from '../projekt-teile';

type Antwort = { projekte: Projekt[]; kandidaten: Kandidat[]; reif: { id: string; titel: string }[]; team: string[] };
type Neu = { name: string; bereich: PBereich; stunden: number; schritt: string };
const LEER: Neu = { name: '', bereich: 'geschaeft', stunden: 4, schritt: '' };

/**
 * Projekte (Weniger gleichzeitig, 0.34, Peter 3.12.2026): höchstens drei aktiv, jedes mit Stunden pro Woche und einem nächsten Schritt.
 * Ein viertes geht nur per Tausch. Darunter Geparkt, Abgegeben, Fertig. Nichts wird gelöscht.
 */
export default function Projekte() {
  const [d, setD] = useState<Antwort | null>(null);
  const [toast, setToast] = useToast();
  const [blatt, setBlatt] = useState<null | { art: 'neu' } | { art: 'tausch'; neuId: number; name: string } | { art: 'abgeben'; p: Projekt }>(null);
  const [neu, setNeu] = useState<Neu>(LEER);
  const [raus, setRaus] = useState<number | null>(null);
  const [wohin, setWohin] = useState<'geparkt' | 'abgegeben'>('geparkt');
  const [an, setAn] = useState('');
  const [schritt, setSchritt] = useState<Record<number, string>>({});
  const [vorschlag, setVorschlag] = useState<{ k: Kandidat[]; wahl: number[] } | null>(null);
  const [busy, setBusy] = useState(false);
  const [fertig, setFertig] = useState<string | null>(null);
  const [offen, setOffen] = useState<Record<string, boolean>>({});

  const laden = useCallback(() => api<Antwort>('/api/projekte').then(setD).catch((e) => setToast((e as Error).message, 'err')), [setToast]);
  useEffect(() => { laden(); }, [laden]);
  useEffect(() => { if (new URLSearchParams(window.location.search).get('neu') === '1') { window.history.replaceState(null, '', '/projekte'); setBlatt({ art: 'neu' }); } }, []);

  const aktive = d?.projekte.filter((p) => p.status === 'aktiv') ?? [];
  const voll = aktive.length >= GRENZE;
  const gruppe = (s: string) => d?.projekte.filter((p) => p.status === s) ?? [];

  async function tun(fn: () => Promise<unknown>, ok?: string) {
    setBusy(true);
    try { await fn(); if (ok) setToast(ok, 'ok'); await laden(); return true; }
    catch (e) { setToast((e as Error).message, 'err'); return false; }
    finally { setBusy(false); }
  }
  const patch = (id: number, body: Record<string, unknown>) => api(`/api/projekte/${id}`, { method: 'PATCH', body: JSON.stringify(body) });

  async function anlegen() {
    if (neu.name.trim().length < 2) return;
    if (voll) {
      // Erst geparkt anlegen, dann tauschen: so geht nie ein viertes durch
      await tun(async () => {
        const r = await api<{ id: number }>('/api/projekte', { method: 'POST', body: JSON.stringify({ aktion: 'neu', ...neu, aktiv: false }) });
        setBlatt({ art: 'tausch', neuId: r.id, name: neu.name.trim() }); setRaus(null); setWohin('geparkt');
      });
      setNeu(LEER);
      return;
    }
    if (await tun(() => api('/api/projekte', { method: 'POST', body: JSON.stringify({ aktion: 'neu', ...neu }) }), 'Projekt ist aktiv')) { setBlatt(null); setNeu(LEER); }
  }
  async function aktivieren(p: Projekt) {
    if (voll) { setBlatt({ art: 'tausch', neuId: p.id, name: p.name }); setRaus(null); setWohin('geparkt'); return; }
    await tun(() => patch(p.id, { status: 'aktiv' }), `„${p.name}“ ist aktiv`);
  }
  async function tauschen() {
    if (blatt?.art !== 'tausch' || raus === null) return;
    const b = blatt;
    if (await tun(async () => {
      if (wohin === 'abgegeben' && an.trim()) await patch(raus, { abgegebenAn: an.trim() });
      await api('/api/projekte', { method: 'POST', body: JSON.stringify({ aktion: 'tausch', neuId: b.neuId, rausId: raus, wohin }) });
    }, `„${b.name}“ ist aktiv`)) { setBlatt(null); setAn(''); }
  }
  async function abgeben() {
    if (blatt?.art !== 'abgeben') return;
    const p = blatt.p;
    if (await tun(async () => { await patch(p.id, { abgegebenAn: an.trim(), status: 'abgegeben', achtzigGefragt: true }); }, `„${p.name}“ ist abgegeben. Die Aufgaben liegen unter Delegieren.`)) { setBlatt(null); setAn(''); }
  }
  async function fertigMachen(p: Projekt) {
    if (await tun(() => patch(p.id, { status: 'fertig' }))) setFertig(p.name);
  }
  async function vorschlagHolen() {
    setBusy(true);
    try { const r = await api<{ kandidaten: Kandidat[]; drei: number[] }>('/api/projekte', { method: 'POST', body: JSON.stringify({ aktion: 'vorschlag' }) }); setVorschlag({ k: r.kandidaten, wahl: r.drei }); }
    catch (e) { setToast((e as Error).message, 'err'); }
    finally { setBusy(false); }
  }
  async function vorschlagUebernehmen() {
    if (!vorschlag) return;
    const v = vorschlag;
    if (await tun(async () => {
      for (const n of v.wahl.slice(0, GRENZE)) {
        const k = v.k[n];
        await api('/api/projekte', { method: 'POST', body: JSON.stringify({ aktion: 'neu', name: k.titel, schritt: k.schritt, stunden: 4, itemId: k.itemId }) });
      }
    }, 'Projekte sind aktiv')) setVorschlag(null);
  }

  const karte = (p: Projekt, i: number) => {
    const anteil = Math.min(1, p.minWoche / Math.max(1, p.stunden * 60));
    const s = schritt[p.id];
    return (
      <article key={p.id} className="pj-karte" style={{ '--pj': PROJEKT_FARBE[i % 3] } as React.CSSProperties} aria-label={p.name}>
        <div className="pj-kopf"><b>{p.name}</b><span>{PROJEKT_BEREICH_NAME[p.bereich]}</span></div>
        <div className="pj-stunden" role="img" aria-label={`${dauer(p.minWoche)} von ${p.stunden} Stunden diese Woche`}>
          <span className="pj-balken"><i style={{ width: `${anteil * 100}%` }} /></span>
          <span className="pj-zahl">{dauer(p.minWoche)} / {String(p.stunden).replace('.', ',')} h</span>
        </div>
        {s === undefined
          ? <button type="button" className="pj-schritt" onClick={() => setSchritt({ ...schritt, [p.id]: p.schritt })}><span className="muted">Nächster Schritt:</span> {p.schritt || <i className="muted">noch keiner</i>}</button>
          : <form className="pj-schritt-feld" onSubmit={(e) => { e.preventDefault(); tun(() => patch(p.id, { schritt: s })).then(() => { const x = { ...schritt }; delete x[p.id]; setSchritt(x); }); }}>
              <input aria-label="Nächster Schritt" value={s} maxLength={140} autoFocus onChange={(e) => setSchritt({ ...schritt, [p.id]: e.target.value })} />
              <button type="submit" className="chipbtn" disabled={busy}>Sichern</button>
            </form>}
        {achtzigFaellig(p) ? (
          <div className="pj-achtzig" role="group" aria-label="Wer macht das fertig?">
            <span>Du schätzt {p.prozent} % fertig. Wer macht den Rest?</span>
            <div className="fb-opts">
              <button type="button" className="fb-chip" disabled={busy} onClick={() => tun(() => patch(p.id, { achtzigGefragt: true }), 'Dann ran. Der nächste Schritt steht oben.')}>Ich</button>
              <button type="button" className="fb-chip" disabled={busy} onClick={() => { setBlatt({ art: 'abgeben', p }); setAn(''); }}>Jemand anderes</button>
              <button type="button" className="fb-chip" disabled={busy} onClick={() => tun(() => patch(p.id, { achtzigGefragt: true }), 'Bleibt bewusst so.')}>Bewusst so lassen</button>
            </div>
          </div>
        ) : null}
        <div className="pj-aktionen">
          <button type="button" className="chipbtn" disabled={busy} onClick={() => tun(() => patch(p.id, { status: 'geparkt' }), `„${p.name}“ ist geparkt`)}>Parken</button>
          <button type="button" className="chipbtn" disabled={busy} onClick={() => { setBlatt({ art: 'abgeben', p }); setAn(''); }}>Abgeben</button>
          <button type="button" className="chipbtn set" disabled={busy} onClick={() => fertigMachen(p)}>{Icon.check} Fertig</button>
        </div>
      </article>
    );
  };

  const liste = (s: 'geparkt' | 'abgegeben' | 'fertig', titel: string) => {
    const ps = gruppe(s);
    if (!ps.length) return null;
    return (
      <section className="gsec">
        <button type="button" className="pj-gruppe" aria-expanded={!!offen[s]} onClick={() => setOffen({ ...offen, [s]: !offen[s] })}>
          <span>{titel} · {ps.length}</span>{Icon.chevronRight}
        </button>
        {offen[s] ? (
          <div className="group pad pj-liste">
            {ps.map((p) => (
              <div key={p.id} className="pj-zeile">
                <span>{p.name}{s === 'abgegeben' && p.abgegebenAn ? <small className="muted"> · an {p.abgegebenAn}</small> : null}{s === 'fertig' && p.fertigAm ? <small className="muted"> · {p.fertigAm.split('-').reverse().slice(0, 2).join('.')}.</small> : null}</span>
                {s !== 'fertig' ? <button type="button" className="chipbtn" disabled={busy} onClick={() => aktivieren(p)}>Aktivieren</button> : null}
              </div>
            ))}
          </div>
        ) : null}
      </section>
    );
  };

  return (
    <main className="wrap">
      <TopBar title="Plan" profil />
      <header className="head">
        <span className="eyebrow">{d ? `${aktive.length} von ${GRENZE} aktiv` : '…'}</span>
        <h1 className="title">Plan<i>.</i></h1>
      </header>
      <PlanUmschalter an="projekte" />

      {!d ? <p className="loading">Lädt …</p> : (
        <>
          {d.kandidaten.length && !d.projekte.length ? (
            <section className="gsec" aria-label="Vorschläge">
              <h2 className="glabel">Deine ersten drei Projekte</h2>
              <div className="group pad pj-vorschlag">
                {!vorschlag ? (
                  <>
                    <p className="small muted">Life kennt {d.kandidaten.length} mögliche Projekte aus deinen Einträgen und der Challenge. Claude wählt die drei, die deinen Engpass am meisten verkleinern. Du bestätigst per Haken.</p>
                    <button type="button" className="btn primary" disabled={busy} onClick={vorschlagHolen}>{busy ? 'Claude wählt …' : 'Aus dem Engpass ableiten'}</button>
                  </>
                ) : (
                  <>
                    <div className="fb-opts stack" role="group" aria-label="Projekte wählen">
                      {vorschlag.k.map((k, n) => {
                        const an = vorschlag.wahl.includes(n);
                        return <button key={n} type="button" className="fb-chip left" aria-pressed={an} disabled={!an && vorschlag.wahl.length >= GRENZE}
                          onClick={() => setVorschlag({ ...vorschlag, wahl: an ? vorschlag.wahl.filter((x) => x !== n) : [...vorschlag.wahl, n] })}>{an ? '✓ ' : ''}{k.titel}</button>;
                      })}
                    </div>
                    <button type="button" className="btn primary wide" disabled={busy || !vorschlag.wahl.length} onClick={vorschlagUebernehmen}>{vorschlag.wahl.length} {vorschlag.wahl.length === 1 ? 'Projekt' : 'Projekte'} aktiv machen</button>
                  </>
                )}
              </div>
            </section>
          ) : null}

          <section className="gsec" aria-label="Aktive Projekte">
            <h2 className="glabel">Aktiv</h2>
            {aktive.length ? <div className="pj-karten">{aktive.map(karte)}</div> : <div className="group pad"><p className="small muted">Noch kein Projekt aktiv. Leg eines an oder lass Claude drei vorschlagen.</p></div>}
            <button type="button" className="btn wide" onClick={() => { setNeu(LEER); setBlatt({ art: 'neu' }); }}>{Icon.plus} Neues Projekt{voll ? ' (nur per Tausch)' : ''}</button>
          </section>

          {liste('geparkt', 'Geparkt')}
          {liste('abgegeben', 'Abgegeben')}
          {liste('fertig', 'Fertig')}
          <Link href="/woche/parkplatz" className="pj-gruppe"><span>Irgendwann{d.reif.length ? ` · ${d.reif.length} ${d.reif.length === 1 ? 'Idee ist' : 'Ideen sind'} reif` : ''}</span>{Icon.chevronRight}</Link>
        </>
      )}

      {blatt ? <button type="button" className="blatt-scrim" aria-label="Schließen" onClick={() => setBlatt(null)} /> : null}
      {blatt?.art === 'neu' ? (
        <div className="blatt" role="dialog" aria-modal="true" aria-label="Neues Projekt">
          <span className="blatt-griff" />
          <h2 className="blatt-titel">Neues Projekt</h2>
          {voll ? <p className="small muted">Drei Projekte sind aktiv. Nach dem Anlegen wählst du, welches Platz macht.</p> : null}
          <div className="field"><label htmlFor="pj-name">Name</label><input id="pj-name" value={neu.name} maxLength={60} onChange={(e) => setNeu({ ...neu, name: e.target.value })} /></div>
          <span className="fb-frage">Bereich</span>
          <div className="fb-opts">{PROJEKT_BEREICHE.map((b) => <button key={b} type="button" className="fb-chip" aria-checked={neu.bereich === b} role="radio" onClick={() => setNeu({ ...neu, bereich: b })}>{PROJEKT_BEREICH_NAME[b]}</button>)}</div>
          <span className="fb-frage">Stunden pro Woche</span>
          <div className="fb-opts">{STUNDEN.map((h) => <button key={h} type="button" className="fb-chip" aria-checked={neu.stunden === h} role="radio" onClick={() => setNeu({ ...neu, stunden: h })}>{h}</button>)}</div>
          <div className="field"><label htmlFor="pj-schritt">Nächster Schritt (frei)</label><input id="pj-schritt" value={neu.schritt} maxLength={140} onChange={(e) => setNeu({ ...neu, schritt: e.target.value })} /></div>
          <button type="button" className="btn primary wide" disabled={busy || neu.name.trim().length < 2} onClick={anlegen}>{voll ? 'Anlegen und tauschen' : 'Projekt anlegen'}</button>
        </div>
      ) : null}
      {blatt?.art === 'tausch' ? (
        <div className="blatt" role="dialog" aria-modal="true" aria-label="Tauschen">
          <span className="blatt-griff" />
          <h2 className="blatt-titel">Was macht Platz für „{blatt.name}“?</h2>
          <p className="small muted">Drei Projekte sind die Grenze. Wähl eines, das geht.</p>
          <div className="fb-opts stack" role="radiogroup" aria-label="Aktives Projekt">
            {aktive.map((p) => <button key={p.id} type="button" role="radio" aria-checked={raus === p.id} className="fb-chip left" onClick={() => setRaus(p.id)}>{p.name}</button>)}
          </div>
          <div className="fb-opts" role="radiogroup" aria-label="Wohin">
            <button type="button" role="radio" aria-checked={wohin === 'geparkt'} className="fb-chip" onClick={() => setWohin('geparkt')}>Parken</button>
            <button type="button" role="radio" aria-checked={wohin === 'abgegeben'} className="fb-chip" onClick={() => setWohin('abgegeben')}>Abgeben</button>
          </div>
          {wohin === 'abgegeben' ? <AnWen team={d?.team ?? []} an={an} setAn={setAn} /> : null}
          <button type="button" className="btn primary wide" disabled={busy || raus === null} onClick={tauschen}>Tauschen</button>
          <button type="button" className="linkbtn" onClick={() => { setBlatt(null); setToast(`„${blatt.name}“ wartet unter Geparkt.`); }}>Erst mal parken</button>
        </div>
      ) : null}
      {blatt?.art === 'abgeben' ? (
        <div className="blatt" role="dialog" aria-modal="true" aria-label="Abgeben">
          <span className="blatt-griff" />
          <h2 className="blatt-titel">Wer macht „{blatt.p.name}“ fertig?</h2>
          <AnWen team={d?.team ?? []} an={an} setAn={setAn} />
          <button type="button" className="btn primary wide" disabled={busy} onClick={abgeben}>Abgeben</button>
        </div>
      ) : null}
      {fertig ? <ProjektFertig name={fertig} onZu={() => setFertig(null)} /> : null}
      {toast}
      <TabBar />
    </main>
  );
}

/** Abgeben an jemanden aus dem Team (Einstellungen) oder mit eigenen Worten. */
function AnWen({ team, an, setAn }: { team: string[]; an: string; setAn: (s: string) => void }) {
  return (
    <>
      {team.length ? <div className="fb-opts" role="radiogroup" aria-label="An wen">{team.map((t) => <button key={t} type="button" role="radio" aria-checked={an === t} className="fb-chip" onClick={() => setAn(t)}>{t}</button>)}</div> : null}
      <div className="field"><label htmlFor="pj-an">{team.length ? 'Oder in eigenen Worten' : 'An wen? (Team trägst du unter Einstellungen ein)'}</label><input id="pj-an" value={an} maxLength={60} onChange={(e) => setAn(e.target.value)} /></div>
    </>
  );
}
