import {
  assertSecureGatewayTransport,
  classifyGatewayProbe,
  extractDispositionFilename,
  extensionFromMime,
  gatewayOriginPattern,
  hasExtension,
  isValidCid,
  isValidIpnsKey,
  makeCleanUrl,
  normalizeGatewayUrl,
  sanitizeFilename,
  scrubSecrets,
  sniffExtensionFromBytes
} from './cid-utils.js';
import {
  clearVaultToken,
  getRawVault,
  getSafeVaultStatus,
  lockVault,
  resolveToken,
  saveVaultSettings,
  unlockVault
} from './crypto-vault.js';
import { CidDockError, ERROR_CODES, isSecurityOrAuthError } from './errors.js';

export const GATEWAY_DNR_RULE_ID = 9001;

/**
 * Builds a minimal-scope declarativeNetRequest session rule scoped strictly to:
 *  - configured gateway hostname (`requestDomains: [gwHost]`)
 *  - `/ipfs/` path prefix (`urlFilter: |<origin>/ipfs/`)
 *  - non-tab requests (`tabIds: [-1]`) and `resourceTypes: ['other']`
 *
 * Removing `main_frame` and pinning `tabIds: [-1]` guarantees:
 *  1) Arbitrary web pages navigating to the user's gateway NEVER receive the auth token.
 *  2) Service-worker `fetch()` probes (`xmlhttprequest`) are unaffected.
 *  3) Cross-origin 3xx redirects during `chrome.downloads.download()` never carry the token.
 */
export function buildGatewayDnrRule(baseUrl, headers) {
  if (!baseUrl || !Array.isArray(headers) || headers.length === 0) return null;
  const parsed = new URL(baseUrl);
  const gwHost = parsed.hostname;
  const gwOrigin = parsed.origin;
  return {
    id: GATEWAY_DNR_RULE_ID,
    priority: 1,
    action: {
      type: 'modifyHeaders',
      requestHeaders: headers.map((h) => ({
        header: h.name,
        operation: 'set',
        value: h.value
      }))
    },
    condition: {
      urlFilter: `|${gwOrigin}/ipfs/`,
      requestDomains: [gwHost],
      tabIds: [-1],
      resourceTypes: ['other']
    }
  };
}

async function hasActiveExtensionDownloads() {
  if (typeof chrome === 'undefined' || !chrome.downloads?.search) return false;
  try {
    const active = await chrome.downloads.search({ state: 'in_progress' });
    return active.some((d) => d.byExtensionId === chrome.runtime.id);
  } catch {
    return false;
  }
}

async function clearGatewayDnrRuleIfIdle() {
  if (await hasActiveExtensionDownloads()) return;
  await clearGatewayDnrRule();
}

async function clearGatewayDnrRule() {
  if (typeof chrome === 'undefined' || !chrome.declarativeNetRequest?.updateSessionRules) return;
  try {
    await chrome.declarativeNetRequest.updateSessionRules({
      removeRuleIds: [GATEWAY_DNR_RULE_ID]
    });
  } catch {
    // Ignore cleanup errors when rule does not exist
  }
}

async function syncGatewayDnrRule(baseUrl, headers) {
  if (typeof chrome === 'undefined' || !chrome.declarativeNetRequest?.updateSessionRules) {
    if (headers.length > 0) {
      throw new CidDockError(
        ERROR_CODES.DNR_UNAVAILABLE,
        '当前浏览器不支持 declarativeNetRequest 会话规则，已拒绝回退至不安全的下载请求头'
      );
    }
    return;
  }
  const rule = buildGatewayDnrRule(baseUrl, headers);
  if (!rule) {
    await clearGatewayDnrRuleIfIdle();
    return;
  }
  await chrome.declarativeNetRequest.updateSessionRules({
    removeRuleIds: [GATEWAY_DNR_RULE_ID],
    addRules: [rule]
  });
}

