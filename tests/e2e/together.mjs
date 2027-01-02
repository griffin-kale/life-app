// Invented data for the page "Wir": snow all day and appointments on today and the days after, in every hour the run may start.
import { writeFileSync } from 'node:fs';

const folder = process.argv[2];
const hour = 3600e3;
const start = Math.floor(Date.now() / hour) * hour - 24 * hour;
const weather = Array.from({ length: 96 }, (_, i) => ({
  timestamp: new Date(start + i * hour).toISOString(), temperature: -2.4, precipitation: 0.6, wind_speed: 12, wind_gust_speed: 30, condition: 'snow',
}));
writeFileSync(`${folder}/weather.json`, JSON.stringify({ weather, sources: [] }));

const day = (n) => new Date(Date.now() + n * 24 * hour).toLocaleDateString('sv', { timeZone: 'Europe/Berlin' }).replaceAll('-', '');
const event = (uid, from, to, title) => `BEGIN:VEVENT\r\nUID:${uid}\r\nDTSTART;${from}\r\nDTEND;${to}\r\nSUMMARY:${title}\r\nEND:VEVENT\r\n`;
const at = (n, time) => `TZID=Europe/Berlin:${day(n)}T${time}00`;
const events = [0, 1].flatMap((n) => [
  event(`dentist-${n}`, at(n, '2300'), at(n, '2359'), 'Erfundener Zahnarzt'),
  event(`bins-${n}`, `VALUE=DATE:${day(n)}`, `VALUE=DATE:${day(n + 1)}`, 'Erfundene Abholung'),
]).concat(event('trip', `VALUE=DATE:${day(5)}`, `VALUE=DATE:${day(6)}`, 'Erfundener Ausflug'), event('visit', at(8, '1500'), at(8, '1700'), 'Erfundener Besuch'));
writeFileSync(`${folder}/calendar.ics`, `BEGIN:VCALENDAR\r\nVERSION:2.0\r\n${events.join('')}END:VCALENDAR\r\n`);
