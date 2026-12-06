// Reads a barcode with the camera and puts the number into the field. The page works without this file:
// the number can be typed. The decoder (zxing, see vendor/README.md) loads only on the first tap, with this page's nonce.
// Nothing leaves the device here. The picture stays in the browser, only the typed or read number goes with the form.
(() => {
  'use strict';
  const start = document.getElementById('scan');
  const box = document.getElementById('scanner');
  const video = document.getElementById('scan-video');
  const status = document.getElementById('scan-status');
  const stop = document.getElementById('scan-stop');
  const field = document.getElementById('ean');
  const nonce = document.currentScript && document.currentScript.nonce;
  if (!start || !box || !video || !field || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) return;
  start.hidden = false;

  let controls = null;
  let loading = null;

  const load = () => loading || (loading = new Promise((resolve, reject) => {
    if (window.ZXingBrowser) return resolve(window.ZXingBrowser);
    const script = document.createElement('script');
    script.src = start.dataset.decoder;
    if (nonce) script.nonce = nonce;
    script.onload = () => (window.ZXingBrowser ? resolve(window.ZXingBrowser) : reject(new Error('decoder')));
    script.onerror = () => { loading = null; reject(new Error('decoder')); };
    document.head.appendChild(script);
  }));

  const close = () => {
    if (controls) { controls.stop(); controls = null; }
    box.hidden = true;
    start.hidden = false;
  };

  const valid = (text) => /^(\d{8}|\d{12,14})$/.test(text);

  start.addEventListener('click', async () => {
    start.hidden = true;
    box.hidden = false;
    status.textContent = 'Halte den Strichcode ruhig vor die Kamera.';
    try {
      const zxing = await load();
      const formats = [zxing.BarcodeFormat.EAN_13, zxing.BarcodeFormat.EAN_8, zxing.BarcodeFormat.UPC_A, zxing.BarcodeFormat.UPC_E];
      // 2 is DecodeHintType.POSSIBLE_FORMATS; the browser bundle does not export the enum.
      const reader = new zxing.BrowserMultiFormatReader(new Map([[2, formats]]));
      controls = await reader.decodeFromConstraints({ video: { facingMode: 'environment' } }, video, (result) => {
        if (!result || !controls) return;
        const text = result.getText();
        if (!valid(text)) return;
        field.value = text;
        close();
        status.textContent = '';
        field.dispatchEvent(new Event('input', { bubbles: true }));
        const grams = document.getElementById('grams');
        if (grams) grams.focus();
      });
      if (box.hidden) close();
    } catch {
      close();
      status.textContent = 'Die Kamera geht hier nicht. Tipp die Nummer unter dem Strichcode ein.';
      start.hidden = false;
    }
  });

  if (stop) stop.addEventListener('click', () => { close(); status.textContent = ''; field.focus(); });
  window.addEventListener('pagehide', close);
})();