// Resilient to MV3 service-worker suspension (~30s idle): queries chrome.downloads.search()
// instead of relying on an ephemeral in-memory Set to know when all downloads have ended.
if (typeof chrome !== 'undefined' && chrome.downloads?.onChanged) {
  chrome.downloads.onChanged.addListener((delta) => {
    const state = delta.state?.current;
    if (state === 'complete' || state === 'interrupted') {
      void clearGatewayDnrRuleIfIdle();
    }
  });
  // On service-worker wake-up, clean up any stale rule if no extension downloads remain active.
  void clearGatewayDnrRuleIfIdle();
}

const ipnsCache = new Map(); // ipnsKey -> { cid, expiresAt }

// 强制保留扩展抓到的文件名或用户手动改名，防止 Pinata / Kubo 网关的
// Content-Disposition（常返回裸 CID）覆盖 chrome.downloads.download({ filename })。
const FILENAME_TTL_MS = 5 * 60 * 1000;
const pendingFilenamesById = new Map();  // downloadId -> { filename, expiresAt }
const pendingFilenamesByUrl = new Map(); // url -> Array<{ filename, expiresAt }>

function prunePendingFilenames() {
  const now = Date.now();
  for (const [id, entry] of pendingFilenamesById.entries()) {
    if (entry.expiresAt <= now) pendingFilenamesById.delete(id);
  }
  for (const [url, list] of pendingFilenamesByUrl.entries()) {
    const alive = list.filter((e) => e.expiresAt > now);
    if (alive.length > 0) pendingFilenamesByUrl.set(url, alive);
    else pendingFilenamesByUrl.delete(url);
  }
}

function registerPendingFilename(url, filename) {
  prunePendingFilenames();
  const expiresAt = Date.now() + FILENAME_TTL_MS;
  const list = pendingFilenamesByUrl.get(url) || [];
  list.push({ filename, expiresAt });
  pendingFilenamesByUrl.set(url, list);
  return expiresAt;
}

function consumePendingFilename(downloadItem) {
  prunePendingFilenames();
  const byId = pendingFilenamesById.get(downloadItem.id);
  if (byId) {
    pendingFilenamesById.delete(downloadItem.id);
    // 同时清理 URL 队列里的对应条目
    for (const u of [downloadItem.url, downloadItem.finalUrl]) {
      const list = u && pendingFilenamesByUrl.get(u);
      if (list && list.length) {
        const idx = list.findIndex((e) => e.filename === byId.filename);
        if (idx >= 0) list.splice(idx, 1);
        if (list.length === 0) pendingFilenamesByUrl.delete(u);
      }
    }
    return byId.filename;
  }

  for (const u of [downloadItem.url, downloadItem.finalUrl]) {
    if (!u) continue;
    const list = pendingFilenamesByUrl.get(u);
    if (list && list.length > 0) {
      const entry = list.shift();
      if (list.length === 0) pendingFilenamesByUrl.delete(u);
      return entry.filename;
    }
  }
  return '';
}

if (typeof chrome !== 'undefined' && chrome.downloads?.onDeterminingFilename) {
  chrome.downloads.onDeterminingFilename.addListener((downloadItem, suggest) => {
    if (downloadItem.byExtensionId !== chrome.runtime.id) return;
    const desired = consumePendingFilename(downloadItem);
    if (desired) {
      suggest({ filename: desired, conflictAction: 'uniquify' });
    }
  });
}

