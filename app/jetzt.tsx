'use client';
import Link from 'next/link';
import { useEffect, useState } from 'react';
import { Icon, api, fTime, taskTitle, type FokusBlock, type Item } from './ui';
import { EnergieChips, WennChip } from './wenn';
import { PROJEKT_FARBE } from './projekt-teile';
import { Ring } from './ringe';
import { FOKUS_LANG_MIN, dauer, stoppuhrSek, tagesSollMin, uhrLang, warteschlange } from '@/lib/projekte-regeln';

type P = { id: number; name: string; stunden: number; minWoche: number };
/** Stunden mit einer Nachkommastelle: „1,5“, „0“. */
const stunden = (min: number) => String(Math.round(min / 6) / 10).replace('.', ',');

/** Sekundentakt mit der Uhr des Servers, damit die Stoppuhr auch nach dem Schlafen des iPhones stimmt. */
function useUhr(server: number | undefined, an: boolean): number {
  const [versatz, setVersatz] = useState(0);
  const [jetzt, setJetzt] = useState(() => Date.now());
  useEffect(() => { if (server) setVersatz(server - Date.now()); }, [server]);
  useEffect(() => { if (!an) return; const t = setInterval(() => setJetzt(Date.now()), 1000); return () => clearInterval(t); }, [an]);
  return jetzt + versatz;
}

/**
 * Heute nach Richtung B „Nur das Jetzt“ (Weniger gleichzeitig, 0.34, Peter 3.12.2026): eine Aufgabe mit Stoppuhr, Los und Fertig.
 * Fertig holt die nächste aus der Warteschlange: Projektaufgaben zuerst, dann Nebenbei. Der Rest des Tages liegt hinter „Tag“.
 * Niklas Steenfatt: nur die Aufgabe sichtbar, die gerade dran ist; Zeit messen; „es dauert, so lange es dauert“.
 */
