'use client';
import Link from 'next/link';
import { Fragment, useCallback, useEffect, useRef, useState } from 'react';
import { Icon, TabBar, TopBar, api, isPending, useBreit, useToast, type Item, type Stand } from './ui';
import { Liste } from './liste';
import { FrageOffen } from './frage-offen';
import { CoachFeld, CoachInhalt, useCheckins, useCoachChat, type Spur } from './coach';
import { KalenderHeute } from './kalender';

import { bausteineAus, type Baustein } from '@/lib/heute-bausteine';
import { Tagesstreifen, useCockpit } from './cockpit';
import { SaisonHeute, useHunderter } from './hunderter';
import { DieseWoche, ErledigtZeit, HeuteListe, stunden } from './jetzt';
import { EintragDetail } from './eintrag/detail';
import { tagesSollMin } from '@/lib/projekte-regeln';
import { VORSCHLAEGE_MAX } from '@/lib/heute-regeln';

/**
 * Heute als Übersicht (0.35, Peter 4.12.2026, nach dem Vergleich mit Quest): Titel mit Datum, die Aufgaben des Tages als gleiche Zeilen,
 * darunter Abgezeichnetes mit der echten Zeit. Rechts (iPhone: darunter) die drei Projekte der Woche und der Coach.
 * Der Fokus ist ein eigener Bildschirm in `HeuteListe`: läuft die Stoppuhr, bleibt nur die Aufgabe.
 */
const AUF_EBENE_ZWEI: Baustein[] = ['fragebogen', 'jetzt', 'erledigt'];
const uhrBerlin = (iso: string) => new Intl.DateTimeFormat('de-DE', { timeZone: 'Europe/Berlin', hour: '2-digit', minute: '2-digit' }).format(new Date(iso));