// Resolve IPNS dynamic key (k51...) to concrete /ipfs/<CID> via official Delegated Routing V1.
// Security: NEVER sends any user gateway token to delegated-ipfs.dev.
async function resolveIpnsToCid(ipnsKey) {
  const key = String(ipnsKey || '').trim();
  if (!isValidIpnsKey(key)) throw new CidDockError(ERROR_CODES.INVALID_IPNS, '无效的 IPNS 键');

  const hit = ipnsCache.get(key);
  if (hit && hit.expiresAt > Date.now()) return hit.cid;

  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), 15000);
  try {
    const resp = await fetchSameOrigin(`https://delegated-ipfs.dev/routing/v1/ipns/${encodeURIComponent(key)}`, {
      method: 'GET',
      headers: { Accept: 'application/vnd.ipfs.ipns-record' },
      signal: ctrl.signal
    });
    if (!resp.ok) {
      throw new CidDockError(ERROR_CODES.IPNS_RESOLVE_FAILED, `IPNS 路由解析失败（HTTP ${resp.status}）`, { status: resp.status });
    }
    const buf = await readHeadBytes(resp, 65536);
    let ascii = '';
    for (let i = 0; i < buf.length; i++) ascii += String.fromCharCode(buf[i]);
    const m = ascii.match(/\/ipfs\/(Qm[1-9A-HJ-NP-Za-km-z]{44}|b[a-z2-7]{50,120}|z[1-9A-HJ-NP-Za-km-z]{46,120})/);
    if (!m) throw new CidDockError(ERROR_CODES.IPNS_NO_CID, '未能从 IPNS 记录中解析出有效的 /ipfs/ CID');

    const cid = m[1];
    ipnsCache.set(key, { cid, expiresAt: Date.now() + 5 * 60 * 1000 });
    return cid;
  } catch (err) {
    if (err?.name === 'AbortError') throw new CidDockError(ERROR_CODES.IPNS_TIMEOUT, 'IPNS 路由解析超时（15 秒）');
    throw err;
  } finally {
    clearTimeout(timer);
  }
}

async function buildAuthorizedContext(override = null) {
  const vault = await getRawVault();
  const baseUrl = normalizeGatewayUrl(override?.baseUrl ?? vault.baseUrl);
  if (!baseUrl) {
    throw new CidDockError(ERROR_CODES.GATEWAY_UNCONFIGURED, '请先在设置页填写你的专属 IPFS 网关域名');
  }

  const originPattern = gatewayOriginPattern(baseUrl);
  const granted = await chrome.permissions.contains({ origins: [originPattern] });
  if (!granted) {
    throw new CidDockError(
      ERROR_CODES.HOST_PERMISSION_MISSING,
      `尚未授予网关域名访问权限（${originPattern}），请先点击保存并授权`,
      { origin: originPattern }
    );
  }

  const authMode = override?.authMode || vault.authMode || 'PinataHeader';
  const customHeaderName = override?.customHeaderName || vault.customHeaderName || 'x-pinata-gateway-token';

  assertSecureGatewayTransport(baseUrl, authMode);

  let token = '';
  if (authMode !== 'None') {
    token = (override?.token || '').trim() || await resolveToken();
    if (!token) {
      if (vault.passphraseProtected && vault.encryptedToken) {
        throw new CidDockError(ERROR_CODES.VAULT_LOCKED, 'VAULT_LOCKED');
      }
      throw new CidDockError(ERROR_CODES.TOKEN_MISSING, '尚未配置网关密钥，请先在设置页填写 Gateway Token');
    }
  }

  const headers = [];
  if (token) {
    if (authMode === 'PinataHeader') {
      headers.push({ name: 'x-pinata-gateway-token', value: token });
    } else if (authMode === 'BearerHeader') {
      headers.push({ name: 'Authorization', value: `Bearer ${token}` });
    } else if (authMode === 'CustomHeader') {
      headers.push({ name: customHeaderName, value: token });
    }
  }

  return { vault, baseUrl, token, headers };
}

function headerArrayToObject(headers) {
  const obj = {};
  for (const h of headers) obj[h.name] = h.value;
  return obj;
}

const REDIRECT_STATUSES = new Set([301, 302, 303, 307, 308]);

// 浏览器中 redirect:'manual' 只会返回 opaqueredirect（status 0、无 Location），
// 无法直接得知跳转目标。这里用一个「不携带任何鉴权头」的 HEAD 请求自动跟随，
// 仅用于发现最终 URL；即使目标是第三方域名也不会泄露 Token。
async function discoverRedirectTarget(url, signal) {
  try {
    const probe = await fetch(url, {
      method: 'HEAD',
      redirect: 'follow',
      credentials: 'omit',
      cache: 'no-store',
      signal
    });
    return probe.redirected && probe.url && probe.url !== url ? probe.url : null;
  } catch (err) {
    if (err?.name === 'AbortError') throw err;
    // 跳到无 CORS / 无权限的第三方域时 fetch 会直接失败：按「无法确认目标」失败关闭。
    return null;
  }
}