export function JetztKarte({ jetzt, projekte, block, server, engpass, laeuft, sortiertAm, ohneTag, onNeuLaden, onSpaeter, onVor, onWenn, onFehler, onNeuSortieren }: {
  /** Mac: der Tag steht in der Mittelspalte (TagSpalte), nicht hinter „Tag“ */
  ohneTag?: boolean;
  jetzt: Item[]; projekte: P[]; block: FokusBlock | null; server: number | undefined; engpass: React.ReactNode; laeuft: boolean; sortiertAm: string | null;
  onNeuLaden: () => Promise<unknown>; onSpaeter: (it: Item) => void; onVor: (it: Item) => void; onWenn: (it: Item, w: string) => void; onFehler: (m: string) => void; onNeuSortieren: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [menue, setMenue] = useState(false);
  useEffect(() => {
    if (!menue) return;
    const f = (e: KeyboardEvent) => { if (e.key === 'Escape') setMenue(false); };
    window.addEventListener('keydown', f);
    return () => window.removeEventListener('keydown', f);
  }, [menue]);
  const [tag, setTag] = useState(false);
  const [fertigText, setFertigText] = useState<string | null>(null);
  const uhrLaeuft = !!block?.stoppuhr && !block.pausiert;
  const now = useUhr(server, uhrLaeuft);
  const aktive = projekte.map((p) => p.id);
  const offen = jetzt.filter((i) => i.status !== 'erledigt');
  const schlange = warteschlange(offen, aktive, block?.stoppuhr ? block.itemId : null);
  const eins = schlange[0] ?? null;
  const danach = schlange.slice(1);
  const meinBlock = block?.stoppuhr && eins && block.itemId === eins.id ? block : null;
  const fremderBlock = block && !meinBlock ? block : null;
  const sek = meinBlock ? stoppuhrSek(meinBlock, now) : 0;
  const pIndex = eins?.projekt_id ? aktive.indexOf(eins.projekt_id) : -1;
  const projekt = pIndex >= 0 ? projekte[pIndex] : null;
  useEffect(() => { if (!fertigText) return; const t = setTimeout(() => setFertigText(null), 2600); return () => clearTimeout(t); }, [fertigText]);

  async function fokus(body: Record<string, unknown>) {
    setBusy(true);
    try { return await api<{ minuten?: number }>('/api/fokus', { method: 'POST', body: JSON.stringify(body) }); }
    catch (e) { onFehler((e as Error).message); return null; }
    finally { await onNeuLaden().catch(() => {}); setBusy(false); }
  }
  async function fertig() {
    if (!eins) return;
    const titel = taskTitle(eins);
    if (meinBlock) {
      const r = await fokus({ aktion: 'uhr-ende', id: meinBlock.id, erledigt: true });
      if (r) setFertigText(`${titel} · ${dauer(r.minuten ?? 0)}`);
      return;
    }
    setBusy(true);
    try { await api(`/api/items/${eins.id}`, { method: 'PATCH', body: JSON.stringify({ erledigt: true }) }); setFertigText(titel); }
    catch (e) { onFehler((e as Error).message); }
    finally { await onNeuLaden().catch(() => {}); setBusy(false); }
  }

  return (
    <section className="jz" aria-label="Jetzt">
      <div className="jz-oben">
        {engpass}
        {projekte.length ? (
          <Link href="/projekte" className="jz-projekte" aria-label="Projekte diese Woche">
            {projekte.map((p, i) => <span key={p.id} style={{ '--pj': PROJEKT_FARBE[i % 3] } as React.CSSProperties}><i />{p.name} <b>{stunden(p.minWoche)}/{String(p.stunden).replace('.', ',')} h</b></span>)}
          </Link>
        ) : <Link href="/projekte" className="jz-projekte leer">Drei Projekte festlegen {Icon.chevronRight}</Link>}
      </div>

      {fertigText ? <p className="jz-geschafft" role="status">{Icon.check} {fertigText}</p> : null}

      {eins ? (
        <div className={'jz-karte' + (meinBlock ? ' laeuft' : '')} style={{ '--pj': projekt ? PROJEKT_FARBE[pIndex % 3] : 'var(--faint)' } as React.CSSProperties}>
          <div className="jz-kopf"><span>{projekt ? projekt.name : 'Nebenbei'}</span>{projekt ? <span>{dauer(projekt.minWoche)} von {String(projekt.stunden).replace('.', ',')} h</span> : null}</div>
          <h2 className="jz-titel"><Link href={`/eintrag/${eins.id}`}>{taskTitle(eins)}</Link></h2>
          {eins.wenn ? <p className="es-wenn">{eins.wenn}</p> : null}
          <div className="jz-uhr" aria-live="off" aria-label={meinBlock ? `Stoppuhr ${uhrLang(sek)}` : 'Stoppuhr steht'}>{uhrLang(sek)}</div>
          <p className="jz-sub">{meinBlock?.pausiert ? 'Pause · die Zeit zählt nicht' : meinBlock ? 'Läuft · es dauert, so lange es dauert' : 'Stoppuhr · startet mit Los'}</p>
          {meinBlock && sek >= FOKUS_LANG_MIN * 60 && !meinBlock.pausiert ? <p className="jz-hinweis">Seit {dauer(sek / 60)} am Stück. Zeit für eine Pause, dann zurück zum Plan.</p> : null}
          {fremderBlock ? <p className="jz-hinweis">Ein Fokusblock läuft schon. <Link href="/fokus">Zum Fokus</Link></p> : null}
          <div className="jz-knoepfe">
            {meinBlock
              ? <button type="button" className="btn" disabled={busy} onClick={() => fokus({ aktion: 'uhr-pause', id: meinBlock.id, pause: !meinBlock.pausiert })}>{meinBlock.pausiert ? <>{Icon.play} Weiter</> : <>{Icon.pause} Pause</>}</button>
              : <button type="button" className="btn primary" disabled={busy || !!fremderBlock} onClick={() => fokus({ aktion: 'uhr-start', itemId: eins.id })}>{Icon.play} Los</button>}
            <button type="button" className="btn jz-fertig" disabled={busy} onClick={fertig}>{Icon.check} Fertig</button>
          </div>
          <button type="button" className="linkbtn jz-spaeter" aria-haspopup="dialog" onClick={() => setMenue(true)}>Mehr zu dieser Aufgabe</button>
        </div>
      ) : (
        <div className="jz-karte leer">
          {laeuft ? <p className="note working">Claude legt die Reihenfolge für heute fest …</p>
            : <><p className="muted">{jetzt.length ? 'Alles für heute erledigt.' : 'Für heute ist nichts gesetzt.'}</p><button type="button" className="linkbtn" onClick={onNeuSortieren}>Neu sortieren</button></>}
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

      {danach.length && !ohneTag ? (
        <button type="button" className="jz-danach" aria-expanded={tag} onClick={() => setTag(!tag)}>
          <span>Danach: {taskTitle(danach[0])}{danach.length > 1 ? ` · noch ${danach.length}` : ''}</span><span className="jz-tag">Tag {Icon.chevronRight}</span>
        </button>
      ) : null}
      {tag && danach.length && !ohneTag ? (
        <ol className="jz-liste group">
          {danach.map((it) => {
            const i = it.projekt_id ? aktive.indexOf(it.projekt_id) : -1;
            return <li key={it.id} style={{ '--pj': i >= 0 ? PROJEKT_FARBE[i % 3] : 'var(--faint)' } as React.CSSProperties}><i /><span>{taskTitle(it)}</span>{i < 0 ? <small>Nebenbei</small> : null}
              {!meinBlock ? <button type="button" className="chipbtn" aria-label={`Nach vorn: ${taskTitle(it)}`} onClick={() => onVor(it)}>{Icon.up}</button> : null}</li>;
          })}
          <li className="jz-ganz"><Link href="/woche#liste">Ganze Liste {Icon.chevronRight}</Link></li>
        </ol>
      ) : null}
    </section>
  );
}

/** Done-Liste statt To-do-Liste: was heute geschafft ist, mit der echten Zeit. */
export function ErledigtZeit({ items, zeiten, onEnergie }: { items: Item[]; zeiten: Record<string, number>; onEnergie: (it: Item, n: number) => void }) {
  const [offen, setOffen] = useState<string | null>(null);
  if (!items.length) return null;
  const summe = items.reduce((a, i) => a + (zeiten[i.id] ?? 0), 0);
  const gemessen = items.some((i) => i.id in zeiten);
  const zeit = (m: number) => (m < 1 ? 'unter 1 Min' : dauer(m));
  return (
    <section className="gsec" aria-label="Erledigt heute">
      <div className="li-kopf"><h2 className="glabel">Erledigt heute</h2><span className="li-stand">{items.length}{gemessen ? ` · ${zeit(summe)}` : ''}</span></div>
      <ul className="jz-erledigt group">
        {items.map((i) => (
          <li key={i.id}>
            <button type="button" className="jz-erl-zeile" aria-expanded={offen === i.id} onClick={() => setOffen(offen === i.id ? null : i.id)}>
              <span>{taskTitle(i)}</span>{i.id in zeiten ? <b>{zeit(zeiten[i.id])}</b> : null}
            </button>
            {offen === i.id ? <EnergieChips wert={i.energie} onSetzen={(n) => onEnergie(i, n)} /> : null}
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Ring oben rechts: Projektstunden heute gegen ein Fünftel der Wochenstunden. Nebenbei zählt nicht. */
export function ProjektRing({ min, projekte }: { min: number | undefined; projekte: P[] | undefined }) {
  if (!projekte?.length || min === undefined) return null;
  const soll = tagesSollMin(projekte.map((p) => p.stunden));
  return (
    <span className="jz-ring" title="Projektzeit heute">
      <Ring wert={soll ? min / soll : null} farbe="var(--ok)" groesse={46} dicke={6} label={`${dauer(min)} Projektzeit von ${dauer(soll)} heute`} />
      <b>{dauer(min)}</b>
    </span>
  );
}

/**
 * Mac (0.34.1): Die Mittelspalte zeigt den Tag offen, Danach in Reihenfolge und Erledigt mit Zeit.
 * So bleibt sie nie leer, und auf dem großen Bildschirm muss niemand „Tag“ aufklappen.
 */
export function TagSpalte({ jetzt, projekte, block, erledigt, zeiten, onVor, onEnergie }: {
  jetzt: Item[]; projekte: P[]; block: FokusBlock | null; erledigt: Item[]; zeiten: Record<string, number>;
  onVor: (it: Item) => void; onEnergie: (it: Item, n: number) => void;
}) {
  const aktive = projekte.map((p) => p.id);
  const danach = warteschlange(jetzt.filter((i) => i.status !== 'erledigt'), aktive, block?.stoppuhr ? block.itemId : null).slice(1);
  const laeuft = !!block?.stoppuhr;
  return (
    <>
      <section className="gsec" aria-label="Danach">
        <div className="li-kopf"><h2 className="glabel">Danach</h2><span className="li-stand">{danach.length || ''}</span></div>
        {danach.length ? (
          <ol className="jz-liste group">
            {danach.map((it) => {
              const i = it.projekt_id ? aktive.indexOf(it.projekt_id) : -1;
              return <li key={it.id} style={{ '--pj': i >= 0 ? PROJEKT_FARBE[i % 3] : 'var(--faint)' } as React.CSSProperties}><i /><span>{taskTitle(it)}</span>{i < 0 ? <small>Nebenbei</small> : null}
                {!laeuft ? <button type="button" className="chipbtn" aria-label={`Nach vorn: ${taskTitle(it)}`} onClick={() => onVor(it)}>{Icon.up}</button> : null}</li>;
            })}
            <li className="jz-ganz"><Link href="/woche#liste">Ganze Liste {Icon.chevronRight}</Link></li>
          </ol>
        ) : <p className="jz-leer">Danach ist für heute nichts gesetzt. <Link href="/woche#liste">Zur Liste</Link></p>}
      </section>
      {erledigt.length ? <ErledigtZeit items={erledigt} zeiten={zeiten} onEnergie={onEnergie} />
        : <section className="gsec" aria-label="Erledigt heute"><div className="li-kopf"><h2 className="glabel">Erledigt heute</h2></div><p className="jz-leer">Was du heute schaffst, steht hier mit der echten Zeit.</p></section>}
    </>
  );
}
