// On-demand page scanner executed only when the user opens the CidDock popup (activeTab + scripting).
// Security: Zero persistent injection, zero global state pollution, never touches any gateway token.

(() => {
  const CID_V0_RE = /^Qm[1-9A-HJ-NP-Za-km-z]{44}$/;
  const CID_V1_RE = /^(b[a-z2-7]{50,120}|k[0-9a-z]{50,120}|z[1-9A-HJ-NP-Za-km-z]{46,120})$/;
  const IPNS_KEY_RE = /^k[0-9a-z]{50,120}$/;

  const IPFS_PATH_RE = /(?:https?:\/\/[^/\s"']+)?\/(ipfs|ipns)\/([A-Za-z0-9]+)(\/[^?#\s"']*)?(?:\?([^#\s"']*))?/gi;
  const IPFS_SCHEME_RE = /(ipfs|ipns):\/\/([A-Za-z0-9]+)(\/[^?#\s"']*)?(?:\?([^#\s"']*))?/gi;
  const SUBDOMAIN_RE = /https?:\/\/([a-z0-9]{46,120})\.(ipfs|ipns)\.[^/\s"']+(\/[^?#\s"']*)?(?:\?([^#\s"']*))?/gi;
  const BARE_CID_SRC = '(?<![A-Za-z0-9])(Qm[1-9A-HJ-NP-Za-km-z]{44}|b[a-z2-7]{50,120}|k[0-9a-z]{50,120})(?![A-Za-z0-9])';
  // Separate RegExp instances for exec loop vs replace to guarantee zero shared lastIndex re-entrancy.
  const BARE_CID_RE = new RegExp(BARE_CID_SRC, 'g');
  const BARE_CID_STRIP_RE = new RegExp(BARE_CID_SRC, 'g');

  const NOISE_LABELS = new Set([
    'download', '下载', '点击下载', '立即下载', '获取', '打开', '查看', '预览',
    'link', 'ipfs', 'ipns', 'cid', 'copy', '复制', '链接', '源文件', '直链', 'open', 'view'
  ]);

  function isValidCid(cid) {
    return Boolean(cid && (CID_V0_RE.test(cid) || CID_V1_RE.test(cid)));
  }

  function isValidIpnsKey(key) {
    return Boolean(key && IPNS_KEY_RE.test(key));
  }

  function decodeRepeated(str) {
    let cur = String(str || '');
    for (let i = 0; i < 3; i++) {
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

  function sanitizeName(raw) {
    if (!raw) return '';
    let s = decodeRepeated(raw).replace(/\s+/g, ' ').trim();
    s = s.replace(BARE_CID_STRIP_RE, '').replace(/(?:ipfs|ipns):\/\/\S+/gi, '').replace(/https?:\/\/\S+/gi, '').trim();
    s = s.replace(/^[:：\-–—|•·\[\]()（）\s]+|[:：\-–—|•·\[\]()（）\s]+$/g, '').trim();
    if (!s || s.length < 2) return '';
    if (NOISE_LABELS.has(s.toLowerCase())) return '';
    // eslint-disable-next-line no-control-regex
    s = s.replace(/\.\.+/g, '.').replace(/[\\/:*?"<>|\x00-\x1f\x7f]+/g, '_').replace(/^[.\s]+|[.\s]+$/g, '').trim();
    if (/^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)/i.test(s)) s = '_' + s;
    return s.slice(0, 120);
  }

  function queryFilename(query) {
    if (!query) return '';
    const params = new URLSearchParams(query);
    const v = params.get('filename') || params.get('name');
    return v ? sanitizeName(v) : '';
  }

  function pathFilename(subPath) {
    if (!subPath || subPath === '/') return '';
    const parts = subPath.split('/').filter(Boolean);
    if (parts.length === 0) return '';
    return sanitizeName(parts[parts.length - 1]);
  }

  function inferNameFromElement(el) {
    if (!el || el.nodeType !== Node.ELEMENT_NODE) return { name: '', source: '' };

    const dl = el.getAttribute?.('download');
    if (dl) {
      const clean = sanitizeName(dl);
      if (clean) return { name: clean, source: '下载属性' };
    }

    for (const candidate of [el.textContent, el.getAttribute?.('title'), el.getAttribute?.('aria-label'), el.getAttribute?.('alt')]) {
      const clean = sanitizeName(candidate);
      if (clean && clean.length <= 90) return { name: clean, source: '链接文案' };
    }

    const tr = el.closest?.('tr');
    if (tr) {
      const cells = tr.querySelectorAll('td, th');
      for (const cell of cells) {
        if (cell.contains(el)) continue;
        const clean = sanitizeName(cell.textContent);
        if (clean) return { name: clean, source: '表格标题' };
      }
    }

    const container = el.closest?.('li, article, section, .card, .item, .file-item, .resource, [data-title], [data-name], div');
    if (container) {
      const dataTitle = sanitizeName(container.getAttribute?.('data-title') || container.getAttribute?.('data-name'));
      if (dataTitle) return { name: dataTitle, source: '页面标题' };

      const heading = container.querySelector('h1, h2, h3, h4, h5, h6, .title, .name, .filename, strong, b');
      if (heading && !heading.contains(el)) {
        const clean = sanitizeName(heading.textContent);
        if (clean) return { name: clean, source: '页面标题' };
      }

      const prev = el.previousElementSibling;
      if (prev) {
        const clean = sanitizeName(prev.textContent);
        if (clean && clean.length <= 80) return { name: clean, source: '邻近标题' };
      }
    }

    return { name: '', source: '' };
  }

  function extractFromString(str, el, map) {
    if (!str || typeof str !== 'string') return;

    const record = (id, subPath, query, kind, isIpnsFlag) => {
      // Respect explicit /ipfs/ vs /ipns/ namespace: do NOT force /ipfs/k... into IPNS.
      const isIpns = Boolean(isIpnsFlag);
      if (isIpns ? !isValidIpnsKey(id) : !isValidCid(id)) return;

      const normSub = subPath && subPath !== '/' ? subPath.replace(/\/+$/, '') : '';
      if (normSub) {
        const segs = normSub.split('/').filter(Boolean);
        if (normSub.includes('\\') || segs.some((seg) => {
          const dec = decodeRepeated(seg);
          return seg === '.' || seg === '..' || dec === '.' || dec === '..' || dec.includes('/') || dec.includes('\\') || dec.includes('\0');
        })) {
          return;
        }
      }
      const key = `${isIpns ? 'ipns' : 'ipfs'}:${id}${normSub}`;

      let inferredName = queryFilename(query) || pathFilename(normSub);
      let source = inferredName ? (isIpns ? 'IPNS 路径' : '链接路径') : '';

      if (!inferredName && el) {
        const domHint = inferNameFromElement(el);
        inferredName = domHint.name;
        source = domHint.source;
      }

      const existing = map.get(key);
      if (!existing) {
        map.set(key, {
          key,
          cid: id,
          isIpns,
          subPath: normSub,
          name: inferredName || id,
          hasReadableName: Boolean(inferredName),
          nameSource: source || (isIpns ? 'IPNS 动态名' : (kind === 'bare' ? '裸 CID' : 'IPFS 链接'))
        });
      } else if (!existing.hasReadableName && inferredName) {
        existing.name = inferredName;
        existing.hasReadableName = true;
        existing.nameSource = source;
      }
    };

    let matchedStructured = false;
    for (const re of [IPFS_PATH_RE, IPFS_SCHEME_RE]) {
      re.lastIndex = 0;
      let m;
      while ((m = re.exec(str)) !== null) {
        record(m[2], m[3] || '', m[4] || '', 'link', m[1].toLowerCase() === 'ipns');
        matchedStructured = true;
      }
    }

    SUBDOMAIN_RE.lastIndex = 0;
    let sm;
    while ((sm = SUBDOMAIN_RE.exec(str)) !== null) {
      record(sm[1], sm[3] || '', sm[4] || '', 'link', sm[2].toLowerCase() === 'ipns');
      matchedStructured = true;
    }

    if (!matchedStructured) {
      BARE_CID_RE.lastIndex = 0;
      let m;
      while ((m = BARE_CID_RE.exec(str)) !== null) {
        record(m[1], '', '', 'bare', isValidIpnsKey(m[1]));
      }
    }
  }

  function scanKuboDirectoryListing(map) {
    const grid = document.querySelector('#main .grid.dir, main .grid.dir, .grid.dir');
    if (!grid) return false;

    const hashLinks = grid.querySelectorAll('a.ipfs-hash[href*="/ipfs/"], a.ipfs-hash[href*="/ipns/"]');
    if (!hashLinks.length) return false;

    hashLinks.forEach((hashEl) => {
      const href = hashEl.getAttribute('href') || '';
      const m = href.match(/\/(ipfs|ipns)\/([A-Za-z0-9]+)(?:\?([^#]*))?/i);
      if (!m) return;

      const isIpns = m[1].toLowerCase() === 'ipns';
      const id = m[2];
      if (isIpns ? !isValidIpnsKey(id) : !isValidCid(id)) return;

      const hashCell = hashEl.closest('.grid.dir > div');
      const nameCell = hashCell?.previousElementSibling;
      const sizeCell = hashCell?.nextElementSibling;

      const nameLink = nameCell?.querySelector('a');
      const rawLabel = (nameLink?.textContent || '').trim();
      if (rawLabel === '..') return;

      let displayName = sanitizeName(rawLabel) || queryFilename(m[3] || '');
      if (!displayName && nameLink) {
        const nameHref = nameLink.getAttribute('href') || '';
        const segs = nameHref.split('?')[0].split('/').filter(Boolean);
        if (segs.length) displayName = sanitizeName(segs[segs.length - 1]);
      }

      const rawSizeText = (sizeCell?.textContent || '').replace(/\u00a0/g, ' ').trim();
      const key = `${isIpns ? 'ipns' : 'ipfs'}:${id}`;
      if (!map.has(key)) {
        map.set(key, {
          key,
          cid: id,
          isIpns,
          subPath: '',
          name: displayName || id,
          hasReadableName: Boolean(displayName),
          nameSource: 'IPFS 目录项',
          displaySize: /^\d+(\.\d+)?\s*(B|KB|MB|GB|TB|KiB|MiB|GiB|TiB)$/i.test(rawSizeText) ? rawSizeText : ''
        });
      }
    });

    return map.size > 0;
  }

  function scanPage() {
    const map = new Map();

    // 0. High-precision parser for standard Kubo IPFS directory listings
    if (scanKuboDirectoryListing(map)) {
      return Array.from(map.values());
    }

    // 1. Scan link/media/data-* attributes
    const attrSelectors = 'a[href], video[src], audio[src], source[src], img[src], iframe[src], [data-cid], [data-ipfs], [data-href], [data-url]';
    document.querySelectorAll(attrSelectors).forEach((el) => {
      if ((el.textContent || '').trim() === '..') return;
      for (const attr of ['href', 'src', 'data-cid', 'data-ipfs', 'data-href', 'data-url']) {
        const val = el.getAttribute(attr);
        if (val) extractFromString(val, el, map);
      }
    });

    // 2. Scan visible text nodes for bare CIDs or text URLs
    if (document.body) {
      const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, {
        acceptNode(node) {
          const parent = node.parentElement;
          if (!parent) return NodeFilter.FILTER_REJECT;
          const tag = parent.tagName;
          if (tag === 'SCRIPT' || tag === 'STYLE' || tag === 'NOSCRIPT' || tag === 'TEXTAREA') {
            return NodeFilter.FILTER_REJECT;
          }
          const txt = node.nodeValue;
          if (!txt || txt.length < 44) return NodeFilter.FILTER_SKIP;
          if (!txt.includes('Qm') && !txt.includes('baf') && !txt.includes('baga') && !txt.includes('k51') && !txt.includes('/ipfs/') && !txt.includes('ipfs://') && !txt.includes('/ipns/') && !txt.includes('ipns://')) {
            return NodeFilter.FILTER_SKIP;
          }
          return NodeFilter.FILTER_ACCEPT;
        }
      });

      let node;
      let visited = 0;
      while ((node = walker.nextNode()) && visited < 4000) {
        visited++;
        extractFromString(node.nodeValue, node.parentElement, map);
      }
    }

    return Array.from(map.values());
  }

  return {
    items: scanPage(),
    pageTitle: document.title || ''
  };
})();
