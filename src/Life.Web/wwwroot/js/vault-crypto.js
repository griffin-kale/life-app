// Vault crypto, only in the browser (WebCrypto). Same format as the old app, so every old block stays readable.
// A random content key (256 bit) encrypts all blocks with AES-GCM. The server keeps it wrapped twice:
// with a key from the passphrase (PBKDF2-SHA-256) and with the recovery key (32 random bytes, for printing).
// A block is base64 of 12 bytes IV followed by ciphertext and tag. A wrong key fails at the tag.
// Passphrase, recovery key and content key never leave the device.
(() => {
  'use strict';
  const ITERATIONS = 600000;
  const PASSPHRASE_MIN = 12;
  const ALPHABET = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';

  const b64 = (bytes) => { let s = ''; bytes.forEach((x) => { s += String.fromCharCode(x); }); return btoa(s); };
  const unb64 = (s) => Uint8Array.from(atob(s), (c) => c.charCodeAt(0));
  const random = (n) => crypto.getRandomValues(new Uint8Array(n));
  const newSalt = () => b64(random(16));

  async function sealRaw(key, plain) {
    const iv = random(12);
    const ct = new Uint8Array(await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, key, plain));
    const out = new Uint8Array(iv.length + ct.length);
    out.set(iv);
    out.set(ct, iv.length);
    return b64(out);
  }

  async function openRaw(key, block) {
    const raw = unb64(block);
    return new Uint8Array(await crypto.subtle.decrypt({ name: 'AES-GCM', iv: raw.slice(0, 12) }, key, raw.slice(12)));
  }

  const aesKey = (raw) => crypto.subtle.importKey('raw', raw, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);

  /** Key from the passphrase: PBKDF2-SHA-256 over the NFC form, not exportable. */
  async function fromPassphrase(passphrase, salt, iterations) {
    const base = await crypto.subtle.importKey('raw', new TextEncoder().encode(passphrase.normalize('NFC')), 'PBKDF2', false, ['deriveKey']);
    return crypto.subtle.deriveKey({ name: 'PBKDF2', hash: 'SHA-256', salt: unb64(salt), iterations }, base, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
  }

  /** Unwraps the content key and makes it usable, not exportable. Throws on a wrong key. */
  async function unwrap(wrapper, block) {
    const raw = await openRaw(wrapper, block);
    try { return await aesKey(raw); } finally { raw.fill(0); }
  }

  /** The raw content key, only to wrap it again with a new passphrase. The caller wipes it. */
  const unwrapRaw = (wrapper, block) => openRaw(wrapper, block);

  const seal = (key, value) => sealRaw(key, new TextEncoder().encode(JSON.stringify(value)));
  const open = async (key, block) => JSON.parse(new TextDecoder().decode(await openRaw(key, block)));

  /** A passphrase works when it is long enough and not made of a few characters only. */
  const passphraseOk = (p) => p.length >= PASSPHRASE_MIN && new Set(p).size >= 5;

  /** Recovery key: 32 random bytes as Crockford Base32 in groups of four. */
  function recoveryText(raw) {
    let bits = 0;
    let value = 0;
    let out = '';
    for (const b of raw) {
      value = (value << 8) | b;
      bits += 8;
      while (bits >= 5) { out += ALPHABET[(value >>> (bits - 5)) & 31]; bits -= 5; }
    }
    if (bits > 0) out += ALPHABET[(value << (5 - bits)) & 31];
    return out.match(/.{1,4}/g).join('-');
  }

  /** Reads a typed key back. O counts as 0, I and L as 1. Null when it does not fit. */
  function recoveryFromText(text) {
    const s = text.toUpperCase().replace(/[\s-]/g, '').replace(/O/g, '0').replace(/[IL]/g, '1');
    if (s.length !== 52 || [...s].some((c) => !ALPHABET.includes(c))) return null;
    const out = [];
    let bits = 0;
    let value = 0;
    for (const c of s) {
      value = ((value << 5) | ALPHABET.indexOf(c)) & 0xffff;
      bits += 5;
      if (bits >= 8) { out.push((value >>> (bits - 8)) & 255); bits -= 8; }
    }
    return out.length === 32 ? Uint8Array.from(out) : null;
  }

  globalThis.VaultCrypto = Object.freeze({
    ITERATIONS, PASSPHRASE_MIN, random, newSalt, fromPassphrase, fromRecovery: aesKey, contentKey: aesKey,
    wrap: sealRaw, unwrap, unwrapRaw, seal, open, passphraseOk, recoveryText, recoveryFromText,
  });
})();
