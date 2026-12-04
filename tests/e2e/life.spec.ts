import './test-env';
import { randomBytes } from 'node:crypto';
import postgres from 'postgres';
import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { signSession } from '../../lib/session';
import { sql as testSql } from '../../lib/db';
import { umschluesseln } from '../../lib/tresor';
import { aufschliessen } from '../../lib/passwort-core';
import { TEST_ENV } from '../../playwright.config';
import { schritt, totp } from '../../lib/totp-core';

// Schreibende Anfragen brauchen die Herkunft von Life (Schutz vor CSRF). Der Browser schickt sie selbst, die Test-Anfragen hier ausdrücklich.
const H = { origin: TEST_ENV.PUBLIC_ORIGIN };

// Ein Durchlauf wie im echten Leben: einrichten, festhalten, sortieren lassen, abhaken, korrigieren,
// abmelden, wieder anmelden. Dazu die Schutzmechanismen, die nicht kaputtgehen dürfen.

test.describe.configure({ mode: 'serial' });

const EINTRAEGE = [
  'KGSt Angebot bis Freitag schicken',
  'Drei Geschichten von Behördenmenschen für die Plattform drehen',
  'Newsletter zum Plattform-Start an alle Fachbereiche',
  'Carlotta soll die Rechnungen der Boutique prüfen',
  'Mit Jonas über Content-Plan sprechen',
  'KGSt-Angebot rausschicken',
  'Alte Messe-Notizen Leipzig sortieren',
  'Mit den Kindern Laternen basteln',
  'Seneca: „Nicht wenig Zeit haben wir, sondern viel verschwenden wir.“',
  'Podcast mit Feuerwehr machen',
];

/** Meldet einen Browser-Kontext an, wie es ein zweites Gerät nach Face ID wäre. Nur mit dem Testgeheimnis. */
async function anmelden(context: BrowserContext, userId = 'peter') {
  process.env.SESSION_SECRET = TEST_ENV.SESSION_SECRET;
  const sid = randomBytes(24).toString('base64url');
  const sql = postgres(TEST_ENV.DATABASE_URL, { max: 1, onnotice: () => {} });
  await sql`insert into sitzungen (id, user_id) values (${sid}, ${userId})`;
  await sql.end();
  const { value } = await signSession({ sid, userId });
  await context.addCookies([{ name: 'life_session', value, url: TEST_ENV.PUBLIC_ORIGIN }]);
}

async function warteBisRuhig(page: Page, sekunden = 40) {
  await expect(page.locator('.working')).toHaveCount(0, { timeout: sekunden * 1000 });
}

test('Schutz: ohne Anmeldung keine Daten, falscher Schlüssel kein Erfassen, Sicherheits-Header', async ({ request, playwright }) => {
  expect((await request.get('/api/items')).status()).toBe(401);
  expect((await request.get('/api/checkin')).status()).toBe(401);
  expect((await request.get('/api/coach')).status()).toBe(401);
  for (const u of ['/api/stand', '/api/stand/1', '/api/kalender', '/api/saison', '/api/fokus']) expect((await request.get(u)).status(), u).toBe(401);
  // Die Musik liegt hinter der Anmeldung, wie alles andere
  expect((await request.get('/musik/m01.m4a', { maxRedirects: 0 })).status()).not.toBe(200);
  expect((await request.post('/api/kalender', { headers: H })).status()).toBe(401);
  // Ein Challenge-Cookie aus der offenen Anmeldung darf nie als Sitzung gelten
  const opt = await request.post('/api/auth/login-options', { headers: H });
  const ch = (opt.headers()['set-cookie'] || '').match(/life_challenge=([^;]+)/)?.[1];
  expect(ch).toBeTruthy();
  expect((await request.get('/api/export', { headers: { cookie: `life_session=${ch}` } })).status()).toBe(401);
  expect((await request.post('/api/capture', { headers: { authorization: 'Bearer falsch' }, data: { text: 'x' } })).status()).toBe(401);
  // CSRF: schreibende Anfragen nur mit der Herkunft von Life. Der Kurzbefehl mit Schlüssel braucht keine.
  expect((await request.post('/api/auth/login-options', { headers: { origin: 'https://boese.example' } })).status()).toBe(403);
  const ohne = await playwright.request.newContext({ baseURL: TEST_ENV.PUBLIC_ORIGIN });
  expect((await ohne.post('/api/auth/login-options')).status()).toBe(403);
  expect((await ohne.post('/api/items', { data: { text: 'x' } })).status()).toBe(403);
  expect((await ohne.post('/api/capture', { headers: { authorization: 'Bearer falsch' }, data: { text: 'x' } })).status()).toBe(401);
  await ohne.dispose();
  const health = await request.get('/api/health');
  expect(health.status()).toBe(200);
  expect(await health.json()).toEqual({ ok: true, db: 'ok', zeitplan: 'aus', backup: 'aus', restore: 'aus' });
  const login = await request.get('/login');
  const h = login.headers();
  expect(h['content-security-policy']).toContain("default-src 'self'");
  const script = h['content-security-policy'].match(/script-src ([^;]*)/)?.[1] ?? '';
  expect(script).toMatch(/'nonce-[A-Za-z0-9+/=]{20,}'/);
  expect(script).toContain("'strict-dynamic'");
  expect(script).not.toContain('unsafe-inline');
  // Jede Antwort hat eine neue Nonce, und Nexts eigene Skripte tragen sie
  const nonce = script.match(/'nonce-([^']+)'/)![1];
  expect((await request.get('/login')).headers()['content-security-policy']).not.toContain(nonce);
  expect(await login.text()).toContain(`nonce="${nonce}"`);
  expect(h['x-content-type-options']).toBe('nosniff');
  expect(h['referrer-policy']).toBe('no-referrer');
});

