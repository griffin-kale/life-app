'use client';
import Link from 'next/link';
import { useEffect, useState } from 'react';
import { Icon, api, fTime, taskTitle, type FokusBlock, type Item } from './ui';
import { EnergieChips, WennChip } from './wenn';
import { PROJEKT_FARBE } from './projekt-teile';
import { FOKUS_LANG_MIN, dauer, stoppuhrSek, uhrLang } from '@/lib/projekte-regeln';
import { davor, heuteHinweis, ruecken } from '@/lib/heute-regeln';

type P = { id: number; name: string; stunden: number; minWoche: number };
/** Stunden mit einer Nachkommastelle: „1,5“, „0“. */
export const stunden = (min: number) => String(Math.round(min / 6) / 10).replace('.', ',');
const farbe = (aktive: number[], id: number | null | undefined) => { const i = id ? aktive.indexOf(id) : -1; return i >= 0 ? PROJEKT_FARBE[i % 3] : 'var(--faint)'; };
const ruhig = () => typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
const tippt = (t: EventTarget | null) => { const e = t as HTMLElement | null; return !!e && (e.tagName === 'INPUT' || e.tagName === 'TEXTAREA' || e.tagName === 'SELECT' || e.isContentEditable); };

/** Sekundentakt mit der Uhr des Servers, damit die Stoppuhr auch nach dem Schlafen des iPhones stimmt. */
function useUhr(server: number | undefined, an: boolean): number {
  const [versatz, setVersatz] = useState(0);
  const [jetzt, setJetzt] = useState(() => Date.now());
  useEffect(() => { if (server) setVersatz(server - Date.now()); }, [server]);
  useEffect(() => { if (!an) return; const t = setInterval(() => setJetzt(Date.now()), 1000); return () => clearInterval(t); }, [an]);
  return jetzt + versatz;
}

/** Die Paraphe, die beim Abzeichnen im Fokus mit Tinte gezogen wird: Lifes eigener Moment. */
const PARAPHE = 'M6 46 C 14 18, 26 10, 24 30 C 22 46, 30 50, 38 34 C 44 22, 50 22, 50 34 C 50 44, 58 44, 66 30 C 72 20, 80 18, 82 30 C 84 40, 96 40, 112 26 C 120 19, 132 17, 144 20';
const haken = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M6 12.5l4 4 8-9" /></svg>;
const mehr = <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><circle cx="6" cy="12" r="1.5" /><circle cx="12" cy="12" r="1.5" /><circle cx="18" cy="12" r="1.5" /></svg>;
const zurueck = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M19 12H5M11 6l-6 6 6 6" /></svg>;

/**
 * Heute als Übersicht, Fokus als eigener Bildschirm (0.35, Peter 4.12.2026, nach dem Vergleich mit Quest).
 * Die Liste zeigt die Aufgaben des Tages als gleiche Zeilen.
 * Seit 0.37 gehört die Liste Peter: seine Aufgaben in seiner Reihenfolge (ziehen oder „…“), darunter bis zu drei Vorschläge von Claude.
 * Beginnen startet die Stoppuhr und öffnet den Fokus: Projekt, Aufgabe, große Zeit, Pause und Abzeichnen. Sonst nichts.
 * Niklas Steenfatt: nur die Aufgabe sichtbar, die gerade dran ist; Zeit messen; „es dauert, so lange es dauert“.
 */
