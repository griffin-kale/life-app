'use client';
import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { useEffect, useRef, useState } from 'react';
import { Icon, TabBar, TopBar, api } from '../ui';
import { useCockpit } from '../cockpit';
import { MiniRinge } from '../ringe';

type Konto = { href: string; name: string; farbe: string; konto: 'geschaeft' | 'koerper' | 'mental' | 'geld' | 'sozial' | 'zeit'; aktion: [string, string] };
/** Die eine Bereichsliste (0.33): Arbeit, Körper, Ruhe, Menschen, Geld, Zeit. Reihenfolge wie in lib/bereiche.ts. */
const KONTEN: Konto[] = [
  { href: '/ziele', name: 'Arbeit', farbe: 'var(--k-arbeit)', konto: 'geschaeft', aktion: ['Fokus starten', '/fokus'] },
  { href: '/koerper', name: 'Körper', farbe: 'var(--k-koerper)', konto: 'koerper', aktion: ['Essen festhalten', '/koerper/essen'] },
  { href: '/koerper/ruhe', name: 'Ruhe', farbe: 'var(--k-mental)', konto: 'mental', aktion: ['Ruhe starten', '/koerper/ruhe'] },
  { href: '/menschen', name: 'Menschen', farbe: 'var(--k-sozial)', konto: 'sozial', aktion: ['Wer ist dran?', '/menschen'] },
  { href: '/geld', name: 'Geld', farbe: 'var(--k-geld)', konto: 'geld', aktion: ['Ausgabe festhalten', '/geld?erfassen=1'] },
  { href: '/woche', name: 'Zeit', farbe: 'var(--k-zeit)', konto: 'zeit', aktion: ['Irgendwann ansehen', '/woche/parkplatz'] },
];

/** Leben (0.28, Peter 31.10.2026; seit 0.33 sechs Lebensbereiche): je ein Satz für heute und ein direkter Weg, darunter der Kompass. Ersetzt „Ich“. */
export default function Leben() {
  const { c } = useCockpit();
  const router = useRouter();
  // Verborgener Zugang zur Ablage (0.30): den Titel lange drücken. Kein Menüpunkt, kein Hinweis.
  const halten = useRef<ReturnType<typeof setTimeout> | null>(null);
  const los = () => { halten.current = setTimeout(() => router.push('/ablage'), 900); };
  const stopp = () => { if (halten.current) clearTimeout(halten.current); halten.current = null; };
  const [ringe, setRinge] = useState<Record<string, number | null> | null>(null);
  useEffect(() => { api<{ jetzt: { ringe: Record<string, number | null> } }>('/api/kompass').then((k) => setRinge(k.jetzt.ringe)).catch(() => {}); }, []);
  const f = c?.woche.fokus;
  const text = (k: Konto['konto']) => (k === 'geschaeft' ? (f ? `${f.erledigt} von ${f.von} Dingen der Woche erledigt` : c?.woche.wochenziel ? `Woche: ${c.woche.wochenziel}` : '') : c?.konten.find((x) => x.konto === k)?.text ?? '');
  return (
    <main className="wrap breit">
      <TopBar title="Leben" profil />
      <header className="head"><h1 className="title lb-titel" onPointerDown={los} onPointerUp={stopp} onPointerLeave={stopp} onPointerCancel={stopp} onContextMenu={(e) => e.preventDefault()}>Leben</h1></header>
      <div className="heute-raster">
        <section className="hl" aria-label="Lebensbereiche">
          <ul className="hl-liste">
            {KONTEN.map((k) => (
              <li key={k.href} className="az lb-konto" style={{ '--pj': k.farbe } as React.CSSProperties}>
                <Link href={k.href} className="az-kopf lb-kopf">
                  <span className="ck-name">{k.name}</span>
                  <span className="lb-text">{k.konto === 'koerper' && c?.erholung != null ? `${c.erholung} % Erholung · ` : ''}{text(k.konto) || 'Noch nichts für heute'}</span>
                </Link>
                <div className="az-fuss"><Link href={k.aktion[1]} className="az-weg">{k.aktion[0]}</Link></div>
              </li>
            ))}
          </ul>
        </section>
        <aside className="heute-rechts" aria-label="Kompass">
          <Link className="lb-kompass" href="/stand">
            <span className="hl-label">Kompass</span>
            {ringe ? <MiniRinge ringe={ringe} anzeige /> : null}
            <span className="hw-link">Wochenringe, Engpass, Richtung {Icon.chevronRight}</span>
          </Link>
        </aside>
      </div>
      <TabBar />
    </main>
  );
}