test('Ganzer Ablauf auf dem iPhone', async ({ page, context }) => {
  const fehler: string[] = [];
  page.on('pageerror', (e) => fehler.push('PAGEERR ' + e.message));
  page.on('console', (m) => { if (m.type() === 'error' && !m.text().includes('403')) fehler.push('CONSOLE ' + m.text()); });

  // Passkey wie Face ID: virtueller Authenticator im Browser
  const cdp = await context.newCDPSession(page);
  await cdp.send('WebAuthn.enable');
  await cdp.send('WebAuthn.addVirtualAuthenticator', { options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true } });

  await test.step('Einrichten: falscher Code abgelehnt, richtiger Code legt Passkey an', async () => {
    await page.goto('/setup');
    await page.fill('#tok', 'falsch-falsch-falsch-falsch-x');
    await page.click('text=Passkey anlegen');
    await expect(page.locator('.err')).toContainText('Einrichtungscode stimmt nicht');
    await page.fill('#tok', TEST_ENV.SETUP_TOKEN);
    await page.click('text=Passkey anlegen');
    await page.waitForURL('/');
    await expect(page.locator('h1')).toContainText('Heute');
  });

  await test.step('Einstellungen: Engpass, Ziele, Team', async () => {
    await page.goto('/einstellungen');
    // Vier Tabs (0.34.2): Claude zuerst, der Schlüssel ganz oben
    const tabs = page.getByRole('navigation', { name: 'Bereich der Einstellungen' });
    await expect(tabs.getByRole('button')).toHaveText(['Claude', 'Alltag', 'Geräte', 'Daten']);
    await expect(tabs.getByRole('button', { name: 'Claude' })).toHaveAttribute('aria-current', 'page');
    await expect(page.getByRole('heading', { name: 'Claude-Schlüssel' })).toBeVisible();
    await tabs.getByRole('button', { name: 'Alltag' }).click();
    await expect(page).toHaveURL(/\/einstellungen\?tab=alltag$/);
    await expect(page.getByRole('radiogroup', { name: 'Darstellung' })).toBeVisible();
    await tabs.getByRole('button', { name: 'Claude' }).click();
    await expect(page.getByRole('button', { name: /Gespeichert/ }).first()).toBeVisible();
    await page.fill('#ktx', 'Engpass: Zu wenige Leute auf der Plattform, Content hochfahren\nPrioritäten: Projekte, Plattform, Boutique');
    await page.fill('#ziele', 'Projekte\nPlattform\nBoutique\nPrivat');
    await page.fill('#team', 'Carlotta: Fachbereiche, Vertrieb');
    await page.getByRole('button', { name: 'Speichern' }).first().click();
    await expect(page.getByRole('button', { name: /Gespeichert/ }).first()).toBeVisible();
  });

  await test.step('Festhalten und von Claude sortieren lassen', async () => {
    await page.goto('/');
    // 0.35: der Engpass steht bei den Projekten der Woche
    await expect(page.locator('.engpass-zeile')).toContainText('Content hochfahren');
    await expect(page.locator('section[aria-label="Festhalten"]')).toHaveCount(0);
    await expect(page.locator('section[aria-label="Heute im Kalender"]')).toHaveCount(0);
    await expect(page.locator('.coach-leiste')).toHaveCount(0);
    // „+“ unten öffnet das kurze Feld, „Gespräch öffnen“ klappt die Zeile Coach auf
    await page.evaluate(() => window.dispatchEvent(new Event('life-festhalten')));
    const kurzFeld = page.getByRole('dialog', { name: 'Was geht dir durch den Kopf?' });
    await expect(kurzFeld.getByLabel('Was geht dir durch den Kopf?')).toBeFocused();
    await kurzFeld.getByRole('button', { name: 'Gespräch öffnen' }).click();
    await expect(page.getByRole('button', { name: /^Coach/ })).toHaveAttribute('aria-expanded', 'true');
    const blatt = page.locator('.hb-coach');
    const feld = blatt.getByLabel('Was geht dir durch den Kopf?');
    // Ein Feld, ein Knopf: Life hält fest, Claude erkennt Fragen an den Coach
    await expect(blatt.getByRole('button', { name: 'Coach fragen' })).toHaveCount(0);
    for (const t of EINTRAEGE) {
      await feld.fill(t);
      await blatt.getByRole('button', { name: 'Senden' }).click();
      await expect(feld).toHaveValue('');
    }
    // Spur im Gespräch: das Letzte steht unten, Ältere hinter „Ganzes Gespräch“
    await expect(blatt.locator('.chat-zeile.fest')).toHaveCount(4);
    await expect(blatt.locator('.chat-zeile.fest').last()).toContainText(EINTRAEGE.at(-1)!);
    await blatt.getByRole('button', { name: /Ganzes Gespräch/ }).click();
    // Die Sortierung im Hintergrund darf die beiden KGSt-Einträge schon zusammengeführt haben: dann einer weniger
    await expect(blatt.locator('.chat-zeile.fest').filter({ hasText: 'Podcast mit Feuerwehr' })).toHaveCount(1);
    expect([EINTRAEGE.length - 1, EINTRAEGE.length]).toContain(await blatt.locator('.chat-zeile.fest').count());
    for (const t of EINTRAEGE.filter((t) => !t.includes('KGSt'))) await expect(blatt.locator('.chat-zeile.fest').filter({ hasText: t })).toHaveCount(1);
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/coach-blatt.png' });
    await page.getByRole('button', { name: /^Coach/ }).click();
    await expect(blatt).toHaveCount(0);
    await warteBisRuhig(page);
    await page.reload();
    await warteBisRuhig(page);
    // 0.35: Heute ist die Übersicht. Die Aufgaben des Tages stehen als gleiche Zeilen, Check-ins als erste Zeile in derselben Form
    const liste = page.locator('section[aria-label="Aufgaben heute"]');
    const zeilen = liste.locator('li.az');
    // 0.37: Heute gehört Peter. Claudes Wahl steht als Vorschlag darunter, die Liste selbst ist leer, bis er etwas dazunimmt
    await expect(zeilen).toHaveCount(0);
    await expect(liste).toContainText('Deine Liste für heute ist leer');
    const vor = page.locator('section[aria-label="Vorschläge von Claude"] li.az');
    await expect(vor).toHaveCount(3);
    await expect(vor.first().locator('.az-titel')).toContainText(/Newsletter|Behörden-Geschichten/);
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/heute-vorschlaege.png' });
    for (let n = 3; n > 0; n--) { await vor.first().getByRole('button', { name: /^Auf Heute: / }).click(); await expect(vor).toHaveCount(n - 1); }
    await expect(zeilen).toHaveCount(3);
    await expect(zeilen.first().locator('.az-titel')).toContainText(/Newsletter|Behörden-Geschichten/);
    // Festhalten auf Heute steht sofort am Ende der Liste und bleibt dort, auch wenn Claude es für eine Idee hält
    await page.locator('form.az-fest').getByLabel('Festhalten').fill('Erfundene Idee: vielleicht irgendwann ein Hörbuch');
    await page.locator('form.az-fest').getByLabel('Festhalten').press('Enter');
    await expect(zeilen).toHaveCount(4);
    await expect(zeilen.last().locator('.az-titel')).toContainText('Hörbuch');
    await warteBisRuhig(page);
    await page.reload();
    await expect(zeilen).toHaveCount(4);
    // Eigene Reihenfolge: die letzte nach oben, sie bleibt nach dem Neuladen dort. Danach wieder runter von Heute
    const letzte = (await zeilen.last().locator('.az-titel').innerText()).trim();
    for (let n = 0; n < 3; n++) {
      await page.getByRole('button', { name: `Mehr: ${letzte}` }).click();
      await page.getByRole('dialog', { name: 'Mehr zu dieser Aufgabe' }).getByRole('button', { name: 'Nach oben' }).click();
      await expect(zeilen.nth(2 - n).locator('.az-titel')).toHaveText(letzte);
    }
    await page.reload();
    await expect(zeilen.first().locator('.az-titel')).toHaveText(letzte);
    expect((await page.request.put('/api/heute', { headers: H, data: { reihenfolge: ['11111111-1111-4111-8111-111111111111'] } })).status()).toBe(409);
    await page.getByRole('button', { name: `Mehr: ${letzte}` }).click();
    await page.getByRole('dialog', { name: 'Mehr zu dieser Aufgabe' }).getByRole('button', { name: 'Nicht heute' }).click();
    await expect(zeilen).toHaveCount(3);
    await expect(zeilen.first().getByRole('button', { name: /^Beginnen: / })).toBeEnabled();
    await expect(page.getByRole('dialog', { name: 'Fokus' })).toHaveCount(0);
    await expect(page.locator('section[aria-label="Projekte diese Woche"]').getByRole('link', { name: 'Drei Projekte festlegen' })).toHaveAttribute('href', '/projekte');
    await expect(page.locator('section[aria-label="Liste"]')).toHaveCount(0);
    await expect(page.locator('section[aria-label="Als Nächstes"]')).toHaveCount(0);
    // MAYA (0.33): höchstens fünf Blöcke, kein Cockpit, keine Konten, keine Schnellzugriffe mehr auf Heute
    await expect(page.locator('section[aria-label="Cockpit"]')).toHaveCount(0);
    await expect(page.locator('section[aria-label="Konten heute"]')).toHaveCount(0);
    await expect(page.locator('section[aria-label="Schnellzugriffe"]')).toHaveCount(0);
    await expect(page.locator('section[aria-label="Danach"]')).toHaveCount(0);
    await expect(page.locator('.tgrund')).toHaveCount(0);
    // Der Engpass steht als eine Zeile über der einen Sache, ohne Erklärung
    await expect(page.locator('.engpass-zeile')).not.toContainText('Zahlt ein');
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/heute-iphone.png' });
  });

  await test.step('Nicht heute und Rückgängig', async () => {
    const zeilen = page.locator('section[aria-label="Aufgaben heute"] li.az');
    const erste = (await zeilen.first().locator('.az-titel').innerText()).trim();
    await page.getByRole('button', { name: `Mehr: ${erste}` }).click();
    await page.getByRole('dialog', { name: 'Mehr zu dieser Aufgabe' }).getByRole('button', { name: 'Nicht heute' }).click();
    await expect(page.locator('.toast')).toContainText('In die Woche geschoben');
    await expect(zeilen).toHaveCount(2);
    await page.locator('.toast button').click();
    await expect(zeilen).toHaveCount(3);
    await expect(zeilen.first().locator('.az-titel')).toHaveText(erste);
  });

  await test.step('Fokus: Beginnen öffnet den einen Bildschirm, Pause, Weiter, zur Übersicht und zurück, Abzeichnen holt die nächste', async () => {
    const liste = page.locator('section[aria-label="Aufgaben heute"]');
    const erste = (await liste.locator('li.az .az-titel').first().innerText()).trim();
    await page.getByRole('button', { name: `Beginnen: ${erste}` }).click();
    const fokus = page.getByRole('dialog', { name: 'Fokus' });
    await expect(fokus.locator('.fo-titel')).toHaveText(erste);
    await expect(fokus.getByRole('timer')).not.toHaveText('0:00', { timeout: 4000 });
    // Im Fokus stehen genau zwei Knöpfe und der Weg zurück
    await expect(fokus.getByRole('button')).toHaveCount(3);
    // Während die Stoppuhr läuft, bietet der Fokus keinen zweiten Block an: er führt zurück nach Heute
    expect((await (await page.request.post('/api/fokus', { headers: H, data: { aktion: 'start', minuten: 25, pause: 5, musik: 'stille' } })).json()).error).toContain('läuft schon');
    await fokus.getByRole('button', { name: 'Pause' }).click();
    await expect(fokus.locator('.fo-stand')).toHaveText('Pause');
    await fokus.getByRole('button', { name: 'Weiter' }).click();
    await expect(fokus.locator('.fo-stand')).toContainText('läuft');
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/heute-stoppuhr.png' });
    // H führt zur Übersicht: die Zeile läuft weiter und trägt die Zeit, andere Aufgaben lassen sich nicht starten
    await page.keyboard.press('h');
    await expect(fokus).toHaveCount(0);
    await expect(liste.locator('li.az.laeuft .az-titel')).toHaveText(erste);
    await expect(liste.getByRole('button', { name: /^Beginnen: / }).first()).toBeDisabled();
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/heute-laeuft.png' });
    await page.getByRole('button', { name: `Fokus öffnen: ${erste}` }).click();
    await fokus.getByRole('button', { name: 'Abzeichnen' }).click();
    await expect(liste.locator('.hl-status')).toContainText(erste);
    await expect(fokus).toHaveCount(0);
    await expect(liste.locator('li.az .az-titel').first()).not.toHaveText(erste);
    const erledigt = page.locator('section[aria-label="Erledigt heute"]');
    await expect(erledigt).toContainText(erste);
    await expect(erledigt.locator('.li-stand')).toHaveText('1');
    const h = await (await page.request.get('/api/heute')).json();
    expect(h.block).toBeNull();
    expect(Object.values(h.zeiten as Record<string, number>).length).toBe(1);
  });

  await test.step('Woche: Kalender, Rhythmen, Stapel, Doppelte zusammengeführt', async () => {
    await page.goto('/woche');
    await warteBisRuhig(page);
    // Life 2.0: sieben Tage, Rhythmen mit fünf Konten, keine Kacheln mit Nullen mehr
    await expect(page.locator('section[aria-label="Kalender"]')).toBeVisible();
    await expect(page.locator('section[aria-label="Rhythmen"] .rh-zeile')).toHaveCount(5);
    await expect(page.locator('section[aria-label="Rhythmen"]')).toContainText('Aufgabe');
    await expect(page.locator('section[aria-label="Bereiche"]')).toHaveCount(0);
    await expect(page.locator('section[aria-label="Mehr zur Woche"]')).toContainText('Irgendwann');
    await expect(page.locator('main')).toContainText('Delegieren');
    await expect(page.locator('main')).toContainText('an Carlotta');
    await expect(page.locator('main')).toContainText('Streichen vorgeschlagen');
    await expect(page.locator('.ttitle', { hasText: 'KGSt' })).toHaveCount(1);
    await page.goto('/woche/ziele');
    await expect(page.locator('main')).toContainText('Plattform');
    // Plan (0.28): Woche und Saison sind zwei Ansichten. Ohne Saison stehen die bisherigen Ziele mit Fortschritt da, dazu der Stand
    await page.locator('.tabbar').getByRole('link', { name: 'Plan' }).click();
    await page.waitForURL('/woche');
    await page.getByRole('navigation', { name: 'Zeitraum' }).getByRole('link', { name: 'Saison' }).click();
    await page.waitForURL('/ziele');
    await expect(page.getByRole('navigation', { name: 'Zeitraum' }).getByRole('link', { name: 'Saison' })).toHaveAttribute('aria-current', 'page');
    await expect(page.locator('section[aria-label="Neue Saison"]')).toContainText('Plattform');
    await expect(page.locator('main').getByRole('link', { name: /^Kompass/ })).toHaveAttribute('href', '/stand');
    expect((await page.request.get('/woche/gibtsnicht')).status()).toBe(404);
  });

  await test.step('Projekte: drei aktiv, ein viertes nur per Tausch, geparkte Aufgaben verschwinden, Fertig', async () => {
    await page.goto('/projekte');
    await expect(page.getByRole('navigation', { name: 'Zeitraum' }).getByRole('link', { name: 'Projekte' })).toHaveAttribute('aria-current', 'page');
    await expect(page.locator('.eyebrow')).toHaveText('0 von 3 aktiv');
    for (const [name, h] of [['Erfundenes Gartenhaus', '6'], ['Erfundener Halbmarathon', '4'], ['Erfundenes Buchkapitel', '2']]) {
      await page.getByRole('button', { name: /^Neues Projekt/ }).click();
      const b = page.getByRole('dialog', { name: 'Neues Projekt' });
      await b.getByLabel('Name').fill(name);
      await b.getByRole('radio', { name: h, exact: true }).click();
      await b.getByLabel('Nächster Schritt (frei)').fill('Ersten Schritt machen');
      await b.getByRole('button', { name: 'Projekt anlegen' }).click();
      await expect(page.locator('.toast')).toContainText('Projekt ist aktiv');
    }
    await expect(page.locator('.pj-karte')).toHaveCount(3);
    await expect(page.locator('.eyebrow')).toHaveText('3 von 3 aktiv');
    // Das vierte geht nur per Tausch, auch an der Schnittstelle vorbei nicht
    const viertes = await page.request.post('/api/projekte', { headers: H, data: { aktion: 'neu', name: 'Erfundenes viertes' } });
    expect(viertes.status()).toBe(409);
    expect((await viertes.json()).error).toContain('Drei Projekte sind aktiv');
    await page.getByRole('button', { name: /^Neues Projekt \(nur per Tausch\)/ }).click();
    const neu = page.getByRole('dialog', { name: 'Neues Projekt' });
    await neu.getByLabel('Name').fill('Erfundener Podcast');
    await neu.getByRole('button', { name: 'Anlegen und tauschen' }).click();
    const tausch = page.getByRole('dialog', { name: 'Tauschen' });
    await expect(tausch.getByRole('button', { name: 'Tauschen' })).toBeDisabled();
    await tausch.getByRole('radio', { name: 'Erfundenes Buchkapitel' }).click();
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/projekte-tausch.png' });
    await tausch.getByRole('button', { name: 'Tauschen' }).click();
    await expect(page.locator('.toast')).toContainText('Erfundener Podcast');
    await expect(page.locator('.pj-karte')).toHaveCount(3);
    await expect(page.locator('.pj-karte', { hasText: 'Erfundener Podcast' })).toBeVisible();
    await page.getByRole('button', { name: /^Geparkt · 1/ }).click();
    await expect(page.locator('.pj-liste')).toContainText('Erfundenes Buchkapitel');
    const ps: { id: number; name: string; status: string }[] = (await (await page.request.get('/api/projekte')).json()).projekte;
    expect(ps.filter((p) => p.status === 'aktiv').length).toBe(3);
    const garten = ps.find((p) => p.name === 'Erfundenes Gartenhaus')!;
    // Eine Aufgabe gehört zum Gartenhaus: geparkt verschwindet sie aus Heute, aktiv kommt sie in die Woche zurück
    const h0 = await (await page.request.get('/api/heute')).json();
    const aufgabe = (h0.items as { id: string; stapel: string; text: string }[]).find((i) => i.text.includes('Messe-Notizen'))!;
    expect((await page.request.patch(`/api/items/${aufgabe.id}`, { headers: H, data: { projekt: garten.id } })).status()).toBe(200);
    expect((await page.request.patch(`/api/projekte/${garten.id}`, { headers: H, data: { status: 'geparkt' } })).status()).toBe(200);
    expect(((await (await page.request.get('/api/heute')).json()).items as { id: string }[]).some((i) => i.id === aufgabe.id)).toBe(false);
    // Zwei aktiv, Platz frei: zurückholen geht direkt
    expect((await page.request.patch(`/api/projekte/${garten.id}`, { headers: H, data: { status: 'aktiv' } })).status()).toBe(200);
    const zurueck = ((await (await page.request.get('/api/heute')).json()).items as { id: string; stapel: string; projekt_id: number }[]).find((i) => i.id === aufgabe.id);
    expect(zurueck?.projekt_id).toBe(garten.id);
    // Fremde Projekte gibt es nicht, kaputte Status auch nicht
    expect((await page.request.patch('/api/projekte/999999', { headers: H, data: { status: 'aktiv' } })).status()).toBe(409);
    expect((await page.request.patch(`/api/projekte/${garten.id}`, { headers: H, data: { status: 'weg' } })).status()).toBe(409);
    // Heute zeigt die drei als eine Zeile mit Stunden
    await page.goto('/');
    await expect(page.locator('section[aria-label="Projekte diese Woche"] .hw-projekte li')).toHaveCount(3);
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/heute-projekte.png' });
    // Fertig bekommt einen eigenen Moment
    await page.goto('/projekte');
    await page.locator('.pj-karte', { hasText: 'Erfundener Podcast' }).getByRole('button', { name: 'Fertig' }).click();
    await expect(page.getByRole('alertdialog', { name: 'Projekt fertig' })).toContainText('Erfundener Podcast');
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/projekt-fertig.png' });
    await page.getByRole('alertdialog', { name: 'Projekt fertig' }).getByRole('button', { name: 'Weiter' }).click();
    await expect(page.locator('.pj-karte')).toHaveCount(2);
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/projekte.png', fullPage: true });
  });

  await test.step('Claude: abgeschnittene Antwort wird mit mehr Platz wiederholt', async () => {
    const r = await (await page.request.post('/api/items', { headers: H, data: { text: 'Langer diktierter Gedanke zum ABSCHNEIDEN, Umfrage seitenweise statt scrollen' } })).json();
    await expect.poll(async () => { const it = await (await page.request.get(`/api/items/${r.id}`)).json(); return it.status === 'neu' && !it.fehler ? 'wartet' : (it.fehler ?? 'ok'); }, { timeout: 15000 }).toBe('ok');
  });

  await test.step('Eintrag öffnen und zurück', async () => {
    await page.goto('/');
    await page.locator('.hl-liste a.az-titel').first().click();
    await expect(page.locator('main')).toContainText('Priorität');
    await expect(page.locator('.back')).toContainText('Heute');
    await page.locator('.back').click();
    await page.waitForURL('/');
  });

  await test.step('Logbuch mit Filter Erledigt', async () => {
    await page.goto('/archiv');
    await page.locator('.filters').getByText('Erledigt').click();
    await expect(page.locator('.log li')).toHaveCount(1);
  });

  await test.step('Einrichten: Lebenslinie mit Vorschlag, Standort, Engpass, fertig (0.39)', async () => {
    await page.goto('/');
    const zeile = page.getByRole('link', { name: /Life einrichten/ });
    await expect(zeile).toBeVisible();
    await zeile.click();
    await page.waitForURL('/einrichten');
    await expect(page.getByRole('heading', { name: 'Life einrichten' })).toBeVisible();
    await expect(page.locator('.tabbar')).toHaveCount(0);
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/einrichten-start.png' });
    await page.getByRole('button', { name: 'Los' }).click();
    await expect(page.getByRole('heading', { name: 'Wie sieht dein Leben in 20 Jahren aus?' })).toBeVisible();
    await page.getByLabel('Ziel').fill('Erfundener Hof an der Küste, drei freie Tage pro Woche.');
    await page.getByLabel('Und die Arbeit?').fill('Erfundene Firma läuft ohne mich.');
    await page.getByRole('button', { name: 'Weiter' }).click();
    // Fünf Jahre: Claude leitet aus der Stufe darüber ab, übernommen wird nur auf Tipp
    await expect(page.locator('.ein-oben')).toContainText('Erfundener Hof an der Küste');
    await page.getByRole('button', { name: 'Vorschlag von Claude' }).click();
    await expect(page.locator('.ein-vorschlag')).toContainText('Erfundenes Eigenkapital');
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/einrichten-vorschlag.png' });
    await page.getByRole('button', { name: 'Übernehmen' }).click();
    await expect(page.getByLabel('Ziel')).toHaveValue('Erfundenes Eigenkapital für den Hof steht.');
    await page.getByRole('button', { name: 'Weiter' }).click();
    for (let k = 0; k < 3; k++) await page.getByRole('button', { name: 'Weiter' }).click();
    await expect(page.getByRole('heading', { name: 'Wo stehst du gerade?' })).toBeVisible();
    await page.getByRole('radiogroup', { name: 'Körper' }).getByRole('radio', { name: 'Gut', exact: true }).click();
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/einrichten-standort.png' });
    await page.getByRole('button', { name: 'Weiter' }).click();
    await page.getByRole('radiogroup', { name: 'Bereich' }).getByRole('radio', { name: 'Ruhe' }).click();
    await page.getByLabel('Etwas dazu sagen').fill('erfundene Unruhe am Abend');
    await page.getByRole('button', { name: 'Weiter' }).click();
    await expect(page.getByRole('heading', { name: 'Woran arbeitest du privat?' })).toBeVisible();
    await page.getByRole('button', { name: 'Weiter' }).click();
    await expect(page.getByRole('heading', { name: 'Life an dich anpassen' })).toBeVisible();
    await page.getByRole('button', { name: 'Weiter' }).click();
    await expect(page.locator('.ein-zitat')).toContainText('Erfundener Hof');
    await page.getByRole('button', { name: 'Zu Heute' }).click();
    await page.waitForURL('/');
    await expect(page.getByRole('link', { name: /Life einrichten/ })).toHaveCount(0);
    const linie = (await (await page.request.get('/api/lebenslinie')).json()).linie;
    expect(linie.map((s: { stufe: string }) => s.stufe)).toEqual(['zwanzig', 'fuenf', 'jahr', 'saison', 'woche']);
    expect(linie[1].ziel).toBe('Erfundenes Eigenkapital für den Hof steht.');
    expect(linie[0].arbeit).toBe('Erfundene Firma läuft ohne mich.');
    expect((await (await page.request.get('/api/settings')).json()).kontext).toMatch(/^Engpass: Ruhe: erfundene Unruhe am Abend/m);
    expect((await (await page.request.get('/api/einrichten')).json()).faellig).toBeNull();
  });

  await test.step('Keine Seite scrollt seitlich auf 390 px', async () => {
    for (const p of ['/', '/woche', '/koerper', '/koerper/training', '/koerper/ruhe', '/koerper/nacht', '/koerper/bewegung', '/koerper/essen', '/einstellungen/heute', '/geld', '/geld/monatlich', '/geld/sparen', '/menschen', '/leben', '/ziele', '/ziele/neu', '/projekte', '/fokus', '/morgen', '/abschluss', '/archiv', '/einstellungen', '/wochenstart', '/stand', '/stand/1', '/einrichten']) {
      await page.goto(p);
      expect(await page.evaluate(() => document.documentElement.scrollWidth), p).toBeLessThanOrEqual(390);
    }
  });

  await test.step('Morgen und Abschluss als Blatt: zum Antippen, speichern als Check-in', async () => {
    // Der Wochenbogen steht nicht mehr auf „Woche“, er läuft alle zwei Wochen in der Wochenrunde
    await page.goto('/woche');
    await expect(page.locator('section[aria-label="Wochenbogen"]')).toHaveCount(0);
    await page.goto('/morgen');
    const m = page.getByRole('group', { name: 'Morgen' });
    await m.getByRole('radiogroup', { name: 'Wie erholt fühlst du dich?' }).getByRole('radio', { name: 'gut' }).click();
    await expect(m.getByRole('heading', { name: 'Was von gestern übrig ist' })).toBeInViewport();
    await m.getByRole('button', { name: 'Weiter' }).click();
    await expect(m.getByRole('radiogroup', { name: 'Die eine Sache' }).getByRole('radio').first()).toHaveAttribute('aria-checked', 'true');
    await m.getByRole('button', { name: 'Tag starten' }).click();
    await page.waitForURL('/');
    await expect(page.locator('.toast')).toContainText('Der Tag steht');
    expect((await (await page.request.get('/api/checkin')).json()).erledigt.morgen).toBe(true);
    await page.goto('/abschluss');
    const a = page.getByRole('group', { name: 'Abend-Check-in' });
    await expect(a.locator('.task').first()).toBeVisible();
    await a.getByRole('button', { name: 'Weiter' }).click();
    await a.getByRole('button', { name: 'Weiter' }).click();
    await a.getByRole('button', { name: 'Tag abschließen' }).click();
    await expect(page.locator('.toast')).toContainText('Tipp an, wie der Tag war');
    await a.getByRole('radiogroup', { name: 'Wie war der Tag?' }).getByRole('radio', { name: 'gut' }).click();
    await a.getByRole('group', { name: 'Was hat Kraft gekostet?' }).getByRole('button', { name: 'Termine' }).click();
    await a.getByLabel('Drei gute Dinge von heute').fill('Erfundener guter Moment');
    await a.getByRole('button', { name: 'Tag abschließen' }).click();
    await page.waitForURL('/');
    await expect(page.locator('.toast')).toContainText('Der Tag ist zu');
    expect((await (await page.request.get('/api/checkin')).json()).erledigt.abend).toBe(true);
  });

  await test.step('Morgen und Abend per Schnittstelle, Coach antwortet mit echten Namen', async () => {
    expect((await page.request.post('/api/checkin', { headers: H, data: { art: 'morgen', antworten: {} } })).status()).toBe(400);
    expect((await page.request.post('/api/checkin', { headers: H, data: { art: 'morgen', antworten: { erholung: { wert: 4 } } } })).status()).toBe(200);
    expect((await page.request.post('/api/checkin', { headers: H, data: { art: 'abend', antworten: { tag: { wert: 2 }, kraft: { auswahl: ['Termine', 'erfunden'] }, plan: { aufgabe: 'Newsletter schreiben', zeit: 'am Vormittag' } } } })).status()).toBe(200);
    await expect.poll(async () => (await (await page.request.get('/api/coach')).json()).morgen?.text ?? '', { timeout: 20_000 }).toContain('Newsletter');
    // Morgen und Abend entstehen nacheinander im Hintergrund
    await expect.poll(async () => (await (await page.request.get('/api/coach')).json()).abend?.text ?? '', { timeout: 20_000 }).toContain('Plan für morgen');
    const c = await (await page.request.get('/api/coach')).json();
    expect(c.morgen.geste).toContain('Carlotta');
    expect(JSON.stringify(c)).not.toContain('[Person');
    expect(c.abend.text).toContain('Plan für morgen');
  });
  await test.step('Heute: Als Nächstes, Saison heute, Coach zum Ansprechen', async () => {
    await page.goto('/');
    // MAYA (0.33, Richtung B): Als Nächstes als eine Zeile, ohne Challenge ein leiser Einstieg statt der Karte
    // Weniger gleichzeitig (0.34): Als Nächstes und Saison heute sind keine Standard-Blöcke mehr, der Fokusblock liegt im Blatt
    await expect(page.locator('section[aria-label="Als Nächstes"]')).toHaveCount(0);
    await expect(page.locator('section[aria-label="Empfohlen für dich"]')).toHaveCount(0);
    await page.getByRole('button', { name: /^Mehr: / }).first().click();
    await expect(page.getByRole('dialog', { name: 'Mehr zu dieser Aufgabe' }).getByRole('link', { name: /Fokusblock/ })).toHaveAttribute('href', /^\/fokus/);
    await page.keyboard.press('Escape');
    const ck = await (await page.request.get('/api/heute/cockpit')).json();
    expect(ck.konten.map((k: { konto: string }) => k.konto)).toEqual(['zeit', 'koerper', 'mental', 'sozial', 'geld']);
    // Ein normaler Gedanke im kurzen Feld: festgehalten, das Feld geht zu
    await page.evaluate(() => window.dispatchEvent(new Event('life-festhalten')));
    const kurz = page.getByRole('dialog', { name: 'Was geht dir durch den Kopf?' });
    await kurz.getByLabel('Was geht dir durch den Kopf?').fill('Erfundene Idee für den Herbst');
    await kurz.getByRole('button', { name: 'Senden' }).click();
    await expect(page.locator('.toast')).toContainText('Festgehalten');
    await expect(kurz).toHaveCount(0);
    // Eine Frage im kurzen Feld: Claude erkennt sie, der Coach antwortet im Gespräch
    await page.evaluate(() => window.dispatchEvent(new Event('life-festhalten')));
    await kurz.getByLabel('Was geht dir durch den Kopf?').fill('Ich bin müde, was jetzt?');
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/coach-feld.png' });
    await kurz.getByRole('button', { name: 'Senden' }).click();
    const coach = page.locator('.hb-coach');
    await expect(coach.locator('.chat-zeile.coach').last()).toContainText('NSDR');
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/coach-antwort.png' });
    // Die Frage landet nicht in den Stapeln
    const offen: { text: string }[] = (await (await page.request.get('/api/heute')).json()).items;
    expect(offen.some((i) => i.text.includes('Ich bin müde'))).toBe(false);
    await coach.getByLabel('Was geht dir durch den Kopf?').fill('Soll Carlotta das Angebot übernehmen, was jetzt?');
    await coach.getByRole('button', { name: 'Senden' }).click();
    await expect(coach.locator('.chat-zeile.coach:not(.working)')).toHaveCount(2);
    await expect(coach.locator('.chat-zeile.ich').last()).toContainText('Carlotta');
    const v = await (await page.request.get('/api/coach/chat')).json();
    expect(v.verlauf.length).toBe(4);
    const prompts: string[] = await (await page.request.get('http://127.0.0.1:4010/prompts')).json();
    const chat = prompts.filter((x) => x.startsWith('COACH CHAT'));
    expect(chat.length).toBe(2);
    expect(chat.join(' ')).not.toContain('Carlotta');
    expect((await page.request.post('/api/coach/chat', { headers: H, data: { text: '' } })).status()).toBe(400);
  });

  await test.step('Körper: WHOOP verbinden und abgleichen, Warnsignal bei kurzen Nächten', async () => {
    await page.goto('/koerper');
    await page.getByRole('link', { name: 'WHOOP verbinden' }).click();
    await page.waitForURL('/koerper');
    await expect(page.locator('.toast')).toContainText('WHOOP ist verbunden');
    await expect(page.locator('main')).not.toContainText('Abgeglichen');
    await page.goto('/koerper/nacht');
    await page.getByRole('button', { name: 'Jetzt abgleichen' }).click();
    await expect(page.locator('main')).toContainText('6:00');
    await page.goto('/koerper');
    await expect(page.locator('.nacht-karte')).toContainText(/40\s?%/);
    await expect(page.locator('main')).toContainText('Drei Nächte unter 6,5 Stunden');
    await expect(page.locator('section[aria-label="Bereiche"]')).toContainText('40 Min.');
    await page.locator('.nacht-karte').click();
    await page.waitForURL('/koerper/nacht');
    await expect(page.locator('.werte')).toContainText('6:00');
    await page.goto('/koerper/bewegung');
    await expect(page.locator('main')).toContainText('40 / 180 Min.');
    await page.goto('/koerper/essen');
    await expect(page.locator('.gnote', { hasText: 'Ziel: 1,6 g' })).toContainText('82 kg');
    await page.goto('/koerper');
  });

  await test.step('Training: Satz abhaken, Pause, Feedback, Satzzahl steigt', async () => {
    // Der Knopf auf Körper steht nur an Trainingstagen. Der Test läuft an jedem Wochentag, deshalb direkt zur Einheit.
    await page.goto('/koerper/training');
    const beine = page.locator('section[aria-label="Goblet-Kniebeuge"]');
    await beine.getByRole('button', { name: 'Satz 1' }).click();
    await expect(page.locator('.pausebar')).toContainText('1:30');
    await page.locator('.pausebar').getByRole('button', { name: 'Weiter' }).click();
    await beine.getByRole('button', { name: 'Satz 2' }).click();
    await page.getByRole('button', { name: 'Einheit beenden' }).click();
    await page.getByRole('radiogroup', { name: 'Pump Beine' }).getByRole('radio', { name: 'wenig' }).click();
    await page.getByRole('radiogroup', { name: 'Muskelkater Beine' }).getByRole('radio', { name: 'kein Muskelkater' }).click();
    await page.getByRole('button', { name: 'Speichern' }).click();
    await expect(page.locator('main')).toContainText('2 Sätze sind festgehalten');
    const plan = await (await page.request.get('/api/training')).json();
    expect(plan.stand.volumen.beine).toBe(3);
    await page.getByRole('link', { name: 'Zurück zu Körper' }).click();
    await expect(page.locator('main')).toContainText('1 / 3');
  });

  await test.step('Essen: Barcode per Nummer und Mahlzeit per Satz', async () => {
    await page.locator('section[aria-label="Bereiche"]').getByRole('link', { name: '+ Mahlzeit' }).click();
    await page.waitForURL('/koerper/essen');
    await page.getByRole('button', { name: 'Barcode scannen' }).click();
    await page.getByLabel('Barcode-Nummer').fill('4000000000001');
    await page.getByRole('button', { name: 'Suchen' }).click();
    await expect(page.locator('.produkt')).toContainText('Skyr natur');
    await expect(page.getByRole('radio', { name: '1 Portion (150 g)' })).toHaveAttribute('aria-checked', 'true');
    await page.locator('.produkt').getByRole('button', { name: 'Festhalten' }).click();
    await expect(page.locator('.essen-liste')).toContainText('Skyr natur');
    await expect(page.locator('.essen-liste')).toContainText('150 g');
    await page.fill('#essen-text', 'Bowl mit Hähnchen, Reis und Gemüse, große Portion');
    await page.getByRole('button', { name: 'Schätzen und festhalten' }).click();
    await expect(page.locator('.essen-liste')).toContainText('Bowl mit Hähnchen');
    await expect(page.locator('.essen-liste')).toContainText('40–55 g Protein');
    expect((await page.request.get('/api/essen/barcode?ean=12ab')).status()).toBe(400);
  });

  await test.step('Ruhe: Wim Hof erst nach Sicherheitsfragen, Stille läuft durch und zählt', async () => {
    await page.goto('/koerper/ruhe');
    const wh = page.locator('section[aria-label="Wim-Hof-Atmung"]');
    await expect(wh.getByRole('button', { name: 'Verstanden' })).toBeDisabled();
    for (const b of await wh.getByRole('group', { name: 'Sicherheit' }).getByRole('button').all()) await b.click();
    await wh.getByRole('button', { name: 'Verstanden' }).click();
    await expect(wh.getByRole('button', { name: 'Starten' })).toBeVisible();
    await page.clock.install();
    await page.reload();
    await page.locator('section[aria-label="Stille"]').getByRole('button', { name: 'Starten' }).click();
    await expect(page.locator('.ruhe-lauf')).toContainText('Stille');
    await page.clock.fastForward('05:02');
    await expect(page.locator('main')).toContainText('Die Minuten sind festgehalten');
    await expect(page.locator('main header')).toContainText('5 Min. an 1 Tag');
  });

  await test.step('Geld: Töpfe anlegen, Ausgaben per Satz und Bon, Stufenplan, Taschengeld', async () => {
    await page.goto('/geld');
    await page.getByRole('button', { name: 'Töpfe anlegen' }).click();
    await expect(page.getByLabel('Ausgabe, zum Beispiel 12,50 Bäcker')).toBeVisible();
    await page.getByLabel('Ausgabe, zum Beispiel 12,50 Bäcker').fill('12,50 Bäcker');
    await page.getByRole('radiogroup', { name: 'Topf' }).getByRole('radio', { name: 'Alltag' }).click();
    await page.getByRole('button', { name: 'Festhalten', exact: true }).click();
    await expect(page.locator('section[aria-label="Zuletzt"] .buchung', { hasText: 'Bäcker' })).toContainText('12,50 €');
    await page.getByRole('radiogroup', { name: 'Topf' }).getByRole('radio', { name: 'Claude ordnet zu' }).click();
    await page.getByLabel('Ausgabe, zum Beispiel 12,50 Bäcker').fill('Tanken 80');
    await page.getByRole('button', { name: 'Festhalten', exact: true }).click();
    await expect(page.locator('section[aria-label="Zuletzt"] .buchung', { hasText: 'Tanken' })).toContainText('80 €');
    await expect(page.locator('main')).toContainText('Topf „Familie“ ist diese Woche 30 € über dem Rahmen');
    await page.locator('input[type=file]').first().setInputFiles({ name: 'bon.png', mimeType: 'image/png', buffer: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64') });
    // Phase 3: Der Bon wird vor dem Senden zugeschnitten, nur der Streifen geht an Claude
    const zuschnitt = page.getByRole('dialog', { name: 'Bon zuschneiden' });
    await expect(zuschnitt).toBeVisible();
    await zuschnitt.getByRole('button', { name: 'Obere Kante, mit Pfeiltasten verschieben' }).press('ArrowDown');
    await zuschnitt.getByRole('button', { name: 'Ausschnitt senden' }).click();
    await expect(page.locator('section[aria-label="Zuletzt"] .buchung', { hasText: 'Testmarkt' })).toContainText('23,45 €');
    await expect(page.locator('section[aria-label="Diese Woche"] .kachel.topf')).toHaveCount(3);
    await expect(page.locator('section[aria-label="Bereiche"]')).toContainText('Stufenplan');
    await page.locator('section[aria-label="Bereiche"]').getByRole('link', { name: /Frei pro Monat/ }).click();
    await page.waitForURL('/geld/monatlich');
    await page.getByLabel('Einnahmen: Name').fill('Gehalt');
    await page.getByLabel('Einnahmen: Betrag').fill('5000');
    await page.locator('section[aria-label="Monatlich"]').getByRole('button', { name: 'Hinzufügen' }).first().click();
    // Das Feld leert sich erst, wenn der Server gespeichert hat. Ohne Warten bricht der Seitenwechsel die Anfrage ab.
    await expect(page.getByLabel('Einnahmen: Name')).toHaveValue('');
    await page.goto('/geld/plan');
    await expect(page.locator('section[aria-label="Stufenplan"]')).toContainText('Stufe 3 von 7');
    await page.goto('/geld/taschengeld');
    await page.getByLabel('Kind: Name').fill('Testkind');
    await page.getByLabel('Kind: Betrag').fill('3');
    await page.locator('section[aria-label="Taschengeld"]').getByRole('button', { name: 'Hinzufügen' }).click();
    await expect(page.locator('section[aria-label="Taschengeld"]')).toContainText('Testkind · 3 € pro Woche');
    // 0.23: Zielsumme eines Sparziels ändern, in der App und über den Coach
    await page.goto('/geld/sparen');
    const spar = page.locator('section[aria-label="Sparziele"]');
    await page.getByLabel('Sparziel: Name').fill('Testurlaub');
    await page.getByLabel('Sparziel: Betrag').fill('1000');
    await spar.getByRole('button', { name: 'Hinzufügen' }).click();
    await expect(spar).toContainText('von 1.000 €');
    await spar.getByRole('button', { name: 'Ziel ändern' }).click();
    await page.getByLabel('Ziel für Testurlaub: Betrag').fill('1500');
    await spar.getByRole('button', { name: 'Speichern' }).click();
    await expect(spar).toContainText('von 1.500 €');
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Setz mein Sparziel Testurlaub auf 2000 Euro' } });
    let verlauf: { text: string }[] = (await (await page.request.get('/api/coach/chat')).json()).verlauf;
    expect(verlauf.at(-1)!.text).toBe('✓ Gespeichert: Ziel für „Testurlaub“ ist jetzt 2.000 €.');
    await page.reload();
    await expect(spar).toContainText('von 2.000 €');
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Setz mein Sparziel Mondreise auf 5000 Euro' } });
    verlauf = (await (await page.request.get('/api/coach/chat')).json()).verlauf;
    expect(verlauf.at(-1)!.text).toMatch(/^Nicht geändert: Ein Sparziel mit diesem Namen gibt es nicht/);
    // Entscheidungen gehen an das stärkste Modell
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Soll ich mehr sparen oder zuerst tilgen?' } });
    const modelle: string[] = await (await page.request.get('http://127.0.0.1:4010/modelle')).json();
    expect(modelle.at(-1)).toBe('claude-opus-5-5');
    await page.goto('/geld');
    await expect(page.locator('section[aria-label="Bereiche"]')).toContainText('Stufe 3');
    expect((await page.request.get('/geld/gibtsnicht')).status()).toBe(404);
    const c = await (await page.request.get('/api/coach')).json();
    expect(c.warnungen.join(' ')).toContain('Familie');
    const prompts: string[] = await (await page.request.get('http://127.0.0.1:4010/prompts')).json();
    expect(prompts.join(' ')).not.toContain('Testkind');
  });

  await test.step('Rückmeldung: klickbar, wird GitHub-Aufgabe mit Platzhaltern', async () => {
    await page.goto('/einstellungen?tab=daten');
    const r = page.locator('section[aria-label="Rückmeldung"]');
    await expect(r.getByRole('button', { name: 'Melden' })).toBeDisabled();
    await r.getByRole('radiogroup', { name: 'Art' }).getByRole('radio', { name: 'Fehler' }).click();
    await r.getByRole('radiogroup', { name: 'Bereich' }).getByRole('radio', { name: 'Geld' }).click();
    await r.getByRole('radiogroup', { name: 'Gewicht' }).getByRole('radio', { name: 'nervt' }).click();
    await r.getByLabel('Beschreibung').fill('Carlotta sieht den Topf doppelt');
    await r.getByRole('button', { name: 'Melden' }).click();
    await expect(page.locator('.toast')).toContainText('Aufgabe Nr. 42');
    await expect(r).toContainText('eingegangen · Nr. 42');
    const issues = await (await page.request.get('http://127.0.0.1:4010/issues')).json();
    expect(issues[0].auth).toBe('Bearer github-test-token');
    expect(issues[0].title).toContain('Fehler (Geld)');
    expect(JSON.stringify(issues[0])).not.toContain('Carlotta');
    expect(issues[0].labels).toContain('bug');
  });

  await test.step('Stand mit Kompass: fünf Ringe aus echten Daten, ohne Punkte, Level und Meilensteine', async () => {
    // Der Kompass hat seit 0.28 keine eigene Seite mehr, alte Wege landen auf Stand
    expect(new URL((await page.goto('/kompass'))!.url()).pathname).toBe('/stand');
    await expect(page.locator('section[aria-label="Diese Woche"] .ringzelle')).toHaveCount(5);
    // Konten zugeklappt: Ring und Prozent. Details eine Ebene tiefer
    await expect(page.locator('details[aria-label="Körper"] .konto-mehr')).toBeHidden();
    await page.locator('details[aria-label="Körper"] summary').click();
    await expect(page.locator('details[aria-label="Körper"]')).toContainText('Kraft');
    await expect(page.locator('details[aria-label="Körper"]')).toContainText('1 / 3');
    // Ringe bleiben, Punkte gehen (Peter, 29.10.2026)
    await expect(page.locator('details[aria-label="Meilensteine"]')).toHaveCount(0);
    await expect(page.locator('section[aria-label="Lebensbereiche"]')).not.toContainText('Level');
    await expect(page.locator('section[aria-label="Lebensbereiche"]')).not.toContainText('Punkte');
    await expect(page.locator('main')).toContainText('Was dich bremst');
    await page.goto('/leben');
    await expect(page.getByRole('link', { name: /^Kompass/ })).toBeVisible();
  });

  await test.step('Darstellung: wie das iPhone als Standard, Hell wählen, bleibt nach dem Neuladen, zurück', async () => {
    await page.goto('/einstellungen?tab=alltag');
    const wahl = page.getByRole('radiogroup', { name: 'Darstellung' });
    await expect(wahl.getByRole('radio', { name: 'Wie das iPhone' })).toHaveAttribute('aria-checked', 'true');
    await wahl.getByRole('radio', { name: 'Hell' }).click();
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
    await page.goto('/');
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
    await expect(page.locator('meta[name="theme-color"]')).toHaveAttribute('content', '#E8EBF0');
    await expect(page.getByRole('region', { name: 'Aufgaben heute' })).toBeVisible();
    if (process.env.SCREENSHOTS) for (const t of ['light', 'dark']) {
      await page.evaluate((x) => { document.documentElement.dataset.theme = x; }, t);
      for (const [p, n] of [['/', 'heute'], ['/koerper', 'koerper'], ['/koerper/ruhe', 'ruhe'], ['/einstellungen', 'einstellungen'], ['/geld', 'geld'], ['/leben', 'leben'], ['/ziele', 'ziele'], ['/menschen', 'menschen'], ['/woche', 'woche'], ['/einstellungen/heute', 'anpassen'], ['/geld/monatlich', 'geld-monatlich'], ['/wochenstart', 'wochenstart'], ['/stand', 'stand'], ['/stand/1', 'stand-etappe']]) {
        await page.context().addCookies([{ name: 'life-thema', value: t, url: new URL('/', page.url()).toString() }]);
        await page.goto(p); await page.waitForTimeout(500);
        await page.screenshot({ path: `test-results/design/${n}-${t}.png`, fullPage: true });
      }
    }
    await page.goto('/einstellungen?tab=alltag');
    await page.getByRole('radiogroup', { name: 'Darstellung' }).getByRole('radio', { name: 'Wie das iPhone' }).click();
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'system');
  });

  await test.step('Heute anpassen: sieben Bausteine, Kalender dazu und nach oben, Standard zurück', async () => {
    await page.goto('/einstellungen/heute');
    await expect(page.getByRole('switch', { name: 'Jetzt anzeigen' })).toBeDisabled();
    await expect(page.locator('section[aria-label="Angezeigt"]')).not.toContainText('Coach');
    // Weniger gleichzeitig (0.34): drei im Standard, vier zum Zuschalten
    await expect(page.locator('section[aria-label="Ausgeblendet"] .schalter')).toHaveCount(4);
    await page.getByRole('switch', { name: 'Kalender anzeigen' }).click();
    await expect(page.locator('section[aria-label="Angezeigt"]')).toContainText('Kalender');
    await page.getByRole('button', { name: 'Kalender nach oben' }).click();
    // Ohne verbundenen Kalender bleibt der Baustein leer, gespeichert ist er trotzdem
    // Speichern läuft im Hintergrund, deshalb warten statt einmal fragen (in CI war das ein Wettlauf)
    await expect.poll(async () => (await (await page.request.get('/api/heute/bausteine')).json()).bausteine).toEqual(['fragebogen', 'jetzt', 'kalender', 'erledigt']);
    // Alte Bausteine (Cockpit, Konten, Schnellzugriffe) gibt es nicht mehr und fallen raus
    const r = await page.request.put('/api/heute/bausteine', { headers: H, data: { bausteine: ['coach', 'cockpit', '<script>', 'liste', 'liste'] } });
    expect((await r.json()).bausteine).toEqual(['fragebogen', 'jetzt', 'liste']);
    await page.goto('/einstellungen/heute');
    await page.getByRole('button', { name: 'Zurück zum Standard' }).click();
    await expect(page.locator('section[aria-label="Angezeigt"]')).toContainText('Erledigt heute');
    await expect(page.locator('section[aria-label="Angezeigt"]')).not.toContainText('Kalender');
  });

  await test.step('Leiste: Suche, drei Tabs in der Kapsel, Festhalten, Halten öffnet sechs Wege', async () => {
    await page.goto('/woche');
    const leiste = page.locator('.tabbar');
    // 0.38 (Peter, 4.12.2026): Suche · Heute · Plan · Leben · +, das Logbuch steckt in der Suche
    for (const n of ['Heute', 'Plan', 'Leben', 'Suchen']) await expect(leiste.getByRole('link', { name: n })).toBeVisible();
    await expect(leiste.getByRole('link', { name: 'Logbuch' })).toHaveCount(0);
    await expect(leiste.getByRole('link', { name: 'Plan' })).toHaveAttribute('aria-current', 'page');
    // Leben ersetzt Ich und Mehr: sechs Lebensbereiche (0.33), jeder mit einem direkten Weg
    await leiste.getByRole('link', { name: 'Leben' }).click();
    await page.waitForURL('/leben');
    await expect(page.locator('section[aria-label="Lebensbereiche"] .lb-konto')).toHaveCount(6);
    await expect(page.locator('section[aria-label="Lebensbereiche"] .ck-name')).toHaveText(['Arbeit', 'Körper', 'Ruhe', 'Menschen', 'Geld', 'Zeit']);
    await expect(page.getByRole('link', { name: 'Ausgabe festhalten' })).toHaveAttribute('href', '/geld?erfassen=1');
    expect(new URL((await page.goto('/mehr'))!.url()).pathname).toBe('/leben');
    expect(new URL((await page.goto('/ich'))!.url()).pathname).toBe('/leben');
    // Einstellungen über den Kreis oben rechts, das Logbuch über die Suche
    await page.getByRole('link', { name: 'Einstellungen' }).first().click();
    await page.waitForURL('/einstellungen');
    await page.goto('/leben');
    await page.locator('.tabbar').getByRole('link', { name: 'Suchen' }).click();
    await page.waitForURL('/archiv');
    await expect(page.getByRole('searchbox', { name: 'Suchen' })).toBeFocused();
    // Ein Tipp auf die Mitte hält einen Gedanken fest, auch von einer anderen Seite aus
    const plus = leiste.getByRole('button', { name: 'Gedanke festhalten' });
    await plus.click();
    await page.waitForURL('/');
    await expect(page.getByRole('dialog', { name: 'Was geht dir durch den Kopf?' }).getByLabel('Was geht dir durch den Kopf?')).toBeFocused();
    await page.keyboard.press('Escape');
    // Halten öffnet die sechs schnellen Wege
    await plus.hover();
    await page.mouse.down(); await page.waitForTimeout(650); await page.mouse.up();
    const schnell = page.getByRole('dialog', { name: 'Schnell festhalten' });
    await expect(schnell.getByRole('button')).toHaveCount(6);
    await expect(schnell.getByRole('button').first()).toHaveText('Fokus');
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/leiste-plus.png' });
    await page.keyboard.press('Escape');
    await expect(schnell).toHaveCount(0);
    await plus.hover();
    await page.mouse.down(); await page.waitForTimeout(650); await page.mouse.up();
    await schnell.getByRole('button', { name: 'Ausgabe' }).click();
    await page.waitForURL('/geld');
    await expect(page.getByLabel('Ausgabe, zum Beispiel 12,50 Bäcker')).toBeFocused();
  });

  await test.step('iPad und Mac: Seitenleiste, Leiste oben, Inspektor, Tastatur', async () => {
    const alt = page.viewportSize()!;
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.goto('/');
    // 0.35: eine Zeile oben statt Seitenleiste und Werkzeugleiste
    const leiste = page.locator('.kopfleiste');
    await expect(leiste).toBeVisible();
    await expect(page.locator('.seitenleiste, .werkzeugleiste, .tabpille')).toHaveCount(0);
    await expect(leiste.getByRole('navigation', { name: 'Bereiche' }).getByRole('link')).toHaveText(['Heute', 'Plan', 'Leben']);
    await expect(leiste.getByRole('link', { name: 'Heute', exact: true })).toHaveAttribute('aria-current', 'page');
    await expect(leiste.getByRole('link', { name: 'Einstellungen' })).toHaveAttribute('href', '/einstellungen');
    await expect(page.locator('.tabbar')).toBeHidden();
    // 0.35: Übersicht links, rechts Woche und Coach. N springt in die Festhalten-Zeile über der Liste
    await expect(page.locator('main.heute .heute-raster')).toBeVisible();
    await expect(page.locator('.coach-leiste')).toHaveCount(0);
    await page.locator('h1').click();
    await page.keyboard.press('n');
    const fest = page.locator('form.az-fest').getByLabel('Festhalten');
    await expect(fest).toBeFocused();
    await fest.fill('Erfundene Zeile vom Mac');
    await fest.press('Enter');
    await expect(fest).toHaveValue('');
    await expect(page.locator('.toast')).toContainText('Festgehalten');
    // Die Aufgabe als eigene Ebene: der Titel öffnet sie über Heute, links Inhalt, rechts Angaben
    const zeile = page.locator('section[aria-label="Aufgaben heute"] li.az a.az-titel').first();
    if (await zeile.count()) {
      await zeile.click();
      await expect(page).toHaveURL('/');
      const ebene = page.getByRole('dialog', { name: 'Aufgabe' });
      await expect(ebene.locator('.ed-links h1')).toBeVisible();
      await expect(ebene.locator('.ed-rechts')).toContainText('Einordnung');
      // 0.36: Titel und Notiz direkt schreiben, Feld verlassen speichert. Die Zeile auf Heute trägt den neuen Titel
      const titel = ebene.getByLabel('Titel');
      await titel.fill('Erfundener Titel von Hand');
      await titel.press('Enter');
      await expect(ebene.locator('.ed-stand')).toHaveText('Gespeichert');
      await ebene.getByLabel('Notiz').fill('Erfundene Notiz\nzweite Zeile');
      await ebene.getByLabel('Stapel').focus();
      await expect(ebene.locator('.ed-stand')).toHaveText('Gespeichert');
      if (process.env.SCREENSHOTS) { await page.waitForTimeout(400); await page.screenshot({ path: 'test-results/design/mac-aufgabe.png' }); }
      await page.keyboard.press('Escape');
      await expect(ebene).toHaveCount(0);
      const neu = page.locator('section[aria-label="Aufgaben heute"] li.az a.az-titel', { hasText: 'Erfundener Titel von Hand' });
      await expect(neu).toHaveCount(1);
      // Neu einordnen lässt den eigenen Titel stehen, die Notiz bleibt
      await neu.click();
      await ebene.getByRole('button', { name: 'Neu einordnen' }).click();
      await expect(ebene.getByLabel('Titel')).toHaveValue('Erfundener Titel von Hand', { timeout: 15000 });
      await expect(ebene.locator('.working')).toHaveCount(0, { timeout: 15000 });
      await expect(ebene.getByLabel('Titel')).toHaveValue('Erfundener Titel von Hand');
      await expect(ebene.getByLabel('Notiz')).toHaveValue('Erfundene Notiz\nzweite Zeile');
      await page.keyboard.press('Escape');
      await expect(ebene).toHaveCount(0);
    }
    await page.locator('h1').click();
    // Unterpunkte stehen auf der Seite selbst, oben bleibt der Bereich markiert
    await leiste.getByRole('link', { name: 'Leben', exact: true }).click();
    await page.waitForURL('/leben');
    await page.goto('/koerper');
    await expect(leiste.locator('.kl-nav a[aria-current="page"]')).toHaveText('Leben');
    await page.keyboard.press('Meta+k');
    await page.waitForURL('/archiv');
    await expect(page.getByRole('searchbox', { name: 'Suchen' })).toBeFocused();
    await page.locator('.mi-liste a[href^="/eintrag/"]').first().click();
    await expect(page).toHaveURL('/archiv');
    await expect(page.locator('.mi-rechts')).toContainText('Einordnung');
    if (process.env.SCREENSHOTS) for (const [g, w, h] of [['mac', 1280, 800], ['ipad', 834, 1112]] as const) {
      await page.setViewportSize({ width: w, height: h });
      for (const [p2, n] of [['/', 'heute'], ['/koerper', 'koerper'], ['/geld', 'geld'], ['/woche', 'woche'], ['/leben', 'leben'], ['/archiv', 'logbuch']]) {
        await page.goto(p2); await page.waitForTimeout(500);
        await page.screenshot({ path: `test-results/design/${g}-${n}.png` });
      }
    }
    await page.setViewportSize({ width: 834, height: 1112 });
    await page.goto('/');
    await expect(page.locator('.kopfleiste')).toBeVisible();
    await page.setViewportSize(alt);
  });

  await test.step('Menschen: anlegen, Kontakt mit Stunden, Vorschlag aus Einträgen', async () => {
    await page.goto('/menschen');
    await page.getByLabel('Name').fill('Testfreundin');
    await page.getByRole('radiogroup', { name: 'Kreis' }).getByRole('radio', { name: 'Freunde' }).click();
    await page.getByRole('button', { name: 'Hinzufügen' }).click();
    const freunde = page.locator('section[aria-label="Freunde"]');
    await expect(freunde).toContainText('Testfreundin');
    await freunde.getByRole('button', { name: 'Abend 3 Std.' }).click();
    await expect(freunde).toContainText('noch 47 Stunden bis zur nächsten Stufe');
    const vorschlag = page.locator('section[aria-label="Vorschläge"]');
    await expect(vorschlag).toContainText('Jonas');
    await vorschlag.getByRole('button', { name: 'Team' }).first().click();
    await expect(page.locator('section[aria-label="Team"]')).toContainText('Jonas');
  });

  await test.step('Zeit: Wenn-dann-Plan, Energie nach dem Abhaken, Zeit kaufen', async () => {
    await page.goto('/');
    await page.getByRole('button', { name: /^Mehr: / }).first().click();
    const menue = page.getByRole('dialog', { name: 'Mehr zu dieser Aufgabe' });
    await menue.getByRole('button', { name: 'Wenn …' }).click();
    await menue.getByRole('radiogroup', { name: 'Wann' }).getByRole('radio', { name: 'am Vormittag' }).click();
    await menue.getByRole('radiogroup', { name: 'Wo' }).getByRole('radio', { name: 'am Schreibtisch' }).click();
    await menue.getByRole('button', { name: 'Plan setzen' }).click();
    await page.keyboard.press('Escape');
    await expect(page.locator('.es-wenn')).toContainText('Wenn es am Vormittag ist und ich am Schreibtisch bin, dann:');
    // „Erledigt heute“ steht unter der Liste, die Energie kommt mit einem Tipp auf die Zeile
    const erledigt = page.locator('section[aria-label="Erledigt heute"]');
    await erledigt.locator('.az-erl').first().click();
    await erledigt.getByRole('radio', { name: 'gab Kraft' }).first().click();
    await expect(erledigt.getByRole('radio', { name: 'gab Kraft' }).first()).toHaveAttribute('aria-checked', 'true');
    await page.goto('/woche');
    await expect(page.locator('section[aria-label="Mehr zur Woche"]')).toContainText('+1 / −0');
    await page.goto('/woche/energie');
    await expect(page.locator('section[aria-label="Energie-Bilanz"]')).toContainText('Gab dir Kraft');
    await page.goto('/woche/zeit-kaufen');
    await page.getByLabel('Was du abgeben könntest').fill('Fenster putzen');
    await page.getByRole('radio', { name: '2 Std. im Monat' }).click();
    await page.getByLabel('Kosten im Monat').fill('60');
    await page.getByRole('button', { name: 'Auf die Liste' }).click();
    await expect(page.locator('section[aria-label="Zeit kaufen"]')).toContainText('30 € pro gewonnene Stunde');
    const prompts: string[] = await (await page.request.get('http://127.0.0.1:4010/prompts')).json();
    expect(prompts.join(' ')).not.toContain('Testfreundin');
  });

  await test.step('Coach kennt das Warnsignal, Push nimmt nur echte Dienste', async () => {
    const c = await (await page.request.get('/api/coach')).json();
    expect(c.warnungen.join(' ')).toContain('Drei Nächte');
    const p = await (await page.request.get('/api/push')).json();
    expect(p.publicKey.length).toBeGreaterThan(60);
    expect((await page.request.post('/api/push', { headers: H, data: { abo: { endpoint: 'https://evil.example/x', keys: { p256dh: 'a', auth: 'b' } } } })).status()).toBe(400);
    expect((await page.request.put('/api/push', { headers: H, data: { verpasst: false, nachmittag: true, wochenstart: true } })).status()).toBe(200);
    const e = (await (await page.request.get('/api/push')).json()).einstellungen;
    expect([e.verpasst, e.nachmittag, e.wochenstart]).toEqual([false, true, true]);
    await page.goto('/einstellungen?tab=alltag');
    await expect(page.locator('main')).toContainText('Mitteilungen');
  });

  await test.step('Kalender: iCloud lesen, Familie geschützt, Coach sieht nur Platzhalter', async () => {
    await page.goto('/einstellungen?tab=alltag');
    const k = page.locator('section[aria-label="Kalender"]');
    await k.getByRole('button', { name: 'Kalender suchen' }).click();
    await expect(page.locator('.toast')).toContainText('2 Kalender');
    await expect(k).toContainText('Privat');
    await expect(k.getByLabel('Art von Familie Gneuß')).toHaveValue('familie');
    await expect(k).not.toContainText('Erinnerungen');
    // Der ganze Tag ist kein Standard mehr auf Heute, lässt sich aber dazuschalten
    const std = (await (await page.request.get('/api/heute/bausteine')).json()).bausteine;
    await page.request.put('/api/heute/bausteine', { headers: H, data: { bausteine: [...std, 'kalender'] } });
    await page.goto('/');
    const heute = page.locator('section[aria-label="Heute im Kalender"]');
    await expect(heute).toContainText('Abstimmung mit Carlotta');
    await expect(heute).toContainText('Laternenumzug');
    await expect(heute).toContainText('08:00');
    await page.getByRole('button', { name: /^Coach/ }).click();
    const coach = page.locator('.hb-coach');
    const vorher = (await (await page.request.get('/api/coach/chat')).json()).verlauf.length;
    await coach.getByLabel('Was geht dir durch den Kopf?').fill('Wann passt das Angebot heute, was jetzt?');
    await coach.getByRole('button', { name: 'Senden' }).click();
    await expect(coach.locator('.chat-zeile.working')).toHaveCount(0);
    await expect.poll(async () => (await (await page.request.get('/api/coach/chat')).json()).verlauf.length).toBe(vorher + 2);
    const prompts: string[] = await (await page.request.get('http://127.0.0.1:4010/prompts')).json();
    const letzter = prompts.filter((x) => x.startsWith('COACH CHAT')).at(-1)!;
    expect(letzter).toContain('16:30–18:00 Familie (geschützt');
    expect(letzter).toMatch(/10:00–11:00 Abstimmung mit \[Person \d+\]/);
    expect(letzter).not.toContain('Laternenumzug');
    // Phase 3: Coach und Sortierlauf bekommen kein Datum, nur Wochentag und relative Fristen
    const mitDatum = prompts.filter((x) => /^(COACH|SORTIERLAUF)/.test(x) && /\d{4}-\d{2}-\d{2}|\d{1,2}\. (Januar|Februar|März|April|Mai|Juni|Juli|August|September|Oktober|November|Dezember)/.test(x));
    expect(mitDatum).toEqual([]);
    expect(letzter).not.toContain('Carlotta');
    // Ausgeschaltet zählt der Kalender nicht mehr
    await page.goto('/einstellungen?tab=alltag');
    await page.getByRole('switch', { name: 'Familie Gneuß einbeziehen' }).click();
    await expect(page.getByRole('switch', { name: 'Familie Gneuß einbeziehen' })).toHaveAttribute('aria-checked', 'false');
    await page.goto('/');
    await expect(page.locator('section[aria-label="Heute im Kalender"]')).not.toContainText('Laternenumzug');
    await page.goto('/einstellungen?tab=alltag');
    await page.getByRole('switch', { name: 'Familie Gneuß einbeziehen' }).click();
    await expect(page.locator('.toast')).toContainText('Termine abgeglichen');
  });

  await test.step('Standortbestimmung: drei Etappen, frei erzählt, Vorschläge übernehmen', async () => {
    expect((await (await page.request.get('/api/coach')).json()).standortEtappe).toBe(1);
    await page.goto('/');
    await page.getByRole('button', { name: /^Coach/ }).click();
    await page.locator('.hb-coach').getByRole('link', { name: 'Standort-Check' }).click();
    await page.waitForURL('/stand/1');
    const seiten = page.locator('.bl-seite');
    await expect(seiten).toHaveCount(6);
    for (let i = 0; i < 5; i++) {
      await seiten.nth(i).getByRole('radio', { name: String(i + 3) }).click();
      await seiten.nth(i).locator('textarea').fill(i === 1 ? 'Mehr Zeit mit Carlotta und dem Team, ohne Bildschirm' : 'Erfundene Testantwort zu diesem Bereich');
    }
    await page.getByRole('button', { name: 'Auswerten lassen' }).click();
    await expect(page.locator('main')).toContainText('Das habe ich gehört');
    await expect(page.locator('section[aria-label="Vorschlag Fokus"]')).toContainText('Zeit');
    await page.locator('section[aria-label="Vorschlag Fokus"]').getByRole('button', { name: 'Übernehmen' }).click();
    await expect(page.locator('section[aria-label="Vorschlag Fokus"]')).toContainText('Übernommen');
    await page.getByRole('link', { name: 'Weiter zu Etappe 2' }).click();
    await page.waitForURL('/stand/2');
    const werte = page.getByRole('group', { name: /Welche drei Werte/ });
    for (const w of ['Familie', 'Mut', 'Wirkung']) await werte.getByRole('button', { name: w }).click();
    await expect(werte.getByRole('button', { name: 'Ruhe' })).toBeDisabled();
    await page.getByLabel(/Es ist ein Jahr später/).fill('Erfundenes Jahresbild für den Test');
    await page.getByRole('button', { name: 'Auswerten lassen' }).click();
    await expect(page.locator('.st-vorschlag')).toHaveCount(4);
    for (let i = 0; i < 4; i++) await page.locator('.st-vorschlag').getByRole('button', { name: 'Übernehmen' }).first().click();
    await expect(page.locator('.st-vorschlag.ja')).toHaveCount(4);
    await page.getByRole('link', { name: 'Weiter zu Etappe 3' }).click();
    await page.waitForURL('/stand/3');
    await page.getByLabel(/Erzähl den Weg/).fill('Erfundener Weg: Kontakte kommen, Gespräche nicht.');
    await page.getByRole('button', { name: 'Auswerten lassen' }).click();
    await expect(page.locator('.st-vorschlag')).toHaveCount(2);
    const eng = page.locator('section[aria-label="Vorschlag Engpass"]');
    await expect(eng).toContainText('es fehlen Gespräche');
    await eng.getByRole('button', { name: 'Anders formulieren' }).click();
    await eng.getByLabel('Engpass in deinen Worten').fill('Zu wenige Erstgespräche mit Behörden, Ziel acht im Monat');
    await eng.getByRole('button', { name: 'So übernehmen' }).click();
    await page.locator('section[aria-label="Vorschlag Wochenziel"]').getByRole('button', { name: 'Übernehmen' }).click();
    await page.getByRole('link', { name: 'Zum Kompass' }).click();
    await page.waitForURL('/stand');
    const main = page.locator('main');
    for (const t of ['Fokus Zeit', 'Zu wenige Erstgespräche mit Behörden', 'Familie, Mut, Wirkung', 'Acht Erstgespräche im Monat', 'Neue Shop-Produkte', 'Drei Erstgespräche vereinbart', 'Wiederholen']) await expect(main).toContainText(t);
    await expect(page.locator('section[aria-label="Baseline"] .ringzelle')).toHaveCount(5);
    expect((await (await page.request.get('/api/coach')).json()).standortEtappe).toBeNull();
    const prompts: string[] = await (await page.request.get('http://127.0.0.1:4010/prompts')).json();
    const st = prompts.filter((x) => x.startsWith('STANDORT'));
    expect(st.length).toBe(3);
    expect(st.join(' ')).not.toContain('Carlotta');
    expect(st[2]).toContain('Fokus: Zeit');
    expect((await page.request.post('/api/stand/2', { headers: H, data: { aktion: 'uebernehmen', vorschlag: { art: 'engpass', text: 'gibt es in Etappe 2 nicht' } } })).status()).toBe(400);
    expect((await page.request.post('/api/stand/1', { headers: H, data: { antworten: { zeit: { wert: 99 } } } })).status()).toBe(400);
    expect((await page.request.get('/api/stand/7')).status()).toBe(404);
    await page.goto('/');
    await expect(page.locator('.engpass-zeile')).toContainText('Zu wenige Erstgespräche mit Behörden');    if (process.env.SCREENSHOTS) for (const [p2, n] of [['/stand', 'stand-voll'], ['/stand/3', 'stand-auswertung'], ['/', 'heute-kalender']] as const) {
      await page.goto(p2); await page.waitForTimeout(600);
      await page.screenshot({ path: `test-results/design/${n}-dark.png`, fullPage: true });
    }
  });

  await test.step('Wochenrunde: Rückblick, Engpass, drei Dinge, Geld, WHO-5 alle zwei Wochen, Parkplatz', async () => {
    expect((await (await page.request.get('/api/coach')).json()).wochenstartOffen).toBe(true);
    await page.goto('/woche');
    await page.locator('.ws-banner').click();
    await page.waitForURL('/wochenstart');
    await expect(page.locator('main')).toContainText('Rückblick');
    await page.getByRole('button', { name: 'Weiter' }).click();
    await page.getByRole('radio', { name: 'Neu setzen' }).click();
    await page.getByLabel('Neuer Engpass').fill('Erfundener Engpass der Testwoche');
    await page.getByRole('button', { name: 'Weiter' }).click();
    const drei = page.getByRole('group', { name: 'Drei Dinge' }).getByRole('button');
    await drei.nth(0).click();
    await drei.nth(1).click();
    await expect(page.locator('main')).toContainText('2 von 3 gewählt');
    await page.getByRole('button', { name: 'Weiter' }).click();
    await expect(page.locator('main')).toContainText('Töpfen im Rahmen');
    await page.getByRole('button', { name: 'Weiter' }).click();
    // Noch nie ausgefüllt, also fällig: WHO-5 und die fünf Konten, nur zum Antippen
    const wie = page.locator('.ws-seite', { has: page.getByRole('heading', { name: 'Wie geht es dir?' }) });
    await expect(wie).toContainText('WHO-5');
    for (const g of await wie.getByRole('radiogroup').all()) await g.getByRole('radio').nth(3).click();
    await page.getByRole('button', { name: 'Weiter' }).click();
    await page.getByRole('button', { name: 'Weiter' }).click();
    await expect(page.locator('main')).toContainText('Erfundener Engpass der Testwoche');
    await expect(page.locator('main')).toContainText('Wie geht es dir: beantwortet');
    await page.getByRole('button', { name: 'Wochenrückblick abschließen' }).click();
    await page.waitForURL(/\/woche/);
    await expect(page.locator('.toast')).toContainText('Wochenrückblick abgeschlossen');
    expect((await (await page.request.get('/api/checkin')).json()).who5).toBe(60);
    expect((await (await page.request.get('/api/wochenstart')).json()).who5Faellig).toBe(false);
    await expect(page.locator('section[aria-label="Drei Dinge der Woche"] .cell')).toHaveCount(2);
    await expect(page.locator('.ws-banner')).toHaveCount(0);
    await page.goto('/');
    await expect(page.locator('.engpass-zeile')).toContainText('Erfundener Engpass');
    expect((await (await page.request.get('/api/coach')).json()).wochenstartOffen).toBe(false);
    expect(await (await page.request.post('/api/wochenstart', { headers: H, data: { aktion: 'fokus', ids: ['x; drop table'] } })).json()).toMatchObject({ ids: [] });
  });

  await test.step('Saison: Blatt mit Zeitraum, Zielen, Hebeln von Claude und Wenn-dann, danach Zielkarten', async () => {
    await page.goto('/ziele');
    // Ohne Saison: Einstieg ins Blatt, die bisherige Liste steht darunter
    await expect(page.locator('main')).toContainText('Bisherige Ziele');
    await page.getByRole('link', { name: /Neue Saison anlegen/ }).click();
    await expect(page).toHaveURL(/\/ziele\/neu$/);
    // MAYA (0.33): zuerst das Format, Ziele ist vorgewählt
    await expect(page.getByRole('radiogroup', { name: 'Format' }).getByRole('radio', { name: /^Ziele/ })).toHaveAttribute('aria-checked', 'true');
    await page.getByRole('button', { name: 'Weiter' }).click();
    const blatt = page.getByRole('group', { name: 'Neue Saison' });
    const weiter = () => blatt.getByRole('button', { name: 'Weiter' }).click();
    // 1 Zeitraum und Leitsatz: der nächste Montag ist vorgewählt
    await expect(blatt.getByRole('radiogroup', { name: 'Start' }).getByRole('radio').first()).toHaveAttribute('aria-checked', 'true');
    await blatt.getByRole('radio', { name: 'Weniger, aber besser.' }).click();
    await weiter();
    // 2 Ziele: Vorschläge aus der alten Liste, feste Ideen, eigene Worte
    await blatt.getByRole('radiogroup', { name: 'Arbeit' }).getByRole('radio', { name: 'Plattform' }).click();
    await blatt.getByLabel('Zielzahl Arbeit').fill('8');
    await blatt.getByRole('radiogroup', { name: 'Körper' }).getByRole('radio', { name: 'Dreimal pro Woche Kraft' }).click();
    await blatt.getByLabel('Eigenes Ziel Menschen').fill('Erfundener Spieleabend im Monat');
    await blatt.getByLabel('Eigenes Ziel Menschen').press('Enter');
    await expect(blatt.getByRole('radiogroup', { name: 'Menschen' }).getByRole('radio', { name: 'Erfundener Spieleabend im Monat' })).toHaveAttribute('aria-checked', 'true');
    await weiter();
    // 3 Routinen: Claudes Vorschläge sind vorgewählt, höchstens drei, eigener Dann-Satz geht
    const hebel = blatt.getByRole('group', { name: 'Routinen für Dreimal pro Woche Kraft' });
    await expect(hebel.getByRole('button', { name: 'Montags koerper-Block' })).toHaveAttribute('aria-pressed', 'true');
    await expect(hebel.getByRole('button', { name: 'Freitags koerper-Rückblick' })).toHaveAttribute('aria-pressed', 'true');
    await hebel.getByRole('button', { name: 'Freitags koerper-Rückblick' }).click();
    await blatt.getByLabel('Eigene Routine für Dreimal pro Woche Kraft').fill('Sonntags Mobility');
    await blatt.getByLabel('Eigene Routine für Dreimal pro Woche Kraft').press('Enter');
    await expect(blatt.getByLabel('Dann-Plan für Plattform')).toHaveValue('Mache ich zehn Minuten direkt nach dem Mittag');
    await expect(blatt.locator('.sz-wenn').first()).toContainText('Wenn der Tag zu voll wird, dann mache ich zehn Minuten direkt nach dem Mittag.');
    await weiter();
    // 4 Fertig
    await blatt.getByRole('button', { name: 'Saison anlegen' }).click();
    await expect(page).toHaveURL(/\/ziele$/);
    await expect(page.locator('.sz-saison')).toContainText('Weniger, aber besser.');
    await expect(page.locator('.sz-ziel')).toHaveCount(3);
    const kraft = page.locator('details[aria-label="Dreimal pro Woche Kraft"]');
    await expect(kraft.locator('.sz-hebel li')).toHaveText([/Montags koerper-Block/, /Mittwochs koerper-Block/, /Sonntags Mobility/]);
    await expect(page.locator('.sz-leer')).toContainText('Zeit, Ruhe, Geld');
    const platt = page.locator('details[aria-label="Plattform"]');
    await expect(platt).toContainText('0 von 8');
    await platt.getByRole('button', { name: 'Plattform: einen mehr' }).click();
    await expect(platt).toContainText('1 von 8');
    // Die Saison gilt jetzt für Claude und die Auswahl im Eintrag, die Einstellungen zeigen sie statt des Textfelds
    expect((await (await page.request.get('/api/settings')).json()).saisonZiele).toEqual(['Plattform', 'Dreimal pro Woche Kraft', 'Erfundener Spieleabend im Monat']);
    await page.goto('/einstellungen');
    await expect(page.locator('#ziele')).toHaveCount(0);
    await expect(page.locator('main')).toContainText('Deine Ziele kommen jetzt aus der Saison');
    // Umbenennen zieht Einträge mit, eine zweite Saison und kaputte Eingaben lehnt Life ab
    const sa = (await (await page.request.get('/api/saison')).json()).saison;
    const pId = sa.ziele.find((z: { titel: string }) => z.titel === 'Plattform').id;
    expect((await page.request.patch(`/api/saison/ziele/${pId}`, { headers: H, data: { titel: 'Plattform wächst' } })).status()).toBe(200);
    expect((await page.request.patch('/api/saison/ziele/999999', { headers: H, data: { delta: 1 } })).status()).toBe(404);
    expect((await page.request.post('/api/saison', { headers: H, data: { start: sa.start, ziele: [{ bereich: 'zeit', titel: 'Zweite Saison' }] } })).status()).toBe(409);
    expect((await page.request.post('/api/saison', { headers: H, data: { start: '2026-11-03', ziele: [{ bereich: 'zeit', titel: 'Kein Montag' }] } })).status()).toBe(400);
    // Wochenrunde (0.27): Hebel bewerten, Hebel dazu und weg, Ziel in einem freien Bereich ergänzen
    const kraftZiel = sa.ziele.find((z: { titel: string }) => z.titel === 'Dreimal pro Woche Kraft');
    const h0 = kraftZiel.hebel[0].id;
    expect((await page.request.patch(`/api/saison/hebel/${h0}`, { headers: H, data: { bewertung: 'anpassen' } })).status()).toBe(200);
    expect((await page.request.patch(`/api/saison/hebel/${h0}`, { headers: H, data: { bewertung: 'quatsch' } })).status()).toBe(400);
    expect((await page.request.post(`/api/saison/ziele/${kraftZiel.id}`, { headers: H, data: { titel: 'Vierter Hebel' } })).status()).toBe(409);
    expect((await page.request.delete(`/api/saison/hebel/${kraftZiel.hebel[2].id}`, { headers: H })).status()).toBe(200);
    expect((await page.request.post(`/api/saison/ziele/${kraftZiel.id}`, { headers: H, data: { titel: 'Freitags Kraft' } })).status()).toBe(200);
    expect((await page.request.post('/api/saison/ziele', { headers: H, data: { bereich: 'zeit', titel: 'Zwei Fokusblöcke pro Tag' } })).status()).toBe(200);
    expect((await page.request.post('/api/saison/ziele', { headers: H, data: { bereich: 'zeit', titel: 'Doppelt' } })).status()).toBe(409);
    await page.goto('/ziele');
    await expect(page.locator('.sz-ziel')).toHaveCount(4);
    const kraftKarte = page.locator('details[aria-label="Dreimal pro Woche Kraft"]');
    await expect(kraftKarte.locator('.sz-hebel li').first()).toContainText('anpassen');
    await expect(kraftKarte.locator('.sz-hebel li').last()).toContainText('Freitags Kraft');
    if (process.env.SCREENSHOTS) for (const [p2, n] of [['/ziele', 'ziele-saison']] as const) {
      await page.goto(p2); await page.waitForTimeout(400);
      await page.screenshot({ path: `test-results/design/${n}.png`, fullPage: true });
    }
  });

  await test.step('Coach: Merkzettel über den Tag hinaus, Festhalten, Wochenziel, Expertenmeinung', async () => {
    // Was Peter festes sagt, merkt sich der Coach und weiß es beim nächsten Mal (Peter, 31.10.2026: Wohlfühlsumme dreimal gesagt)
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Meine Wohlfühlsumme sind 20000 Euro' } });
    let verlauf: { text: string; experte?: boolean }[] = (await (await page.request.get('/api/coach/chat')).json()).verlauf;
    expect(verlauf.at(-1)!.text).toBe('✓ Gemerkt: Wohlfühlsumme auf dem Konto: 20000 Euro');
    const punkte = (await (await page.request.get('/api/coach/merken')).json()).punkte;
    expect(punkte.map((x: { text: string }) => x.text)).toEqual(['Wohlfühlsumme auf dem Konto: 20000 Euro']);
    // Gespräch von gestern zählt mit: Der Merkzettel steht in jedem Prompt
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Wie hoch ist meine Wohlfühlsumme?' } });
    verlauf = (await (await page.request.get('/api/coach/chat')).json()).verlauf;
    expect(verlauf.at(-1)!.text).toContain('20000 Euro');
    // Festhalten landet im Logbuch, Wochenziel steht im Cockpit
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Schreib auf: Erfundene Idee vom Coach für den Winter' } });
    verlauf = (await (await page.request.get('/api/coach/chat')).json()).verlauf;
    expect(verlauf.at(-1)!.text).toMatch(/^✓ Im Logbuch festgehalten: Erfundene Idee vom Coach/);
    await expect.poll(async () => ((await (await page.request.get('/api/items?q=Erfundene%20Idee%20vom%20Coach')).json()) as unknown[]).length).toBe(1);
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Wochenziel: Zwei erfundene Angebote raus' } });
    expect((await (await page.request.get('/api/heute/cockpit')).json()).woche.wochenziel).toBe('Zwei erfundene Angebote raus');
    // Mit laufender Saison schlägt der Coach keine neue vor, Life sagt warum
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Schlag mir eine Saison vor' } });
    verlauf = (await (await page.request.get('/api/coach/chat')).json()).verlauf;
    expect(verlauf.at(-1)!.text).toBe('Nicht geändert: Die Saison läuft schon. Ziele änderst du unter Plan → Saison.');
    // Vergessen: der Punkt geht, eine erfundene Aktion bleibt ohne Wirkung
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Vergiss Punkt 1' } });
    expect((await (await page.request.get('/api/coach/merken')).json()).punkte).toEqual([]);
    // Expertenmeinung: Knopf im Coach, Opus mit mehr Platz, Antwort ist gekennzeichnet
    await page.goto('/');
    await page.getByRole('button', { name: /^Coach/ }).click();
    const coach = page.locator('.hb-coach');
    await coach.getByRole('button', { name: 'Expertenmeinung' }).click();
    await expect(coach.getByRole('button', { name: 'Expertenmeinung' })).toHaveAttribute('aria-pressed', 'true');
    await coach.getByLabel('Was geht dir durch den Kopf?').fill('Puffer oder tilgen?');
    await coach.getByRole('button', { name: 'Senden' }).click();
    await expect(coach.locator('.chat-zeile.coach.experte')).toContainText('Gründlich abgewogen');
    await expect(coach.getByRole('button', { name: 'Expertenmeinung' })).toHaveAttribute('aria-pressed', 'false');
    const modelle: string[] = await (await page.request.get('http://127.0.0.1:4010/modelle')).json();
    expect(modelle.at(-1)).toBe('claude-opus-5-5');
    const prompts: string[] = await (await page.request.get('http://127.0.0.1:4010/prompts')).json();
    expect(prompts.at(-1)).toMatch(/^COACH EXPERTENMEINUNG/);
    // Merkzettel unter Einstellungen
    await page.request.post('/api/coach/chat', { headers: H, data: { text: 'Meine Wohlfühlsumme sind 25000 Euro' } });
    await page.goto('/einstellungen');
    const mz = page.locator('section[aria-label="Was der Coach weiß"]');
    await expect(mz).toContainText('25000 Euro');
    await mz.getByRole('button', { name: /^Streichen/ }).click();
    await expect(mz).toContainText('Noch nichts');
    expect((await page.request.delete('/api/coach/merken?id=abc', { headers: H })).status()).toBe(400);
  });

  await test.step('Ablage: verborgen, Face ID und Passphrase, Ende-zu-Ende verschlüsselt, Wiederherstellung, Export', async () => {
    expect(await (await page.request.get('/api/ablage')).json()).toEqual({ eingerichtet: false, offen: false });
    expect((await page.request.get('/api/ablage/eintraege')).status()).toBe(403);
    expect((await page.request.post('/api/ablage/eintraege', { headers: H, data: { block: 'A'.repeat(40) } })).status()).toBe(403);
    // Kein Menüpunkt: Leben zeigt keinen Hinweis, der Titel lange gedrückt führt hin
    await page.goto('/leben');
    await expect(page.locator('main')).not.toContainText(/Ablage|Tresor/);
    await page.locator('h1.lb-titel').hover();
    await page.mouse.down(); await page.waitForTimeout(1100); await page.mouse.up();
    await page.waitForURL('/ablage');
    await page.getByRole('button', { name: 'Mit Passkey' }).click();
    const form = page.locator('section[aria-label="Einrichten"]');
    await form.getByLabel('Passphrase', { exact: true }).fill('zu kurz');
    await form.getByLabel('Passphrase wiederholen').fill('zu kurz');
    await form.getByRole('button', { name: 'Einrichten' }).click();
    await expect(form.getByRole('alert')).toContainText('Mindestens 12 Zeichen');
    await form.getByLabel('Passphrase', { exact: true }).fill('Erfundene lange Testpassphrase');
    await form.getByLabel('Passphrase wiederholen').fill('Erfundene lange Testpassphrase');
    await form.getByRole('button', { name: 'Einrichten' }).click();
    // Der Wiederherstellungsschlüssel erscheint genau einmal
    const schluessel = (await page.locator('.tr-schluessel').innerText()).trim();
    expect(schluessel).toMatch(/^([0-9A-HJKMNP-TV-Z]{4}-){12}[0-9A-HJKMNP-TV-Z]{4}$/);
    await page.getByRole('checkbox', { name: 'Ich habe den Schlüssel sicher notiert' }).check();
    await page.getByRole('button', { name: 'Weiter' }).click();
    // Plan-Datei einlesen (erfundener Inhalt): vier Reiter statt einer langen Seite
    const plan = { schema: 'test.plan.v1', titel: 'Erfundener Langfristplan', ziel: 'Erfundenes Ziel', stand: '2026-10', fokus_wahlen: [{ jahr: 2036, alter: 46, art: 'Probe', prioritaet: 'hoch' }],
      kategorien: [{ nr: 1, name: 'Erfundene Kategorie', typ: 'Gate', ist_2026: 2, ziel_2032: 5, soll_2045: 9 }], jahresziele: [{ jahr: '2027', ziele: [{ text: 'Erfundenes Jahresziel', kategorien: [1] }] }], rote_linien: ['Erfundene rote Linie'],
      annahmen: ['Erfundene Annahme'], dividenden_gewohnheiten: [{ ebene: 'Tag', text: 'Erfundene Tagesgewohnheit', rhythmus: 'täglich', kategorien: [1] }],
      betriebssystem: { prinzipien: ['Erfundenes Prinzip'], rhythmen: [{ ebene: 'Tag', name: 'Erfundener Abendblick', dauer_min: 5, abendfrage: { frage: 'Erfundene Abendfrage?', optionen: ['Ja', 'Nein'] }, zielquote: '4/5' }] } };
    await page.locator('input[type="file"]').setInputFiles({ name: 'plan.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(plan)) });
    const heuteListe = page.locator('section[aria-label="Heute"]');
    await expect(heuteListe).toContainText('Erfundene Tagesgewohnheit');
    await page.getByRole('checkbox', { name: 'Erfundene Tagesgewohnheit' }).click();
    await expect(page.getByRole('checkbox', { name: 'Erfundene Tagesgewohnheit' })).toBeChecked();
    await heuteListe.getByLabel('Heute: hinzufügen').fill('Erfundene neue Gewohnheit');
    await heuteListe.getByRole('button', { name: 'Dazu' }).click();
    await expect(heuteListe).toContainText('Erfundene neue Gewohnheit');
    const abend = page.locator('section[aria-label="Abendfrage"]');
    await expect(abend).toContainText('Erfundene Abendfrage?');
    await abend.getByRole('radio', { name: 'Ja' }).click();
    await expect(abend.getByRole('radio', { name: 'Ja' })).toHaveAttribute('aria-checked', 'true');
    await expect.poll(async () => (await (await page.request.get('/api/ablage/zeichen')).json()).offen).toBe(false);
    // Weg: Meilenstein anlegen, Jahresziel abhaken
    await page.getByRole('button', { name: 'Weg' }).click();
    await page.getByLabel('Neuer Meilenstein').fill('Erfundener Meilenstein');
    await page.locator('section[aria-label="Meilensteine"]').getByRole('button', { name: 'Dazu' }).click();
    await expect(page.locator('section[aria-label="Meilensteine"]')).toContainText('Erfundener Meilenstein');
    const det = page.locator('section[aria-label="Jahresziele"] details', { hasText: '2027' });
    if ((await det.getAttribute('open')) === null) await det.locator('summary').click();
    await page.getByRole('checkbox', { name: 'Erfundenes Jahresziel' }).click();
    await expect(det).toContainText('1 von 1');
    // Woche: Wochenaufgabe und Wochenblick
    await page.getByRole('button', { name: 'Woche', exact: true }).click();
    await page.getByLabel('Wochenaufgaben: hinzufügen').fill('Erfundene Wochenaufgabe');
    await page.locator('section[aria-label="Wochenaufgaben"]').getByRole('button', { name: 'Dazu' }).click();
    await expect(page.locator('section[aria-label="Wochenaufgaben"]')).toContainText('Erfundene Wochenaufgabe');
    await page.getByRole('radio', { name: 'Gut', exact: true }).click();
    await expect(page.getByRole('radio', { name: 'Gut' })).toHaveAttribute('aria-checked', 'true');
    // Kompass: Überblick, Gedanke, neue Fassung mit Abgleich
    await page.getByRole('button', { name: 'Kompass' }).click();
    await expect(page.locator('section[aria-label="Überblick"]')).toContainText('Erfundener Langfristplan');
    await page.locator('details[aria-label="Gedanken"] summary').click();
    await page.getByLabel('Gedanke', { exact: true }).fill('Erfundene streng geheime Testnotiz');
    await page.getByRole('button', { name: 'Verschlüsselt speichern' }).click();
    await expect(page.locator('details[aria-label="Gedanken"]')).toContainText('Erfundene streng geheime Testnotiz');
    const plan2 = { ...plan, titel: 'Erfundener Langfristplan zwei', dividenden_gewohnheiten: [...plan.dividenden_gewohnheiten, { ebene: 'Woche', text: 'Erfundene zweite Gewohnheit', rhythmus: 'wöchentlich' }] };
    await page.locator('section[aria-label="Plan pflegen"] input[type="file"]').setInputFiles({ name: 'plan2.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(plan2)) });
    await expect(page.locator('section[aria-label="Neue Fassung"]')).toContainText('+ Erfundene zweite Gewohnheit');
    await page.getByRole('button', { name: 'Übernehmen' }).click();
    await expect(page.locator('section[aria-label="Überblick"]')).toContainText('Erfundener Langfristplan zwei');
    await expect(page.locator('section[aria-label="Plan pflegen"]')).toContainText('Frühere Fassungen · 1');
    // Auf dem Server liegt nur Unlesbares
    const sql = postgres(TEST_ENV.DATABASE_URL, { max: 1, onnotice: () => {} });
    const roh = await sql<{ block: string }[]>`select block from ablage_bloecke where user_id = 'peter'`;
    const kopfRoh = await sql<{ pass_block: string }[]>`select pass_block from ablage where user_id = 'peter'`;
    await sql.end();
    expect(roh.length).toBeGreaterThanOrEqual(5);
    const alles = roh.map((r) => r.block + Buffer.from(r.block, 'base64').toString('latin1')).join(' ') + kopfRoh[0].pass_block;
    // Nur lange Wörter aus den Testdaten: kurze wie „plan“ tauchen in zufälligem Base64 gelegentlich auf (Test schlug am 23.11. deshalb fehl)
    expect(alles).not.toMatch(/geheim|Langfristplan|Jahresziel|Erfunden|Gewohnheit|Meilenstein|Notiz für/);
    expect((await page.request.post('/api/ablage/eintraege', { headers: H, data: { block: '<b>klartext</b>' } })).status()).toBe(400);
    // Verschlüsselter Export: Datei ohne Klartext
    const [download] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: /^Verschlüsselt exportieren/ }).click()]);
    const datei = (await (await import('node:fs/promises')).readFile((await download.path())!)).toString();
    expect(JSON.parse(datei).bloecke).toHaveLength(roh.length);
    expect(datei).not.toMatch(/geheim|Langfristplan|Erfunden/i);
    // Sperren: ohne Face ID kommt nichts mehr
    await page.getByRole('button', { name: 'Sperren' }).click();
    await expect(page.getByRole('button', { name: 'Mit Passkey' })).toBeVisible();
    // Das Schließen des Riegels läuft im Hintergrund, deshalb kurz warten
    await expect.poll(async () => (await page.request.get('/api/ablage/eintraege')).status()).toBe(403);
    expect(await (await page.request.get('/api/ablage')).json()).toEqual({ eingerichtet: true, offen: false });
    // Falsche Passphrase scheitert, Wiederherstellungsschlüssel öffnet und setzt eine neue Passphrase
    await page.getByRole('button', { name: 'Mit Passkey' }).click();
    const tor = page.locator('section[aria-label="Entsperren"]');
    await tor.getByLabel('Passphrase').fill('Eine ganz falsche Passphrase');
    await tor.getByRole('button', { name: 'Entsperren' }).click();
    await expect(tor.getByRole('alert')).toContainText('stimmt nicht');
    await tor.getByRole('button', { name: 'Passphrase vergessen?' }).click();
    await page.getByLabel('Wiederherstellungsschlüssel').fill(schluessel.toLowerCase());
    await page.getByRole('button', { name: 'Öffnen' }).click();
    const neu = page.locator('section[aria-label="Neue Passphrase"]');
    await neu.getByLabel('Passphrase', { exact: true }).fill('Zweite erfundene Testpassphrase');
    await neu.getByLabel('Passphrase wiederholen').fill('Zweite erfundene Testpassphrase');
    await neu.getByRole('button', { name: 'Passphrase speichern' }).click();
    await expect(page.locator('section[aria-label="Heute"]')).toContainText('Erfundene Tagesgewohnheit');
    await page.getByRole('button', { name: 'Sperren' }).click();
    await page.getByRole('button', { name: 'Mit Passkey' }).click();
    await page.locator('section[aria-label="Entsperren"]').getByLabel('Passphrase').fill('Zweite erfundene Testpassphrase');
    await page.locator('section[aria-label="Entsperren"]').getByRole('button', { name: 'Entsperren' }).click();
    await page.getByRole('button', { name: 'Kompass' }).click();
    await page.locator('details[aria-label="Gedanken"] summary').click();
    await expect(page.locator('details[aria-label="Gedanken"]')).toContainText('Erfundene streng geheime Testnotiz');
    // Kein Weg nach außen: nicht in der Suche, nicht beim Coach
    expect(((await (await page.request.get('/api/items?q=geheime')).json()) as unknown[]).length).toBe(0);
    const prompts: string[] = await (await page.request.get('http://127.0.0.1:4010/prompts')).json();
    expect(prompts.join(' ')).not.toMatch(/geheime Testnotiz|Langfristplan/);
    // Die Seite in den Hintergrund: sofort gesperrt
    await page.evaluate(() => { Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true }); document.dispatchEvent(new Event('visibilitychange')); });
    await expect(page.getByRole('button', { name: 'Mit Passkey' })).toBeVisible();
    await expect(page.locator('main')).not.toContainText('geheime Testnotiz');
    await page.goto('/');
  });

  await test.step('Deep Work: ein Bildschirm mit Timer, Sache, Termin, Musik, Gedanke parken, Bewertung, Musiktest', async () => {
    // Von der einen Sache in den Modus, ohne Seitenleiste und Leiste
    await page.goto('/');
    const sache = (await page.locator('.hl-liste .az-titel').first().innerText()).trim();
    await page.getByRole('button', { name: /^Mehr: / }).first().click();
    await page.getByRole('dialog', { name: 'Mehr zu dieser Aufgabe' }).getByRole('link', { name: /Fokusblock/ }).click();
    await page.waitForURL(/\/fokus\?item=/);
    const dw = page.getByRole('main', { name: 'Fokus' });
    await expect(dw.locator('h1.dw-sache')).toHaveText(sache);
    await expect(page.locator('.tabbar')).toHaveCount(0);
    await dw.getByRole('radiogroup', { name: 'Musik' }).getByRole('radio', { name: 'Stille' }).click();
    await dw.getByRole('button', { name: 'Starten' }).click();
    await expect(dw.getByRole('timer')).toContainText(/2[45]:\d\d/);
    // Der Timer zeigt 25:00 schon vor dem Start, deshalb auf den gespeicherten Block warten (in CI war das ein Wettlauf)
    await expect.poll(async () => (await (await page.request.get('/api/fokus')).json()).block !== null, { timeout: 10000 }).toBe(true);
    const lauf = (await (await page.request.get('/api/fokus')).json()).block;
    expect(lauf).toMatchObject({ minuten: 25, pause: 5, musik: 'stille', test: false });
    // Ein zweiter Block gleichzeitig geht nicht
    expect((await page.request.post('/api/fokus', { headers: H, data: { aktion: 'start', minuten: 25, pause: 5, musik: 'stille' } })).status()).toBe(409);
    // Gedanke parken, ohne den Modus zu verlassen
    await dw.getByRole('button', { name: 'Gedanke parken' }).click();
    await page.getByRole('dialog', { name: 'Gedanke parken' }).getByLabel('Gedanke').fill('Erfundener Gedanke aus dem Deep Work');
    await page.getByRole('dialog', { name: 'Gedanke parken' }).getByRole('button', { name: 'Parken' }).click();
    await expect(page.locator('.toast')).toContainText('Geparkt');
    expect(page.url()).toContain('/fokus');
    // Block beenden ohne Erledigt, dann bewerten
    await dw.getByRole('button', { name: 'Block beenden, Aufgabe bleibt offen' }).click();
    await dw.getByRole('radiogroup', { name: 'Wie gut ging es' }).getByRole('radio', { name: 'im Fluss' }).click();
    await expect(dw.getByRole('button', { name: 'Aufgabe ist erledigt' })).toHaveAttribute('aria-pressed', 'false');
    await dw.getByRole('button', { name: 'Fertig' }).click();
    await expect(page.locator('.toast')).toContainText('Festgehalten: im Fluss');
    // Die Stoppuhr von Heute zählt als Block mit (0.34)
    await expect(dw.locator('.dw-kopf')).toContainText('Heute 2 Blöcke');
    expect((await page.request.post('/api/fokus', { headers: H, data: { aktion: 'start', minuten: 30, pause: 5, musik: 'stille' } })).status()).toBe(409);
    expect((await page.request.post('/api/fokus', { headers: H, data: { aktion: 'start', minuten: 25, pause: 5, musik: 'techno' } })).status()).toBe(400);
    // Musiktest: Life wählt, erst Klassik, dann Fokus-Welle
    await dw.getByRole('button', { name: 'Musiktest' }).click();
    await dw.getByRole('button', { name: 'Musiktest starten' }).click();
    await expect(dw.getByRole('button', { name: /Musiktest · Tag 1 von 14/ })).toBeVisible();
    await expect(dw).toContainText('Dein Musiktest wählt: Klassik');
    const t1 = (await (await page.request.post('/api/fokus', { headers: H, data: { aktion: 'start', minuten: 25, pause: 5, musik: 'test' } })).json()).block;
    expect(t1).toMatchObject({ musik: 'klassik', test: true });
    expect((await page.request.post('/api/fokus', { headers: H, data: { aktion: 'ende', id: t1.id, bewertung: 'okay' } })).status()).toBe(200);
    expect((await (await page.request.get('/api/fokus')).json()).naechste).toBe('welle');
    expect((await page.request.post('/api/fokus', { headers: H, data: { aktion: 'ende', id: t1.id, bewertung: 'super' } })).status()).toBe(400);
    // Die Musik kommt vom eigenen Server, in Stücken abrufbar
    const m = await page.request.get('/musik/m01.m4a', { headers: { range: 'bytes=0-99' } });
    expect([200, 206]).toContain(m.status());
    expect(m.headers()['content-type']).toContain('audio/mp4');
    // Verlassen führt zurück zu Heute
    await dw.getByRole('button', { name: 'Fokus verlassen' }).click();
    await page.waitForURL('/');
    if (process.env.SCREENSHOTS) { await page.goto('/fokus'); await page.waitForTimeout(400); await page.screenshot({ path: 'test-results/design/deep-work.png', fullPage: true }); }
  });

  await test.step('Abmelden sperrt die Daten, auch für ein kopiertes Cookie, Face ID öffnet sie wieder', async () => {
    const alt = (await context.cookies()).find((c) => c.name === 'life_session')?.value;
    expect(alt).toBeTruthy();
    await page.goto('/einstellungen?tab=daten');
    await page.getByRole('button', { name: 'Abmelden', exact: true }).click();
    await page.waitForURL('/login');
    expect((await page.request.get('/api/items')).status()).toBe(401);
    // Die Signatur stimmt noch, die Sitzung ist aber widerrufen
    expect((await page.request.get('/api/items', { headers: { cookie: `life_session=${alt}` } })).status()).toBe(401);
    expect((await page.request.get('/api/export', { headers: { cookie: `life_session=${alt}` } })).status()).toBe(401);
    await page.click('text=Mit Face ID anmelden');
    await page.waitForURL('/');
  });

  expect(fehler, fehler.join('\n')).toEqual([]);
});