async function fetchSameOriginWithUrl(initialUrl, options = {}, maxRedirects = 5) {
  let currentUrl = initialUrl;
  for (let hop = 0; hop <= maxRedirects; hop++) {
    const resp = await fetch(currentUrl, { ...options, redirect: 'manual' });
    if (resp.type === 'opaqueredirect') {
      if (hop === maxRedirects) {
        throw new CidDockError(ERROR_CODES.REDIRECT_LIMIT, `同源重定向次数超过上限（${maxRedirects} 次）`, { max: maxRedirects });
      }
      const target = await discoverRedirectTarget(currentUrl, options.signal);
      if (!target) {
        throw new CidDockError(
          ERROR_CODES.OPAQUE_REDIRECT,
          '安全拦截：网关返回了无法确认目标的重定向，已拒绝跟随以防密钥泄露'
        );
      }
      if (new URL(target).origin !== new URL(currentUrl).origin) {
        throw new CidDockError(
          ERROR_CODES.CROSS_ORIGIN_REDIRECT,
          '安全拦截：网关尝试跨源重定向，已拒绝跟随以防密钥泄露'
        );
      }
      currentUrl = target;
      continue;
    }
    // 非浏览器环境（如 Node 测试）下 manual 模式会返回真实 3xx 与 Location。
    if (!REDIRECT_STATUSES.has(resp.status)) {
      return { resp, finalUrl: currentUrl };
    }
    const loc = resp.headers.get('location');
    if (!loc) {
      throw new CidDockError(ERROR_CODES.REDIRECT_NO_LOCATION, '网关返回重定向但缺少 Location 响应头');
    }
    if (hop === maxRedirects) {
      throw new CidDockError(ERROR_CODES.REDIRECT_LIMIT, `同源重定向次数超过上限（${maxRedirects} 次）`, { max: maxRedirects });
    }
    const prev = new URL(currentUrl);
    const next = new URL(loc, prev);
    if (prev.origin !== next.origin) {
      throw new CidDockError(
        ERROR_CODES.CROSS_ORIGIN_REDIRECT,
        '安全拦截：网关尝试跨源重定向，已拒绝跟随以防密钥泄露'
      );
    }
    currentUrl = next.toString();
  }
  throw new CidDockError(ERROR_CODES.REDIRECT_LIMIT, '重定向处理异常终止', { max: maxRedirects });
}

async function fetchSameOrigin(initialUrl, options = {}, maxRedirects = 5) {
  const { resp } = await fetchSameOriginWithUrl(initialUrl, options, maxRedirects);
  return resp;
}

async function scrubWithActiveVault(message, extraTokens = []) {
  const tokens = [...extraTokens];
  try {
    const t = await resolveToken();
    if (t) tokens.push(t);
  } catch {
    // Ignore vault lookup failures during error scrubbing.
  }
  return scrubSecrets(message, tokens);
}

async function readHeadBytes(resp, maxBytes) {
  if (!resp.body) return new Uint8Array(0);
  const reader = resp.body.getReader();
  const out = new Uint8Array(maxBytes);
  let filled = 0;
  try {
    while (filled < maxBytes) {
      const { done, value } = await reader.read();
      if (done || !value) break;
      const n = Math.min(value.length, maxBytes - filled);
      out.set(value.subarray(0, n), filled);
      filled += n;
    }
  } finally {
    reader.cancel().catch(() => {});
  }
  return out.subarray(0, filled);
}

