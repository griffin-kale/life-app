# Fremder Code im Browser

| Datei | Paket | Version | Lizenz | Quelle |
|---|---|---|---|---|
| `zxing-browser-0.2.1.min.js` | `@zxing/browser` (enthält `@zxing/library` 0.23.0) | 0.2.1, fest | MIT, darin Apache-2.0 | npm-Registry, Datei `umd/zxing-browser.min.js` aus dem Paket |

- Freigabe: Peter, 6.12.2026, 19:31.
- npm-Integrität geprüft (gleich wie im Lockfile der alten App): `@zxing/browser` sha512-92pVfVDU…HWMs/Sw==, `@zxing/library` sha512-6fkkoFwP…Q2urA==.
- SHA-256 der Datei: `066bc34edfcdd4a33f0964aeec967752a0dea1ccaf36e58e319ac9fcb5070f6a`. Ein Test prüft ihn, damit niemand die Datei unbemerkt tauscht.
- `npm audit` am 6.12.2026: 0 bekannte Lücken. Die Datei enthält keinen Netzaufruf, kein `eval` und kein `new Function`.
- Geladen wird sie nur auf `/food`, erst beim Tipp auf „Mit der Kamera“, mit der Nonce der Seite.
- Lizenztexte: `LICENSE-zxing-browser.txt`, `LICENSE-zxing-library.txt`.