test('Namen erreichen Claude nur als Platzhalter', async ({ request }) => {
  const prompts: string[] = await (await request.get('http://127.0.0.1:4010/prompts')).json();
  expect(prompts.length).toBeGreaterThan(5);
  for (const p of prompts) {
    expect(p).not.toContain('Carlotta');
    expect(p).not.toMatch(/\bPeter\b/);
  }
  // Jonas stand nicht im Team: Claude sieht ihn beim ersten Eintrag, danach nur noch als Platzhalter
  const ersterJonas = prompts.findIndex((p) => p.includes('Jonas'));
  expect(ersterJonas).toBeGreaterThanOrEqual(0);
  const spaeter = prompts.slice(ersterJonas + 1).filter((p) => p.startsWith('SORTIERLAUF'));
  expect(spaeter.length).toBeGreaterThan(0);
  for (const p of spaeter.slice(-1)) expect(p).not.toContain('Jonas');
});

test('Einrichtungscode gilt nach der Einrichtung nicht mehr', async ({ request }) => {
  for (const [url, data] of [['/api/auth/register-options', { token: TEST_ENV.SETUP_TOKEN }], ['/api/auth/code/start', { token: TEST_ENV.SETUP_TOKEN, password: 'x'.repeat(20) }]] as const) {
    const r = await request.post(url, { headers: H, data });
    expect(r.status(), url).toBe(403);
    expect((await r.json()).error).toContain('schon eingerichtet');
  }
});

