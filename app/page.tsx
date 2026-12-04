'use client';
import Link from 'next/link';
import { Fragment, useCallback, useEffect, useState } from 'react';
import { Icon, TabBar, TopBar, api, isPending, useBreit, useToast, type Item, type Stand } from './ui';
import { Liste } from './liste';
import { FrageOffen } from './frage-offen';
import { CoachFeld, CoachInhalt, useCheckins, useCoachChat, type Spur } from './coach';
import { KalenderHeute } from './kalender';

import { bausteineAus, type Baustein } from '@/lib/heute-bausteine';
import { Tagesstreifen, useCockpit } from './cockpit';
import { SaisonHeute, useHunderter } from './hunderter';
import { CheckinJetzt, HeuteZeilen, JetztKarte, useInsBild } from './jetzt';

/**
 * Heute, Richtung H „Eine Fläche“ (0.35, Peter 4.12.2026): ein Blatt, eine Spalte, auf iPhone und Mac gleich.
 * Ebene 1: Projekt, Aufgabe, Zeit, Abzeichnen. Ebene 2: Danach, Dein Tag, Coach als Zeilen, die an Ort und Stelle aufklappen.
 * Hick-Hyman: jede Wahl weniger auf Ebene 1 macht die Entscheidung schneller. Zusätzliche Bausteine aus den Einstellungen stehen darunter.
 */
const AUF_EBENE_ZWEI: Baustein[] = ['fragebogen', 'jetzt', 'erledigt'];
const uhrBerlin = (iso: string) => new Intl.DateTimeFormat('de-DE', { timeZone: 'Europe/Berlin', hour: '2-digit', minute: '2-digit' }).format(new Date(iso));

const nachZeit = (a: Item, b: Item) => (a.zeit && b.zeit ? a.zeit.localeCompare(b.zeit) : a.zeit ? -1 : b.zeit ? 1 : (a.rang ?? 99) - (b.rang ?? 99));

