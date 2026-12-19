import { fmtBytes, shortCid } from './cid-utils.js';
import { applyDom, getLang, initLang, persistLang, t } from './i18n.js';

const THEME_KEY = 'ciddock_ext_theme_v1';
const VALID_THEMES = ['ikb', 'midnight-ink', 'ink-classic', 'safety-orange'];

const state = {
  tabId: null,
  items: [],
  selectedKeys: new Set(),
  downloadingKeys: new Set(),
  batchDownloading: false,
  probing: false,
  vault: null,
  hostGranted: false,
  filter: ''
};

const ICON_DOWNLOAD = `
  <svg viewBox="0 0 16 16" fill="none">
    <path d="M8 2.5v8m0 0-3-3m3 3 3-3M3 13h10" stroke="currentColor" stroke-width="1.6" stroke-linecap="square" />
  </svg>`;

const ICON_CHECK = `
  <svg viewBox="0 0 16 16" fill="none">
    <path d="M3.2 8.4l3.1 3.1 6.5-6.8" stroke="currentColor" stroke-width="1.8" stroke-linecap="square" />
  </svg>`;

const ICON_SPINNER = '<span class="ext-spinner"></span>';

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
  return resp?.error || t('common.reqFailed');
}

function send(msg) {
  return new Promise((resolve, reject) => {
    chrome.runtime.sendMessage(msg, (resp) => {
      if (chrome.runtime.lastError) {
        reject(new Error(chrome.runtime.lastError.message));
        return;
      }
      if (!resp?.ok) {
        const err = new Error(formatRpcError(resp));
        err.code = resp?.errorCode || '';
        reject(err);
      } else {
        resolve(resp.data);
      }
    });
  });
}

function showToast(text) {
  const el = document.getElementById('toast');
  el.textContent = text;
  el.classList.remove('hidden');
  clearTimeout(showToast._t);
  showToast._t = setTimeout(() => el.classList.add('hidden'), 2600);
}

function extLabel(name, probedExt) {
  const m = (name || '').match(/\.([a-z0-9]{1,6})$/i);
  const ext = (m ? m[1] : (probedExt || '').replace('.', '')).toUpperCase();
  return ext ? ext.slice(0, 4) : 'CID';
}

