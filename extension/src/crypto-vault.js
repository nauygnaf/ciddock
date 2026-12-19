// Encrypted gateway vault backed by extension-isolated chrome.storage.local
// Supports:
//  1) Persistent auto-unlock mode (AES-256-GCM with device-local key in isolated storage)
//  2) Optional Master Passphrase lock mode (PBKDF2-SHA256 600k iterations + AES-256-GCM,
//     unlocked session key kept only in memory via chrome.storage.session; legacy 210k vaults auto-upgrade on unlock)

const VAULT_KEY = 'ciddock_vault_v1';
const LOCAL_KEK_KEY = 'ciddock_local_kek_v1';
const SESSION_KEY_JWK = 'ciddock_session_key_jwk';
const UNLOCK_BACKOFF_KEY = 'ciddock_unlock_backoff_v1';
export const LEGACY_PBKDF2_ITERATIONS = 210000;
export const PBKDF2_ITERATIONS = 600000;
const UNLOCK_BASE_DELAY_MS = 1000;
const UNLOCK_MAX_DELAY_MS = 30000;

let memUnlockBackoff = { failedCount: 0, lockedUntil: 0 };

async function getUnlockBackoff() {
  if (chrome.storage.session) {
    try {
      const s = await chrome.storage.session.get(UNLOCK_BACKOFF_KEY);
      return s[UNLOCK_BACKOFF_KEY] || { failedCount: 0, lockedUntil: 0 };
    } catch {
      // Fallback to in-memory tracker only when chrome.storage.session throws
    }
  }
  return memUnlockBackoff;
}

async function setUnlockBackoff(state) {
  memUnlockBackoff = state;
  if (chrome.storage.session) {
    try {
      await chrome.storage.session.set({ [UNLOCK_BACKOFF_KEY]: state });
    } catch {
      // Ignore session storage errors
    }
  }
}

async function resetUnlockBackoff() {
  memUnlockBackoff = { failedCount: 0, lockedUntil: 0 };
  if (chrome.storage.session) {
    try {
      await chrome.storage.session.remove(UNLOCK_BACKOFF_KEY);
    } catch {
      // Ignore session storage errors
    }
  }
}

function toB64(buf) {
  const bytes = buf instanceof Uint8Array ? buf : new Uint8Array(buf);
  let bin = '';
  for (let i = 0; i < bytes.length; i++) bin += String.fromCharCode(bytes[i]);
  return btoa(bin);
}

function fromB64(b64) {
  const bin = atob(b64);
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
  return out;
}

let localKeyPromise = null;

function getOrCreateLocalKey() {
  // 缓存 Promise，避免首次并发调用各自生成不同密钥、后写入者覆盖前者导致密文无法解密
  if (!localKeyPromise) {
    localKeyPromise = loadOrCreateLocalKey().catch((err) => {
      localKeyPromise = null;
      throw err;
    });
  }
  return localKeyPromise;
}

async function loadOrCreateLocalKey() {
  const stored = await chrome.storage.local.get(LOCAL_KEK_KEY);
  if (stored[LOCAL_KEK_KEY]) {
    return crypto.subtle.importKey(
      'jwk',
      stored[LOCAL_KEK_KEY],
      { name: 'AES-GCM', length: 256 },
      true,
      ['encrypt', 'decrypt']
    );
  }
  const key = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, true, ['encrypt', 'decrypt']);
  const jwk = await crypto.subtle.exportKey('jwk', key);
  await chrome.storage.local.set({ [LOCAL_KEK_KEY]: jwk });
  return key;
}

async function derivePassphraseKey(passphrase, saltBytes, iterations = PBKDF2_ITERATIONS) {
  const baseKey = await crypto.subtle.importKey(
    'raw',
    new TextEncoder().encode(passphrase),
    'PBKDF2',
    false,
    ['deriveKey']
  );
  return crypto.subtle.deriveKey(
    {
      name: 'PBKDF2',
      salt: saltBytes,
      iterations,
      hash: 'SHA-256'
    },
    baseKey,
    { name: 'AES-GCM', length: 256 },
    true,
    ['encrypt', 'decrypt']
  );
}