async function probeUrlMetadata(cleanUrl, hdrObj, { needSniff = true, timeoutMs = 12000 } = {}) {
  let finalUrl = cleanUrl;
  let size = 0;
  let ext = '';
  let dispositionName = '';
  let contentType = '';

  // 1. Combined security preflight + lightweight HEAD probe (same-origin redirects only)
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), timeoutMs);
  try {
    const { resp, finalUrl: resolvedUrl } = await fetchSameOriginWithUrl(cleanUrl, {
      method: 'HEAD',
      headers: hdrObj,
      signal: ctrl.signal
    });
    if (resp.status === 401 || resp.status === 403) {
      throw new CidDockError(ERROR_CODES.GATEWAY_AUTH_FAILED, `密钥被拒绝（HTTP ${resp.status}）`, { status: resp.status });
    }
    finalUrl = resolvedUrl;
    if (resp.ok) {
      size = Number(resp.headers.get('content-length') || 0);
      contentType = resp.headers.get('content-type') || '';
      dispositionName = extractDispositionFilename(resp.headers.get('content-disposition'));
      ext = extensionFromMime(contentType);
    }
  } catch (err) {
    if (isSecurityOrAuthError(err)) {
      throw err;
    }
    // Non-security HEAD error (e.g. gateway disallows HEAD 405): continue safely because
    // download auth is enforced at the network layer via host-scoped declarativeNetRequest rules.
  } finally {
    clearTimeout(timer);
  }

  // 2. If still no clear extension and sniffing is needed, stream ONLY first 64 bytes for magic-byte sniffing
  if (needSniff && !ext && !hasExtension(dispositionName)) {
    const rangeCtrl = new AbortController();
    const rangeTimer = setTimeout(() => rangeCtrl.abort(), timeoutMs);
    try {
      const { resp: rangeResp, finalUrl: rangeUrl } = await fetchSameOriginWithUrl(finalUrl, {
        method: 'GET',
        headers: { ...hdrObj, Range: 'bytes=0-63' },
        signal: rangeCtrl.signal
      });
      if (rangeResp.status === 401 || rangeResp.status === 403) {
        throw new CidDockError(ERROR_CODES.GATEWAY_AUTH_FAILED, `密钥被拒绝（HTTP ${rangeResp.status}）`, { status: rangeResp.status });
      }
      finalUrl = rangeUrl;
      if (rangeResp.ok || rangeResp.status === 206) {
        if (!dispositionName) {
          dispositionName = extractDispositionFilename(rangeResp.headers.get('content-disposition'));
        }
        const buf = await readHeadBytes(rangeResp, 64);
        ext = sniffExtensionFromBytes(buf) || extensionFromMime(rangeResp.headers.get('content-type'));
        if (!size) {
          const cr = rangeResp.headers.get('content-range');
          const m = cr && cr.match(/\/(\d+)$/);
          if (m) size = Number(m[1]);
        }
      }
    } catch (err) {
      if (isSecurityOrAuthError(err)) {
        throw err;
      }
      // Ignore probe error; download can still proceed
    } finally {
      clearTimeout(rangeTimer);
    }
  }

  return { finalUrl, size, ext, dispositionName, contentType };
}

async function probeItemMetadata(cid, subPath, isIpns = false) {
  let targetCid = cid;
  if (isIpns) {
    targetCid = await resolveIpnsToCid(cid);
  }
  if (!isValidCid(targetCid)) throw new CidDockError(ERROR_CODES.INVALID_CID, '无效的 CID');
  const { baseUrl, headers } = await buildAuthorizedContext();
  const cleanUrl = makeCleanUrl(baseUrl, targetCid, subPath);
  const hdrObj = headerArrayToObject(headers);
  const { size, ext, dispositionName, contentType } = await probeUrlMetadata(cleanUrl, hdrObj, { needSniff: true });
  return { size, ext, dispositionName, contentType };
}