export default function Heute() {
  const [st, setSt] = useState<Stand | null>(null);
  const [leaving, setLeaving] = useState<string | null>(null);
  const [toast, setToast] = useToast();
  const ci = useCheckins();
  const chat = useCoachChat();
  const [coachModus, setCoachModus] = useState<'zu' | 'feld'>('zu');
  const [coachAuf, setCoachAuf] = useState(false);
  const [wartet, setWartet] = useState<string | null>(null);
  const [coachFokus, setCoachFokus] = useState(0);
  // Festhalten als erste Zeile der Liste (0.35): Eingabe, Enter, fertig
  const [fest, setFest] = useState('');
  const festFeld = useRef<HTMLInputElement>(null);
  const ausZeile = useRef(false);
  // Die Aufgabe als eigene Ebene (0.35): ab 1000 px öffnet der Titel sie über Heute statt als Seite
  const [offen, setOffen] = useState<string | null>(null);
  const [bausteine, setBausteine] = useState<Baustein[]>(() => bausteineAus(null));
  const breit = useBreit(1000);
  useEffect(() => { api<{ bausteine: Baustein[] }>('/api/heute/bausteine').then((r) => setBausteine(bausteineAus(r.bausteine))).catch(() => {}); }, []);
  const { c: cockpit, laden: cockpitLaden } = useCockpit();
  const fehler = useCallback((m: string) => setToast(m, 'err'), [setToast]);
  const { h: challenge, tun: challengeTun } = useHunderter(fehler);
  // Uhrzeit erst im Browser setzen, damit Server und Browser dasselbe zeichnen
  const [minuten, setMinuten] = useState<number | null>(null);
  useEffect(() => {
    const setzen = () => { const p = new Intl.DateTimeFormat('en-GB', { timeZone: 'Europe/Berlin', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(new Date()).split(':'); setMinuten(Number(p[0]) * 60 + Number(p[1])); };
    setzen(); const t = setInterval(setzen, 60_000); return () => clearInterval(t);
  }, []);

  const load = useCallback(async () => { setSt(await api<Stand>('/api/heute')); }, []);
  useEffect(() => { load().catch((e) => setToast((e as Error).message, 'err')); }, [load, setToast]);
  // Während Claude einordnet oder sortiert: nachsehen, bis es fertig ist.
  useEffect(() => {
    if (!st || !(st.laeuft || st.zuletzt.some(isPending))) return;
    const t = setTimeout(() => load().catch(() => {}), 2500);
    return () => clearTimeout(t);
  }, [st, load]);

  function patch(id: string, body: Record<string, unknown>) {
    return api<Item & { verdraengt?: string | null }>(`/api/items/${id}`, { method: 'PATCH', body: JSON.stringify(body) });
  }
  async function act(fn: () => Promise<unknown>) {
    try { await fn(); } catch (e) { setToast((e as Error).message, 'err'); } finally { await Promise.all([load().catch(() => {}), cockpitLaden().catch(() => {})]); }
  }
  const pause = () => new Promise((r) => setTimeout(r, 320));

  function toggle(it: Item) {
    const fertig = it.status !== 'erledigt';
    if (fertig) setLeaving(it.id);
    act(async () => {
      await patch(it.id, { erledigt: fertig });
      if (fertig) { await pause(); setToast('Erledigt', 'ok', { label: 'Rückgängig', run: () => act(() => patch(it.id, { erledigt: false })) }); }
    }).finally(() => setLeaving(null));
  }
  function spaeter(it: Item, warEins = false) {
    setLeaving(it.id);
    act(async () => {
      await patch(it.id, { stapel: 'woche' });
      await pause();
      setToast('In die Woche geschoben', 'ok', { label: 'Rückgängig', run: () => act(() => patch(it.id, warEins ? { stapel: 'jetzt', eineSache: true } : { stapel: 'jetzt' })) });
    }).finally(() => setLeaving(null));
  }
  function neuSortieren() {
    setSt((s) => s && { ...s, laeuft: true });
    act(() => api('/api/heute', { method: 'POST' }));
  }

  /** Ein Feld für alles: festhalten, dann nachsehen, ob Claude den Text als Frage an den Coach erkennt. */
  async function senden(t: string, heute = false) {
    try {
      const r = await api<{ id: string }>('/api/items', { method: 'POST', body: JSON.stringify(heute ? { text: t, heute: true } : { text: t }) });
      setWartet(r.id); load().catch(() => {}); return true;
    } catch (e) { setToast('Nicht gespeichert. ' + (e as Error).message, 'err'); return false; }
  }
  useEffect(() => {
    if (!wartet) return;
    let n = 0; let aus = false;
    const runde = async () => {
      if (aus) return;
      n++;
      const it = await api<Item>(`/api/items/${wartet}`).catch(() => null);
      const fertig = !!it && (it.status !== 'neu' || !!it.fehler);
      if (fertig || n > 16) {
        await Promise.all([load().catch(() => {}), chat.neuLaden().catch(() => {})]);
        setWartet(null);
        if (it?.an_coach) { setCoachModus('zu'); setCoachAuf(true); }
        else if (ausZeile.current) setToast('Festgehalten');
        else setCoachModus((m) => { if (m === 'feld') { setToast('Festgehalten'); return 'zu'; } return m; });
        ausZeile.current = false;
        return;
      }
      setTimeout(runde, 1200);
    };
    const t = setTimeout(runde, 900);
    return () => { aus = true; clearTimeout(t); };
  }, [wartet, load, chat.neuLaden, setToast]);

  const today = new Intl.DateTimeFormat('de-DE', { timeZone: 'Europe/Berlin', weekday: 'long', day: 'numeric', month: 'long' }).format(new Date());
  const items = st?.items ?? [];
  // Heute gehört Peter (0.37): seine Liste in seiner Reihenfolge. Was Claude für „jetzt“ hält, ist ein Vorschlag darunter
  const [ordnung, setOrdnung] = useState<string[] | null>(null);
  const meine = st?.heute ?? [];
  const jetzt = ordnung ? [...meine].sort((a, b) => (ordnung.indexOf(a.id) + 1 || 999) - (ordnung.indexOf(b.id) + 1 || 999)) : meine;
  const vorschlaege = items.filter((i) => i.stapel === 'jetzt' && !i.heute_fest).sort((a, b) => (a.rang ?? 99) - (b.rang ?? 99)).slice(0, VORSCHLAEGE_MAX);
  function reihenfolge(ids: string[]) {
    setOrdnung(ids);
    act(() => api('/api/heute', { method: 'PUT', body: JSON.stringify({ reihenfolge: ids }) })).finally(() => setOrdnung(null));
  }
  const dazu = (it: Item) => act(() => patch(it.id, { heute: true }));

  // Gedanke aus Schnellzugriff, Taste N oder ?festhalten=1: auf dem iPhone das kurze Feld, auf dem Mac klappt der Coach rechts auf und der Fokus springt ins Feld
  const gedanke = useCallback(() => { if (breit) festFeld.current?.focus(); else { setCoachModus('feld'); setCoachFokus((n) => n + 1); } }, [breit]);
  async function festhalten(e: React.FormEvent) {
    e.preventDefault();
    const t = fest.trim();
    if (!t || wartet) return;
    ausZeile.current = true;
    if (await senden(t, true)) setFest(''); else ausZeile.current = false;
  }
  useEffect(() => {
    if (!offen) return;
    const f = (e: KeyboardEvent) => { if (e.key === 'Escape') setOffen(null); };
    window.addEventListener('keydown', f);
    return () => window.removeEventListener('keydown', f);
  }, [offen]);
  useEffect(() => {
    if (new URLSearchParams(window.location.search).get('festhalten') !== '1') return;
    window.history.replaceState(null, '', '/');
    const t = setTimeout(gedanke, 300);
    return () => clearTimeout(t);
  }, [gedanke]);
  useEffect(() => { window.addEventListener('life-festhalten', gedanke); return () => window.removeEventListener('life-festhalten', gedanke); }, [gedanke]);
  // Zurück aus Morgen oder Abschluss: kurz bestätigen, der Coach schreibt im Hintergrund
  useEffect(() => {
    const r = new URLSearchParams(window.location.search).get('ritual');
    if (r !== 'morgen' && r !== 'abschluss') return;
    window.history.replaceState(null, '', '/');
    setToast(r === 'morgen' ? 'Der Tag steht. Der Coach meldet sich gleich.' : 'Der Tag ist zu. Gute Nacht.');
  }, [setToast]);
  // „Coach“ im Schnellmenü der Mitte öffnet das Gespräch ohne Tastatur
  useEffect(() => { const f = () => setCoachAuf(true); window.addEventListener('life-coach', f); return () => window.removeEventListener('life-coach', f); }, []);
  const spuren: Spur[] = [...(st?.zuletzt ?? [])].reverse()
    .map((it) => ({ id: it.id, text: it.roh || it.text, zeit: uhrBerlin(it.created_at), titel: it.titel, laeuft: isPending(it) }));
  const coachInhalt = <CoachInhalt stand={ci} chat={chat} spuren={spuren} onSenden={(t) => senden(t)} wartet={!!wartet} fokus={coachFokus > 0 && coachModus !== 'feld'} key={coachFokus} kompakt onFehler={(m) => setToast(m, 'err')} />;

  // Der Engpass steht als eine Zeile über der einen Sache, ohne Erklärung (Peter, 26.10.2026)
  const zielscheibe = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true"><circle cx="12" cy="12" r="9" /><circle cx="12" cy="12" r="5" /><circle cx="12" cy="12" r="1.5" fill="currentColor" /></svg>;
  const engpassZeile = st?.engpass
    ? <Link href="/einstellungen" className="engpass-zeile" aria-label={`Engpass: ${st.engpass}`}>{zielscheibe}<span>{st.engpass}</span></Link>
    : st ? <Link href="/einstellungen" className="engpass-zeile leer">{zielscheibe}<span>Engpass festlegen</span>{Icon.chevronRight}</Link> : null;
  // Check-ins und Wochenrückblick stehen als erste Zeilen der Liste, in derselben Form wie Aufgaben
  const rituale = [
    ...(ci.coach?.einrichten ? [{ href: '/einrichten', name: ci.coach.einrichten === 'neu' ? 'Life einrichten' : 'Lebenslinie prüfen', dauer: '15 Min' }] : []),
    ...(ci.zeige === 'morgen' ? [{ href: '/morgen', name: 'Morgen-Check-in', dauer: '2 Min' }] : []),
    ...(ci.zeige === 'abend' ? [{ href: '/abschluss', name: 'Abend-Check-in', dauer: '2 Min' }] : []),
    ...(ci.coach?.wochenstartOffen && !ci.zeige ? [{ href: '/wochenstart', name: 'Wochenrückblick', dauer: '10 Min' }] : []),
  ];
  const coachHat = !!(ci.coach && (ci.coach.warnungen.length || ci.coach.offen?.length));
  const projekte = st?.projekte ?? [];
  const heuteMin = st?.projektHeuteMin ?? 0;
  const sollMin = tagesSollMin(projekte.map((p) => p.stunden));
  // Bausteine, die Peter in den Einstellungen dazuschaltet, stehen unter den drei Zeilen
  const extra: Record<Exclude<Baustein, 'fragebogen' | 'jetzt' | 'erledigt'>, React.ReactNode> = {
    saison: <SaisonHeute h={challenge} tun={challengeTun} />,
    streifen: <Tagesstreifen c={cockpit} jetzt={minuten} />,
    liste: <Liste jetzt={jetzt} eins={null} erledigtHeute={st?.erledigtHeute ?? []} zuletzt={st?.zuletzt ?? []} woche={items.filter((i) => i.stapel === 'woche').length} geparkt={items.filter((i) => i.stapel === 'geparkt').length} leaving={leaving} onToggle={toggle} onVor={(it) => act(() => patch(it.id, { eineSache: true }))} />,
    kalender: <KalenderHeute />,
  };

  const coach = <div className="hero coach hb-coach">{coachInhalt}</div>;

  return (
    <main className="wrap breit heute">
      <TopBar title="Heute" profil />
      <header className="head heute-kopf">
        <h1 className="title"><span className="sr-only">Heute, </span>{today}</h1>
        {projekte.length ? (
          <p className="hk-zeit" aria-label={`${stunden(heuteMin)} Stunden Projektzeit heute von ${stunden(sollMin)}`}>
            <b>{stunden(heuteMin)} h</b> heute
            <span className="hk-balken" aria-hidden="true"><i style={{ width: `${Math.min(100, sollMin ? (heuteMin / sollMin) * 100 : 0)}%` }} /></span>
          </p>
        ) : null}
      </header>

      <div className="heute-raster">
        <div className="heute-links" onClickCapture={(e) => {
          if (!breit) return;
          const a = (e.target as HTMLElement).closest('a[href^="/eintrag/"]') as HTMLAnchorElement | null;
          if (!a || e.metaKey || e.ctrlKey) return;
          e.preventDefault();
          setOffen(new URL(a.href).pathname.split('/')[2] ?? null);
        }}>
          <form className="az az-fest" onSubmit={festhalten}>
            <span className="az-plus" aria-hidden="true">{Icon.plus}</span>
            <input ref={festFeld} value={fest} onChange={(e) => setFest(e.target.value)} aria-label="Festhalten" placeholder="Festhalten" maxLength={8000} enterKeyHint="done" autoComplete="off" />
            {wartet ? <span className="az-uhr" role="status">Claude ordnet ein …</span> : <kbd aria-hidden="true">N</kbd>}
          </form>
          {st === null ? <div className="loading">Lädt …</div>
            : <HeuteListe jetzt={jetzt} vorschlaege={vorschlaege} onDazu={dazu} onReihenfolge={reihenfolge} projekte={projekte} block={st.block ?? null} server={st.jetzt} laeuft={st.laeuft} sortiertAm={st.sortiertAm} rituale={rituale}
                onNeuLaden={load} onSpaeter={(it) => spaeter(it, true)} onWenn={(it, w) => act(() => patch(it.id, { wenn: w }))}
                onFehler={(m) => setToast(m, 'err')} onNeuSortieren={neuSortieren} />}
          {st?.fehler ? <p className="gnote bad">Sortieren hat nicht geklappt: {st.fehler}</p> : null}
          <FrageOffen />
          {st ? <ErledigtZeit items={st.erledigtHeute ?? []} zeiten={st.zeiten ?? {}} projekte={projekte} onEnergie={(it, n) => act(() => patch(it.id, { energie: n }))} /> : null}
        </div>
        <aside className="heute-rechts" aria-label="Woche und Coach">
          {st ? <DieseWoche projekte={projekte} engpass={engpassZeile} /> : null}
          {(
            <div className={'hz-zeile' + (coachAuf ? ' auf' : '')}>
              <button type="button" className="hz-knopf" aria-expanded={coachAuf} onClick={() => setCoachAuf((x) => !x)}>
                <span className="hz-titel">Coach</span>
                {coachHat ? <span className="hz-punkt" role="img" aria-label="Der Coach hat etwas für dich" /> : null}
                <svg className="hz-pfeil" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M6 9l6 6 6-6" /></svg>
              </button>
              {coachAuf ? coach : null}
            </div>
          )}
          {bausteine.filter((b) => !AUF_EBENE_ZWEI.includes(b)).map((b) => <Fragment key={b}>{extra[b as keyof typeof extra]}</Fragment>)}
        </aside>
      </div>

      {offen ? <>
        <button type="button" className="blatt-scrim" aria-label="Schließen" onClick={() => setOffen(null)} />
        <div className="eb" role="dialog" aria-modal="true" aria-label="Aufgabe">
          <div className="eb-kopf"><span>Aufgabe</span><button type="button" className="az-knopf" aria-label="Schließen" autoFocus onClick={() => setOffen(null)}>{Icon.close}</button></div>
          <EintragDetail key={offen} id={offen} back={{ label: 'Heute', href: '/' }} eingebettet ebene onGeaendert={() => { load().catch(() => {}); }} onWeg={() => setOffen(null)} />
        </div>
      </> : null}
      {coachModus === 'feld' ? <CoachFeld stand={ci} onSenden={(t) => senden(t)} wartet={!!wartet} onGespraech={() => { setCoachModus('zu'); setCoachAuf(true); }} onZu={() => setCoachModus('zu')} onFehler={(m) => setToast(m, 'err')} /> : null}
      {toast}
      <TabBar />
    </main>
  );
}
