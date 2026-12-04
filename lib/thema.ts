/** Darstellung: wie das Gerät (Standard ab 0.38), Hell oder Dunkel. Steht in einem Cookie, damit der Server die Seite gleich richtig ausliefert. */
export const THEMEN = ['dark', 'light', 'system'] as const;
export type Thema = (typeof THEMEN)[number];
export const THEMA_COOKIE = 'life-thema';
export const themaAus = (v: string | undefined): Thema => (THEMEN as readonly string[]).includes(v ?? '') ? (v as Thema) : 'system';
/** Farbe der Statusleiste und des Browserrands pro Modus */
export const RAND = { dark: '#121621', light: '#E8EBF0' } as const;