function esc(s) {
  return String(s ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

function getFilteredItems() {
  const q = state.filter.trim().toLowerCase();
  if (!q) return state.items;
  return state.items.filter(
    (it) => it.name.toLowerCase().includes(q) || it.cid.toLowerCase().includes(q)
  );
}

function renderStatus() {
  const v = state.vault;
  const ready = Boolean(v?.baseUrl && state.hostGranted && (v.authMode === 'None' || v.hasToken));
  const locked = Boolean(v?.locked);

  document.getElementById('needSetupBanner').classList.toggle('hidden', ready);
  document.getElementById('unlockBanner').classList.toggle('hidden', !(ready && locked));

  const sub = document.getElementById('gatewaySub');
  const dot = document.getElementById('footerDot');
  const lockNowBtn = document.getElementById('lockNowBtn');

  if (!ready) {
    sub.textContent = t('popup.statusUnset');
    dot.classList.remove('ok');
    lockNowBtn.classList.add('hidden');
  } else if (locked) {
    sub.textContent = t('popup.statusLocked', { name: v.name });
    dot.classList.remove('ok');
    lockNowBtn.classList.add('hidden');
  } else {
    sub.textContent = v.passphraseProtected
      ? t('popup.statusReadyPassphrase', { name: v.name })
      : t('popup.statusReady', { name: v.name });
    dot.classList.add('ok');
    lockNowBtn.classList.toggle('hidden', !v.passphraseProtected);
  }
}

function renderList() {
  const filtered = getFilteredItems();
  const listEl = document.getElementById('itemList');
  const emptyEl = document.getElementById('emptyState');

  document.getElementById('captureCountLabel').textContent = `CAPTURED · ${state.items.length}`;
  emptyEl.classList.toggle('hidden', filtered.length > 0);
  listEl.classList.toggle('hidden', filtered.length === 0);

  const selectedVisibleCount = filtered.filter((it) => state.selectedKeys.has(it.key)).length;
  const allCb = document.getElementById('selectAllCheckbox');
  allCb.checked = filtered.length > 0 && selectedVisibleCount === filtered.length;
  allCb.indeterminate = selectedVisibleCount > 0 && selectedVisibleCount < filtered.length;

  const batchBtn = document.getElementById('batchDownloadBtn');
  if (state.batchDownloading) {
    batchBtn.innerHTML = `${ICON_SPINNER} ${esc(t('popup.batchStartingGeneric'))}`;
    batchBtn.classList.add('is-loading');
    batchBtn.disabled = true;
  } else {
    batchBtn.textContent = t('popup.batchBtn', { n: state.selectedKeys.size });
    batchBtn.classList.remove('is-loading');
    batchBtn.disabled = state.selectedKeys.size === 0;
  }

  const probeBtn = document.getElementById('probeAllBtn');
  if (probeBtn) {
    probeBtn.disabled = state.items.length === 0 || state.probing;
    probeBtn.classList.toggle('is-loading', state.probing);
  }

  listEl.innerHTML = filtered.map((it) => {
    const checked = state.selectedKeys.has(it.key) ? 'checked' : '';
    const sizeText = it.probedSize ? fmtBytes(it.probedSize) : (it.displaySize || '');
    const isBusy = state.downloadingKeys.has(it.key);

    return `
      <div class="cid-card" data-key="${esc(it.key)}">
        <input type="checkbox" class="row-check" data-key="${esc(it.key)}" ${checked} />
        <div class="ext-pill">${esc(extLabel(it.name, it.probedExt))}</div>
        <div class="cid-main">
          <input type="text" class="name-input" data-key="${esc(it.key)}" value="${esc(it.name)}" title="${esc(t('popup.nameInputTitle'))}" />
          <div class="cid-meta">
            <span class="mono" title="${esc(it.cid)}">${esc(shortCid(it.cid))}</span>
            <span class="src-tag">${esc(it.nameSource || 'CID')}</span>
            ${sizeText ? `<span class="size-tag">${esc(sizeText)}</span>` : ''}
          </div>
        </div>
        <div class="card-actions">
          <button class="copy-one-btn" data-copy="${esc(it.key)}" title="${esc(t('popup.copyTitle'))}">
            <svg viewBox="0 0 16 16" fill="none">
              <rect x="5.5" y="5.5" width="7.5" height="7.5" stroke="currentColor" stroke-width="1.4" />
              <path d="M3 10.5V3h7.5" stroke="currentColor" stroke-width="1.4" stroke-linecap="square" />
            </svg>
          </button>
          <button class="dl-one-btn ${isBusy ? 'is-loading' : ''}" data-dl="${esc(it.key)}" ${isBusy ? 'disabled' : ''} title="${esc(isBusy ? t('popup.dlTitleBusy') : t('popup.dlTitleIdle'))}">
            ${isBusy ? ICON_SPINNER : ICON_DOWNLOAD}
          </button>
        </div>
      </div>
    `;
  }).join('');
}

function setCardDownloadState(key, mode) {
  const listEl = document.getElementById('itemList');
  const card = Array.from(listEl.children).find((el) => el.dataset.key === key);
  const btn = card?.querySelector('[data-dl]');
  if (!btn) return;

  btn.classList.remove('is-loading', 'is-done');
  if (mode === 'loading') {
    btn.classList.add('is-loading');
    btn.disabled = true;
    btn.title = t('popup.dlTitleBusy');
    btn.innerHTML = ICON_SPINNER;
  } else if (mode === 'done') {
    btn.classList.add('is-done');
    btn.disabled = false;
    btn.title = t('popup.dlTitleDone');
    btn.innerHTML = ICON_CHECK;
    setTimeout(() => {
      if (!state.downloadingKeys.has(key) && btn.isConnected) {
        btn.classList.remove('is-done');
        btn.title = t('popup.dlTitleIdle');
        btn.innerHTML = ICON_DOWNLOAD;
      }
    }, 1400);
  } else {
    btn.disabled = false;
    btn.title = t('popup.dlTitleIdle');
    btn.innerHTML = ICON_DOWNLOAD;
  }
}

async function downloadSelection(items, isBatch = false) {
  const pendingItems = items.filter((it) => !state.downloadingKeys.has(it.key));
  if (!pendingItems.length) return;

  pendingItems.forEach((it) => {
    state.downloadingKeys.add(it.key);
    setCardDownloadState(it.key, 'loading');
  });

  const batchBtn = document.getElementById('batchDownloadBtn');
  if (isBatch && batchBtn) {
    state.batchDownloading = true;
    batchBtn.disabled = true;
    batchBtn.classList.add('is-loading');
    batchBtn.innerHTML = `${ICON_SPINNER} ${esc(t('popup.batchStarting', { n: pendingItems.length }))}`;
  }

  try {
    const res = await send({ action: 'downloadItems', items: pendingItems });
    const okList = res.results.filter((r) => r.ok);
    const failList = res.results.filter((r) => !r.ok);

    okList.forEach((r) => setCardDownloadState(r.key, 'done'));
    failList.forEach((r) => setCardDownloadState(r.key, 'idle'));

    if (failList.some((f) => f.errorCode === 'VAULT_LOCKED' || f.error === 'VAULT_LOCKED')) {
      showToast(t('popup.toastVaultLocked'));
      await reloadState();
      return;
    }

    if (okList.length > 0 && failList.length === 0) {
      showToast(t('popup.toastStartedAll', { ok: okList.length }));
    } else if (okList.length > 0) {
      showToast(t('popup.toastStartedPartial', { ok: okList.length, fail: failList.length, err: formatRpcError(failList[0]) }));
    } else {
      showToast(t('popup.toastFailed', { err: failList[0] ? formatRpcError(failList[0]) : t('popup.toastUnknownErr') }));
    }
  } catch (err) {
    pendingItems.forEach((it) => setCardDownloadState(it.key, 'idle'));
    showToast(err.message);
  } finally {
    pendingItems.forEach((it) => state.downloadingKeys.delete(it.key));
    if (isBatch && batchBtn) {
      state.batchDownloading = false;
      batchBtn.classList.remove('is-loading');
      batchBtn.textContent = t('popup.batchBtn', { n: state.selectedKeys.size });
      batchBtn.disabled = state.selectedKeys.size === 0;
    }
  }
}

function patchItemCard(item) {
  const listEl = document.getElementById('itemList');
  const card = Array.from(listEl.children).find((el) => el.dataset.key === item.key);
  if (!card) return;

  const pill = card.querySelector('.ext-pill');
  if (pill) pill.textContent = extLabel(item.name, item.probedExt);

  const nameInput = card.querySelector('.name-input');
  if (nameInput && document.activeElement !== nameInput && !item.userRenamed) {
    nameInput.value = item.name;
  }

  const meta = card.querySelector('.cid-meta');
  if (meta) {
    const srcTag = meta.querySelector('.src-tag');
    if (srcTag) srcTag.textContent = item.nameSource || 'CID';
    const sizeText = item.probedSize ? fmtBytes(item.probedSize) : (item.displaySize || '');
    let sizeTag = meta.querySelector('.size-tag');
    if (sizeText) {
      if (!sizeTag) {
        sizeTag = document.createElement('span');
        sizeTag.className = 'size-tag';
        meta.appendChild(sizeTag);
      }
      sizeTag.textContent = sizeText;
    }
  }
}

async function reloadState() {
  const data = await send({ action: 'getPopupState' });
  state.tabId = data.tabId;
  state.items = data.items || [];
  state.vault = data.vault;
  state.hostGranted = Boolean(data.hostGranted);
  renderStatus();
  renderList();
  if (data.scanError && state.items.length === 0) {
    document.querySelector('#emptyState .empty-desc').textContent = t('popup.emptyScanErr');
  }
}

function bindEvents() {
  document.getElementById('langToggleBtn').addEventListener('click', async () => {
    const next = getLang() === 'zh' ? 'en' : 'zh';
    await persistLang(next);
    applyDom();
    renderStatus();
    renderList();
    showToast(t('popup.toastLangSwitched'));
  });

  document.getElementById('themeSwitcher').addEventListener('click', async (e) => {
    const btn = e.target.closest('[data-theme-set]');
    if (!btn) return;
    const t = btn.dataset.themeSet;
    applyTheme(t);
    try { await chrome.storage.local.set({ [THEME_KEY]: t }); } catch {}
  });

  const openOpts = () => chrome.runtime.openOptionsPage();
  document.getElementById('openOptionsBtn').addEventListener('click', openOpts);
  document.getElementById('goOptionsBtn').addEventListener('click', openOpts);

  document.getElementById('searchInput').addEventListener('input', (e) => {
    state.filter = e.target.value;
    renderList();
  });

  document.getElementById('selectAllCheckbox').addEventListener('change', (e) => {
    const filtered = getFilteredItems();
    if (e.target.checked) filtered.forEach((it) => state.selectedKeys.add(it.key));
    else filtered.forEach((it) => state.selectedKeys.delete(it.key));
    renderList();
  });

  document.getElementById('itemList').addEventListener('change', (e) => {
    if (e.target.classList.contains('row-check')) {
      const k = e.target.dataset.key;
      if (e.target.checked) state.selectedKeys.add(k);
      else state.selectedKeys.delete(k);
      renderList();
    } else if (e.target.classList.contains('name-input')) {
      const k = e.target.dataset.key;
      const item = state.items.find((x) => x.key === k);
      if (item && e.target.value.trim()) {
        item.name = e.target.value.trim();
        item.userRenamed = true;
      }
    }
  });

  document.getElementById('itemList').addEventListener('click', async (e) => {
    const copyBtn = e.target.closest('[data-copy]');
    if (copyBtn) {
      const item = state.items.find((x) => x.key === copyBtn.dataset.copy);
      if (item) {
        const hasName = Boolean((item.hasReadableName || item.userRenamed) && item.name && item.name !== item.cid);
        const scheme = item.isIpns ? 'ipns' : 'ipfs';
        const base = item.subPath ? `${scheme}://${item.cid}${item.subPath}` : `${scheme}://${item.cid}`;
        const text = hasName
          ? `${base}?filename=${encodeURIComponent(item.name)}`
          : (item.subPath ? `/${scheme}/${item.cid}${item.subPath}` : (item.isIpns ? `/ipns/${item.cid}` : item.cid));
        try {
          await navigator.clipboard.writeText(text);
          showToast(hasName ? t('popup.toastCopiedWithName') : t('popup.toastCopiedCid'));
        } catch {
          showToast(t('popup.toastCopyFail'));
        }
      }
      return;
    }
    const dlBtn = e.target.closest('[data-dl]');
    if (!dlBtn) return;
    const item = state.items.find((x) => x.key === dlBtn.dataset.dl);
    if (item) downloadSelection([item]);
  });

  document.getElementById('batchDownloadBtn').addEventListener('click', () => {
    const chosen = state.items.filter((it) => state.selectedKeys.has(it.key));
    downloadSelection(chosen, true);
  });

  document.getElementById('rescanBtn').addEventListener('click', async () => {
    if (state.tabId == null) return;
    try {
      const res = await send({ action: 'rescanTab', tabId: state.tabId });
      state.items = res.items || [];
      state.selectedKeys.clear();
      renderList();
      showToast(t('popup.toastRescanOk', { n: state.items.length }));
    } catch {
      showToast(t('popup.toastRescanFail'));
    }
  });

  document.getElementById('probeAllBtn').addEventListener('click', async () => {
    if (state.probing) return;
    const targets = state.selectedKeys.size > 0
      ? state.items.filter((it) => state.selectedKeys.has(it.key))
      : state.items.slice(0, 12);

    if (!targets.length) {
      showToast(t('popup.toastNoProbeTarget'));
      return;
    }

    const probeBtn = document.getElementById('probeAllBtn');
    state.probing = true;
    if (probeBtn) {
      probeBtn.disabled = true;
      probeBtn.classList.add('is-loading');
      probeBtn.innerHTML = `${ICON_SPINNER} ${esc(t('popup.probingBtn'))}`;
    }

    showToast(t('popup.toastProbing', { n: targets.length }));
    let okCount = 0;
    let abortedByLock = false;
    try {
      for (const item of targets) {
        try {
          const meta = await send({ action: 'probeItem', cid: item.cid, subPath: item.subPath, isIpns: Boolean(item.isIpns) });
          if (meta.size) item.probedSize = meta.size;
          if (meta.ext) item.probedExt = meta.ext;
          if (meta.dispositionName && !item.userRenamed && !item.hasReadableName) {
            item.name = meta.dispositionName;
            item.nameSource = t('popup.sourceGatewayName');
          } else if (meta.ext && !/\.[a-z0-9]{1,6}$/i.test(item.name)) {
            item.name = item.name + meta.ext;
          }
          okCount++;
          // 局部刷新卡片元数据，绝不整表重绘打断用户正在编辑的文件名
          patchItemCard(item);
        } catch (err) {
          if (err.code === 'VAULT_LOCKED' || err.message === 'VAULT_LOCKED') {
            abortedByLock = true;
            break;
          }
        }
      }
      if (abortedByLock) {
        showToast(okCount > 0 ? t('popup.toastProbeLockedSome', { ok: okCount }) : t('popup.toastProbeLockedNone'));
        await reloadState();
      } else {
        showToast(t('popup.toastProbeDone', { ok: okCount, total: targets.length }));
      }
    } finally {
      state.probing = false;
      if (probeBtn) {
        probeBtn.classList.remove('is-loading');
        probeBtn.textContent = t('popup.probeBtn');
        probeBtn.disabled = state.items.length === 0;
      }
    }
  });

  document.getElementById('unlockBanner').addEventListener('submit', async (e) => {
    e.preventDefault();
    const errEl = document.getElementById('unlockError');
    errEl.classList.add('hidden');
    try {
      const pass = document.getElementById('unlockInput').value;
      const v = await send({ action: 'vault.unlock', passphrase: pass });
      state.vault = v;
      document.getElementById('unlockInput').value = '';
      renderStatus();
      showToast(t('popup.toastUnlocked'));
    } catch (err) {
      errEl.textContent = err.message;
      errEl.classList.remove('hidden');
    }
  });

  document.getElementById('lockNowBtn').addEventListener('click', async () => {
    state.vault = await send({ action: 'vault.lock' });
    renderStatus();
    showToast(t('popup.toastLocked'));
  });
}

(async () => {
  await initLang();
  applyDom();
  initTheme();
  bindEvents();
  reloadState().catch((err) => showToast(err.message));
})();