async function downloadCidItem(item) {
  let targetCid = item?.cid;
  if (item?.isIpns) {
    targetCid = await resolveIpnsToCid(targetCid);
  }
  if (!isValidCid(targetCid)) throw new CidDockError(ERROR_CODES.INVALID_CID, '无效的 CID');
  const { baseUrl, headers } = await buildAuthorizedContext();
  const cleanUrl = makeCleanUrl(baseUrl, targetCid, item.subPath);
  const hdrObj = headerArrayToObject(headers);

  let filename = sanitizeFilename(item.name) || targetCid;
  const needMeta = !hasExtension(filename);

  // Lightweight metadata/magic-byte probe (optional when extension is already known).
  const meta = await probeUrlMetadata(cleanUrl, hdrObj, { needSniff: needMeta });
  const safeDownloadUrl = meta.finalUrl;

  if (needMeta) {
    if (meta.dispositionName && !item.userRenamed) {
      filename = meta.dispositionName;
    }
    if (!hasExtension(filename) && meta.ext) {
      filename += meta.ext;
    }
  }

  // Security: inject auth headers via host-scoped declarativeNetRequest session rule
  // instead of chrome.downloads.download({ headers }). If the gateway ever returns a
  // cross-origin 3xx redirect (e.g. to a CDN), Chromium naturally strips/omits the header
  // because the redirected host does not match requestDomains.
  await syncGatewayDnrRule(baseUrl, headers);

  const expiresAt = registerPendingFilename(safeDownloadUrl, filename);

  const downloadId = await chrome.downloads.download({
    url: safeDownloadUrl,
    filename,
    conflictAction: 'uniquify',
    saveAs: false
  });
  pendingFilenamesById.set(downloadId, { filename, expiresAt });

  return { downloadId, filename };
}

async function testGatewayConnection(override = null) {
  const { baseUrl, token, headers } = await buildAuthorizedContext(override);
  const probeUrl = makeCleanUrl(baseUrl, 'bafkreihdwdcefgh4dqkjv67uzcmw7ojee6xedzdetojuzjevtenxquvyku');
  const started = performance.now();
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), 15000);
  try {
    const resp = await fetchSameOrigin(probeUrl, {
      method: 'HEAD',
      headers: headerArrayToObject(headers),
      signal: ctrl.signal
    });
    const ms = Math.round(performance.now() - started);

    const verdict = classifyGatewayProbe({
      status: resp.status,
      ok: resp.ok,
      hasCredentials: headers.length > 0,
      latencyMs: ms
    });
    if (!verdict.needAnonymousProbe) {
      return verdict;
    }
    // HTTP 404 不能证明鉴权生效：部分网关对未授权请求或探测路径同样返回 404。
    // 认证模式下补发一次匿名 HEAD：DNR 规则已限定 resourceTypes:['other'] + tabIds:[-1]，
    // 不会作用于扩展 fetch() (xmlhttprequest)，且不清除规则以免中断正在进行的下载。
    try {
      const anonResp = await fetchSameOrigin(probeUrl, { method: 'HEAD', headers: {}, signal: ctrl.signal });
      return classifyGatewayProbe({
        status: resp.status,
        ok: resp.ok,
        hasCredentials: true,
        anonymousStatus: anonResp.status,
        latencyMs: Math.round(performance.now() - started)
      });
    } catch (anonErr) {
      const safeAnonMsg = scrubSecrets(anonErr?.message || String(anonErr), [token, override?.token]);
      return { success: false, message: `匿名探针失败：${safeAnonMsg}` };
    }
  } catch (err) {
    if (err?.name === 'AbortError') {
      return { success: false, message: '连接超时（15 秒），请检查网关域名与网络' };
    }
    const safeMsg = scrubSecrets(err?.message || String(err), [token, override?.token]);
    return { success: false, message: `网络错误：${safeMsg}` };
  } finally {
    clearTimeout(timer);
  }
}

async function scanTabOnDemand(tabId) {
  const results = await chrome.scripting.executeScript({
    target: { tabId },
    files: ['src/content.js']
  });
  const payload = results?.[0]?.result;
  return {
    items: Array.isArray(payload?.items) ? payload.items : [],
    pageTitle: payload?.pageTitle || ''
  };
}