async function encryptString(key, plaintext) {
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const cipher = await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv },
    key,
    new TextEncoder().encode(plaintext)
  );
  return { iv: toB64(iv), ct: toB64(cipher) };
}

async function decryptString(key, box) {
  const plain = await crypto.subtle.decrypt(
    { name: 'AES-GCM', iv: fromB64(box.iv) },
    key,
    fromB64(box.ct)
  );
  return new TextDecoder().decode(plain);
}

async function getSessionUnlockedKey() {
  if (!chrome.storage.session) return null;
  const s = await chrome.storage.session.get(SESSION_KEY_JWK);
  if (!s[SESSION_KEY_JWK]) return null;
  return crypto.subtle.importKey(
    'jwk',
    s[SESSION_KEY_JWK],
    { name: 'AES-GCM', length: 256 },
    false,
    ['encrypt', 'decrypt']
  );
}

export async function getRawVault() {
  const data = await chrome.storage.local.get(VAULT_KEY);
  return data[VAULT_KEY] || {
    name: 'Pinata 专属网关',
    baseUrl: '',
    authMode: 'PinataHeader',
    customHeaderName: 'x-pinata-gateway-token',
    passphraseProtected: false,
    salt: '',
    encryptedToken: null
  };
}

export async function getSafeVaultStatus() {
  const vault = await getRawVault();
  const hasToken = Boolean(vault.encryptedToken && vault.encryptedToken.ct);
  let locked = false;
  if (vault.passphraseProtected && hasToken) {
    const sk = await getSessionUnlockedKey();
    locked = !sk;
  }
  return {
    name: vault.name || 'Pinata 专属网关',
    baseUrl: vault.baseUrl || '',
    authMode: vault.authMode || 'PinataHeader',
    customHeaderName: vault.customHeaderName || 'x-pinata-gateway-token',
    hasToken,
    passphraseProtected: Boolean(vault.passphraseProtected),
    locked
  };
}

export async function saveVaultSettings({
  name,
  baseUrl,
  authMode,
  customHeaderName,
  token,
  passphraseProtected,
  passphrase
}) {
  const current = await getRawVault();
  let plainToken = (token || '').trim();

  // Keep existing token if user didn't enter a new one
  if (!plainToken && current.encryptedToken) {
    plainToken = await resolveToken();
    if (!plainToken && current.passphraseProtected) {
      throw new Error('请先解锁保险箱或重新输入 Gateway Token');
    }
  }

  let salt = '';
  let pbkdf2Iterations = 0;
  let encryptedToken = null;

  if (plainToken) {
    const reuseSessionKey = passphraseProtected && !passphrase &&
      current.passphraseProtected && current.salt ? await getSessionUnlockedKey() : null;

    if (reuseSessionKey) {
      // 已处于主密码模式且已解锁、本次未输入新主密码：沿用当前会话密钥、盐值与迭代次数，
      // 无需每次修改网关名称/地址都重新输入主密码
      salt = current.salt;
      pbkdf2Iterations = current.pbkdf2Iterations || LEGACY_PBKDF2_ITERATIONS;
      encryptedToken = await encryptString(reuseSessionKey, plainToken);
    } else if (passphraseProtected) {
      if (!passphrase || passphrase.length < 6) {
        throw new Error('启用主密码锁定模式时，主密码至少需要 6 位字符');
      }
      const saltBytes = crypto.getRandomValues(new Uint8Array(16));
      salt = toB64(saltBytes);
      pbkdf2Iterations = PBKDF2_ITERATIONS;
      const key = await derivePassphraseKey(passphrase, saltBytes, pbkdf2Iterations);
      encryptedToken = await encryptString(key, plainToken);
      if (chrome.storage.session) {
        const jwk = await crypto.subtle.exportKey('jwk', key);
        await chrome.storage.session.set({ [SESSION_KEY_JWK]: jwk });
      }
    } else {
      const key = await getOrCreateLocalKey();
      encryptedToken = await encryptString(key, plainToken);
      if (chrome.storage.session) {
        await chrome.storage.session.remove(SESSION_KEY_JWK);
      }
    }
  }

  const next = {
    name: (name || '专属 IPFS 网关').trim(),
    baseUrl: (baseUrl || '').trim(),
    authMode: authMode || 'PinataHeader',
    customHeaderName: (customHeaderName || 'x-pinata-gateway-token').trim(),
    passphraseProtected: Boolean(passphraseProtected),
    salt,
    pbkdf2Iterations,
    encryptedToken
  };

  await chrome.storage.local.set({ [VAULT_KEY]: next });
  await resetUnlockBackoff();
  return getSafeVaultStatus();
}

