// Browser run of Life in a real Chrome against the real app, with invented data only.
// Passkey setup and sign-in with Chrome's virtual authenticator, the main flows, then every page
// at 390 px in light and dark, then at 1280 px. On every view: axe-core (WCAG 2.2 AA) and no console errors,
// which includes violations of the Content-Security-Policy.
//
//   node tests/e2e/run.mjs <base url> <enrolment code> [screenshot folder]
//
// tests/e2e/run.sh prepares a database and the app and calls this. See tests/e2e/README.md.
import fs from 'node:fs';
import { createRequire } from 'node:module';
import puppeteer from 'puppeteer-core';

const require = createRequire(import.meta.url);
const axeSource = fs.readFileSync(require.resolve('axe-core/axe.min.js'), 'utf8');
const [base, enrolmentCode, shotDir] = process.argv.slice(2);
const problems = [];
const checked = [];

const browser = await puppeteer.launch({
  executablePath: process.env.CHROME ?? '/usr/bin/google-chrome',
  // The certificate of the local run is made fresh each time; Chrome accepts it only here.
  args: ['--no-sandbox', '--disable-gpu', '--force-prefers-reduced-motion', '--ignore-certificate-errors'],
  acceptInsecureCerts: true,
});

function expect(condition, message) {
  if (!condition) problems.push(message);
}

async function newPage(context) {
  const page = await context.newPage();
  await page.setViewport({ width: 390, height: 844, isMobile: true, hasTouch: true });
  page.on('console', (message) => {
    if (message.type() === 'error') problems.push(`console error on ${page.url()}: ${message.text()}`);
  });
  page.on('pageerror', (error) => problems.push(`script error on ${page.url()}: ${error.message}`));
  page.on('response', (response) => {
    if (response.status() >= 500) problems.push(`HTTP ${response.status()} for ${response.url()}`);
  });
  return page;
}

async function check(page, label) {
  await page.evaluate(axeSource);
  const result = await page.evaluate(() =>
    // The red night of "Mulde" is dim on purpose (Peter, 26.12.2026), so its contrast is not measured. The run may happen at any hour.
    axe.run(document, {
      runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'] },
      rules: { 'color-contrast': { enabled: !document.documentElement.classList.contains('night') } },
    }));
  for (const violation of result.violations) {
    const data = violation.nodes[0].any?.[0]?.data;
    const detail = data?.contrastRatio ? ` (${data.fgColor} on ${data.bgColor}, ${data.contrastRatio}:1)` : '';
    problems.push(`a11y on ${label}: ${violation.id} (${violation.impact}) – ${violation.nodes.length}x, e.g. ${violation.nodes[0].html.slice(0, 140)}${detail}`);
  }
  const wide = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
  expect(!wide, `${label}: wider than the screen`);
  checked.push(label);
  if (shotDir) await page.screenshot({ path: `${shotDir}/${label.replace(/[^a-z0-9]+/gi, '-')}.png`, fullPage: true });
}

async function go(page, path, label) {
  const response = await page.goto(base + path, { waitUntil: 'networkidle0' });
  expect(response.status() === 200, `GET ${path} answered ${response.status()}`);
  if (label) await check(page, label);
}

// Fills the fields of one form by name and sends it like a person would, without JavaScript tricks on the server side.
async function post(page, formSelector, values = {}) {
  await page.$eval(formSelector, (form, entries) => {
    for (const [name, value] of entries) {
      const fields = [...form.querySelectorAll(`[name="${name}"]`)];
      if (!fields.length) throw new Error(`no field ${name}`);
      for (const field of fields) {
        if (field.type === 'radio' || field.type === 'checkbox') field.checked = [].concat(value).map(String).includes(field.value);
        else field.value = value;
      }
    }
  }, Object.entries(values));
  const [response] = await Promise.all([
    page.waitForNavigation({ waitUntil: 'networkidle0' }),
    page.$eval(formSelector, (form) => form.requestSubmit()),
  ]);
  expect(response && response.status() < 400, `form ${formSelector} on ${page.url()} answered ${response?.status()}`);
}