if (typeof chrome !== 'undefined' && chrome.runtime?.onMessage) {
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  // Mode B strict boundary: only extension's own pages (popup / options) may invoke background actions.
  const fromExtensionPage =
    sender.id === chrome.runtime.id &&
    typeof sender.url === 'string' &&
    sender.url.startsWith(chrome.runtime.getURL(''));

  if (!fromExtensionPage) {
    sendResponse({ ok: false, error: 'Forbidden' });
    return false;
  }

  (async () => {
    switch (msg?.action) {
      case 'getPopupState': {
        const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
        let scanned = { items: [], pageTitle: '' };
        let scanError = '';

        if (tab?.id != null) {
          try {
            scanned = await scanTabOnDemand(tab.id);
          } catch (err) {
            scanError = err?.message || 'UNSUPPORTED_PAGE';
          }
        }

        const vault = await getSafeVaultStatus();
        let hostGranted = false;
        if (vault.baseUrl) {
          try {
            hostGranted = await chrome.permissions.contains({ origins: [gatewayOriginPattern(vault.baseUrl)] });
          } catch {
            hostGranted = false;
          }
        }

        sendResponse({
          ok: true,
          data: {
            tabId: tab?.id ?? null,
            pageTitle: scanned.pageTitle || '',
            items: scanned.items,
            scanError,
            vault,
            hostGranted
          }
        });
        return;
      }

      case 'rescanTab': {
        const scanned = await scanTabOnDemand(msg.tabId);
        sendResponse({ ok: true, data: { items: scanned.items } });
        return;
      }

      case 'probeItem': {
        const meta = await probeItemMetadata(msg.cid, msg.subPath, Boolean(msg.isIpns));
        sendResponse({ ok: true, data: meta });
        return;
      }

      case 'downloadItems': {
        const results = [];
        for (const item of msg.items || []) {
          try {
            const res = await downloadCidItem(item);
            results.push({ key: item.key, ok: true, ...res });
          } catch (err) {
            const safeErr = await scrubWithActiveVault(err?.message || String(err));
            results.push({
              key: item.key,
              ok: false,
              error: safeErr,
              errorCode: err?.code || ERROR_CODES.UNKNOWN,
              errorParams: err?.params || {}
            });
          }
        }
        sendResponse({ ok: true, data: { results } });
        return;
      }

      case 'vault.get': {
        const status = await getSafeVaultStatus();
        let hostGranted = false;
        if (status.baseUrl) {
          try {
            hostGranted = await chrome.permissions.contains({ origins: [gatewayOriginPattern(status.baseUrl)] });
          } catch {}
        }
        sendResponse({ ok: true, data: { ...status, hostGranted } });
        return;
      }

      case 'vault.save': {
        const status = await saveVaultSettings(msg.payload || {});
        sendResponse({ ok: true, data: status });
        return;
      }

      case 'vault.unlock': {
        await unlockVault(msg.passphrase || '');
        const status = await getSafeVaultStatus();
        sendResponse({ ok: true, data: status });
        return;
      }

      case 'vault.lock': {
        await clearGatewayDnrRule();
        const status = await lockVault();
        sendResponse({ ok: true, data: status });
        return;
      }

      case 'vault.clearToken': {
        await clearGatewayDnrRule();
        const status = await clearVaultToken();
        sendResponse({ ok: true, data: status });
        return;
      }

      case 'vault.test': {
        const res = await testGatewayConnection(msg.payload || null);
        sendResponse({ ok: true, data: res });
        return;
      }

      default:
        sendResponse({ ok: false, error: 'Unknown action' });
    }
  })().catch(async (err) => {
    const extra = [msg?.payload?.token, msg?.passphrase].filter(Boolean);
    const safeErr = await scrubWithActiveVault(err?.message || String(err), extra);
    sendResponse({
      ok: false,
      error: safeErr,
      errorCode: err?.code || ERROR_CODES.UNKNOWN,
      errorParams: err?.params || {}
    });
  });

  return true;
});
}