test('Passwort und Code: einrichten ohne QR, anmelden, Code gilt nur einmal', async ({ page, request, context, browser }) => {
  const PW = 'erfundenes-test-passwort-1234';
  let secret = ''; let setupSchritt = 0;

  await test.step('Einrichten mit kopierbarem Schlüssel, angemeldet und ohne Einrichtungscode', async () => {
    await anmelden(context);
    await page.goto('/setup');
    await expect(page.getByText('Du bist angemeldet')).toBeVisible();
    await expect(page.locator('#tok')).toHaveCount(0);
    await page.getByRole('button', { name: 'Passwort und Code statt Passkey' }).click();
    await page.fill('#pw', 'zu-kurz');
    await expect(page.getByRole('button', { name: 'Weiter' })).toBeDisabled();
    await page.fill('#pw', PW);
    await page.getByRole('button', { name: 'Weiter' }).click();
    secret = (await page.locator('.secret').innerText()).replace(/\s/g, '');
    expect(secret).toMatch(/^[A-Z2-7]{32}$/);
    await page.fill('#code', '000000');
    await page.getByRole('button', { name: 'Fertig' }).click();
    await expect(page.locator('.err')).toContainText('Code stimmt nicht');
    setupSchritt = schritt(Date.now());
    await page.fill('#code', totp(secret, setupSchritt * 30_000));
    await page.getByRole('button', { name: 'Fertig' }).click();
    await page.waitForURL('/');
  });

  await test.step('Einstellungen zeigen den Status', async () => {
    await page.goto('/einstellungen?tab=geraete');
    await expect(page.locator('.cell', { hasText: 'Passwort und Code' }).first()).toContainText('an');
  });

  await test.step('Abmelden, falscher Code abgelehnt, richtiger Code meldet an', async () => {
    await page.request.post('/api/auth/logout', { headers: H });
    await page.goto('/login');
    await page.getByRole('button', { name: 'Mit Passwort und Code anmelden' }).click();
    await page.fill('#pw', PW);
    await page.fill('#code', '123456');
    await page.getByRole('button', { name: 'Anmelden', exact: true }).click();
    await expect(page.locator('.err')).toContainText('Anmeldung fehlgeschlagen');
    // Der Code der Einrichtung ist verbraucht. Der nächste Zeitschritt liegt im erlaubten Fenster.
    const code = totp(secret, (setupSchritt + 1) * 30_000);
    await page.fill('#pw', PW);
    await page.fill('#code', code);
    await page.getByRole('button', { name: 'Anmelden', exact: true }).click();
    await page.waitForURL('/');
    const nochmal = await page.request.post('/api/auth/code/login', { headers: H, data: { password: PW, code } });
    expect(nochmal.status()).toBe(401);
    const falschesPw = await page.request.post('/api/auth/code/login', { headers: H, data: { password: 'falsch-falsch-falsch-1', code: totp(secret) } });
    expect(falschesPw.status()).toBe(401);
  });

  await test.step('Ohne Sitzung kein Status und kein Ausschalten', async () => {
    expect((await request.get('/api/auth/code')).status()).toBe(401);
    expect((await request.delete('/api/auth/code', { headers: H })).status()).toBe(401);
    expect((await request.post('/api/auth/code/start', { headers: H, data: { token: 'falsch', password: 'x'.repeat(20) } })).status()).toBe(403);
  });

  await test.step('iPhone ohne Passkey: Ablage mit Passwort und Code, dann PIN, Sperre nach 5, zu nach Seitenwechsel', async () => {
    // Dieses Gerät hat keinen Passkey (kein virtueller Authentifikator), wie Peters iPhone
    await page.setViewportSize({ width: 390, height: 844 });
    const sql = postgres(TEST_ENV.DATABASE_URL, { max: 1, onnotice: () => {} });
    const frischerCode = async () => { await sql`update settings set value = '0' where key = 'totp_last'`; return totp(secret); };
    await page.goto('/ablage');
    const tor = page.locator('section[aria-label="Öffnen"]');
    // Erster Weg ist kein Passkey (kein QR-Code): ohne PIN zuerst Passwort und Code
    await expect(tor.getByRole('button').first()).toHaveText('Mit Passwort und Code öffnen');
    await tor.getByLabel('Passwort').fill(PW);
    await tor.getByLabel('Code').fill(await frischerCode());
    await tor.getByRole('button', { name: 'Mit Passwort und Code öffnen' }).click();
    // Frisch bestätigt: PIN festlegen
    const pinForm = page.locator('section[aria-label="PIN festlegen"]');
    await pinForm.getByLabel('Neue PIN').fill('482915');
    await pinForm.getByLabel('PIN wiederholen').fill('482915');
    await pinForm.getByRole('button', { name: 'PIN speichern' }).click();
    await expect(page.locator('section[aria-label="Entsperren"]')).toBeVisible();
    const pinRoh = await sql<{ hash: string }[]>`select hash from ablage_pin where user_id = 'peter'`;
    expect(pinRoh[0].hash).toMatch(/^scrypt\$/);
    expect(pinRoh[0].hash).not.toContain('482915');
    // Seitenwechsel schließt den Riegel auf dem Server
    await page.goto('/');
    await expect.poll(async () => (await (await page.request.get('/api/ablage')).json()).offen).toBe(false);
    // Jetzt steht die PIN vorn, „Mit Passkey“ darunter
    await page.goto('/ablage');
    const pinTor = page.locator('section[aria-label="Öffnen"]');
    await expect(pinTor.getByLabel('PIN')).toBeVisible();
    await expect(pinTor.getByRole('button', { name: 'Mit Passkey' })).toBeVisible();
    for (let i = 0; i < 4; i++) {
      await pinTor.getByLabel('PIN').fill('000000');
      await pinTor.getByRole('button', { name: 'Öffnen', exact: true }).click();
      await expect(pinTor.getByRole('alert')).toHaveText('Die PIN stimmt nicht.');
    }
    await pinTor.getByLabel('PIN').fill('482915');
    await pinTor.getByRole('button', { name: 'Öffnen', exact: true }).click();
    await expect(page.locator('section[aria-label="Entsperren"]')).toBeVisible();
    // Richtige PIN setzt den Zähler zurück; nach 5 Fehlversuchen ist sie gesperrt, auch die richtige zählt nicht mehr
    await page.goto('/'); await page.goto('/ablage');
    for (let i = 0; i < 5; i++) {
      await pinTor.getByLabel('PIN').fill('111111');
      await pinTor.getByRole('button', { name: 'Öffnen', exact: true }).click();
      await expect(pinTor.getByRole('alert')).toBeVisible();
    }
    await expect(pinTor.getByRole('alert')).toContainText('gesperrt');
    expect((await page.request.post('/api/ablage/riegel', { headers: H, data: { pin: '482915' } })).status()).toBe(423);
    // Passwort und Code öffnen und heben die Sperre auf
    await page.reload();
    await tor.getByLabel('Passwort').fill(PW);
    await tor.getByLabel('Code').fill(await frischerCode());
    await tor.getByRole('button', { name: 'Mit Passwort und Code öffnen' }).click();
    await expect(page.locator('section[aria-label="Entsperren"]')).toBeVisible();
    expect(await (await page.request.get('/api/ablage/pin')).json()).toMatchObject({ gesetzt: true, gesperrt: false });
    // PIN ändern ohne frische Bestätigung geht nicht
    await sql`update sitzungen set bestaetigt = now() - interval '10 minutes'`;
    expect((await page.request.put('/api/ablage/pin', { headers: H, data: { pin: '123123' } })).status()).toBe(403);
    expect((await page.request.put('/api/ablage/pin', { headers: H, data: { pin: '12' } })).status()).toBe(400);
    // Ohne Nutzung zu nach 5 Minuten
    await sql`update sitzungen set ecke_bis = now() - interval '1 second'`;
    expect((await page.request.get('/api/ablage/eintraege')).status()).toBe(403);
    await sql.end();
  });

  await test.step('Claude-Schlüssel unter Einstellungen: nur mit Passwort und Code, geprüft, verschlüsselt, nie zurück', async () => {
    const sql = postgres(TEST_ENV.DATABASE_URL, { max: 1, onnotice: () => {} });
    const frischerCode = async () => { await sql`update settings set value = '0' where key = 'totp_last'`; return totp(secret); };
    const NEU = 'sk-ant-erfundener-test-schluessel-' + 'x'.repeat(12) + 'Wxyz';
    await page.goto('/einstellungen');
    await expect(page.getByText('über den Schlüssel auf dem Server, endet auf …appe')).toBeVisible();
    await page.getByRole('button', { name: 'Neuen Schlüssel eintragen' }).click();
    await page.getByLabel('Claude-Schlüssel').fill(NEU);
    await page.getByLabel('Dein Life-Passwort').fill(PW);
    await page.getByLabel('Code aus der Authenticator-App').fill('000000');
    await page.getByRole('button', { name: 'Prüfen und speichern' }).click();
    await expect(page.locator('.toast')).toContainText('Passwort oder Code stimmt nicht');
    await page.getByLabel('Code aus der Authenticator-App').fill(await frischerCode());
    await page.getByRole('button', { name: 'Prüfen und speichern' }).click();
    await expect(page.locator('.toast')).toContainText('Claude ist verbunden');
    await expect(page.getByText('Schlüssel aus Life, endet auf …Wxyz')).toBeVisible();
    if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/claude-schluessel.png' });
    // Verschlüsselt gespeichert, nie im Klartext, nie zurück an den Browser
    const [roh] = await sql<{ value: string }[]>`select value from settings where key = 'claude_schluessel'`;
    expect(roh.value).not.toContain('erfundener');
    expect(JSON.stringify(await (await page.request.get('/api/claude-schluessel')).json())).not.toContain('erfundener');
    // Mit dem neuen Schlüssel sortiert Life weiter
    expect((await page.request.post('/api/heute', { headers: H })).status()).toBeLessThan(300);
    // Falsche Form und fehlende Bestätigung gehen nicht
    expect((await page.request.put('/api/claude-schluessel', { headers: H, data: { schluessel: 'kein-schluessel', passwort: PW, code: '123456' } })).status()).toBe(422);
    expect((await page.request.put('/api/claude-schluessel', { headers: H, data: { schluessel: NEU } })).status()).toBe(422);
    // Entfernen: danach gilt wieder der Schlüssel vom Server
    const weg = await page.request.delete('/api/claude-schluessel', { headers: H, data: { passwort: PW, code: await frischerCode() } });
    expect(await weg.json()).toMatchObject({ quelle: 'server', ende: 'appe' });
    await sql.end();
  });

  await test.step('Auf allen Geräten abmelden beendet auch die Sitzung auf dem anderen Gerät', async () => {
    const anderes = await browser.newContext();
    await anmelden(anderes);
    expect((await anderes.request.get('/api/items')).status()).toBe(200);
    await page.goto('/einstellungen?tab=geraete');
    await page.getByRole('button', { name: 'Auf allen Geräten abmelden' }).click();
    await page.waitForURL('/login');
    expect((await anderes.request.get('/api/items')).status()).toBe(401);
    await anderes.close();
  });
});

