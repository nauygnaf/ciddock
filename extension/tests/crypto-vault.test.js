import { webcrypto } from 'node:crypto';

if (!globalThis.crypto) {
  globalThis.crypto = webcrypto;
}

function createMemoryArea() {
  const store = new Map();
  return {
    async get(keys) {
      if (typeof keys === 'string') return store.has(keys) ? { [keys]: structuredClone(store.get(keys)) } : {};
      if (Array.isArray(keys)) {
        const out = {};
        for (const k of keys) if (store.has(k)) out[k] = structuredClone(store.get(k));
        return out;
      }
      const out = {};
      for (const [k, v] of store.entries()) out[k] = structuredClone(v);
      return out;
    },
    async set(obj) {
      for (const [k, v] of Object.entries(obj)) store.set(k, structuredClone(v));
    },
    async remove(key) {
      if (Array.isArray(key)) key.forEach((k) => store.delete(k));
      else store.delete(key);
    },
    _clear() {
      store.clear();
    }
  };
}

const localArea = createMemoryArea();
const sessionArea = createMemoryArea();
globalThis.chrome = {
  storage: {
    local: localArea,
    session: sessionArea
  }
};

const vaultMod = await import('../src/crypto-vault.js');

describe('crypto-vault security & PBKDF2 600k upgrade', () => {
  beforeEach(() => {
    localArea._clear();
    sessionArea._clear();
  });

  test('default local mode encrypts token at rest and decrypts via resolveToken', async () => {
    const secret = 'test-gateway-token-default-mode';
    await vaultMod.saveVaultSettings({
      name: 'Pinata',
      baseUrl: 'https://gw.example',
      authMode: 'PinataHeader',
      token: secret,
      passphraseProtected: false
    });

    const raw = await vaultMod.getRawVault();
    expect(JSON.stringify(raw)).not.toContain(secret);
    expect(raw.encryptedToken?.ct).toBeTruthy();
    expect(await vaultMod.resolveToken()).toBe(secret);
  });

  test('master passphrase uses 600k PBKDF2 iterations and enforces unlock failure backoff', async () => {
    const secret = 'secret-passphrase-protected-token';
    await vaultMod.saveVaultSettings({
      name: 'Private',
      baseUrl: 'https://gw.example',
      authMode: 'BearerHeader',
      token: secret,
      passphraseProtected: true,
      passphrase: 'correct-horse-battery'
    });

    const raw = await vaultMod.getRawVault();
    expect(raw.pbkdf2Iterations).toBe(600000);
    expect(JSON.stringify(raw)).not.toContain(secret);

    // Lock clears session key
    await vaultMod.lockVault();
    expect(await vaultMod.resolveToken()).toBe('');

    // Wrong passphrase triggers failure backoff
    await expect(vaultMod.unlockVault('wrong-passphrase')).rejects.toThrow(/等待 \d+ 秒/);
    // Immediate retry must be blocked by active backoff
    await expect(vaultMod.unlockVault('correct-horse-battery')).rejects.toThrow(/尝试次数过多|连续错误过多/);

    // Clear backoff window in session to simulate elapsed wait, then unlock succeeds
    await sessionArea.remove('ciddock_unlock_backoff_v1');
    await expect(vaultMod.unlockVault('correct-horse-battery')).resolves.toEqual({ unlocked: true });
    expect(await vaultMod.resolveToken()).toBe(secret);
  });

  test('legacy 210k PBKDF2 vault unlocks seamlessly and auto-upgrades to 600k', async () => {
    const secret = 'legacy-210k-token-value';
    const pass = 'legacy-master-pass';
    const saltBytes = crypto.getRandomValues(new Uint8Array(16));
    const baseKey = await crypto.subtle.importKey('raw', new TextEncoder().encode(pass), 'PBKDF2', false, ['deriveKey']);
    const legacyKey = await crypto.subtle.deriveKey(
      { name: 'PBKDF2', salt: saltBytes, iterations: 210000, hash: 'SHA-256' },
      baseKey,
      { name: 'AES-GCM', length: 256 },
      true,
      ['encrypt', 'decrypt']
    );
    const iv = crypto.getRandomValues(new Uint8Array(12));
    const ctBuf = await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, legacyKey, new TextEncoder().encode(secret));
    const toB64 = (u8) => Buffer.from(u8).toString('base64');

    // Simulate legacy v1 vault lacking pbkdf2Iterations field
    await localArea.set({
      ciddock_vault_v1: {
        name: 'Legacy GW',
        baseUrl: 'https://legacy.example',
        authMode: 'PinataHeader',
        customHeaderName: 'x-pinata-gateway-token',
        passphraseProtected: true,
        salt: toB64(saltBytes),
        encryptedToken: { iv: toB64(iv), ct: toB64(new Uint8Array(ctBuf)) }
      }
    });

    await vaultMod.unlockVault(pass);
    expect(await vaultMod.resolveToken()).toBe(secret);

    const upgraded = await vaultMod.getRawVault();
    expect(upgraded.pbkdf2Iterations).toBe(600000);
  });
});
