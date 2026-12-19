import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const contentScriptSource = fs.readFileSync(path.resolve(__dirname, '../src/content.js'), 'utf8');

const CID_V0 = 'QmR7GSQM93Cx5eAg6a6yRzNde1FQv7uL6X1o4k7zrJa3LX';
const CID_V1 = 'bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi';
const CID_V1_BARE = 'bafkreihdwdcefgh4dqkjv67uzcmw7ojee6xedzdetojuzjevtenxquvyku';
const IPNS_KEY = 'k51qzi5uqu5dlvj2baxnqndepeb86cbk3ng7n3i46uzyxzyqj2xjonzllnv0v8';

function runContentScanner(mockDocument) {
  const sandbox = {
    document: mockDocument,
    Node: { ELEMENT_NODE: 1 },
    NodeFilter: { SHOW_TEXT: 4, FILTER_REJECT: 2, FILTER_SKIP: 3, FILTER_ACCEPT: 1 },
    URLSearchParams
  };
  return vm.runInNewContext(contentScriptSource, sandbox);
}

function makeEl({ tagName = 'A', attrs = {}, textContent = '', tr = null, container = null, prev = null } = {}) {
  return {
    nodeType: 1,
    tagName,
    textContent,
    previousElementSibling: prev,
    getAttribute: (k) => (k in attrs ? attrs[k] : null),
    contains: (other) => other === this,
    closest: (sel) => {
      if (sel === 'tr') return tr;
      if (sel.includes('div')) return container;
      return null;
    }
  };
}

describe('content.js on-demand extractor', () => {
  test('extracts /ipfs/, ipfs://, /ipns/, subdomain gateway, and bare CIDs from DOM', () => {
    const rowTitleCell = { textContent: 'IPFS 白皮书原版文档.pdf', contains: () => false };
    const rowLinkEl = makeEl({
      tagName: 'A',
      attrs: { href: `https://ipfs.io/ipfs/${CID_V1}/video/aurora_4k_demo.mp4` },
      textContent: '点击下载'
    });
    const schemeEl = makeEl({
      tagName: 'A',
      attrs: { href: `ipfs://${CID_V0}?filename=design-kit-v2.zip` },
      textContent: '获取直链'
    });
    const ipnsEl = makeEl({
      tagName: 'A',
      attrs: { href: `https://dweb.link/ipns/${IPNS_KEY}/release/notes.md` },
      textContent: '下载'
    });
    const subdomainEl = makeEl({
      tagName: 'A',
      attrs: { href: `https://${CID_V1}.ipfs.dweb.link/pics/cover.png` },
      textContent: '预览'
    });
    const bareParent = makeEl({
      tagName: 'CODE',
      textContent: CID_V1_BARE,
      tr: { querySelectorAll: () => [rowTitleCell] }
    });
    const textNodes = [{ nodeValue: CID_V1_BARE, parentElement: bareParent }];
    let cursor = 0;

    const mockDoc = {
      title: 'Test Page',
      body: {},
      querySelector: () => null,
      querySelectorAll: () => [rowLinkEl, schemeEl, ipnsEl, subdomainEl],
      createTreeWalker: (_root, _what, filter) => ({
        nextNode() {
          while (cursor < textNodes.length) {
            const n = textNodes[cursor++];
            if (filter.acceptNode(n) === 1) return n;
          }
          return null;
        }
      })
    };

    const res = runContentScanner(mockDoc);
    expect(res.pageTitle).toBe('Test Page');
    expect(res.items.length).toBe(5);
    expect(res.items.find((i) => i.name === 'aurora_4k_demo.mp4')?.cid).toBe(CID_V1);
    expect(res.items.find((i) => i.name === 'design-kit-v2.zip')?.cid).toBe(CID_V0);
    expect(res.items.find((i) => i.cid === IPNS_KEY)?.isIpns).toBe(true);
    expect(res.items.find((i) => i.name === 'cover.png')?.subPath).toBe('/pics/cover.png');
    expect(res.items.find((i) => i.name === 'IPFS 白皮书原版文档.pdf')?.cid).toBe(CID_V1_BARE);
  });

  test('parses Kubo directory listing (.grid.dir) and skips parent ".." entry', () => {
    const parentRowNameCell = { querySelector: () => ({ textContent: '..', getAttribute: () => '/ipfs/parent' }) };
    const parentHashCell = { previousElementSibling: parentRowNameCell, nextElementSibling: { textContent: '-' } };
    const parentHashLink = {
      getAttribute: () => `/ipfs/${CID_V0}`,
      closest: () => parentHashCell
    };

    const fileNameCell = {
      querySelector: () => ({ textContent: 'dataset.tar.gz', getAttribute: () => `/ipfs/${CID_V1}/dataset.tar.gz` })
    };
    const fileHashCell = { previousElementSibling: fileNameCell, nextElementSibling: { textContent: '42.5 MiB' } };
    const fileHashLink = {
      getAttribute: () => `/ipfs/${CID_V1}?filename=dataset.tar.gz`,
      closest: () => fileHashCell
    };

    const mockGrid = {
      querySelectorAll: () => [parentHashLink, fileHashLink]
    };

    const mockDoc = {
      title: 'Index of /ipfs/root',
      body: {},
      querySelector: (sel) => (sel.includes('.grid.dir') ? mockGrid : null),
      querySelectorAll: () => []
    };

    const res = runContentScanner(mockDoc);
    expect(res.items).toHaveLength(1);
    expect(res.items[0]).toMatchObject({
      cid: CID_V1,
      isIpns: false,
      name: 'dataset.tar.gz',
      displaySize: '42.5 MiB',
      nameSource: 'IPFS 目录项'
    });
  });

  test('ignores links containing path traversal subPaths like /../ or /%2e%2e/', () => {
    const evil1 = makeEl({ tagName: 'A', attrs: { href: `https://ipfs.io/ipfs/${CID_V1}/../../etc/passwd` } });
    const evil2 = makeEl({ tagName: 'A', attrs: { href: `https://ipfs.io/ipfs/${CID_V1}/%2e%2e/secret` } });
    const mockDoc = {
      title: 'Evil Page',
      body: null,
      querySelector: () => null,
      querySelectorAll: () => [evil1, evil2]
    };
    const res = runContentScanner(mockDoc);
    expect(res.items).toHaveLength(0);
  });
});