test('Kurzbefehl erfasst mit richtigem Schlüssel', async ({ request }) => {
  const r = await request.post('/api/capture', { headers: { authorization: `Bearer ${TEST_ENV.CAPTURE_TOKEN}`, 'content-type': 'text/plain' }, data: 'Vom Kurzbefehl diktiert' });
  expect(r.status()).toBe(200);
  expect(await r.text()).toBe('Festgehalten');
});

test('Begrenzung: nach 10 Einrichtungsversuchen ist Schluss', async ({ request }) => {
  const codes: number[] = [];
  for (let i = 0; i < 12; i++) codes.push((await request.post('/api/auth/register-options', { headers: H, data: { token: 'falsch' } })).status());
  expect(codes).toContain(429);
});

test('ENCRYPTION_KEY: Umschlüsseln hebt gespeicherte Geheimnisse einmal auf v2', async () => {
  // Läuft im Testprozess gegen die Testdatenbank. Der Einmal-Code aus dem Test oben liegt noch als v1 dort.
  const sql = testSql;
  const vorher = (await sql<{ value: string }[]>`select value from settings where key = 'totp_enc'`)[0]?.value ?? '';
  expect(vorher).toMatch(/^v1\./);
  const klar = aufschliessen(vorher, 'totp');
  delete process.env.ENCRYPTION_KEY;
  expect(await umschluesseln()).toBe(0); // ohne Schlüssel passiert nichts
  process.env.ENCRYPTION_KEY = 'test-encryption-key-nur-fuer-tests-fedcba9876543210';
  try {
    expect(await umschluesseln()).toBeGreaterThanOrEqual(1);
    const nachher = (await sql<{ value: string }[]>`select value from settings where key = 'totp_enc'`)[0].value;
    expect(nachher).toMatch(/^v2\./);
    expect(aufschliessen(nachher, 'totp')).toBe(klar);
    expect(await umschluesseln()).toBe(0); // zweiter Start: nichts mehr zu tun
  } finally { delete process.env.ENCRYPTION_KEY; await sql.end(); }
});

