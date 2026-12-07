// Settings: confirm with a passkey you already have, then add another one or unlock removing.
(() => {
  'use strict';
  const status = document.getElementById('passkey-status');
  const add = document.getElementById('passkey-add');
  const confirmButton = document.getElementById('passkey-confirm');
  if (!status || !add) return;
  const token = document.querySelector('#settings-token input[name="__RequestVerificationToken"]').value;
  const say = (text) => { status.textContent = text; };
  if (!window.PublicKeyCredential || !PublicKeyCredential.parseRequestOptionsFromJSON) {
    say('Dieses Gerät kann keine Passkeys.');
    return;
  }

  const post = async (url, body) => {
    const response = await fetch(url, {
      method: 'POST', credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
      body: JSON.stringify(body),
    });
    if (!response.ok) throw new Error('refused');
    return response.json();
  };

  const confirmNow = async () => {
    const options = await post('/confirm/options', {});
    const credential = await navigator.credentials.get({ publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(options) });
    await post('/confirm/finish', credential.toJSON());
  };

  add.hidden = false;
  const addButton = add.querySelector('button');
  addButton.addEventListener('click', async () => {
    addButton.disabled = true;
    try {
      say('Zuerst mit einem Passkey bestätigen, den du schon hast …');
      await confirmNow();
      say('Jetzt den neuen Passkey anlegen …');
      const options = await post('/passkeys/add/options', { name: document.getElementById('passkey-name').value.trim() });
      const credential = await navigator.credentials.create({ publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(options) });
      await post('/passkeys/add/finish', credential.toJSON());
      window.location.assign('/settings?done=passkey#devices');
    } catch {
      say('Das hat nicht geklappt. Versuch es noch einmal.');
      addButton.disabled = false;
    }
  });

  if (confirmButton) {
    confirmButton.hidden = false;
    confirmButton.addEventListener('click', async () => {
      confirmButton.disabled = true;
      try {
        await confirmNow();
        window.location.assign('/settings#devices');
      } catch {
        say('Die Bestätigung hat nicht geklappt.');
        confirmButton.disabled = false;
      }
    });
  }
})();
