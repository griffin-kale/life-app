'use client';
import { useCallback, useEffect, useRef, useState } from 'react';
import { api } from './ui';
import type { Projekt } from '@/lib/projekte';
import { GRENZE, PROZENT, STUNDEN, dauer } from '@/lib/projekte-regeln';
import { PROJEKT_FARBE, ProjektFertig } from './projekt-teile';

type Antwort = { projekte: Projekt[]; reif: { id: string; titel: string }[]; team: string[] };
const WEGE: [string, string][] = [['aktiv', 'Weiter'], ['geparkt', 'Parken'], ['abgegeben', 'Abgeben'], ['fertig', 'Fertig']];

/**
 * Projekt-Check im Wochenrückblick (Weniger gleichzeitig, Stufe 3): Projektstunden der letzten Woche gegen das Ziel,
 * pro aktivem Projekt eine Frage (Weiter, Parken, Abgeben, Fertig), Stunden für die nächste Woche, geschätzter Fortschritt.
 * Danach die Ideen aus „Irgendwann“, deren 72 Stunden um sind. Jede Wahl gilt sofort.
 */
export function ProjektCheck({ onFehler }: { onFehler: (m: string) => void }) {
  const [d, setD] = useState<Antwort | null>(null);
  const [wahl, setWahl] = useState<Record<number, string>>({});
  const [ideen, setIdeen] = useState<Record<string, string>>({});
  const [fertig, setFertig] = useState<string | null>(null);
  // Fehler über eine Referenz, damit eine neue Funktion des Elternteils kein neues Laden auslöst
  const fehler = useRef(onFehler); fehler.current = onFehler;
  const laden = useCallback(() => api<Antwort>('/api/projekte').then(setD).catch((e) => fehler.current((e as Error).message)), []);
  useEffect(() => { laden(); }, [laden]);
  if (!d) return <p className="loading">Lädt …</p>;
  const aktive = d.projekte.filter((p) => p.status === 'aktiv' || wahl[p.id]);
  const nochAktiv = d.projekte.filter((p) => p.status === 'aktiv').length;
  const summe = aktive.reduce((a, p) => a + p.minVorwoche, 0);
  const ziel = aktive.reduce((a, p) => a + p.stunden * 60, 0);

  async function patch(p: Projekt, body: Record<string, unknown>) {
    try { await api(`/api/projekte/${p.id}`, { method: 'PATCH', body: JSON.stringify(body) }); await laden(); return true; }
    catch (e) { onFehler((e as Error).message); return false; }
  }
  async function status(p: Projekt, s: string) {
    if (await patch(p, { status: s })) { setWahl({ ...wahl, [p.id]: s }); if (s === 'fertig') setFertig(p.name); }
  }
  async function idee(id: string, titel: string, wohin: 'projekt' | 'warten' | 'streichen') {
    try {
      if (wohin === 'projekt') await api('/api/projekte', { method: 'POST', body: JSON.stringify({ aktion: 'neu', name: titel.slice(0, 60), itemId: id }) });
      else await api('/api/projekte', { method: 'POST', body: JSON.stringify({ aktion: 'idee', id, wohin }) });
      setIdeen({ ...ideen, [id]: wohin });
    } catch (e) { onFehler((e as Error).message); }
  }

  return (
    <div className="ws-seite">
      <h2 className="ws-titel">Projekte</h2>
      {aktive.length ? (
        <>
          <p className="muted small">Letzte Woche: {dauer(summe)} Projektzeit von {dauer(ziel)}. Nebenbei zählt nicht.</p>
          <div className="pj-check-stunden">
            {aktive.map((p, i) => (
              <div key={p.id} className="pj-stunden" style={{ '--pj': PROJEKT_FARBE[i % 3] } as React.CSSProperties}>
                <span className="pj-check-name">{p.name}</span>
                <span className="pj-balken"><i style={{ width: `${Math.min(1, p.minVorwoche / Math.max(1, p.stunden * 60)) * 100}%` }} /></span>
                <span className="pj-zahl">{dauer(p.minVorwoche)} / {String(p.stunden).replace('.', ',')} h</span>
              </div>
            ))}
          </div>
          {aktive.map((p) => (
            <div key={p.id} className="fb-q">
              <span className="fb-frage">{p.name}: Wie geht es weiter?</span>
              <div className="fb-opts" role="radiogroup" aria-label={`${p.name}: wie weiter`}>
                {WEGE.map(([k, l]) => <button key={k} type="button" role="radio" aria-checked={(wahl[p.id] ?? (p.status === 'aktiv' ? '' : p.status)) === k} className="fb-chip" onClick={() => status(p, k)}>{l}</button>)}
              </div>
              {(wahl[p.id] ?? 'aktiv') === 'aktiv' && p.status === 'aktiv' ? (
                <>
                  <span className="small muted">Stunden nächste Woche</span>
                  <div className="fb-opts" role="radiogroup" aria-label={`${p.name}: Stunden`}>
                    {STUNDEN.map((h) => <button key={h} type="button" role="radio" aria-checked={p.stunden === h} className="fb-chip" onClick={() => patch(p, { stunden: h })}>{h}</button>)}
                  </div>
                  <span className="small muted">Wie weit ist es, geschätzt?</span>
                  <div className="fb-opts" role="radiogroup" aria-label={`${p.name}: Fortschritt`}>
                    {PROZENT.map((z) => <button key={z} type="button" role="radio" aria-checked={p.prozent === z} className="fb-chip" onClick={() => patch(p, { prozent: z })}>{z} %</button>)}
                  </div>
                </>
              ) : null}
            </div>
          ))}
        </>
      ) : <p className="muted small">Kein Projekt aktiv. Unter Plan → Projekte legst du bis zu drei an.</p>}

      {d.reif.length ? (
        <>
          <span className="fb-frage">Reife Ideen aus Irgendwann</span>
          <p className="muted small">Ihre 72 Stunden sind um. Ein Projekt wird eine Idee nur, wenn ein Platz frei ist.</p>
          {d.reif.map((i) => (
            <div key={i.id} className="fb-q">
              <span>{i.titel}</span>
              {ideen[i.id] ? <span className="small muted">{ideen[i.id] === 'projekt' ? 'Ist jetzt ein Projekt.' : ideen[i.id] === 'warten' ? 'Wartet eine Woche.' : 'Gestrichen.'}</span> : (
                <div className="fb-opts">
                  <button type="button" className="fb-chip" disabled={nochAktiv >= GRENZE} onClick={() => idee(i.id, i.titel, 'projekt')}>{nochAktiv >= GRENZE ? 'Kein Platz frei' : 'Projekt'}</button>
                  <button type="button" className="fb-chip" onClick={() => idee(i.id, i.titel, 'warten')}>Weiter warten</button>
                  <button type="button" className="fb-chip" onClick={() => idee(i.id, i.titel, 'streichen')}>Streichen</button>
                </div>
              )}
            </div>
          ))}
        </>
      ) : null}
      {fertig ? <ProjektFertig name={fertig} onZu={() => setFertig(null)} /> : null}
    </div>
  );
}