export default function Heute() {
  const [st, setSt] = useState<Stand | null>(null);
  const [leaving, setLeaving] = useState<string | null>(null);
  const [toast, setToast] = useToast();
  const ci = useCheckins();
  const chat = useCoachChat();
  const [coachModus, setCoachModus] = useState<'zu' | 'feld'>('zu');
  const [offen, setOffen] = useState<string | null>(null);
  // „Später“ gilt für den Rest des Tages in diesem Fenster, damit der Check-in nicht nach jedem Neuladen wieder vorn steht
  const [checkinSpaeter, setCheckinSpaeter] = useState<string | null>(null);
  useEffect(() => { try { setCheckinSpaeter(sessionStorage.getItem('life-checkin-spaeter')); } catch { /* Safari privat */ } }, []);
  const tippe = useCallback((id: string) => setOffen((o) => (o === id ? null : id)), []);
  const zeilenRef = useInsBild(offen);
  const [wartet, setWartet] = useState<string | null>(null);
  const [coachFokus, setCoachFokus] = useState(0);
  const [bausteine, setBausteine] = useState<Baustein[]>(() => bausteineAus(null));
  const breit = useBreit(768);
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
  async function senden(t: string) {
    try {
      const r = await api<{ id: string }>('/api/items', { method: 'POST', body: JSON.stringify({ text: t }) });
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
        if (it?.an_coach) { setCoachModus('zu'); setOffen('coach'); }
        else setCoachModus((m) => { if (m === 'feld') { setToast('Festgehalten'); return 'zu'; } return m; });
        return;
      }
      setTimeout(runde, 1200);
    };
    const t = setTimeout(runde, 900);
    return () => { aus = true; clearTimeout(t); };
  }, [wartet, load, chat.neuLaden, setToast]);

  const today = new Intl.DateTimeFormat('de-DE', { timeZone: 'Europe/Berlin', weekday: 'long', day: 'numeric', month: 'long' }).format(new Date());
  const items = st?.items ?? [];
  const jetzt = items.filter((i) => i.stapel === 'jetzt').sort(nachZeit);

  // Gedanke aus Schnellzugriff, Taste N oder ?festhalten=1: auf dem iPhone das kurze Feld, auf dem Mac die Zeile Coach mit Fokus im Feld
  const gedanke = useCallback(() => { if (breit) setOffen('coach'); else setCoachModus('feld'); setCoachFokus((n) => n + 1); }, [breit]);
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
  useEffect(() => { const f = () => setOffen('coach'); window.addEventListener('life-coach', f); return () => window.removeEventListener('life-coach', f); }, []);
  const spuren: Spur[] = [...(st?.zuletzt ?? [])].reverse()
    .map((it) => ({ id: it.id, text: it.roh || it.text, zeit: uhrBerlin(it.created_at), titel: it.titel, laeuft: isPending(it) }));
  const coachInhalt = <CoachInhalt stand={ci} chat={chat} spuren={spuren} onSenden={senden} wartet={!!wartet} fokus={coachFokus > 0 && coachModus !== 'feld'} key={coachFokus} kompakt onFehler={(m) => setToast(m, 'err')} />;

  // Der Engpass steht als eine Zeile über der einen Sache, ohne Erklärung (Peter, 26.10.2026)
  const zielscheibe = <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true"><circle cx="12" cy="12" r="9" /><circle cx="12" cy="12" r="5" /><circle cx="12" cy="12" r="1.5" fill="currentColor" /></svg>;
  const engpassZeile = st?.engpass
    ? <Link href="/einstellungen" className="engpass-zeile" aria-label={`Engpass: ${st.engpass}`}>{zielscheibe}<span>{st.engpass}</span></Link>
    : st ? <Link href="/einstellungen" className="engpass-zeile leer">{zielscheibe}<span>Engpass festlegen</span>{Icon.chevronRight}</Link> : null;
  const tagKurz = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Berlin' }).format(new Date());
  const faellig = ci.zeige === 'morgen' || ci.zeige === 'abend' ? ci.zeige : null;
  const checkin = faellig && checkinSpaeter !== `${faellig}:${tagKurz}` ? faellig : null;
  const spaeterCheckin = () => {
    if (!faellig) return;
    const w = `${faellig}:${tagKurz}`;
    setCheckinSpaeter(w);
    try { sessionStorage.setItem('life-checkin-spaeter', w); } catch { /* Safari privat */ }
  };
  const coachHat = !!(ci.coach && (ci.coach.warnungen.length || ci.coach.offen?.length));
  const laeuftUhr = !!st?.block?.stoppuhr && !st.block.pausiert;
  // Bausteine, die Peter in den Einstellungen dazuschaltet, stehen unter den drei Zeilen
  const extra: Record<Exclude<Baustein, 'fragebogen' | 'jetzt' | 'erledigt'>, React.ReactNode> = {
    saison: <SaisonHeute h={challenge} tun={challengeTun} />,
    streifen: <Tagesstreifen c={cockpit} jetzt={minuten} />,
    liste: <Liste jetzt={jetzt} eins={null} erledigtHeute={st?.erledigtHeute ?? []} zuletzt={st?.zuletzt ?? []} woche={items.filter((i) => i.stapel === 'woche').length} geparkt={items.filter((i) => i.stapel === 'geparkt').length} leaving={leaving} onToggle={toggle} onVor={(it) => act(() => patch(it.id, { eineSache: true }))} />,
    kalender: <KalenderHeute />,
  };

  return (
    <main className={'wrap heute-blatt' + (laeuftUhr ? ' uhr-laeuft' : '')}>
      <TopBar title="Heute" profil />
      <header className="hb-kopf">
        <span className="hb-zeichen" aria-hidden="true">L</span>
        <h1 className="hb-datum"><span className="sr-only">Heute, </span>{today}</h1>
        <span className="hb-punkt" role="img" aria-label={laeuftUhr ? 'Stoppuhr läuft' : 'Stoppuhr steht'} />
      </header>

      <div className="hb-seite">
        {checkin ? <CheckinJetzt art={checkin} onSpaeter={spaeterCheckin} />
          : st === null || !ci.bereit ? <div className="loading">Lädt …</div>
          : <JetztKarte jetzt={jetzt} projekte={st.projekte ?? []} block={st.block ?? null} server={st.jetzt} laeuft={st.laeuft} sortiertAm={st.sortiertAm}
              onNeuLaden={load} onSpaeter={(it) => spaeter(it, true)} onWenn={(it, w) => act(() => patch(it.id, { wenn: w }))}
              onFehler={(m) => setToast(m, 'err')} onNeuSortieren={neuSortieren} />}
        {st?.fehler ? <p className="gnote bad">Sortieren hat nicht geklappt: {st.fehler}</p> : null}
        <FrageOffen />

        <div className="hb-unten" ref={zeilenRef}>
          {ci.coach?.wochenstartOffen && !ci.zeige ? <Link href="/wochenstart" className="hz-ritual">Wochenrückblick <span>10 Min</span>{Icon.chevronRight}</Link> : null}
          {st ? <HeuteZeilen offen={offen} onTipp={tippe} jetzt={jetzt} projekte={st.projekte ?? []} block={st.block ?? null} erledigt={st.erledigtHeute ?? []} zeiten={st.zeiten ?? {}}
            engpass={engpassZeile} coachHat={coachHat} coach={<div className="hero coach hb-coach">{coachInhalt}</div>}
            onVor={(it) => act(() => patch(it.id, { eineSache: true }))} onEnergie={(it, n) => act(() => patch(it.id, { energie: n }))} /> : null}
          {bausteine.filter((b) => !AUF_EBENE_ZWEI.includes(b)).map((b) => <Fragment key={b}>{extra[b as keyof typeof extra]}</Fragment>)}
        </div>
      </div>

      {coachModus === 'feld' ? <CoachFeld stand={ci} onSenden={senden} wartet={!!wartet} onGespraech={() => { setCoachModus('zu'); setOffen('coach'); }} onZu={() => setCoachModus('zu')} onFehler={(m) => setToast(m, 'err')} /> : null}
      {toast}
      <TabBar />
    </main>
  );
}
