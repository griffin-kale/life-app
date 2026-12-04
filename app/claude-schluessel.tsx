'use client';
import { useEffect, useState } from 'react';
import { api } from './ui';

type Stand = { quelle: 'life' | 'server' | null; ende: string | null; darf?: boolean };

/**
 * Claude-Schlüssel unter Einstellungen (0.34.1, Peter 4.12.2026): auf dem iPhone und dem Mac eintragen, ohne Terminal.
 * Life prüft den Schlüssel bei Anthropic, bevor es ihn verschlüsselt speichert. Zurück kommen nur die letzten vier Zeichen.
 */
export function ClaudeSchluessel({ onToast }: { onToast: (t: string, k?: 'ok' | 'err') => void }) {
  const [st, setSt] = useState<Stand | null>(null);
  const [offen, setOffen] = useState(false);
  const [schluessel, setSchluessel] = useState('');
  const [passwort, setPasswort] = useState('');
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  useEffect(() => { api<Stand>('/api/claude-schluessel').then(setSt).catch(() => setSt({ quelle: null, ende: null })); }, []);

  async function speichern(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      const neu = await api<Stand>('/api/claude-schluessel', { method: 'PUT', body: JSON.stringify({ schluessel: schluessel.trim(), passwort, code }) });
      setSt({ ...st, ...neu }); setOffen(false); setSchluessel(''); setPasswort(''); setCode('');
      onToast('Claude ist verbunden. Tipp auf Heute „Neu sortieren“.', 'ok');
    } catch (err) { onToast((err as Error).message, 'err'); }
    finally { setBusy(false); }
  }

  const text = st === null ? '…'
    : st.quelle === 'life' ? `Claude ist verbunden. Schlüssel aus Life, endet auf …${st.ende}.`
    : st.quelle === 'server' ? `Claude ist verbunden über den Schlüssel auf dem Server, endet auf …${st.ende}.`
    : 'Claude ist noch nicht verbunden.';

  return (
    <div className="cs">
      <p className="muted small">{text}</p>
      {st?.darf === false ? null : !offen ? (
        <button type="button" className="chipbtn" onClick={() => setOffen(true)}>{st?.quelle ? 'Neuen Schlüssel eintragen' : 'Schlüssel eintragen'}</button>
      ) : (
        <form className="cs-form" onSubmit={speichern} autoComplete="off">
          <ol className="cs-schritte small muted">
            <li>In der Claude Console (platform.claude.com) unter Settings → API keys auf „Create key“ tippen.</li>
            <li>Name „Life Server“, Linked account: ein Dienstkonto, dann anlegen.</li>
            <li>Den Schlüssel kopieren, in 1Password ablegen und hier einfügen.</li>
          </ol>
          <div className="field"><label htmlFor="cs-schluessel">Claude-Schlüssel</label>
            <input id="cs-schluessel" type="password" value={schluessel} onChange={(e) => setSchluessel(e.target.value)} placeholder="sk-ant-…" autoComplete="off" spellCheck={false} autoCapitalize="off" /></div>
          <div className="field"><label htmlFor="cs-passwort">Dein Life-Passwort</label>
            <input id="cs-passwort" type="password" value={passwort} onChange={(e) => setPasswort(e.target.value)} autoComplete="current-password" /></div>
          <div className="field"><label htmlFor="cs-code">Code aus der Authenticator-App</label>
            <input id="cs-code" inputMode="numeric" pattern="[0-9]*" maxLength={6} value={code} onChange={(e) => setCode(e.target.value.replace(/\D/g, ''))} autoComplete="one-time-code" /></div>
          <p className="gnote flush">Life fragt einmal bei Anthropic nach, ob der Schlüssel gilt, und speichert ihn dann verschlüsselt. Danach zeigt Life nur noch die letzten vier Zeichen.</p>
          <div className="cs-knoepfe">
            <button type="submit" className="btn primary" disabled={busy || !schluessel.trim().startsWith('sk-ant-') || !passwort || code.length !== 6}>{busy ? 'Prüft …' : 'Prüfen und speichern'}</button>
            <button type="button" className="linkbtn" onClick={() => { setOffen(false); setSchluessel(''); setPasswort(''); setCode(''); }}>Abbrechen</button>
          </div>
        </form>
      )}
    </div>
  );
}
