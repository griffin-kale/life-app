'use client';
import { useEffect } from 'react';
import { Ring } from './ringe';

/** Feste Farben für die drei Plätze aktiver Projekte, über die Tokens (Dunkel und Hell). */
export const PROJEKT_FARBE = ['var(--k-zeit)', 'var(--k-sozial)', 'var(--k-mental)'] as const;

/**
 * Fertig bekommt einen eigenen Moment (Weniger gleichzeitig, Stufe 4): Abschließen soll sich besser anfühlen als Anfangen.
 * Ring schließt sich, kurze Meldung, nach fünf Sekunden von selbst zu.
 */
export function ProjektFertig({ name, onZu }: { name: string; onZu: () => void }) {
  useEffect(() => { const t = setTimeout(onZu, 5000); return () => clearTimeout(t); }, [onZu]);
  return (
    <>
      <button type="button" className="blatt-scrim" aria-label="Schließen" onClick={onZu} />
      <div className="pj-fertig" role="alertdialog" aria-modal="true" aria-label="Projekt fertig">
        <span className="pj-fertig-ring"><Ring wert={1} farbe="var(--ok)" groesse={112} dicke={11} label="geschlossen" /></span>
        <b className="pj-fertig-titel">Fertig.</b>
        <p>„{name}“ ist abgeschlossen. Das war die schwierige Hälfte.</p>
        <button type="button" className="btn primary" onClick={onZu}>Weiter</button>
      </div>
    </>
  );
}