export async function unlockVault(passphrase) {
  const vault = await getRawVault();
  if (!vault.passphraseProtected || !vault.encryptedToken || !vault.salt) {
    return { unlocked: true };
  }

  const backoff = await getUnlockBackoff();
  const now = Date.now();
  if (backoff.lockedUntil > now) {
    const waitSec = Math.ceil((backoff.lockedUntil - now) / 1000);
    throw new Error(`主密码连续错误过多，请在 ${waitSec} 秒后再试`);
  }

  const storedIterations = vault.pbkdf2Iterations || LEGACY_PBKDF2_ITERATIONS;
  let activeKey = await derivePassphraseKey(passphrase, fromB64(vault.salt), storedIterations);
  try {
    // Verify passphrase by decrypting ciphertext
    const plainToken = await decryptString(activeKey, vault.encryptedToken);

    // Transparently upgrade legacy 210k vaults to 600k iterations on successful unlock.
    if (storedIterations < PBKDF2_ITERATIONS) {
      const newSaltBytes = crypto.getRandomValues(new Uint8Array(16));
      const upgradedKey = await derivePassphraseKey(passphrase, newSaltBytes, PBKDF2_ITERATIONS);
      const upgradedCipher = await encryptString(upgradedKey, plainToken);
      vault.salt = toB64(newSaltBytes);
      vault.pbkdf2Iterations = PBKDF2_ITERATIONS;
      vault.encryptedToken = upgradedCipher;
      await chrome.storage.local.set({ [VAULT_KEY]: vault });
      activeKey = upgradedKey;
    }

    if (chrome.storage.session) {
      const jwk = await crypto.subtle.exportKey('jwk', activeKey);
      await chrome.storage.session.set({ [SESSION_KEY_JWK]: jwk });
    }
    await resetUnlockBackoff();
    return { unlocked: true };
  } catch {
    const failedCount = (backoff.failedCount || 0) + 1;
    const delayMs = Math.min(UNLOCK_MAX_DELAY_MS, UNLOCK_BASE_DELAY_MS * Math.pow(2, failedCount - 1));
    await setUnlockBackoff({ failedCount, lockedUntil: Date.now() + delayMs });
    const waitSec = Math.ceil(delayMs / 1000);
    throw new Error(`主密码不正确，无法解密网关密钥（请等待 ${waitSec} 秒后重试）`);
  }
}

export async function lockVault() {
  if (chrome.storage.session) {
    await chrome.storage.session.remove(SESSION_KEY_JWK);
  }
  return getSafeVaultStatus();
}

export async function clearVaultToken() {
  const vault = await getRawVault();
  vault.encryptedToken = null;
  vault.salt = '';
  await chrome.storage.local.set({ [VAULT_KEY]: vault });
  if (chrome.storage.session) {
    await chrome.storage.session.remove(SESSION_KEY_JWK);
  }
  await resetUnlockBackoff();
  return getSafeVaultStatus();
}

export async function resolveToken() {
  const vault = await getRawVault();
  if (!vault.encryptedToken || !vault.encryptedToken.ct) return '';

  if (vault.passphraseProtected) {
    const sk = await getSessionUnlockedKey();
    if (!sk) return '';
    try {
      return await decryptString(sk, vault.encryptedToken);
    } catch {
      return '';
    }
  }

  try {
    const localKey = await getOrCreateLocalKey();
    return await decryptString(localKey, vault.encryptedToken);
  } catch {
    return '';
  }
}
