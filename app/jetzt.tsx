'use client';
import Link from 'next/link';
import { useEffect, useRef, useState } from 'react';
import { Icon, api, fTime, taskTitle, type FokusBlock, type Item } from './ui';
import { EnergieChips, WennChip } from './wenn';
import { PROJEKT_FARBE } from './projekt-teile';
import { FOKUS_LANG_MIN, dauer, stoppuhrSek, uhrLang, warteschlange } from '@/lib/projekte-regeln';

type P = { id: number; name: string; stunden: number; minWoche: number };
/** Stunden mit einer Nachkommastelle: „1,5“, „0“. */
const stunden = (min: number) => String(Math.round(min / 6) / 10).replace('.', ',');
const farbe = (aktive: number[], id: number | null | undefined) => { const i = id ? aktive.indexOf(id) : -1; return i >= 0 ? PROJEKT_FARBE[i % 3] : 'var(--faint)'; };
const ruhig = () => typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

/** Sekundentakt mit der Uhr des Servers, damit die Stoppuhr auch nach dem Schlafen des iPhones stimmt. */
function useUhr(server: number | undefined, an: boolean): number {
  const [versatz, setVersatz] = useState(0);
  const [jetzt, setJetzt] = useState(() => Date.now());
  useEffect(() => { if (server) setVersatz(server - Date.now()); }, [server]);
  useEffect(() => { if (!an) return; const t = setInterval(() => setJetzt(Date.now()), 1000); return () => clearInterval(t); }, [an]);
  return jetzt + versatz;
}

/** Die Paraphe, die beim Abzeichnen mit Tinte gezogen wird (0.35, Richtung H). */
const PARAPHE = 'M6 46 C 14 18, 26 10, 24 30 C 22 46, 30 50, 38 34 C 44 22, 50 22, 50 34 C 50 44, 58 44, 66 30 C 72 20, 80 18, 82 30 C 84 40, 96 40, 112 26 C 120 19, 132 17, 144 20';
const feder = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M4 20c3-1 5-2 7-4l8.5-8.5a2.1 2.1 0 0 0-3-3L8 13c-2 2-3 4-4 7z" /><path d="M14.5 6.5l3 3" /></svg>;
const mehr = <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><circle cx="6" cy="12" r="1.5" /><circle cx="12" cy="12" r="1.5" /><circle cx="18" cy="12" r="1.5" /></svg>;
const sonne = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" aria-hidden="true"><circle cx="12" cy="12" r="4" /><path d="M12 3v2M12 19v2M3 12h2M19 12h2M5.6 5.6l1.4 1.4M17 17l1.4 1.4M5.6 18.4L7 17M17 7l1.4-1.4" /></svg>;
const mond = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M19 14.5A7.5 7.5 0 0 1 9.5 5a7.5 7.5 0 1 0 9.5 9.5z" /></svg>;

/**
 * Heute, Richtung H „Eine Fläche“ (0.35, Peter 4.12.2026): Ebene 1 zeigt Projekt, Aufgabe, Zeit und einen Knopf.
 * Abzeichnen zieht eine Paraphe, dann kommt die nächste aus der Warteschlange (Projektaufgaben zuerst, dann Nebenbei).
 * Niklas Steenfatt: nur die Aufgabe sichtbar, die gerade dran ist; Zeit messen; „es dauert, so lange es dauert“.
 */
