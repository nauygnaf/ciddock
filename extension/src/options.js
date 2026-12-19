import { assertSecureGatewayTransport, gatewayOriginPattern, normalizeGatewayUrl, parseGatewayFullLink } from './cid-utils.js';
import { applyDom, getLang, initLang, persistLang, t } from './i18n.js';

let currentVault = null;

const THEME_KEY = 'ciddock_ext_theme_v1';
const VALID_THEMES = ['ikb', 'midnight-ink', 'ink-classic', 'safety-orange'];

function applyTheme(theme) {
  const t = VALID_THEMES.includes(theme) ? theme : 'ikb';
  document.documentElement.setAttribute('data-theme', t);
  document.querySelectorAll('[data-theme-set]').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.themeSet === t);
  });
}

async function initTheme() {
  try {
    const res = await chrome.storage.local.get(THEME_KEY);
    applyTheme(res[THEME_KEY] || 'ikb');
  } catch {
    applyTheme('ikb');
  }
}

function formatRpcError(resp) {
  if (resp?.errorCode) {
    const key = `err.${resp.errorCode}`;
    const translated = t(key, resp.errorParams || {});
    if (translated !== key) return translated;
  }
  return resp?.error || t('common.opFailed');
}

function send(msg) {
  return new Promise((resolve, reject) => {
    chrome.runtime.sendMessage(msg, (resp) => {
      if (chrome.runtime.lastError) {
        reject(new Error(chrome.runtime.lastError.message));
        return;
      }
      if (!resp?.ok) reject(new Error(formatRpcError(resp)));
      else resolve(resp.data);
    });
  });
}

function showMsg(text, ok = true) {
  const box = document.getElementById('msgBox');
  box.className = 'msg-box ' + (ok ? 'ok' : 'fail');
  box.textContent = text;
  box.classList.remove('hidden');
}

function syncUi() {
  const mode = document.getElementById('authMode').value;
  document.getElementById('customHeaderField').classList.toggle('hidden', mode !== 'CustomHeader');
  document.getElementById('tokenField').classList.toggle('hidden', mode === 'None');
  const usePass = document.getElementById('passphraseMode').checked;
  document.getElementById('passphraseField').classList.toggle('hidden', !usePass);
}

function renderTokenChip(v) {
  const chip = document.getElementById('tokenChip');
  if (v?.hasToken) {
    chip.textContent = v.passphraseProtected ? t('opt.tokenChipPassphrase') : t('opt.tokenChipSandbox');
    chip.classList.add('ok');
  } else {
    chip.textContent = t('opt.tokenChipUnset');
    chip.classList.remove('ok');
  }
}

async function load() {
  const v = await send({ action: 'vault.get' });
  currentVault = v;
  document.getElementById('gwName').value = v.name || t('opt.gwNameDefault');
  document.getElementById('gwUrl').value = v.baseUrl || '';
  document.getElementById('authMode').value = v.authMode || 'PinataHeader';
  document.getElementById('customHeaderName').value = v.customHeaderName || 'x-pinata-gateway-token';
  document.getElementById('passphraseMode').checked = Boolean(v.passphraseProtected);

  renderTokenChip(v);
  syncUi();
}

document.getElementById('langToggleBtn').addEventListener('click', async () => {
  const next = getLang() === 'zh' ? 'en' : 'zh';
  await persistLang(next);
  applyDom();
  document.title = t('opt.pageTitle');
  renderTokenChip(currentVault);
});

document.getElementById('themeSwitcher').addEventListener('click', async (e) => {
  const btn = e.target.closest('[data-theme-set]');
  if (!btn) return;
  const t = btn.dataset.themeSet;
  applyTheme(t);
  try { await chrome.storage.local.set({ [THEME_KEY]: t }); } catch {}
});

document.getElementById('authMode').addEventListener('change', syncUi);
document.getElementById('passphraseMode').addEventListener('change', syncUi);

document.getElementById('toggleImportBtn').addEventListener('click', () => {
  const bar = document.getElementById('importBar');
  bar.classList.toggle('hidden');
  if (!bar.classList.contains('hidden')) {
    document.getElementById('importLinkInput').focus();
  }
});

document.getElementById('applyImportBtn').addEventListener('click', () => {
  const input = document.getElementById('importLinkInput');
  const parsed = parseGatewayFullLink(input.value);
  if (!parsed) {
    showMsg(t('opt.msgInvalidLink'), false);
    return;
  }
  document.getElementById('gwUrl').value = parsed.baseUrl;
  document.getElementById('authMode').value = parsed.authMode;
  if (parsed.token) {
    document.getElementById('gwToken').value = parsed.token;
  }
  syncUi();
  input.value = '';
  document.getElementById('importBar').classList.add('hidden');
  showMsg(parsed.token ? t('opt.msgImportWithToken') : t('opt.msgImportHostOnly'), true);
});

document.getElementById('settingsForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  try {
    const rawUrl = document.getElementById('gwUrl').value.trim();
    const authMode = document.getElementById('authMode').value;
    const normalized = assertSecureGatewayTransport(normalizeGatewayUrl(rawUrl), authMode);

    const originPattern = gatewayOriginPattern(normalized);
    const granted = await chrome.permissions.request({ origins: [originPattern] });
    if (!granted) {
      showMsg(t('opt.msgPermDenied', { origin: originPattern }), false);
      return;
    }

    await send({
      action: 'vault.save',
      payload: {
        name: document.getElementById('gwName').value.trim(),
        baseUrl: normalized,
        authMode: document.getElementById('authMode').value,
        customHeaderName: document.getElementById('customHeaderName').value.trim(),
        token: document.getElementById('gwToken').value.trim(),
        passphraseProtected: document.getElementById('passphraseMode').checked,
        passphrase: document.getElementById('passphraseInput').value
      }
    });

    document.getElementById('gwToken').value = '';
    document.getElementById('passphraseInput').value = '';
    await load();
    const usedPass = document.getElementById('passphraseMode').checked;
    showMsg(
      usedPass
        ? t('opt.msgSavedPassphrase', { origin: originPattern })
        : t('opt.msgSavedSandbox', { origin: originPattern }),
      true
    );
  } catch (err) {
    showMsg(err.message, false);
  }
});

document.getElementById('testBtn').addEventListener('click', async () => {
  showMsg(t('opt.msgTesting'), true);
  try {
    const rawUrl = document.getElementById('gwUrl').value.trim();
    const authMode = document.getElementById('authMode').value;
    const normalized = assertSecureGatewayTransport(normalizeGatewayUrl(rawUrl), authMode);
    const originPattern = gatewayOriginPattern(normalized);
    const granted = await chrome.permissions.request({ origins: [originPattern] });
    if (!granted) {
      showMsg(t('opt.msgTestPermDenied', { origin: originPattern }), false);
      return;
    }
    const res = await send({
      action: 'vault.test',
      payload: {
        baseUrl: normalized,
        authMode: document.getElementById('authMode').value,
        customHeaderName: document.getElementById('customHeaderName').value.trim(),
        token: document.getElementById('gwToken').value.trim()
      }
    });
    showMsg(res.message, res.success);
  } catch (err) {
    showMsg(err.message, false);
  }
});

document.getElementById('clearTokenBtn').addEventListener('click', async () => {
  const confirmed = window.confirm(t('opt.confirmClearToken'));
  if (!confirmed) return;
  await send({ action: 'vault.clearToken' });
  await load();
  showMsg(t('opt.msgTokenCleared'), true);
});

(async () => {
  await initLang();
  applyDom();
  document.title = t('opt.pageTitle');
  initTheme();
  load().catch((err) => showMsg(err.message, false));
})();
