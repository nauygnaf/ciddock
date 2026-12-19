export const LANG_KEY = 'ciddock_ext_lang_v1';
export const VALID_LANGS = ['zh', 'en'];

export const MESSAGES = {
  zh: {
    // Common
    'lang.toggleText': 'EN',
    'lang.toggleTitle': 'Switch to English',
    'theme.title': '切换配色主题',
    'theme.ikb': '克莱因蓝',
    'theme.midnight': '午夜墨',
    'theme.paper': '墨水经典',
    'theme.orange': '安全橙',
    'common.reqFailed': '请求失败',
    'common.opFailed': '操作失败',

    // Popup
    'popup.loadingVault': '正在读取加密库…',
    'popup.rescanTitle': '重新扫描当前网页',
    'popup.optionsTitle': '网关与安全设置',
    'popup.needSetupText': '先填写专属网关与密钥，即可一键安全下载。',
    'popup.goOptionsBtn': '去配置 →',
    'popup.unlockPlaceholder': '输入主密码以解锁 AES-256-GCM 密钥库…',
    'popup.unlockBtn': '解锁',
    'popup.searchPlaceholder': '按文件名或 CID 筛选…',
    'popup.probeBtn': '探测元数据',
    'popup.probeBtnTitle': '仅拉取 64 字节探测真实扩展名与文件大小',
    'popup.probingBtn': '探测中…',
    'popup.batchBtn': '下载所选 ({n}) →',
    'popup.batchStarting': '正在启动 ({n})…',
    'popup.batchStartingGeneric': '正在启动下载…',
    'popup.emptyTitle': '当前页面未捕获到 IPFS CID',
    'popup.emptyDesc': '自动识别 /ipfs/ 链接、ipfs://、子域名网关与正文中的裸 CIDv0 / CIDv1。',
    'popup.emptyScanErr': '当前页面无法扫描（系统内置页不可注入；本地 file:// 页需在扩展详情中开启「允许访问文件网址」）。',
    'popup.footerSec': '请求头传密钥 · 下载记录不留密钥',
    'popup.lockNow': '立即锁定',
    'popup.statusUnset': '未配置 · 点右上角盾牌设置',
    'popup.statusLocked': '{name} · 已锁定',
    'popup.statusReadyPassphrase': '{name} · 主密码已解锁',
    'popup.statusReady': '{name} · 沙箱隔离就绪',
    'popup.nameInputTitle': '点击可直接修改保存文件名',
    'popup.copyTitle': '复制 CID / 路径（可粘贴到 CidDock 桌面端多线程下载）',
    'popup.dlTitleIdle': '通过专属网关安全下载',
    'popup.dlTitleBusy': '正在校验网关并启动下载…',
    'popup.dlTitleDone': '已提交至浏览器下载',
    'popup.toastVaultLocked': '保险箱已锁定，请先输入主密码解锁',
    'popup.toastStartedAll': '已启动 {ok} 项安全下载（历史零密钥）',
    'popup.toastStartedPartial': '已启动 {ok} 项，{fail} 项失败：{err}',
    'popup.toastFailed': '下载失败：{err}',
    'popup.toastUnknownErr': '未知错误',
    'popup.toastCopiedWithName': '已复制（含文件名），贴进桌面端自动保留原名',
    'popup.toastCopiedCid': '已复制 CID，可直接粘贴到桌面端高速下载',
    'popup.toastCopyFail': '复制失败，请检查剪贴板权限',
    'popup.toastRescanOk': '重新扫描完成，发现 {n} 个 CID',
    'popup.toastRescanFail': '当前页不支持扫描（本地 file:// 页需在扩展管理开启允许访问文件网址）',
    'popup.toastNoProbeTarget': '当前没有可探测的 CID',
    'popup.toastProbing': '正在轻量探测 {n} 项文件类型与大小…',
    'popup.toastProbeLockedSome': '已探测 {ok} 项，保险箱已锁定，请先解锁主密码',
    'popup.toastProbeLockedNone': '请先解锁主密码',
    'popup.toastProbeDone': '探测完成（成功 {ok}/{total} 项）',
    'popup.sourceGatewayName': '网关文件名',
    'popup.toastUnlocked': '保险箱已解锁',
    'popup.toastLocked': '已立即锁定网关密钥',
    'popup.toastLangSwitched': '已切换为简体中文',

    // Options
    'opt.pageTitle': 'CidDock — 网关安全库',
    'opt.heading': '网关与密钥安全库',
    'opt.subheading': '配置你的私有 IPFS 专属网关与密钥，长期保持状态，下载历史与网页脚本零接触。',
    'opt.sec1Title': '仅授权单一网关域名',
    'opt.sec1Desc': '最小权限边界，密钥绝不会发往除你专属网关外的任何网站。',
    'opt.sec2Title': '下载记录不留密钥',
    'opt.sec2Desc': '通过请求头悄悄传递密钥，按 Ctrl+J 复制下载链接绝不会泄露 Token。',
    'opt.sec3Title': '沙箱隔离 · 可选主密码真加密',
    'opt.sec3Desc': '默认保存在扩展私有沙箱（网页不可读）；开启主密码后采用 PBKDF2 + AES-256-GCM 静态加密，密钥不落盘。',
    'opt.importKicker': 'QUICK IMPORT · 手里只有一条完整网关链接？',
    'opt.importToggle': '从完整链接自动拆分填入',
    'opt.importPlaceholder': '粘贴如 https://xxx.mypinata.cloud/ipfs/bafy...?pinataGatewayToken=...',
    'opt.importApply': '解析填入',
    'opt.gwNameLabel': '网关名称',
    'opt.gwNamePlaceholder': '例如：Pinata 专属网关',
    'opt.gwNameDefault': 'Pinata 专属网关',
    'opt.gwUrlLabel': '专属网关域名（Base URL）',
    'opt.gwUrlHint': '保存时浏览器将弹窗请求「仅访问该域名」的最小权限，点击允许即可。',
    'opt.authModeLabel': '鉴权协议',
    'opt.authPinata': 'Pinata Header（推荐 · x-pinata-gateway-token）',
    'opt.authBearer': 'Bearer Token（Authorization: Bearer）',
    'opt.authCustom': '自定义 HTTP Header',
    'opt.authNone': '公开网关（无需密钥）',
    'opt.customHeaderLabel': '自定义 Header 键名',
    'opt.tokenLabel': 'Gateway Token / 密钥',
    'opt.tokenPlaceholder': '粘贴你的网关密钥（已保存且无需修改可留空）',
    'opt.tokenChipUnset': '未配置密钥',
    'opt.tokenChipPassphrase': '主密码静态加密 (PBKDF2)',
    'opt.tokenChipSandbox': '扩展存储隔离',
    'opt.passphraseTitle': '启用主密码静态强加密（PBKDF2 60万次 + AES-256-GCM，推荐共享或敏感设备）',
    'opt.passphraseHint': '不勾选：使用扩展私有存储隔离保存（网页不可读、重启自动就绪，但本地密钥与密文同在浏览器配置目录，仅防网页隔离而不防读取磁盘的本机恶意软件）；勾选：密钥永不落盘，重启浏览器需输主密码解锁一次。',
    'opt.passphraseLabel': '设置主密码（至少 6 位）',
    'opt.passphrasePlaceholder': '输入主密码以加密密钥库',
    'opt.testBtn': '测试连通性',
    'opt.clearTokenBtn': '清除已存密钥',
    'opt.saveBtn': '授权域名并保存配置 →',
    'opt.msgInvalidLink': '无法识别该链接，请粘贴完整的 https:// 网关链接。',
    'opt.msgImportWithToken': '已自动拆分网关域名与密钥，请点击「测试连通性」或「授权域名并保存配置 →」。',
    'opt.msgImportHostOnly': '已提取网关域名（链接中未检测到密钥参数）。',
    'opt.msgPermDenied': '你取消了 {origin} 的访问授权，插件无法向该网关发送请求。',
    'opt.msgSavedPassphrase': '已仅授权 {origin}，密钥已通过 PBKDF2 + AES-256-GCM 主密码静态加密保存。',
    'opt.msgSavedSandbox': '已仅授权 {origin}，密钥已保存至扩展隔离存储（如需静态强加密可勾选上方主密码）。',
    'opt.msgTesting': '正在向专属网关发送轻量 Header 探针…',
    'opt.msgTestPermDenied': '未授予 {origin} 权限，无法测试连通性。',
    'opt.confirmClearToken': '确认彻底清除本机已保存的网关密钥？清除后需重新输入 Token 才能通过私有网关下载。',
    'opt.msgTokenCleared': '已彻底清除本机保存的网关密钥。',
    'err.VAULT_LOCKED': '保险箱已锁定，请先输入主密码解锁',
    'err.ERR_GATEWAY_UNCONFIGURED': '请先在设置页填写你的专属 IPFS 网关域名',
    'err.ERR_HOST_PERMISSION_MISSING': '尚未授予网关域名访问权限（{origin}），请先在设置页保存授权',
    'err.ERR_TOKEN_MISSING': '尚未配置网关密钥，请先在设置页填写 Gateway Token',
    'err.ERR_GATEWAY_AUTH_FAILED': '网关拒绝了鉴权密钥（HTTP {status}），请检查 Token 是否有效',
    'err.ERR_CROSS_ORIGIN_REDIRECT': '安全拦截：网关尝试跨源重定向，已拒绝跟随以防密钥泄露',
    'err.ERR_OPAQUE_REDIRECT': '安全拦截：网关返回了无法确认目标的重定向，已拒绝跟随',
    'err.ERR_REDIRECT_LIMIT': '同源重定向次数超过上限（{max} 次）',
    'err.ERR_REDIRECT_NO_LOCATION': '网关返回重定向但缺少 Location 响应头',
    'err.ERR_INVALID_CID': '无效的 IPFS CID',
    'err.ERR_INVALID_IPNS': '无效的 IPNS 键',
    'err.ERR_IPNS_RESOLVE_FAILED': 'IPNS 路由解析失败（HTTP {status}）',
    'err.ERR_IPNS_NO_CID': '未能从 IPNS 记录中解析出有效的 /ipfs/ CID',
    'err.ERR_IPNS_TIMEOUT': 'IPNS 路由解析超时（15 秒）',
    'err.ERR_DNR_UNAVAILABLE': '当前浏览器不支持 declarativeNetRequest 会话规则，已拒绝不安全回退'
  },

  en: {
    // Common
    'lang.toggleText': '中文',
    'lang.toggleTitle': '切换为简体中文',
    'theme.title': 'Switch theme',
    'theme.ikb': 'IKB Blue',
    'theme.midnight': 'Midnight Ink',
    'theme.paper': 'Ink Classic',
    'theme.orange': 'Safety Orange',
    'common.reqFailed': 'Request failed',
    'common.opFailed': 'Operation failed',

    // Popup
    'popup.loadingVault': 'Loading encrypted vault…',
    'popup.rescanTitle': 'Rescan current page',
    'popup.optionsTitle': 'Gateway & Security Settings',
    'popup.needSetupText': 'Configure your dedicated gateway & token to enable one-click secure downloads.',
    'popup.goOptionsBtn': 'Configure →',
    'popup.unlockPlaceholder': 'Enter passphrase to unlock AES-256-GCM vault…',
    'popup.unlockBtn': 'Unlock',
    'popup.searchPlaceholder': 'Filter by filename or CID…',
    'popup.probeBtn': 'Probe Meta',
    'popup.probeBtnTitle': 'Fetch only 64 bytes to sniff real extension and file size',
    'popup.probingBtn': 'Probing…',
    'popup.batchBtn': 'Download ({n}) →',
    'popup.batchStarting': 'Starting ({n})…',
    'popup.batchStartingGeneric': 'Starting downloads…',
    'popup.emptyTitle': 'No IPFS CIDs detected on this page',
    'popup.emptyDesc': 'Detects /ipfs/ URLs, ipfs:// links, subdomain gateways, and bare CIDv0 / CIDv1 in page text.',
    'popup.emptyScanErr': 'Cannot scan this page (built-in browser pages are restricted; for local file:// pages enable "Allow access to file URLs" in extension settings).',
    'popup.footerSec': 'Header-only auth · Zero tokens in history',
    'popup.lockNow': 'Lock Now',
    'popup.statusUnset': 'Not configured · Click shield icon',
    'popup.statusLocked': '{name} · Locked',
    'popup.statusReadyPassphrase': '{name} · Vault Unlocked',
    'popup.statusReady': '{name} · Sandbox Ready',
    'popup.nameInputTitle': 'Click to edit the saved filename',
    'popup.copyTitle': 'Copy CID / path (paste into CidDock Desktop for 8-thread download)',
    'popup.dlTitleIdle': 'Secure download via dedicated gateway',
    'popup.dlTitleBusy': 'Verifying gateway & starting download…',
    'popup.dlTitleDone': 'Submitted to browser downloads',
    'popup.toastVaultLocked': 'Vault is locked — enter passphrase to unlock',
    'popup.toastStartedAll': 'Started {ok} secure download(s) (zero-leak history)',
    'popup.toastStartedPartial': 'Started {ok}, {fail} failed: {err}',
    'popup.toastFailed': 'Download failed: {err}',
    'popup.toastUnknownErr': 'Unknown error',
    'popup.toastCopiedWithName': 'Copied with filename — paste into CidDock Desktop',
    'popup.toastCopiedCid': 'Copied CID — paste into CidDock Desktop',
    'popup.toastCopyFail': 'Copy failed — check clipboard permissions',
    'popup.toastRescanOk': 'Rescan complete: found {n} CID(s)',
    'popup.toastRescanFail': 'Cannot scan this page (for file:// pages enable file URL access in extension settings)',
    'popup.toastNoProbeTarget': 'No CIDs available to probe',
    'popup.toastProbing': 'Probing metadata for {n} item(s)…',
    'popup.toastProbeLockedSome': 'Probed {ok} item(s); vault locked — unlock to continue',
    'popup.toastProbeLockedNone': 'Please unlock your vault passphrase first',
    'popup.toastProbeDone': 'Probe finished ({ok}/{total} succeeded)',
    'popup.sourceGatewayName': 'GATEWAY',
    'popup.toastUnlocked': 'Vault unlocked',
    'popup.toastLocked': 'Gateway vault locked',
    'popup.toastLangSwitched': 'Switched to English',

    // Options
    'opt.pageTitle': 'CidDock — Gateway Vault',
    'opt.heading': 'Gateway & Security Vault',
    'opt.subheading': 'Configure your dedicated IPFS gateway and token. Kept isolated from web pages and browser download history.',
    'opt.sec1Title': 'Single-Origin Host Permission',
    'opt.sec1Desc': 'Least-privilege scope: your token is never sent to any site other than your configured gateway.',
    'opt.sec2Title': 'Zero Tokens in Download History',
    'opt.sec2Desc': 'Auth secrets travel only in HTTP headers — copying links from Ctrl+J never exposes your token.',
    'opt.sec3Title': 'Sandbox Isolation · Optional Passphrase',
    'opt.sec3Desc': 'Stored in extension sandbox by default; enable a master passphrase for PBKDF2 + AES-256-GCM encryption with zero key material on disk.',
    'opt.importKicker': 'QUICK IMPORT · Have a full gateway URL with a token?',
    'opt.importToggle': 'Auto-split from full URL',
    'opt.importPlaceholder': 'Paste e.g. https://xxx.mypinata.cloud/ipfs/bafy...?pinataGatewayToken=...',
    'opt.importApply': 'Parse & Fill',
    'opt.gwNameLabel': 'Gateway Name',
    'opt.gwNamePlaceholder': 'e.g. My Pinata Gateway',
    'opt.gwNameDefault': 'My Pinata Gateway',
    'opt.gwUrlLabel': 'Gateway Base URL',
    'opt.gwUrlHint': 'On save, the browser will prompt to allow access only to this single gateway domain.',
    'opt.authModeLabel': 'Auth Protocol',
    'opt.authPinata': 'Pinata Header (Recommended · x-pinata-gateway-token)',
    'opt.authBearer': 'Bearer Token (Authorization: Bearer)',
    'opt.authCustom': 'Custom HTTP Header',
    'opt.authNone': 'Public Gateway (No token)',
    'opt.customHeaderLabel': 'Custom Header Name',
    'opt.tokenLabel': 'Gateway Token / Secret',
    'opt.tokenPlaceholder': 'Paste your gateway token (leave blank to keep existing token)',
    'opt.tokenChipUnset': 'No token set',
    'opt.tokenChipPassphrase': 'Passphrase Encrypted (PBKDF2)',
    'opt.tokenChipSandbox': 'Extension Storage Isolation',
    'opt.passphraseTitle': 'Enable master passphrase encryption (PBKDF2 600k + AES-256-GCM, recommended for shared devices)',
    'opt.passphraseHint': 'Unchecked: isolated in extension storage (inaccessible to web pages, stays ready across restarts, but not encrypted against local disk access). Checked: key never touches disk and requires unlocking once per browser restart.',
    'opt.passphraseLabel': 'Master Passphrase (min. 6 characters)',
    'opt.passphrasePlaceholder': 'Enter passphrase to encrypt the vault',
    'opt.testBtn': 'Test Connection',
    'opt.clearTokenBtn': 'Clear Saved Token',
    'opt.saveBtn': 'Grant Origin & Save →',
    'opt.msgInvalidLink': 'Could not parse link — please paste a full https:// gateway URL.',
    'opt.msgImportWithToken': 'Split gateway host & token — click "Test Connection" or "Grant Origin & Save →".',
    'opt.msgImportHostOnly': 'Extracted gateway host (no token parameter found in URL).',
    'opt.msgPermDenied': 'Access to {origin} was denied. The extension cannot reach this gateway.',
    'opt.msgSavedPassphrase': 'Granted {origin} only. Token encrypted at rest with PBKDF2 + AES-256-GCM master passphrase.',
    'opt.msgSavedSandbox': 'Granted {origin} only. Token saved in extension-isolated storage (enable passphrase above for encryption at rest).',
    'opt.msgTesting': 'Sending lightweight header probe to gateway…',
    'opt.msgTestPermDenied': 'Permission for {origin} was not granted. Cannot test connection.',
    'opt.confirmClearToken': 'Permanently clear the saved gateway token? You will need to re-enter it to download from a private gateway.',
    'opt.msgTokenCleared': 'Saved gateway token cleared.',
    'err.VAULT_LOCKED': 'Vault is locked — enter passphrase to unlock',
    'err.ERR_GATEWAY_UNCONFIGURED': 'Please configure your IPFS gateway URL in Settings first',
    'err.ERR_HOST_PERMISSION_MISSING': 'Host permission not granted for {origin}. Save settings to grant access.',
    'err.ERR_TOKEN_MISSING': 'No gateway token configured. Please enter your token in Settings.',
    'err.ERR_GATEWAY_AUTH_FAILED': 'Gateway rejected credentials (HTTP {status}). Check your token.',
    'err.ERR_CROSS_ORIGIN_REDIRECT': 'Blocked: gateway attempted a cross-origin redirect (prevented token leak)',
    'err.ERR_OPAQUE_REDIRECT': 'Blocked: gateway returned an unverifiable redirect target',
    'err.ERR_REDIRECT_LIMIT': 'Exceeded maximum same-origin redirects ({max})',
    'err.ERR_REDIRECT_NO_LOCATION': 'Gateway returned a redirect without a Location header',
    'err.ERR_INVALID_CID': 'Invalid IPFS CID',
    'err.ERR_INVALID_IPNS': 'Invalid IPNS key',
    'err.ERR_IPNS_RESOLVE_FAILED': 'IPNS routing resolution failed (HTTP {status})',
    'err.ERR_IPNS_NO_CID': 'No valid /ipfs/ CID found in IPNS record',
    'err.ERR_IPNS_TIMEOUT': 'IPNS routing resolution timed out (15s)',
    'err.ERR_DNR_UNAVAILABLE': 'Browser lacks declarativeNetRequest session rules; refused unsafe header fallback'
  }
};