export function HeuteListe({ jetzt, vorschlaege, projekte, block, server, laeuft, sortiertAm, rituale, onNeuLaden, onSpaeter, onWenn, onFehler, onNeuSortieren, onDazu, onReihenfolge }: {
  jetzt: Item[]; vorschlaege: Item[]; onDazu: (it: Item) => void; onReihenfolge: (ids: string[]) => void; projekte: P[]; block: FokusBlock | null; server: number | undefined; laeuft: boolean; sortiertAm: string | null;
  /** Check-ins und Wochenrückblick stehen als erste Zeilen in derselben Form */
  rituale: { href: string; name: string; dauer: string }[];
  onNeuLaden: () => Promise<unknown>; onSpaeter: (it: Item) => void; onWenn: (it: Item, w: string) => void; onFehler: (m: string) => void; onNeuSortieren: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [menue, setMenue] = useState<Item | null>(null);
  const [uebersicht, setUebersicht] = useState(false);
  const [zieht, setZieht] = useState(false);
  const [fertigText, setFertigText] = useState<string | null>(null);
  const uhr = block?.stoppuhr ? block : null;
  const now = useUhr(server, !!uhr && !uhr.pausiert);
  const aktive = projekte.map((p) => p.id);
  const schlange = jetzt.filter((i) => i.status !== 'erledigt');
  const ids = schlange.map((i) => i.id);
  const [gezogen, setGezogen] = useState<string | null>(null);
  const [ueber, setUeber] = useState<string | null>(null);
  const hinweis = heuteHinweis(schlange.length);
  const dran = uhr ? schlange.find((i) => i.id === uhr.itemId) ?? null : null;
  const sek = uhr ? stoppuhrSek(uhr, now) : 0;
  const fokusOffen = !!dran && !uebersicht;
  const name = (it: Item) => (it.projekt_id ? projekte.find((p) => p.id === it.projekt_id)?.name : null) ?? 'Nebenbei';
  useEffect(() => { if (!fertigText) return; const t = setTimeout(() => setFertigText(null), 4000); return () => clearTimeout(t); }, [fertigText]);
  useEffect(() => {
    if (!menue && !fokusOffen) return;
    const f = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && menue) setMenue(null);
      else if (fokusOffen && !tippt(e.target) && (e.key === 'Escape' || e.key === 'h' || e.key === 'H')) setUebersicht(true);
    };
    window.addEventListener('keydown', f);
    return () => window.removeEventListener('keydown', f);
  }, [menue, fokusOffen]);
  useEffect(() => {
    if (!fokusOffen) return;
    const alt = document.body.style.overflow; document.body.style.overflow = 'hidden';
    return () => { document.body.style.overflow = alt; };
  }, [fokusOffen]);

  async function fokus(body: Record<string, unknown>) {
    setBusy(true);
    try { return await api<{ minuten?: number }>('/api/fokus', { method: 'POST', body: JSON.stringify(body) }); }
    catch (e) { onFehler((e as Error).message); return null; }
    finally { await onNeuLaden().catch(() => {}); setBusy(false); }
  }
  async function beginnen(it: Item) { setUebersicht(false); await fokus({ aktion: 'uhr-start', itemId: it.id }); }
  /** Im Fokus läuft die Paraphe, während Life speichert. Erst wenn beides fertig ist, geht es zurück zur Übersicht. */
  async function abzeichnen(it: Item, mitParaphe: boolean) {
    if (busy) return;
    const titel = taskTitle(it);
    setBusy(true);
    const bewegt = mitParaphe && !ruhig();
    if (bewegt) { setZieht(true); try { navigator.vibrate?.(10); } catch { /* iOS kennt kein vibrate */ } }
    const warten = new Promise((r) => setTimeout(r, bewegt ? 750 : 0));
    try {
      if (uhr && uhr.itemId === it.id) {
        const r = await api<{ minuten?: number }>('/api/fokus', { method: 'POST', body: JSON.stringify({ aktion: 'uhr-ende', id: uhr.id, erledigt: true }) });
        setFertigText(`${titel} abgezeichnet · ${dauer(r.minuten ?? 0)}`);
      } else {
        await api(`/api/items/${it.id}`, { method: 'PATCH', body: JSON.stringify({ erledigt: true }) });
        setFertigText(`${titel} abgezeichnet`);
      }
      await warten;
    } catch (e) { onFehler((e as Error).message); }
    finally { await onNeuLaden().catch(() => {}); setZieht(false); setBusy(false); }
  }

  return (
    <>
    <section className="hl" aria-label="Aufgaben heute">
      <p className="sr-only hl-status" role="status">{fertigText ?? ''}</p>
      <ol className="hl-liste">
        {rituale.map((r) => (
          <li key={r.href}><Link href={r.href} className="az az-ritual"><span className="az-titel">{r.name}</span><span className="az-uhr">{r.dauer}</span>{Icon.chevronRight}</Link></li>
        ))}
        {schlange.map((it) => {
          const meins = uhr?.itemId === it.id ? uhr : null;
          const titel = taskTitle(it);
          return (
            <li key={it.id} className={'az' + (meins ? ' laeuft' : '') + (gezogen === it.id ? ' gezogen' : '') + (ueber === it.id && gezogen !== it.id ? ' ziel' : '')} style={{ '--pj': farbe(aktive, it.projekt_id) } as React.CSSProperties}
              draggable={schlange.length > 1}
              onDragStart={(e) => { setGezogen(it.id); e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/plain', titel); }}
              onDragOver={(e) => { if (gezogen) { e.preventDefault(); setUeber(it.id); } }}
              onDrop={(e) => { e.preventDefault(); if (gezogen) { const neu = davor(ids, gezogen, it.id); if (neu !== ids) onReihenfolge(neu); } setGezogen(null); setUeber(null); }}
              onDragEnd={() => { setGezogen(null); setUeber(null); }}>
              <div className="az-kopf">
                <button type="button" className="az-haken" disabled={busy} aria-label={`Abzeichnen: ${titel}`} onClick={() => abzeichnen(it, false)}>{haken}</button>
                <span className="az-text"><Link href={`/eintrag/${it.id}`} className="az-titel">{titel}</Link>{it.wenn ? <span className="es-wenn">{it.wenn}</span> : null}</span>
              </div>
              <div className="az-fuss">
                <span className="az-chip"><i aria-hidden="true" />{name(it)}</span>
                {meins ? <>
                  <button type="button" className="az-uhr an" aria-label={`Fokus öffnen: ${titel}`} onClick={() => setUebersicht(false)}>{uhrLang(sek)}{meins.pausiert ? ' · Pause' : ''}</button>
                  <button type="button" className="az-knopf" disabled={busy} aria-label={meins.pausiert ? `Weiter: ${titel}` : `Pause: ${titel}`} onClick={() => fokus({ aktion: 'uhr-pause', id: meins.id, pause: !meins.pausiert })}>{meins.pausiert ? Icon.play : Icon.pause}</button>
                </> : <button type="button" className="az-knopf" disabled={busy || !!block} aria-label={`Beginnen: ${titel}`} onClick={() => beginnen(it)}>{Icon.play}</button>}
                <button type="button" className="az-knopf still" aria-label={`Mehr: ${titel}`} aria-haspopup="dialog" onClick={() => setMenue(it)}>{mehr}</button>
              </div>
            </li>
          );
        })}
      </ol>
      {!schlange.length ? <div className="hl-leer"><p>Deine Liste für heute ist leer. Halt oben fest, woran du arbeitest.</p></div> : null}
      {hinweis ? <p className="hl-hinweis">{hinweis}</p> : null}
      {block && !uhr ? <p className="hl-hinweis">Ein Fokusblock läuft schon. <Link href="/fokus">Zum Fokus</Link></p> : null}

      {menue ? <>
        <button type="button" className="blatt-scrim" aria-label="Schließen" onClick={() => setMenue(null)} />
        <div className="blatt es-blatt" role="dialog" aria-modal="true" aria-label="Mehr zu dieser Aufgabe">
          <span className="blatt-griff" aria-hidden="true" />
          <h2 className="blatt-titel">{taskTitle(menue)}</h2>
          <div className="es-aktionen">
            {ids.indexOf(menue.id) > 0 ? <button type="button" className="chipbtn" onClick={() => { const id = menue.id; setMenue(null); onReihenfolge(ruecken(ids, id, -1)); }}>Nach oben</button> : null}
            {ids.indexOf(menue.id) >= 0 && ids.indexOf(menue.id) < ids.length - 1 ? <button type="button" className="chipbtn" onClick={() => { const id = menue.id; setMenue(null); onReihenfolge(ruecken(ids, id, 1)); }}>Nach unten</button> : null}
            {uhr?.itemId !== menue.id ? <button type="button" className="chipbtn" onClick={() => { const it = menue; setMenue(null); onSpaeter(it); }}>Nicht heute</button> : null}
            <WennChip aufgabe={taskTitle(menue)} wert={menue.wenn} onSetzen={(w) => onWenn(menue, w)} />
            {!block ? <Link href={`/fokus?item=${menue.id}`} className="chipbtn">{Icon.play}Fokusblock mit Musik</Link> : null}
          </div>
          <p className="gnote flush">
            {laeuft ? <span className="working">Claude sucht Vorschläge …</span> : sortiertAm ? `Vorschläge von ${fTime(sortiertAm)}` : 'Noch keine Vorschläge'}
            {' · '}<button type="button" className="linkbtn" onClick={() => { setMenue(null); onNeuSortieren(); }} disabled={laeuft}>Neue Vorschläge</button>
          </p>
        </div>
      </> : null}

      {fokusOffen && dran && uhr ? (
        <div className={'fo' + (zieht ? ' zieht' : '')} role="dialog" aria-modal="true" aria-label="Fokus" style={{ '--pj': farbe(aktive, dran.projekt_id) } as React.CSSProperties}>
          <button type="button" className="fo-zurueck" aria-label="Zur Übersicht" onClick={() => setUebersicht(true)}>{zurueck}</button>
          <div className="fo-mitte">
            <span className="fo-chip"><i aria-hidden="true" />{name(dran)}</span>
            <h2 className="fo-titel">{taskTitle(dran)}</h2>
            {dran.wenn ? <p className="fo-wenn">{dran.wenn}</p> : null}
            <div className="fo-uhr" role="timer" aria-label={`Stoppuhr ${uhrLang(sek)}`}>{uhrLang(sek)}</div>
            <p className="fo-stand">{uhr.pausiert ? 'Pause' : 'läuft'}{!uhr.pausiert && sek >= FOKUS_LANG_MIN * 60 ? ` · seit ${dauer(sek / 60)} am Stück, Zeit für eine Pause` : ''}</p>
            <div className="fo-knoepfe">
              <button type="button" className="kn" disabled={busy} onClick={() => fokus({ aktion: 'uhr-pause', id: uhr.id, pause: !uhr.pausiert })}>{uhr.pausiert ? <>{Icon.play}Weiter</> : <>{Icon.pause}Pause</>}</button>
              <button type="button" className="kn voll" disabled={busy} onClick={() => abzeichnen(dran, true)}>{haken}Abzeichnen</button>
            </div>
            <svg className="fo-paraphe" viewBox="0 0 150 60" aria-hidden="true"><path d={PARAPHE} /></svg>
          </div>
        </div>
      ) : null}
    </section>
      {vorschlaege.length ? (
        <section className="hl hl-vor" aria-label="Vorschläge von Claude">
          <h2 className="hl-label">Vorschläge von Claude</h2>
          <ul className="hl-liste">
            {vorschlaege.map((it) => (
              <li key={it.id} className="az vorschlag" style={{ '--pj': farbe(aktive, it.projekt_id) } as React.CSSProperties}>
                <div className="az-kopf"><span className="az-text"><Link href={`/eintrag/${it.id}`} className="az-titel">{taskTitle(it)}</Link></span></div>
                <div className="az-fuss"><button type="button" className="az-weg" aria-label={`Auf Heute: ${taskTitle(it)}`} onClick={() => onDazu(it)}>Auf Heute</button></div>
              </li>
            ))}
          </ul>
        </section>
      ) : laeuft ? <p className="hl-hinweis working">Claude sucht Vorschläge …</p> : null}
    </>
  );
}

/** Done-Liste statt To-do-Liste: was heute abgezeichnet ist, mit der echten Zeit, in derselben Zeilenform. */
export function ErledigtZeit({ items, zeiten, projekte, onEnergie }: { items: Item[]; zeiten: Record<string, number>; projekte: P[]; onEnergie: (it: Item, n: number) => void }) {
  const [offen, setOffen] = useState<string | null>(null);
  if (!items.length) return null;
  const aktive = projekte.map((p) => p.id);
  const zeit = (m: number) => (m < 1 ? 'unter 1 Min' : dauer(m));
  return (
    <section className="hl" aria-label="Erledigt heute">
      <h2 className="hl-label">Abgezeichnet <span className="li-stand">{items.length}</span></h2>
      <ul className="hl-liste">
        {items.map((i) => (
          <li key={i.id} className="az fertig" style={{ '--pj': farbe(aktive, i.projekt_id) } as React.CSSProperties}>
            <button type="button" className="az-erl" aria-expanded={offen === i.id} onClick={() => setOffen(offen === i.id ? null : i.id)}>
              <span className="az-titel">{taskTitle(i)}</span>{i.id in zeiten ? <span className="az-uhr">{zeit(zeiten[i.id])}</span> : null}
            </button>
            {offen === i.id ? <EnergieChips wert={i.energie} onSetzen={(n) => onEnergie(i, n)} /> : null}
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Die drei Projekte mit ihren Wochenstunden und der Engpass. Steht auf dem Mac rechts, auf dem iPhone unter der Liste. */
export function DieseWoche({ projekte, engpass }: { projekte: P[]; engpass: React.ReactNode }) {
  return (
    <section className="hw" aria-label="Projekte diese Woche">
      <h2 className="hl-label">Diese Woche</h2>
      {projekte.length ? (
        <ul className="hw-projekte">
          {projekte.map((p, i) => (
            <li key={p.id} style={{ '--pj': PROJEKT_FARBE[i % 3], '--anteil': `${Math.min(100, (p.minWoche / Math.max(1, p.stunden * 60)) * 100)}%` } as React.CSSProperties}>
              <i aria-hidden="true" /><span>{p.name}</span><b>{stunden(p.minWoche)} von {String(p.stunden).replace('.', ',')} h</b>
            </li>
          ))}
        </ul>
      ) : null}
      <Link href="/projekte" className="hw-link">{projekte.length ? 'Projekte' : 'Drei Projekte festlegen'} {Icon.chevronRight}</Link>
      {engpass}
    </section>
  );
}
