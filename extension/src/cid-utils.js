// Shared CID validation, filename sanitization, and magic-byte sniffing utilities.

const CID_V0_RE = /^Qm[1-9A-HJ-NP-Za-km-z]{44}$/;
const CID_V1_RE = /^(b[a-z2-7]{50,120}|k[0-9a-z]{50,120}|z[1-9A-HJ-NP-Za-km-z]{46,120})$/;
const IPNS_KEY_RE = /^k[0-9a-z]{50,120}$/;

export function isValidCid(cid) {
  if (!cid || typeof cid !== 'string') return false;
  const s = cid.trim();
  return CID_V0_RE.test(s) || CID_V1_RE.test(s);
}

export function isValidIpnsKey(key) {
  if (!key || typeof key !== 'string') return false;
  return IPNS_KEY_RE.test(key.trim());
}

export function decodeUriRepeated(raw, maxRounds = 3) {
  let cur = String(raw || '');
  for (let i = 0; i < maxRounds; i++) {
    if (!cur.includes('%')) break;
    try {
      const next = decodeURIComponent(cur);
      if (next === cur) break;
      cur = next;
    } catch {
      break;
    }
  }
  return cur;
}

export function sanitizeFilename(name) {
  if (!name || typeof name !== 'string') return '';
  let cleaned = name
    .trim()
    .replace(/\.\.+/g, '.')
    // eslint-disable-next-line no-control-regex
    .replace(/[\\/:*?"<>|\x00-\x1f\x7f]+/g, '_')
    .replace(/^[.\s]+|[.\s]+$/g, '');
  // Windows 保留设备名（CON、NUL、COM1 等）会导致 chrome.downloads 报 Invalid filename
  if (/^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)/i.test(cleaned)) cleaned = '_' + cleaned;
  const maxLen = 160;
  if (cleaned.length <= maxLen) return cleaned;
  const lastDot = cleaned.lastIndexOf('.');
  if (lastDot > 0 && cleaned.length - lastDot <= 16) {
    const ext = cleaned.slice(lastDot);
    const stemMax = maxLen - ext.length;
    if (stemMax > 0) return cleaned.slice(0, stemMax).replace(/[.\s]+$/, '') + ext;
  }
  return cleaned.slice(0, maxLen);
}

export function parseGatewayFullLink(raw) {
  const text = String(raw || '').trim();
  if (!text) return null;
  let url;
  try {
    url = new URL(/^https?:\/\//i.test(text) ? text : `https://${text}`);
  } catch {
    return null;
  }
  if (url.protocol !== 'https:' && url.protocol !== 'http:') return null;
  const baseUrl = `${url.protocol}//${url.host}`;
  const pinataToken = url.searchParams.get('pinataGatewayToken');
  const genericToken = url.searchParams.get('token') || url.searchParams.get('access_token');
  const token = (pinataToken || genericToken || '').trim();
  let authMode = 'None';
  if (pinataToken) authMode = 'PinataHeader';
  else if (genericToken) authMode = 'BearerHeader';
  else if (url.hostname.toLowerCase().includes('mypinata.cloud')) authMode = 'PinataHeader';
  return { baseUrl, token, authMode };
}

export function normalizeGatewayUrl(raw) {
  let url = (raw || '').trim();
  if (!url) return '';
  if (!/^https?:\/\//i.test(url)) url = 'https://' + url;
  url = url.replace(/\/+$/, '');
  if (/\/ipfs$/i.test(url)) url = url.slice(0, -5);
  return url;
}

export function gatewayOriginPattern(baseUrl) {
  const normalized = normalizeGatewayUrl(baseUrl);
  if (!normalized) return '';
  const u = new URL(normalized);
  return `${u.protocol}//${u.host}/*`;
}

function isUnsafePathSegment(seg) {
  if (seg === '.' || seg === '..') return true;
  if (seg.includes('/') || seg.includes('\\') || seg.includes('\0')) return true;
  // eslint-disable-next-line no-control-regex
  if (/[\x00-\x1f\x7f]/.test(seg)) return true;
  return false;
}

export function encodeSubPath(subPath) {
  if (!subPath || typeof subPath !== 'string') return '';
  const trimmed = subPath.trim();
  if (!trimmed || trimmed === '/') return '';
  // eslint-disable-next-line no-control-regex
  if (trimmed.includes('\\') || /[\x00-\x1f\x7f]/.test(trimmed)) {
    throw new Error('非法的子路径：检测到非法字符，已拒绝请求');
  }

  const rawSegments = trimmed.split('/').filter((s) => s.length > 0);
  if (!rawSegments.length) return '';

  const encoded = [];
  for (const rawSeg of rawSegments) {
    const repeated = decodeUriRepeated(rawSeg);
    if (isUnsafePathSegment(rawSeg) || isUnsafePathSegment(repeated)) {
      throw new Error('非法的子路径：检测到路径穿越（..），已拒绝请求');
    }

    let logical = rawSeg;
    if (rawSeg.includes('%')) {
      try {
        const once = decodeURIComponent(rawSeg);
        if (isUnsafePathSegment(once)) {
          throw new Error('非法的子路径：检测到路径穿越（..），已拒绝请求');
        }
        logical = once;
      } catch (err) {
        if (err instanceof Error && err.message.startsWith('非法的子路径')) throw err;
        logical = rawSeg;
      }
    }
    encoded.push(encodeURIComponent(logical));
  }

  return '/' + encoded.join('/');
}

export function makeCleanUrl(baseUrl, cid, subPath = '') {
  const normalized = normalizeGatewayUrl(baseUrl);
  if (!normalized) throw new Error('无效的网关地址');
  const cleanCid = String(cid || '').trim();
  if (!isValidCid(cleanCid)) throw new Error('无效的 CID');
  const suffix = encodeSubPath(subPath);
  return `${normalized}/ipfs/${encodeURIComponent(cleanCid)}${suffix}`;
}

export function isLoopbackHost(hostname) {
  const h = String(hostname || '').toLowerCase();
  return h === 'localhost' || h === '127.0.0.1' || h === '::1' || h === '[::1]';
}

export function assertSecureGatewayTransport(baseUrl, authMode = 'PinataHeader') {
  const normalized = normalizeGatewayUrl(baseUrl);
  if (!normalized) throw new Error('无效的网关地址');
  let u;
  try {
    u = new URL(normalized);
  } catch {
    throw new Error('无效的网关地址格式');
  }
  if (u.protocol !== 'https:' && u.protocol !== 'http:') {
    throw new Error('网关地址仅支持 https:// 或本地 http://');
  }
  if (authMode !== 'None' && u.protocol === 'http:' && !isLoopbackHost(u.hostname)) {
    throw new Error('安全拦截：含密钥鉴权的专属网关必须使用 HTTPS（仅 localhost / 127.0.0.1 允许 HTTP 本地调试）');
  }
  return normalized;
}

export function scrubSecrets(text, tokens = []) {
  let out = String(text ?? '');
  if (!out) return '';
  for (const raw of tokens) {
    const t = typeof raw === 'string' ? raw.trim() : '';
    if (!t) continue;
    out = out.split(t).join('***');
    const enc = encodeURIComponent(t);
    if (enc && enc !== t) out = out.split(enc).join('***');
  }
  // Fallback structural redaction for rotated/deleted tokens
  out = out.replace(/(pinataGatewayToken=)([^&\s"']+)/gi, '$1***');
  out = out.replace(/(Authorization\s*:\s*Bearer\s+)([^\s"']+)/gi, '$1***');
  out = out.replace(/(x-pinata-gateway-token\s*:\s*)([^\s"']+)/gi, '$1***');
  return out;
}

export function extensionFromMime(contentType) {
  if (!contentType) return '';
  const mime = contentType.split(';')[0].trim().toLowerCase();
  const map = {
    'video/mp4': '.mp4',
    'video/webm': '.webm',
    'video/x-matroska': '.mkv',
    'video/quicktime': '.mov',
    'video/x-msvideo': '.avi',
    'audio/mpeg': '.mp3',
    'audio/flac': '.flac',
    'audio/wav': '.wav',
    'audio/ogg': '.ogg',
    'image/png': '.png',
    'image/jpeg': '.jpg',
    'image/webp': '.webp',
    'image/gif': '.gif',
    'image/svg+xml': '.svg',
    'application/pdf': '.pdf',
    'application/zip': '.zip',
    'application/x-7z-compressed': '.7z',
    'application/vnd.rar': '.rar',
    'application/gzip': '.gz',
    'application/json': '.json',
    'text/plain': '.txt',
    'text/markdown': '.md'
  };
  return map[mime] || '';
}

export function sniffExtensionFromBytes(bytes) {
  if (!bytes || bytes.length < 4) return '';
  const ascii = (start, len) =>
    String.fromCharCode(...bytes.slice(start, Math.min(bytes.length, start + len)));

  if (bytes.length >= 12 && ascii(4, 4) === 'ftyp') {
    const brand = ascii(8, 4).toLowerCase();
    if (brand === 'qt  ') return '.mov';
    if (brand.startsWith('3gp')) return '.3gp';
    if (brand.startsWith('m4v')) return '.m4v';
    if (brand.startsWith('m4a')) return '.m4a';
    if (brand.startsWith('avif')) return '.avif';
    return '.mp4';
  }
  if (bytes[0] === 0x1a && bytes[1] === 0x45 && bytes[2] === 0xdf && bytes[3] === 0xa3) {
    const headText = ascii(0, bytes.length).toLowerCase();
    return headText.includes('webm') ? '.webm' : '.mkv';
  }
  if (bytes.length >= 12 && ascii(0, 4) === 'RIFF') {
    const kind = ascii(8, 4);
    if (kind === 'AVI ') return '.avi';
    if (kind === 'WAVE') return '.wav';
    if (kind === 'WEBP') return '.webp';
  }
  if (ascii(0, 3) === 'FLV') return '.flv';
  if (ascii(0, 4) === 'fLaC') return '.flac';
  if (ascii(0, 4) === 'OggS') return '.ogg';
  if (ascii(0, 3) === 'ID3' || (bytes[0] === 0xff && (bytes[1] & 0xe0) === 0xe0)) return '.mp3';
  if (bytes.length >= 5 && ascii(0, 5) === '%PDF-') return '.pdf';
  if (bytes.length >= 8 && bytes[0] === 0x89 && bytes[1] === 0x50 && bytes[2] === 0x4e && bytes[3] === 0x47) return '.png';
  if (bytes[0] === 0xff && bytes[1] === 0xd8 && bytes[2] === 0xff) return '.jpg';
  if (bytes.length >= 6 && ascii(0, 4) === 'GIF8') return '.gif';
  if (bytes.length >= 6 && bytes[0] === 0x37 && bytes[1] === 0x7a && bytes[2] === 0xbc && bytes[3] === 0xaf) return '.7z';
  if (ascii(0, 4) === 'Rar!') return '.rar';
  if (bytes[0] === 0x1f && bytes[1] === 0x8b) return '.gz';
  if (bytes[0] === 0x50 && bytes[1] === 0x4b && (bytes[2] === 0x03 || bytes[2] === 0x05 || bytes[2] === 0x07)) return '.zip';
  return '';
}

export function extractDispositionFilename(header) {
  if (!header) return '';
  let m = header.match(/filename\*\s*=\s*UTF-8''([^;]+)/i);
  if (!m) m = header.match(/filename\s*=\s*"([^"]+)"/i) || header.match(/filename\s*=\s*([^;]+)/i);
  if (!m) return '';
  try {
    return sanitizeFilename(decodeURIComponent(m[1].trim().replace(/^"|"$/g, '')));
  } catch {
    return sanitizeFilename(m[1].trim().replace(/^"|"$/g, ''));
  }
}

export function hasExtension(filename) {
  return /\.[a-z0-9]{1,8}$/i.test((filename || '').trim());
}

export function fmtBytes(bytes) {
  if (!bytes || bytes <= 0) return '';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let v = bytes;
  let i = 0;
  while (v >= 1024 && i < units.length - 1) {
    v /= 1024;
    i++;
  }
  return i === 0 ? `${Math.round(v)} B` : `${v.toFixed(1)} ${units[i]}`;
}

export function shortCid(cid) {
  if (!cid || cid.length <= 18) return cid || '';
  return `${cid.slice(0, 10)}…${cid.slice(-6)}`;
}

/**
 * 判定网关连通性测试结果（background.js 与单元测试共用）。
 * HTTP 404 不能证明鉴权生效：部分网关对未授权请求或探测路径同样返回 404，
 * 因此认证模式下返回 { needAnonymousProbe: true }，由调用方补发一次匿名 HEAD 后再判定。
 */
export function classifyGatewayProbe({ status, ok = false, hasCredentials = false, anonymousStatus = null, latencyMs = 0 }) {
  if (status === 401 || status === 403) {
    return { success: false, message: `网关可达，但密钥认证未通过（HTTP ${status}）` };
  }
  if (ok) {
    return { success: true, message: `专属网关连接正常，Header 鉴权已就绪（${latencyMs} ms）` };
  }
  if (status !== 404) {
    return { success: false, message: `网关返回状态 HTTP ${status}（${latencyMs} ms）` };
  }
  if (anonymousStatus === null) {
    if (!hasCredentials) {
      return { success: true, message: `专属网关连接正常且允许匿名访问（HTTP 404 探针，${latencyMs} ms）` };
    }
    return { needAnonymousProbe: true };
  }
  if (anonymousStatus === 401 || anonymousStatus === 403) {
    return { success: true, message: `专属网关连接正常，Header 鉴权已生效（匿名请求被拒绝 HTTP ${anonymousStatus}；${latencyMs} ms）` };
  }
  if (anonymousStatus >= 200 && anonymousStatus < 400) {
    return { success: false, message: `网关未启用鉴权：未携带 Token 的请求也返回 HTTP ${anonymousStatus}，无法确认密钥已生效` };
  }
  return { success: false, message: `网关可达，但未携带 Token 的探针返回 HTTP ${anonymousStatus}，无法确认密钥是否生效（${latencyMs} ms）` };
}