export function detectDefaultLang() {
  const nav = (typeof navigator !== 'undefined' && navigator.language ? navigator.language : 'en').toLowerCase();
  return nav.startsWith('zh') ? 'zh' : 'en';
}

let currentLang = detectDefaultLang();

export function getLang() {
  return currentLang;
}

export function setLang(lang) {
  currentLang = VALID_LANGS.includes(lang) ? lang : detectDefaultLang();
  if (typeof document !== 'undefined') {
    document.documentElement.lang = currentLang === 'zh' ? 'zh-CN' : 'en';
  }
  return currentLang;
}

export async function initLang() {
  try {
    const res = await chrome.storage.local.get(LANG_KEY);
    if (VALID_LANGS.includes(res[LANG_KEY])) {
      setLang(res[LANG_KEY]);
      return currentLang;
    }
  } catch {}
  return setLang(detectDefaultLang());
}

export async function persistLang(lang) {
  const applied = setLang(lang);
  try {
    await chrome.storage.local.set({ [LANG_KEY]: applied });
  } catch {}
  return applied;
}

export function t(key, params) {
  const dict = MESSAGES[currentLang] || MESSAGES.en;
  let str = dict[key] ?? MESSAGES.en[key] ?? key;
  if (params) {
    str = str.replace(/\{(\w+)\}/g, (_, k) => (params[k] !== undefined ? String(params[k]) : `{${k}}`));
  }
  return str;
}

export function applyDom(root = document) {
  root.querySelectorAll('[data-i18n]').forEach((el) => {
    el.textContent = t(el.dataset.i18n);
  });
  root.querySelectorAll('[data-i18n-placeholder]').forEach((el) => {
    el.setAttribute('placeholder', t(el.dataset.i18nPlaceholder));
  });
  root.querySelectorAll('[data-i18n-title]').forEach((el) => {
    el.setAttribute('title', t(el.dataset.i18nTitle));
  });
  const toggleBtn = root.getElementById ? root.getElementById('langToggleBtn') : null;
  if (toggleBtn) {
    toggleBtn.textContent = t('lang.toggleText');
    toggleBtn.title = t('lang.toggleTitle');
  }
}
