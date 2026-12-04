'use client';
import Link from 'next/link';
import { useEffect, useState } from 'react';
import { Icon, TabBar, TopBar, api, useToast } from '../ui';
import { Mitteilungen } from '../mitteilungen';
import { KalenderEinstellungen } from '../kalender';
import { Rueckmeldung } from '../rueckmeldung';
import { Darstellung } from '../darstellung';
import { Merkzettel } from '../merkzettel';
import { ClaudeSchluessel } from '../claude-schluessel';
import { version as VERSION } from '../../package.json';

type S = { kontext: string; ziele: string; team: string; namen: string; namen_auto: string };
const LEER: S = { kontext: '', ziele: '', team: '', namen: '', namen_auto: '' };

type Tab = 'claude' | 'alltag' | 'geraete' | 'daten';
const TABS: [Tab, string][] = [['claude', 'Claude'], ['alltag', 'Alltag'], ['geraete', 'Geräte'], ['daten', 'Daten']];
const istTab = (x: string | null): x is Tab => TABS.some(([k]) => k === x);

export default function Einstellungen() {
  const [v, setV] = useState<S>(LEER);
  const [saved, setSaved] = useState<S>(LEER);
  const [saisonZiele, setSaisonZiele] = useState<string[] | null>(null);
  const [origin, setOrigin] = useState('');
  const [toast, setToast] = useToast();
  const [code, setCode] = useState<boolean | null>(null);
  // Tab steht in der Adresse (?tab=alltag), damit Links und Mitteilungen direkt hinführen
  const [tab, setTab] = useState<Tab>('claude');
  useEffect(() => { const t = new URLSearchParams(window.location.search).get('tab'); if (istTab(t)) setTab(t); }, []);
  const wechseln = (t: Tab) => { setTab(t); window.history.replaceState(null, '', t === 'claude' ? '/einstellungen' : `/einstellungen?tab=${t}`); window.scrollTo(0, 0); };
  useEffect(() => {
    setOrigin(window.location.origin);
    api<{ aktiv: boolean }>('/api/auth/code').then((r) => setCode(r.aktiv)).catch(() => {});
    // Hat Peter schon getippt, bevor die Werte da sind, bleibt sein Text stehen.
    api<S & { claude: boolean; saisonZiele: string[] | null }>('/api/settings').then(({ claude: _c, saisonZiele: sz, ...s }) => { void _c; setV((cur) => (cur === LEER ? s : cur)); setSaved(s); setSaisonZiele(sz); }).catch(() => {});
  }, []);
  const dirty = (Object.keys(LEER) as (keyof S)[]).some((k) => v[k] !== saved[k]);
  const set = (k: keyof S) => (e: React.ChangeEvent<HTMLTextAreaElement>) => setV((x) => ({ ...x, [k]: e.target.value }));
  async function save() {
    try { await api('/api/settings', { method: 'PUT', body: JSON.stringify(v) }); setSaved(v); }
    catch (e) { setToast((e as Error).message, 'err'); }
  }
  async function codeAus() {
    if (!window.confirm('Anmeldung mit Passwort und Code ausschalten? Danach geht es nur noch mit Face ID.')) return;
    try { await api('/api/auth/code', { method: 'DELETE' }); setCode(false); setToast('Ausgeschaltet'); }
    catch (e) { setToast((e as Error).message, 'err'); }
  }
  return (
    <main className="wrap">
      <TopBar title="Einstellungen" back={{ label: 'Zurück', href: '/' }} />
      <header className="head"><span className="eyebrow">Wie Life für dich arbeitet</span><h1 className="title">Einstellungen</h1></header>

      {/* Vier Tabs (0.34.2, Peter 4.12.2026): vorher elf Blöcke auf einer Seite, der Claude-Schlüssel stand ganz unten */}
      <nav className="plan-um ein-tabs" aria-label="Bereich der Einstellungen">
        {TABS.map(([k, name]) => <button key={k} type="button" aria-current={tab === k ? 'page' : undefined} onClick={() => wechseln(k)}>{name}</button>)}
      </nav>

      {tab === 'claude' ? <>
      <section className="gsec">
        <h2 className="glabel">Claude-Schlüssel</h2>
        <div className="group pad"><ClaudeSchluessel onToast={(t, k) => setToast(t, k)} /></div>
      </section>
      <section className="gsec">
        <h2 className="glabel">Was Claude beim Sortieren weiß</h2>
        <div className="group pad">
          <div className="field"><label htmlFor="ktx">Engpass, Prioritäten, Leitsatz</label>
            <textarea id="ktx" rows={5} value={v.kontext} onChange={set('kontext')} placeholder={'Engpass: …\nPrioritäten diese Woche: …\nLeitsatz: …'} /></div>
          {saisonZiele ? (
            <div className="field"><span className="fld-label">Ziele</span>
              <p className="muted small">Deine Ziele kommen jetzt aus der Saison: {saisonZiele.join(' · ')}. <Link href="/ziele" className="linkbtn">Zur Saison</Link></p></div>
          ) : (
            <div className="field"><label htmlFor="ziele">Ziele, eins pro Zeile</label>
              <textarea id="ziele" rows={4} value={v.ziele} onChange={set('ziele')} placeholder={'Projekte\nPlattform\nBoutique\nPrivat'} /></div>
          )}
          <div className="field"><label htmlFor="team">Wem du etwas geben kannst, eine Person pro Zeile</label>
            <textarea id="team" rows={3} value={v.team} onChange={set('team')} placeholder={'Name: wofür sie oder er gut ist'} /></div>
          <button type="button" className="btn primary" onClick={save} disabled={!dirty}>{dirty ? 'Speichern' : <>{Icon.check}Gespeichert</>}</button>
        </div>
        <p className="gnote">Die Zeile mit „Engpass:“ steht oben auf Heute. Claude ordnet jeden Eintrag einem Ziel zu und sortiert jeden Morgen danach.</p>
      </section>
      <section className="gsec">
        <h2 className="glabel">Was Claude nie sieht</h2>
        <div className="group pad">
          <div className="field"><label htmlFor="namen">Namen, die Life vor dem Senden ersetzt, einer pro Zeile</label>
            <textarea id="namen" rows={5} value={v.namen} onChange={set('namen')} placeholder={'Name einer Person\nFirma: Name einer Firma\nOrt: Name eines Orts'} /></div>
          <div className="field"><label htmlFor="namen_auto">Von Claude erkannt und ab jetzt ersetzt</label>
            <textarea id="namen_auto" rows={4} value={v.namen_auto} onChange={set('namen_auto')} placeholder="Noch keine" /></div>
          <button type="button" className="btn primary" onClick={save} disabled={!dirty}>{dirty ? 'Speichern' : <>{Icon.check}Gespeichert</>}</button>
        </div>
        <p className="gnote">Claude bekommt [Person 1] statt des Namens, ebenso bei E-Mail-Adressen, Telefonnummern und IBANs. Dein Name und dein Team sind immer dabei. Taucht ein neuer Name zum ersten Mal auf, sieht Claude ihn einmal und meldet ihn zurück. Danach steht er hier.</p>
      </section>
      <Merkzettel onToast={(t, k) => setToast(t, k)} />
      </> : null}

      {tab === 'alltag' ? <>
      <Darstellung />
      <section className="gsec" aria-label="Heute">
        <Link className="group cell" href="/einstellungen/heute"><span>Heute anpassen</span><span className="val">Bausteine und Reihenfolge{Icon.chevronRight}</span></Link>
      </section>
      <Mitteilungen onToast={(t, k) => setToast(t, k)} />
      <KalenderEinstellungen onToast={(t, k) => setToast(t, k)} />
      </> : null}

      {tab === 'geraete' ? <>
      <section className="gsec">
        <h2 className="glabel">Anmeldung</h2>
        <div className="group">
          <div className="cell static"><span>Face ID (Passkey)</span><span className="val">bevorzugt</span></div>
          <div className="cell static"><span>Passwort und Code</span><span className="val">{code === null ? '…' : code ? 'an' : 'aus'}</span></div>
          {code ? <button type="button" className="cell danger" onClick={codeAus}>Passwort und Code ausschalten</button> : null}
          <a className="cell tint" href="/setup"><span>Weiteres Gerät einrichten</span>{Icon.chevronRight}</a>
          <button type="button" className="cell danger" onClick={() => fetch('/api/auth/logout', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ alle: true }) }).then(() => { window.location.href = '/login'; })}>Auf allen Geräten abmelden</button>
        </div>
        <p className="gnote">Passwort und Code sind der Weg für Geräte ohne Passkey. Sobald Face ID überall geht, schalte ihn hier aus. „Auf allen Geräten abmelden“ beendet jede Sitzung, auch eine gestohlene.</p>
      </section>
      <section className="gsec">
        <h2 className="glabel">Aktionstaste und Teilen-Menü</h2>
        <div className="group pad">
          <ol className="steps">
            <li>Kurzbefehle-App öffnen, neuer Kurzbefehl „Life“.</li>
            <li>Aktion <b>Text diktieren</b> hinzufügen, Sprache Deutsch.</li>
            <li>Aktion <b>Inhalte von URL abrufen</b>: Adresse <code>{origin}/api/capture</code>, Methode POST, Header <code>Authorization</code> mit <code>Bearer</code> plus Erfassungsschlüssel, Text als Anfragetext.</li>
            <li>Einstellungen → Aktionstaste → Kurzbefehl → „Life“.</li>
            <li>Im Kurzbefehl „Im Teilen-Menü anzeigen“ einschalten. Dann landen YouTube- und Safari-Links mit einem Tipp hier.</li>
          </ol>
        </div>
        <p className="gnote">Den Erfassungsschlüssel legt Claude beim Einrichten des Servers an. Er gehört nur in den Kurzbefehl.</p>
      </section>
      </> : null}

      {tab === 'daten' ? <>
      <section className="gsec">
        <h2 className="glabel">Einrichten</h2>
        <div className="group">
          <Link className="cell tint" href="/einrichten"><span>Life neu einrichten</span>{Icon.chevronRight}</Link>
        </div>
        <p className="gnote">Lebenslinie, Standort, Projekte und Verbindungen in einem Durchgang. Einmal im Jahr schlägt Life das von selbst vor.</p>
      </section>
      <section className="gsec">
        <h2 className="glabel">Deine Daten</h2>
        <div className="group">
          <a className="cell tint" href="/api/export" download><span>Export herunterladen</span>{Icon.chevronRight}</a>
          <button type="button" className="cell danger" onClick={() => fetch('/api/auth/logout', { method: 'POST' }).then(() => { window.location.href = '/login'; })}>Abmelden</button>
        </div>
        <p className="gnote">Der Export ist eine Textdatei mit allen Einträgen, lesbar in jedem Programm, auch ohne diese App.</p>
      </section>
      <Rueckmeldung onToast={(t, k) => setToast(t, k)} />
      </> : null}

      <p className="foot">Life {VERSION} · Server in Deutschland</p>
      {toast}
      <TabBar />
    </main>
  );
}