export function JetztKarte({ jetzt, projekte, block, server, laeuft, sortiertAm, onNeuLaden, onSpaeter, onWenn, onFehler, onNeuSortieren }: {
  jetzt: Item[]; projekte: P[]; block: FokusBlock | null; server: number | undefined; laeuft: boolean; sortiertAm: string | null;
  onNeuLaden: () => Promise<unknown>; onSpaeter: (it: Item) => void; onWenn: (it: Item, w: string) => void; onFehler: (m: string) => void; onNeuSortieren: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [menue, setMenue] = useState(false);
  const [zieht, setZieht] = useState(false);
  useEffect(() => {
    if (!menue) return;
    const f = (e: KeyboardEvent) => { if (e.key === 'Escape') setMenue(false); };
    window.addEventListener('keydown', f);
    return () => window.removeEventListener('keydown', f);
  }, [menue]);
  const [fertigText, setFertigText] = useState<string | null>(null);
  const uhrLaeuft = !!block?.stoppuhr && !block.pausiert;
  const now = useUhr(server, uhrLaeuft);
  const aktive = projekte.map((p) => p.id);
  const schlange = warteschlange(jetzt.filter((i) => i.status !== 'erledigt'), aktive, block?.stoppuhr ? block.itemId : null);
  const eins = schlange[0] ?? null;
  const meinBlock = block?.stoppuhr && eins && block.itemId === eins.id ? block : null;
  const fremderBlock = block && !meinBlock ? block : null;
  const sek = meinBlock ? stoppuhrSek(meinBlock, now) : 0;
  const projekt = eins?.projekt_id ? projekte.find((p) => p.id === eins.projekt_id) ?? null : null;
  useEffect(() => { if (!fertigText) return; const t = setTimeout(() => setFertigText(null), 4000); return () => clearTimeout(t); }, [fertigText]);

  async function fokus(body: Record<string, unknown>) {
    setBusy(true);
    try { return await api<{ minuten?: number }>('/api/fokus', { method: 'POST', body: JSON.stringify(body) }); }
    catch (e) { onFehler((e as Error).message); return null; }
    finally { await onNeuLaden().catch(() => {}); setBusy(false); }
  }
  /** Die Paraphe läuft, während Life speichert. Erst wenn beides fertig ist, kommt die nächste Aufgabe. */
  async function abzeichnen() {
    if (!eins || busy) return;
    const titel = taskTitle(eins);
    setBusy(true);
    if (!ruhig()) { setZieht(true); try { navigator.vibrate?.(10); } catch { /* iOS kennt kein vibrate */ } }
    const warten = new Promise((r) => setTimeout(r, ruhig() ? 0 : 700));
    try {
      if (meinBlock) {
        const r = await api<{ minuten?: number }>('/api/fokus', { method: 'POST', body: JSON.stringify({ aktion: 'uhr-ende', id: meinBlock.id, erledigt: true }) });
        setFertigText(`${titel} abgezeichnet · ${dauer(r.minuten ?? 0)}`);
      } else {
        await api(`/api/items/${eins.id}`, { method: 'PATCH', body: JSON.stringify({ erledigt: true }) });
        setFertigText(`${titel} abgezeichnet`);
      }
      await warten;
    } catch (e) { onFehler((e as Error).message); }
    finally { await onNeuLaden().catch(() => {}); setZieht(false); setBusy(false); }
  }

  const zustand = meinBlock?.pausiert ? 'Pause' : meinBlock ? 'läuft' : '';
  return (
    <section className="jz" aria-label="Jetzt">
      <p className="sr-only jz-geschafft" role="status">{fertigText ?? ''}</p>
      {eins ? (
        <div className={'jz-karte' + (meinBlock ? ' laeuft' : '') + (zieht ? ' zieht' : '')} style={{ '--pj': farbe(aktive, eins.projekt_id) } as React.CSSProperties}>
          <div className="jz-kopf"><i aria-hidden="true" />{projekt ? projekt.name : 'Nebenbei'}</div>
          <h2 className="jz-titel"><Link href={`/eintrag/${eins.id}`}>{taskTitle(eins)}</Link></h2>
          {eins.wenn ? <p className="es-wenn">{eins.wenn}</p> : null}
          <p className="jz-zeit">
            <span className="jz-uhr" aria-label={meinBlock ? `Stoppuhr ${uhrLang(sek)}` : 'Stoppuhr steht'}>{uhrLang(sek)}</span>
            {zustand ? <span className="jz-sub">{zustand}</span> : null}
          </p>
          {meinBlock && sek >= FOKUS_LANG_MIN * 60 && !meinBlock.pausiert ? <p className="jz-hinweis">Seit {dauer(sek / 60)} am Stück. Zeit für eine Pause.</p> : null}
          {fremderBlock ? <p className="jz-hinweis">Ein Fokusblock läuft schon. <Link href="/fokus">Zum Fokus</Link></p> : null}
          <div className="jz-knoepfe">
            {meinBlock && !meinBlock.pausiert ? <>
              <button type="button" className="jz-haupt" disabled={busy} onClick={abzeichnen}>{feder}Abzeichnen</button>
              <button type="button" className="jz-quadrat" disabled={busy} aria-label="Pause" onClick={() => fokus({ aktion: 'uhr-pause', id: meinBlock.id, pause: true })}>{Icon.pause}</button>
            </> : <>
              {meinBlock
                ? <button type="button" className="jz-haupt" disabled={busy} onClick={() => fokus({ aktion: 'uhr-pause', id: meinBlock.id, pause: false })}>{Icon.play}Weiter</button>
                : <button type="button" className="jz-haupt" disabled={busy || !!fremderBlock} onClick={() => fokus({ aktion: 'uhr-start', itemId: eins.id })}>{Icon.play}Beginnen</button>}
              <button type="button" className="jz-quadrat" disabled={busy} aria-label="Abzeichnen" onClick={abzeichnen}>{feder}</button>
            </>}
            <button type="button" className="jz-quadrat still" aria-label="Mehr zu dieser Aufgabe" aria-haspopup="dialog" onClick={() => setMenue(true)}>{mehr}</button>
          </div>
          <svg className="jz-paraphe" viewBox="0 0 150 60" aria-hidden="true"><path d={PARAPHE} /></svg>
        </div>
      ) : (
        <div className="jz-karte leer">
          {laeuft ? <p className="note working">Claude legt die Reihenfolge für heute fest …</p>
            : <><h2 className="jz-titel">{jetzt.length ? 'Alles abgezeichnet' : 'Für heute ist nichts gesetzt'}</h2><button type="button" className="linkbtn" onClick={onNeuSortieren}>Neu sortieren</button></>}
        </div>
      )}

      {menue && eins ? <>
        <button type="button" className="blatt-scrim" aria-label="Schließen" onClick={() => setMenue(false)} />
        <div className="blatt es-blatt" role="dialog" aria-modal="true" aria-label="Mehr zu dieser Aufgabe">
          <span className="blatt-griff" aria-hidden="true" />
          <h2 className="blatt-titel">{taskTitle(eins)}</h2>
          <div className="es-aktionen">
            {!meinBlock ? <button type="button" className="chipbtn" onClick={() => { setMenue(false); onSpaeter(eins); }}>Nicht heute</button> : null}
            <WennChip aufgabe={taskTitle(eins)} wert={eins.wenn} onSetzen={(w) => onWenn(eins, w)} />
            {!block ? <Link href={`/fokus?item=${eins.id}`} className="chipbtn">{Icon.play}Fokusblock mit Musik</Link> : null}
          </div>
          <p className="gnote flush">
            {laeuft ? <span className="working">Claude sortiert …</span> : sortiertAm ? `Sortiert um ${fTime(sortiertAm)}` : 'Noch nicht sortiert'}
            {' · '}<button type="button" className="linkbtn" onClick={() => { setMenue(false); onNeuSortieren(); }} disabled={laeuft}>Neu sortieren</button>
          </p>
        </div>
      </> : null}
    </section>
  );
}

/** Morgen- oder Abend-Check-in steht auf Ebene 1 an der Stelle der Aufgabe, bis er gemacht ist oder Peter „Später“ wählt. */
export function CheckinJetzt({ art, onSpaeter }: { art: 'morgen' | 'abend'; onSpaeter: () => void }) {
  const m = art === 'morgen';
  return (
    <section className="jz" aria-label="Check-in">
      <div className="jz-karte">
        <div className="jz-kopf jz-kopf-ico">{m ? sonne : mond}{m ? 'Morgen-Check-in' : 'Abend-Check-in'}</div>
        <h2 className="jz-titel">{m ? 'Zwei Minuten für den Tag' : 'Zwei Minuten, dann ist der Tag zu'}</h2>
        <p className="jz-sub jz-sub-satz">{m ? 'Danach steht die Reihenfolge' : 'Abzeichnen, Offenes verteilen, ein Wort zum Tag'}</p>
        <div className="jz-knoepfe">
          <Link href={m ? '/morgen' : '/abschluss'} className="jz-haupt">{Icon.play}Beginnen</Link>
          <button type="button" className="jz-quadrat still jz-text" onClick={onSpaeter}>Später</button>
        </div>
      </div>
    </section>
  );
}

/** Eine Zeile am Fuß des Blatts, die an Ort und Stelle aufklappt. Zu ist der Inhalt aus der Tab-Reihenfolge. */
function Zeile({ id, offen, onTipp, ico, titel, wert, children }: {
  id: string; offen: string | null; onTipp: (id: string) => void; ico: React.ReactNode; titel: React.ReactNode; wert?: React.ReactNode; children: React.ReactNode;
}) {
  const auf = offen === id;
  return (
    <div className={'hz-zeile' + (auf ? ' auf' : '')}>
      <button type="button" className="hz-knopf" aria-expanded={auf} aria-controls={`hz-${id}`} onClick={() => onTipp(id)}>
        <span className="hz-ico" aria-hidden="true">{ico}</span><span className="hz-titel">{titel}</span>
        {wert ? <span className="hz-wert">{wert}</span> : null}
        <svg className="hz-pfeil" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M6 9l6 6 6-6" /></svg>
      </button>
      <div className="hz-klappe" id={`hz-${id}`} inert={!auf}><div><div className="hz-inhalt">{children}</div></div></div>
    </div>
  );
}

const icoDanach = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round"><path d="M5 12h12M13 7l5 5-5 5" /></svg>;
const icoTag = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round"><path d="M4 20h16M7 20v-6M12 20V9M17 20v-9" /></svg>;
const icoCoach = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinejoin="round"><path d="M5 18.5V7a3 3 0 0 1 3-3h8a3 3 0 0 1 3 3v6a3 3 0 0 1-3 3H8.5z" /></svg>;

/**
 * Die zweite Ebene von Heute (0.35): Danach, Dein Tag und Coach als drei Zeilen. Immer nur eine ist offen.
 * Dein Tag zeigt Erledigtes mit der echten Zeit, die drei Projekte mit ihren Wochenstunden und den Engpass.
 */
export function HeuteZeilen({ offen, onTipp, jetzt, projekte, block, erledigt, zeiten, engpass, coachHat, coach, onVor, onEnergie }: {
  offen: string | null; onTipp: (id: string) => void;
  jetzt: Item[]; projekte: P[]; block: FokusBlock | null; erledigt: Item[]; zeiten: Record<string, number>; engpass: React.ReactNode;
  coachHat: boolean; coach: React.ReactNode; onVor: (it: Item) => void; onEnergie: (it: Item, n: number) => void;
}) {
  const aktive = projekte.map((p) => p.id);
  const danach = warteschlange(jetzt.filter((i) => i.status !== 'erledigt'), aktive, block?.stoppuhr ? block.itemId : null).slice(1);
  const summe = erledigt.reduce((a, i) => a + (zeiten[i.id] ?? 0), 0);
  const gemessen = erledigt.some((i) => i.id in zeiten);
  const fest = !!block?.stoppuhr;
  return (
    <div className="hz">
      <Zeile id="danach" offen={offen} onTipp={onTipp} ico={icoDanach}
        titel={danach.length ? <>Danach <b>{taskTitle(danach[0])}</b></> : 'Danach'} wert={danach.length > 1 ? `noch ${danach.length}` : danach.length ? '' : 'nichts gesetzt'}>
        {danach.length ? (
          <ol className="jz-liste">
            {danach.map((it, n) => (
              <li key={it.id} style={{ '--pj': farbe(aktive, it.projekt_id) } as React.CSSProperties}>
                <span className="jz-nr">{n + 1}</span><span className="jz-name">{taskTitle(it)}</span>{it.projekt_id ? null : <small>Nebenbei</small>}<i aria-hidden="true" />
                {!fest ? <button type="button" className="jz-vor" aria-label={`Nach vorn: ${taskTitle(it)}`} onClick={() => onVor(it)}>{Icon.up}</button> : null}
              </li>
            ))}
          </ol>
        ) : null}
        <Link href="/woche#liste" className="hz-link">Ganze Liste {Icon.chevronRight}</Link>
      </Zeile>

      <Zeile id="tag" offen={offen} onTipp={onTipp} ico={icoTag} titel="Dein Tag"
        wert={erledigt.length ? (gemessen ? (summe < 1 ? 'unter 1 Min' : dauer(summe)) : `${erledigt.length} abgezeichnet`) : 'noch nichts'}>
        <ErledigtZeit items={erledigt} zeiten={zeiten} onEnergie={onEnergie} />
        <section className="hz-teil" aria-label="Projekte diese Woche">
          <h3 className="hz-teil-titel">Diese Woche</h3>
          {projekte.length ? (
            <ul className="hz-projekte">
              {projekte.map((p, i) => (
                <li key={p.id} style={{ '--pj': PROJEKT_FARBE[i % 3], '--anteil': `${Math.min(100, (p.minWoche / Math.max(1, p.stunden * 60)) * 100)}%` } as React.CSSProperties}>
                  <i aria-hidden="true" /><span>{p.name}</span><b>{stunden(p.minWoche)} von {String(p.stunden).replace('.', ',')} h</b>
                </li>
              ))}
            </ul>
          ) : null}
          <Link href="/projekte" className="hz-link">{projekte.length ? 'Projekte' : 'Drei Projekte festlegen'} {Icon.chevronRight}</Link>
        </section>
        {engpass}
      </Zeile>

      <Zeile id="coach" offen={offen} onTipp={onTipp} ico={icoCoach} titel="Coach"
        wert={coachHat ? <span className="hz-punkt" role="img" aria-label="Der Coach hat etwas für dich" /> : null}>
        {offen === 'coach' ? coach : null}
      </Zeile>
    </div>
  );
}

/** Done-Liste statt To-do-Liste: was heute geschafft ist, mit der echten Zeit. */
export function ErledigtZeit({ items, zeiten, onEnergie }: { items: Item[]; zeiten: Record<string, number>; onEnergie: (it: Item, n: number) => void }) {
  const [offen, setOffen] = useState<string | null>(null);
  const zeit = (m: number) => (m < 1 ? 'unter 1 Min' : dauer(m));
  return (
    <section className="hz-teil" aria-label="Erledigt heute">
      <h3 className="hz-teil-titel">Abgezeichnet <span className="li-stand">{items.length || ''}</span></h3>
      {items.length ? (
        <ul className="jz-erledigt">
          {items.map((i) => (
            <li key={i.id}>
              <button type="button" className="jz-erl-zeile" aria-expanded={offen === i.id} onClick={() => setOffen(offen === i.id ? null : i.id)}>
                <span>{taskTitle(i)}</span>{i.id in zeiten ? <b>{zeit(zeiten[i.id])}</b> : null}
              </button>
              {offen === i.id ? <EnergieChips wert={i.energie} onSetzen={(n) => onEnergie(i, n)} /> : null}
            </li>
          ))}
        </ul>
      ) : <p className="jz-leer">Was du abzeichnest, steht hier mit der echten Zeit.</p>}
    </section>
  );
}

/** Bringt eine Zeile ins Bild, wenn sie aufgeht und unten aus dem Fenster liefe. */
export function useInsBild(offen: string | null) {
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!offen) return;
    const t = setTimeout(() => ref.current?.querySelector('.hz-zeile.auf')?.scrollIntoView({ block: 'nearest', behavior: ruhig() ? 'auto' : 'smooth' }), 280);
    return () => clearTimeout(t);
  }, [offen]);
  return ref;
}