test('Zwei Menschen: jeder sieht nur seine eigenen Einträge, Einstellungen und sein Geld', async ({ browser }) => {
  const sql = postgres(TEST_ENV.DATABASE_URL, { max: 1, onnotice: () => {} });
  await sql`insert into haushalte (id, name) values ('zweiter', 'Zweiter Haushalt') on conflict do nothing`;
  await sql`insert into nutzer (id, haushalt_id, name) values ('zweite', 'zweiter', 'Zweite') on conflict do nothing`;
  await sql.end();
  const peter = await browser.newContext(); await anmelden(peter);
  const zweite = await browser.newContext(); await anmelden(zweite, 'zweite');
  const P = peter.request, Z = zweite.request;

  // Die Zweite hält etwas fest
  // Der große Ablauf davor schreibt viel. Ist die Schreibgrenze (120 pro Minute) noch voll, eine Minute warten, dann ist das Fenster leer
  let neu = await Z.post('/api/items', { headers: H, data: { text: 'Erfundener Eintrag nur für die Zweite' } });
  if (neu.status() === 429) {
    test.setTimeout(150_000);
    await new Promise((r) => setTimeout(r, 61_000));
    neu = await Z.post('/api/items', { headers: H, data: { text: 'Erfundener Eintrag nur für die Zweite' } });
  }
  expect(neu.status()).toBe(200);
  const { id } = await neu.json();

  // Peter sieht ihn nicht, auch nicht per ID, und kann ihn weder ändern noch löschen
  const peterListe = await (await P.get('/api/items?limit=200')).json();
  expect(peterListe.some((i: { id: string }) => i.id === id)).toBe(false);
  expect((await P.get(`/api/items/${id}`)).status()).toBe(404);
  expect((await P.patch(`/api/items/${id}`, { headers: H, data: { text: 'übernommen' } })).status()).toBe(404);
  await P.delete(`/api/items/${id}`, { headers: H });
  expect((await Z.get(`/api/items/${id}`)).status()).toBe(200);

  // Die Zweite sieht nur ihren Eintrag, nichts von Peter
  const zListe = await (await Z.get('/api/items?limit=200')).json();
  expect(zListe.map((i: { id: string }) => i.id)).toEqual([id]);
  expect(await (await Z.get('/api/export')).text()).not.toContain(EINTRAEGE[0]);

  // Engpass gilt pro Mensch
  expect((await Z.put('/api/settings', { headers: H, data: { kontext: 'Engpass: Zweitengpass ohne Bezug' } })).status()).toBe(200);
  expect((await (await P.get('/api/settings')).json()).kontext).not.toContain('Zweitengpass');
  expect((await (await Z.get('/api/settings')).json()).kontext).toContain('Zweitengpass');

  // Die Saison gehört dem eigenen Menschen: die Zweite sieht keine und kann Peters Ziele nicht zählen
  // Die Ablage eines anderen sieht niemand, ohne eigenen Passkey geht keine auf, und es gibt keinen Hinweis auf fremde
  expect((await Z.get('/api/ablage/eintraege')).status()).toBe(403);
  expect((await Z.post('/api/ablage/riegel-optionen', { headers: H })).status()).toBe(409);
  expect(await (await Z.get('/api/ablage')).json()).toEqual({ eingerichtet: false, offen: false });
  // Merkzettel und Saisonvorschlag des Coachs gehören nur dem eigenen Menschen
  await Z.post('/api/coach/chat', { headers: H, data: { text: 'Meine Wohlfühlsumme sind 5000 Euro' } });
  expect((await (await Z.get('/api/coach/merken')).json()).punkte).toHaveLength(1);
  expect((await (await P.get('/api/coach/merken')).json()).punkte.some((x: { text: string }) => x.text.includes('5000'))).toBe(false);
  const zp = (await (await Z.get('/api/coach/merken')).json()).punkte[0];
  expect((await P.delete(`/api/coach/merken?id=${zp.id}`, { headers: H })).status()).toBe(404);
  await Z.post('/api/coach/chat', { headers: H, data: { text: 'Schlag mir eine Saison vor' } });
  expect((await (await Z.get('/api/saison')).json()).coach).toEqual([{ bereich: 'geschaeft', text: 'Zehn neue Kunden' }, { bereich: 'koerper', text: 'Dreimal Kraft pro Woche' }]);
  expect((await (await P.get('/api/saison')).json()).coach).toEqual([]);
  const ps = (await (await P.get('/api/saison')).json()).saison;
  expect((await (await Z.get('/api/saison')).json()).saison).toBeNull();
  if (ps) expect((await Z.patch(`/api/saison/ziele/${ps.ziele[0].id}`, { headers: H, data: { delta: 1 } })).status()).toBe(404);

  // Fokusblöcke gehören dem eigenen Menschen
  const pf = await (await P.post('/api/fokus', { headers: H, data: { aktion: 'start', minuten: 25, pause: 5, musik: 'stille' } })).json();
  if (pf.block) {
    expect((await Z.post('/api/fokus', { headers: H, data: { aktion: 'ende', id: pf.block.id, bewertung: 'zaeh' } })).status()).toBe(404);
    expect((await (await Z.get('/api/fokus')).json()).block).toBeNull();
    await P.post('/api/fokus', { headers: H, data: { aktion: 'ende', id: pf.block.id, bewertung: null } });
  }

  // Geld hängt am eigenen Haushalt
  expect((await (await Z.get('/api/geld')).json()).haushalt).toBe('zweiter');
  expect((await (await P.get('/api/geld')).json()).haushalt).toBe('gneuss');

  // Passwort und Code gehören dem ersten Menschen: die Zweite kann sie weder einrichten noch abschalten
  // (Die Begrenzung fürs Einrichten ist nach dem Test oben schon ausgeschöpft, dann antwortet sie zuerst mit 429.)
  expect([403, 429]).toContain((await Z.post('/api/auth/code/start', { headers: H, data: { password: 'x'.repeat(24) } })).status());
  expect([403, 429]).toContain((await Z.post('/api/auth/code/fertig', { headers: H, data: { code: '000000' } })).status());
  expect((await Z.delete('/api/auth/code', { headers: H })).status()).toBe(403);

  // Der iCloud-Zugang aus der .env gilt nur für den ersten Menschen
  expect((await (await Z.get('/api/kalender')).json()).bereit).toBe(false);
  expect((await Z.post('/api/kalender', { headers: H })).status()).toBe(502);

  // Neu einordnen geht nur für eigene Einträge
  const peterEintrag = peterListe[0]?.id;
  if (peterEintrag) expect((await Z.patch(`/api/items/${peterEintrag}`, { headers: H, data: { neuSortieren: true } })).status()).toBe(404);

  await peter.close(); await zweite.close();
});