// Without a choice Life follows the device.
async function useScheme(page, scheme) {
  await page.emulateMediaFeatures([{ name: 'prefers-color-scheme', value: scheme }]);
  await go(page, '/', null);
  const ground = await page.evaluate(() => getComputedStyle(document.body).backgroundColor);
  expect(ground === (scheme === 'light' ? 'rgb(204, 208, 207)' : 'rgb(22, 37, 49)'), `${scheme}: the ground is ${ground}`);
}

const path = (page) => new URL(page.url()).pathname;
const text = (page) => page.evaluate(() => document.body.innerText);

try {
  const context = await browser.createBrowserContext();
  const page = await newPage(context);
  const cdp = await page.createCDPSession();
  await cdp.send('WebAuthn.enable');
  await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
  });

  // ----- first person: enrolment code and passkey ---------------------------------------------
  await go(page, '/setup', 'setup');
  await page.type('#code', enrolmentCode);
  await page.type('#displayName', 'Erfundene Testperson');
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('form[data-passkey] button')]);
  expect(path(page) === '/', `after setup the browser is on ${page.url()}`);
  await check(page, 'today-empty');

  // ----- capture, Today, item ------------------------------------------------------------------
  await go(page, '/capture', 'capture');
  await post(page, 'form.capture', { text: 'Erfundene Aufgabe für heute' });
  expect((await text(page)).includes('Erfundene Aufgabe für heute'), 'the captured item is not on Today');
  await check(page, 'today-one');
  const itemLink = await page.$eval('a[href^="/item/"]', (a) => a.getAttribute('href')).catch(() => null);
  expect(itemLink, 'no link from Today to the item');
  if (itemLink) await go(page, itemLink, 'item');
  for (const text of ['Zweite erfundene Aufgabe', 'Dritte erfundene Aufgabe mit einem Titel, der über zwei Zeilen läuft']) {
    await go(page, '/capture', null);
    await post(page, 'form.capture', { text });
  }

  // ----- projects, season, challenge --------------------------------------------------------------
  await go(page, '/projects', 'projects-empty');
  await post(page, 'form.new-project', { name: 'Erfundenes Projekt', area: 'work', hours: '2' });
  expect((await text(page)).includes('Erfundenes Projekt'), 'the project is not listed');
  await check(page, 'projects');

  await go(page, '/season', 'season-empty');
  await post(page, 'form[action*="handler=Start"]', { motto: 'Erfundener Leitsatz für zwölf Wochen' });
  await check(page, 'season-started');
  await post(page, 'form.new-project', { title: 'Erfundenes Ziel für die Saison', area: 'body', target: '12' });
  expect((await text(page)).includes('Erfundenes Ziel für die Saison'), 'the season goal is not listed');
  await check(page, 'season-goal');

  await go(page, '/challenge', 'challenge-empty');
  await post(page, 'form[action*="handler=Start"]', { name: 'Erfundene Challenge', days: '30', standard1: 'Lesen', standard2: 'Laufen' });
  await check(page, 'challenge');

  // ----- check-ins, week ---------------------------------------------------------------------------
  await go(page, '/morning', 'morning');
  await post(page, 'form.capture', { recovery: '4' });
  await go(page, '/evening', 'evening');
  await post(page, 'form.capture', { day: '4', good: 'Ein erfundener guter Moment' });
  await go(page, '/week', 'week');

  // ----- body, rest, money, people ------------------------------------------------------------------
  await go(page, '/body', 'body');
  await post(page, 'form[action*="handler=Weight"]', { weight: '80' });
  await go(page, '/rest', 'rest');
  await post(page, 'form[action*="handler=Add"]', { kind: 'breath', minutes: '10' });
  await go(page, '/money/pots', 'money-pots-empty');
  await post(page, 'form[action*="handler=Add"]', { kind: 'week', name: 'Erfundener Wochentopf', amount: '150' });
  await check(page, 'money-pots');
  await go(page, '/money', 'money');
  await post(page, 'form[action*="handler=Spend"]', { text: 'Erfundener Einkauf 12,50' });
  await check(page, 'money-spent');
  await go(page, '/people', 'people-empty');
  await post(page, 'form.capture[action*="handler=Add"]', { name: 'Erfundene Freundin', circle: 'friends' });
  expect((await text(page)).includes('Erfundene Freundin'), 'the person is not listed');
  await check(page, 'people');

  // ----- settings, logbook ------------------------------------------------------------------------
  await go(page, '/settings', 'settings');
  await post(page, 'form[action*="handler=AddName"]', { name: 'Erfundene Firma', kind: 'company' });
  await post(page, 'form[action*="handler=Feedback"]', { kind: 'idea', area: 'Heute', weight: 'minor', text: 'Eine erfundene Idee' });
  await go(page, '/log?q=Erfundene', 'log-search');
  expect((await text(page)).includes('Erfundene Aufgabe für heute'), 'the search does not find the item');

  // ----- every page, light and dark --------------------------------------------------------------
  const pages = ['/', '/plan', '/leben', '/projects', '/focus', '/lifeline/year', '/compass', '/onboarding', '/season', '/challenge',
    '/morning', '/evening', '/week', '/days', '/bearings', '/bearings/1', '/rings', '/body', '/training', '/food', '/rest',
    '/money', '/money/pots', '/money/plan', '/people', '/calendar', '/coach', '/notifications', '/settings', '/log', '/vault'];
  for (const scheme of ['light', 'dark']) {
    await useScheme(page, scheme);
    for (const p of pages) await go(page, p, `${scheme}${p.replace(/\//g, '-') || '-today'}`);
  }

  // ----- the same pages on a wide screen, with the sidebar ---------------------------------------
  await page.setViewport({ width: 1280, height: 800 });
  for (const scheme of ['light', 'dark']) {
    await useScheme(page, scheme);
    for (const p of pages) await go(page, p, `wide-${scheme}${p.replace(/\//g, '-') || '-today'}`);
  }
  await page.setViewport({ width: 390, height: 844, isMobile: true, hasTouch: true });
  await page.emulateMediaFeatures([{ name: 'prefers-color-scheme', value: 'light' }]);

  // ----- "Ruhig": only the core stays ------------------------------------------------------------
  await go(page, '/settings', null);
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('button[name="quiet"][value="on"]')]);
  await go(page, '/?show=wir', 'together');
  expect((await text(page)).includes('Erfundener Zahnarzt') && (await text(page)).includes('Schneehose'), 'the shared page lacks weather or appointment');
  expect(await page.$('.switch a[href="/?show=things"]'), 'no way from Wir to Ich');
  await page.setViewport({ width: 1280, height: 800 });
  await go(page, '/?show=wir', 'together-wide');
  expect(await page.evaluate(() => document.documentElement.scrollHeight <= innerHeight), 'Wir scrolls on a wide screen');
  await page.setViewport({ width: 390, height: 844, isMobile: true, hasTouch: true });
  // "/" depends on the hour, "?show=things" always shows the list.
  await go(page, '/?show=things', 'quiet-full');
  expect(!(await page.$('.slot.free')), 'a full Today still offers a place');
  expect(!(await page.$('a[href="/plan"]')), 'quiet Today still links to Plan');
  await go(page, '/capture', null);
  await page.type('#text', 'Ein erfundenes viertes Ding');
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.keyboard.press('Enter')]);
  expect((await text(page)).includes('Was weicht?'), 'a fourth thing does not ask what gives way');
  await check(page, 'what-gives-way');
  await go(page, '/capture', null);
  await page.type('#text', 'Eine erfundene Idee für den Ponyhof');
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('button[value="someday"]')]);
  expect(path(page) === '/ponyhof' && (await text(page)).includes('Eine erfundene Idee'), 'the idea is not on the Ponyhof list');
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('.core-ponyhof a.task-text')]);
  expect(path(page).startsWith('/item/'), 'a tap on the Ponyhof list does not open the thing');
  await check(page, 'ponyhof-item');
  await go(page, '/?show=things', null);
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('#today .tick')]);
  await go(page, '/?show=things', 'quiet-room');
  expect(await page.$('.slot.is-done'), 'the done thing lost its place');

  await go(page, '/sport?mode=ruhe', 'sport-rest');
  expect(await page.$eval('.g-core.rest-go', (b) => !b.hidden), 'rest cannot be started on the sport page');
  await page.click('.gauge .tick');
  await new Promise((r) => setTimeout(r, 300));
  expect(await page.$eval('#rest-run', (s) => !s.hidden), 'the rest session does not run');
  await check(page, 'sport-rest-running');
  await page.click('#rest-stop');
  await new Promise((r) => setTimeout(r, 2200));
  await page.click('.gauge .tick');
  await new Promise((r) => setTimeout(r, 300));
  expect(await page.$eval('#rest-run', (s) => !s.hidden), 'after a stop the next session does not start');
  await go(page, '/sport', 'sport');
  await post(page, 'form[action*="handler=Start"]', {});
  expect(await page.$('#countdown'), 'sport has no running clock');
  await check(page, 'sport-running');
  await post(page, 'form[action*="handler=Done"]', {});
  await go(page, '/sport', 'sport-done');
  expect((await text(page)).includes('Erledigt.'), 'sport is not ticked');

  await go(page, '/sunday', 'sunday-start');
  await post(page, 'form[action*="handler=Start"]', {});
  for (const step of [1, 2, 3, 4, 5]) {
    if (step === 3) {
      await post(page, 'form[action*="handler=Add"]', { text: 'Ein erfundenes Ding für die Woche' });
      expect((await text(page)).includes('Ein erfundenes Ding für die Woche'), 'the thing of the week is missing');
    }
    for (const scheme of ['light', 'dark']) {
      await page.emulateMediaFeatures([{ name: 'prefers-color-scheme', value: scheme }]);
      await check(page, `sunday-${step}-${scheme}`);
    }
    if (step === 2) {
      await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('button[value="body"]')]);
    } else await post(page, 'form[action*="handler=Next"]', {});
  }
  await go(page, '/sunday', 'sunday-done');
  expect((await text(page)).includes('Fertig für diese Woche'), 'the hour is not finished');

  // The routine: the answer is kept when the rest begins; the clock of the page is turned on, so nobody waits ten minutes.
  await go(page, '/routine', 'routine');
  await page.type('#made', 'Etwas Erfundenes gemacht');
  await page.click('.rest-go');
  await page.waitForSelector('#rest-run:not([hidden])');
  await check(page, 'routine-rest');
  await page.evaluate(() => { const now = Date.now; Date.now = () => now() + 601000; });
  await page.waitForNavigation({ waitUntil: 'networkidle0', timeout: 15000 });
  expect(path(page) === '/', `the routine ended on ${page.url()}`);
  await go(page, '/routine', null);
  expect(await page.$eval('#made', (field) => field.value) === 'Etwas Erfundenes gemacht', 'the answer of the evening is lost');
  for (const [width, mobile] of [[390, true], [1280, false]]) {
    await page.setViewport({ width, height: 844, isMobile: mobile, hasTouch: mobile });
    for (const scheme of ['light', 'dark']) {
      await page.emulateMediaFeatures([{ name: 'prefers-color-scheme', value: scheme }]);
      for (const p of [...pages, '/move', '/sleep', '/capture', '/ponyhof', '/sport', '/sunday', '/lifeline/week', '/authenticator', itemLink]) {
        await go(page, p, `quiet-${width}-${scheme}${p.replace(/\//g, '-') || '-today'}`);
        if (shotDir && width === 390 && scheme === 'dark') {
          for (const night of [false, true]) {
            await page.evaluate((on) => document.documentElement.classList.toggle('night', on), night);
            await new Promise((r) => setTimeout(r, 400));
            await page.screenshot({ path: `${shotDir}/all-${night ? 'red' : 'day'}${p.replace(/[/?=&]/g, '-')}.png` });
          }
        }
        expect(await page.$('.dial-lens'), `no wheel on ${p}`);
        expect(!(await page.$('.back a[href="/plan"]')), `${p} leads back to Plan`);
      }
    }
  }
  await page.setViewport({ width: 390, height: 844, isMobile: true, hasTouch: true });
  for (const night of [false, true]) {
    for (const p of ['/', '/?show=things', '/sport', '/sport?mode=ruhe', '/routine', '/ponyhof', '/leben', '/capture']) {
      await go(page, p, null);
      await page.evaluate((on) => document.documentElement.classList.toggle('night', on), night);
      await new Promise((r) => setTimeout(r, 500));
      if (shotDir) await page.screenshot({ path: `${shotDir}/mulde-${night ? 'red' : 'day'}${p.replace(/[/?=&]/g, '-')}.png` });
    }
  }
  // The wheel behind the lens: tap opens it, holding and dragging turns it, a tap on a place goes there.
  await go(page, '/', null);
  await page.click('.dial-lens');
  expect(await page.$eval('.wheel', (w) => getComputedStyle(w).display === 'block'), 'the wheel does not open');
  for (const scheme of ['light', 'dark']) {
    await page.emulateMediaFeatures([{ name: 'prefers-color-scheme', value: scheme }]);
    await check(page, `quiet-390-${scheme}-wheel`);
  }
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('.spot[data-pos="1"] .tick')]);
  expect(page.url().endsWith('/sport'), `the wheel went to ${page.url()} instead of /sport`);
  await go(page, '/', null);
  const lens = await (await page.$('.dial-lens')).boundingBox();
  const [x, y] = [lens.x + lens.width / 2, lens.y + lens.height / 2];
  await page.mouse.move(x, y);
  await page.mouse.down();
  await new Promise((r) => setTimeout(r, 450));
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.mouse.move(x - 200, y, { steps: 6 }).then(() => page.mouse.up())]);
  expect(page.url().endsWith('/routine'), `turning the wheel went to ${page.url()} instead of /routine`);
  await go(page, '/', null);
  await page.click('.dial-lens');
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('.hub .tick')]);
  expect(page.url().endsWith('/capture'), 'tapping twice does not capture');
  // Pull to reload, as on the home screen.
  await page.evaluateOnNewDocument(() => Object.defineProperty(navigator, 'standalone', { value: true }));
  await go(page, '/sport', null);
  await page.evaluate(() => { window.stale = true; });
  const pull = async (to) => {
    await page.touchscreen.touchStart(195, 120);
    await page.touchscreen.touchMove(195, to);
    await page.touchscreen.touchEnd();
    await new Promise((r) => setTimeout(r, 900));
  };
  await pull(160);
  expect(await page.evaluate(() => window.stale === true), 'a short pull reloads');
  await pull(300);
  expect(await page.evaluate(() => window.stale === undefined), 'pulling down does not reload');

  await page.emulateMediaFeatures([{ name: 'prefers-color-scheme', value: 'light' }]);
  await go(page, '/settings', null);
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('button[name="quiet"][value="off"]')]);

  // ----- sign out and back in with the passkey --------------------------------------------------
  await go(page, '/settings', null);
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.$eval('form[action="/logout"]', (form) => form.requestSubmit())]);
  expect(path(page) === '/login', `after sign-out the browser is on ${page.url()}`);
  await check(page, 'login');
  await post(page, 'form[action*="handler=Mail"]', { email: 'niemand@beispiel.invalid' });
  expect(path(page) === '/login/code', `asking for a code ended on ${page.url()}`);
  await check(page, 'login-code');
  await go(page, '/login', null);
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('form[data-passkey] button')]);
  expect(path(page) === '/', `passkey sign-in ended on ${page.url()}`);
  expect((await text(page)).includes('Zweite erfundene Aufgabe'), 'after signing in again Today misses the item');
} catch (error) {
  problems.push(`run stopped: ${error.stack ?? error}`);
} finally {
  await browser.close();
}

console.log(`${checked.length} views checked`);
if (problems.length) {
  console.log(problems.join('\n'));
  process.exit(1);
}
console.log('no accessibility violations, no console errors');
