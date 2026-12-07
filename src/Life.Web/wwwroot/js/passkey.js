// Passkeys need the browser's WebAuthn API. This is the only reason this file exists.
(() => {
  'use strict';
  const form = document.querySelector('form[data-passkey]');
  if (!form) return;
  const status = document.getElementById('passkey-status');
  const token = form.querySelector('input[name="__RequestVerificationToken"]').value;
  const kind = form.dataset.passkey;
  const say = (text) => { status.textContent = text; };

  const post = async (url, body) => {
    const response = await fetch(url, {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
      body: JSON.stringify(body),
    });
    if (!response.ok) throw new Error('refused');
    return response.json();
  };

  form.addEventListener('submit', async (event) => {
    event.preventDefault();
    if (!window.PublicKeyCredential || !PublicKeyCredential.parseRequestOptionsFromJSON) {
      say('Dieses Gerät kann keine Passkeys. Aktualisiere iOS oder den Browser.');
      return;
    }
    const button = form.querySelector('button');
    button.disabled = true;
    say('Einen Moment …');
    try {
      if (kind === 'setup') {
        const data = new FormData(form);
        const options = await post('/setup/options', { code: data.get('code'), displayName: data.get('displayName') });
        const credential = await navigator.credentials.create({ publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(options) });
        await post('/setup/finish', credential.toJSON());
      } else {
        const options = await post('/login/options', {});
        const credential = await navigator.credentials.get({ publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(options) });
        await post('/login/finish', credential.toJSON());
      }
      window.location.assign('/');
    } catch {
      say(kind === 'setup' ? 'Das hat nicht geklappt. Prüf den Code und versuch es noch einmal.' : 'Die Anmeldung hat nicht geklappt. Versuch es noch einmal.');
      button.disabled = false;
    }
  });
})();