test('Challenge (früher die Hunderter): Format wählen, Standards, Leben, Joker, Raster unter Plan → Saison', async ({ page, context }) => {
  await anmelden(context);
  // Ein Lauf auf frischer Datenbank startet heute, sonst läuft die Challenge schon
  const vorher = await (await page.request.get('/api/hunderter')).json();
  if (!vorher.heute) {
    // Seit 0.34 steht „Saison heute“ nicht mehr im Standard von Heute: Einstieg über Plan → Saison → Neue Saison
    await page.goto('/ziele/neu?format=challenge');
    await expect(page.getByRole('radiogroup', { name: 'Format' }).getByRole('radio', { name: /^Challenge/ })).toHaveAttribute('aria-checked', 'true');
    await page.getByRole('button', { name: 'Weiter' }).click();
    // Name zum Antippen, Länge, Start, Standards mit Art: ein Fokus-Standard und ein Haken
    await page.getByRole('radiogroup', { name: 'Name' }).getByRole('radio', { name: 'Winter-Challenge' }).click();
    await page.getByRole('radiogroup', { name: 'Länge' }).getByRole('radio', { name: /^66 Tage/ }).click();
    await page.getByRole('radiogroup', { name: 'Start' }).getByRole('radio', { name: 'Heute' }).click();
    await page.getByRole('button', { name: '+ Lesen' }).click();
    await page.getByLabel('Eigener Standard').fill('Plattform bauen');
    await page.getByLabel('Eigener Standard').press('Enter');
    await expect(page.getByRole('list', { name: 'Standards' }).locator('li')).toHaveCount(3);
    // Weniger gleichzeitig (0.34): höchstens drei Standards
    await expect(page.getByRole('button', { name: '+ Akquise' })).toBeDisabled();
    await page.getByRole('button', { name: 'Challenge starten' }).click();
    await page.waitForURL('/ziele');
    await expect(page.locator('.sz-saison').first()).toContainText('Winter-Challenge');
    await expect(page.locator('.sz-saison').first()).toContainText('66 Tage');
  }
  // „Saison heute“ lässt sich zuschalten
  await page.request.put('/api/heute/bausteine', { headers: { origin: TEST_ENV.PUBLIC_ORIGIN }, data: { bausteine: ['fragebogen', 'jetzt', 'saison', 'erledigt'] } });
  await page.goto('/');
  const karte = page.getByRole('region', { name: 'Saison heute' });
  await expect(karte.getByText(/Winter-Challenge · Tag 1 von 66/)).toBeVisible();
  await expect(karte.getByText('25 Liegestütze in zwei Sätzen')).toBeVisible();
  // Haken zählt per Tipp, Fokus-Standards tragen von Hand nach
  await karte.getByRole('button', { name: /^Lesen: offen/ }).click();
  await expect(karte.getByRole('button', { name: /^Lesen: Hälfte/ })).toBeVisible();
  for (const b of ['Fokus Arbeit', 'Plattform bauen']) {
    await karte.getByRole('button', { name: `${b}: eine Phase nachtragen` }).click();
    await expect(karte.getByRole('link', { name: new RegExp(`^${b}: 1 von 2`) })).toBeVisible();
  }
  await expect(karte.getByText(/fehlt: 5 Leben-Aufgaben/)).toBeVisible();
  await expect(karte.locator('.hu-kachel')).toHaveCount(3);
  for (const l of await karte.locator('.hu-haken').all()) { await l.click(); await expect(l).toHaveAttribute('aria-pressed', 'true'); }
  await expect(karte.getByText('Der Tag zählt. Alles darüber ist Bonus.')).toBeVisible();
  if (process.env.SCREENSHOTS) await page.screenshot({ path: 'test-results/design/heute-saison.png', fullPage: true });
  // Fokus mit Standard startet mit 50 + 10
  await karte.getByRole('link', { name: /^Plattform bauen: 1 von 2/ }).click();
  await expect(page.getByRole('radio', { name: '50 + 10' })).toHaveAttribute('aria-checked', 'true');
  await expect(page.getByRole('radiogroup', { name: 'Standard der Challenge' }).getByRole('radio', { name: 'Plattform' })).toHaveAttribute('aria-checked', 'true');
  // Fremde Standards und Joker rückwirkend gehen nicht
  const H2 = { origin: TEST_ENV.PUBLIC_ORIGIN };
  expect((await page.request.post('/api/hunderter', { data: { aktion: 'phase', bereich: 'shop', delta: 1 }, headers: H2 })).status()).toBe(409);
  expect((await page.request.post('/api/hunderter', { data: { aktion: 'haken', key: 'DROP', n: 1 }, headers: H2 })).status()).toBe(400);
  expect((await page.request.post('/api/hunderter', { data: { aktion: 'joker', tag: '2020-01-01', setzen: true }, headers: H2 })).status()).toBe(409);
  // Eine zweite Challenge gleichzeitig geht nicht, eine kaputte schon gar nicht
  expect((await page.request.post('/api/hunderter', { data: { aktion: 'anlegen', start: vorher.datum ?? '2026-11-23', format: { name: 'X', tage: 66, standards: [] } }, headers: H2 })).status()).toBe(400);
  // Alte Adresse landet unter Plan → Saison mit Raster und Jokern
  expect(new URL((await page.goto('/hunderter'))!.url()).pathname).toBe('/ziele');
  await expect(page.locator('.hu-raster .hu-zelle')).toHaveCount(66);
  await expect(page.locator('.hu-raster .hu-zelle.zaehlt, .hu-raster .hu-zelle.voll')).toHaveCount(1);
  await expect(page.getByText(/7 von 7 frei/)).toBeVisible();
  if (process.env.SCREENSHOTS) {
    await page.screenshot({ path: 'test-results/design/saison-challenge.png', fullPage: true });
    // Heute mit laufender Challenge auf allen Größen, hell und dunkel (0.33.1: Peters Mac hat 1288 × 728)
    for (const t of ['dark', 'light']) {
      await context.addCookies([{ name: 'life-thema', value: t, url: TEST_ENV.PUBLIC_ORIGIN }]);
      for (const [g, w, h] of [['mac-klein', 1288, 728], ['mac', 1440, 900], ['ipad-quer', 1180, 820], ['ipad', 834, 1112], ['iphone', 390, 844]] as const) {
        await page.setViewportSize({ width: w, height: h });
        for (const [p2, n] of [['/', 'heute'], ['/ziele', 'saison'], ['/leben', 'leben'], ['/ziele/neu?format=challenge', 'neu']] as const) {
          await page.goto(p2); await page.waitForTimeout(500);
          await page.screenshot({ path: `test-results/design/pruef-${g}-${n}-${t}.png` });
        }
      }
    }
    await context.addCookies([{ name: 'life-thema', value: 'dark', url: TEST_ENV.PUBLIC_ORIGIN }]);
    await page.setViewportSize({ width: 390, height: 844 });
  }
});
