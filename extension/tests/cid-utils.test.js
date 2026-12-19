import {
  assertSecureGatewayTransport,
  classifyGatewayProbe,
  decodeUriRepeated,
  encodeSubPath,
  extensionFromMime,
  extractDispositionFilename,
  gatewayOriginPattern,
  hasExtension,
  isValidCid,
  isValidIpnsKey,
  makeCleanUrl,
  normalizeGatewayUrl,
  parseGatewayFullLink,
  sanitizeFilename,
  scrubSecrets,
  sniffExtensionFromBytes
} from '../src/cid-utils.js';

const CID_V0 = 'QmR7GSQM93Cx5eAg6a6yRzNde1FQv7uL6X1o4k7zrJa3LX';
const CID_V1 = 'bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi';
const IPNS_KEY = 'k51qzi5uqu5dlvj2baxnqndepeb86cbk3ng7n3i46uzyxzyqj2xjonzllnv0v8';

describe('cid-utils', () => {
  test('validates CIDv0, CIDv1, and IPNS keys', () => {
    expect(isValidCid(CID_V0)).toBe(true);
    expect(isValidCid(CID_V1)).toBe(true);
    expect(isValidCid(IPNS_KEY)).toBe(true);
    expect(isValidCid('QmTooShort')).toBe(false);
    expect(isValidCid('')).toBe(false);
    expect(isValidIpnsKey(IPNS_KEY)).toBe(true);
    expect(isValidIpnsKey(CID_V1)).toBe(false);
  });

  test('makeCleanUrl encodes subPath segment-by-segment without leaking query token', () => {
    const url = makeCleanUrl(
      'https://my-gw.mypinata.cloud/ipfs/',
      CID_V1,
      '/中文目录/aurora 4k #1.mp4'
    );
    expect(url).toBe(
      `https://my-gw.mypinata.cloud/ipfs/${CID_V1}/%E4%B8%AD%E6%96%87%E7%9B%AE%E5%BD%95/aurora%204k%20%231.mp4`
    );

    const alreadyEncoded = makeCleanUrl('my-gw.mypinata.cloud', CID_V0, '/dir/my%20file.pdf');
    expect(alreadyEncoded).toBe(`https://my-gw.mypinata.cloud/ipfs/${CID_V0}/dir/my%20file.pdf`);
  });

  test.each([
    '/../secret',
    '/a/../../etc/passwd',
    '/%2e%2e/secret',
    '/%252e%252e/secret',
    '/./self',
    '/foo\\bar',
    '/bad%5cpath',
    '/null%00byte',
    '/ctrl\x07char'
  ])('encodeSubPath and makeCleanUrl reject traversal/malicious path: %s', (badPath) => {
    expect(() => encodeSubPath(badPath)).toThrow();
    expect(() => makeCleanUrl('https://gw.example', CID_V1, badPath)).toThrow();
  });

  test('sanitizeFilename blocks Windows reserved names and invalid characters', () => {
    expect(sanitizeFilename('CON.txt')).toBe('_CON.txt');
    expect(sanitizeFilename('nul')).toBe('_nul');
    expect(sanitizeFilename('a/b:c*d?e"f<g>h|i')).toBe('a_b_c_d_e_f_g_h_i');
    expect(sanitizeFilename('..hello..world..')).toBe('hello.world');
  });

  test('decodeUriRepeated decodes double-encoded Kubo filenames safely', () => {
    expect(decodeUriRepeated('%25E6%25B5%258B%25E8%25AF%2595.pdf')).toBe('测试.pdf');
  });

  test('scrubSecrets redacts plaintext, URI-encoded, and structural header/query token patterns', () => {
    const tok = 'pinata+tok/123=abc def';
    const msg = `Failed with ${tok} and ${encodeURIComponent(tok)}`;
    const cleaned = scrubSecrets(msg, [tok]);
    expect(cleaned).not.toContain(tok);
    expect(cleaned).not.toContain(encodeURIComponent(tok));
    expect(cleaned).toBe('Failed with *** and ***');

    const rotated = 'url?pinataGatewayToken=old_tok_888 Authorization: Bearer secret_jwt_xyz x-pinata-gateway-token: old_pinata_key';
    const scrubbedRotated = scrubSecrets(rotated, []);
    expect(scrubbedRotated).not.toContain('old_tok_888');
    expect(scrubbedRotated).not.toContain('secret_jwt_xyz');
    expect(scrubbedRotated).not.toContain('old_pinata_key');
  });

  test('assertSecureGatewayTransport blocks remote HTTP when authenticated, allows HTTPS and localhost', () => {
    expect(() => assertSecureGatewayTransport('http://remote.example.com', 'PinataHeader')).toThrow(/HTTPS/);
    expect(assertSecureGatewayTransport('https://remote.example.com', 'PinataHeader')).toBe('https://remote.example.com');
    expect(assertSecureGatewayTransport('http://127.0.0.1:8080', 'PinataHeader')).toBe('http://127.0.0.1:8080');
    expect(assertSecureGatewayTransport('http://localhost:8080', 'BearerHeader')).toBe('http://localhost:8080');
    expect(assertSecureGatewayTransport('http://public.example.com', 'None')).toBe('http://public.example.com');
  });

  test('sniffExtensionFromBytes detects PNG, PDF, MP4, ZIP, WebP', () => {
    expect(sniffExtensionFromBytes(new Uint8Array([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]))).toBe('.png');
    expect(sniffExtensionFromBytes(new TextEncoder().encode('%PDF-1.7'))).toBe('.pdf');
    expect(sniffExtensionFromBytes(new Uint8Array([0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6f, 0x6d]))).toBe('.mp4');
    expect(sniffExtensionFromBytes(new Uint8Array([0x50, 0x4b, 0x03, 0x04]))).toBe('.zip');
    expect(sniffExtensionFromBytes(new TextEncoder().encode('RIFF\0\0\0\0WEBP'))).toBe('.webp');
  });

  test('gatewayOriginPattern, normalizeGatewayUrl, MIME and disposition helpers work', () => {
    expect(normalizeGatewayUrl('gw.example.com/ipfs/')).toBe('https://gw.example.com');
    expect(gatewayOriginPattern('gw.example.com')).toBe('https://gw.example.com/*');
    expect(extensionFromMime('video/mp4; codecs=avc1')).toBe('.mp4');
    expect(extractDispositionFilename("attachment; filename*=UTF-8''hello%20world.pdf")).toBe('hello world.pdf');
    expect(hasExtension('movie.mp4')).toBe(true);
    expect(hasExtension('QmHashOnly')).toBe(false);
  });

  test('sanitizeFilename preserves extension when truncating long names', () => {
    const longName = 'a'.repeat(190) + '.mp4';
    const cleaned = sanitizeFilename(longName);
    expect(cleaned.length).toBeLessThanOrEqual(160);
    expect(cleaned.endsWith('.mp4')).toBe(true);
  });

  test('parseGatewayFullLink splits Pinata gateway URL and query token cleanly', () => {
    const parsed = parseGatewayFullLink('https://demo.mypinata.cloud/ipfs/bafy123?pinataGatewayToken=secret_demo_key');
    expect(parsed).toEqual({
      baseUrl: 'https://demo.mypinata.cloud',
      token: 'secret_demo_key',
      authMode: 'PinataHeader'
    });
    expect(parseGatewayFullLink('https://dweb.link/ipfs/bafy123')).toEqual({
      baseUrl: 'https://dweb.link',
      token: '',
      authMode: 'None'
    });
    expect(parseGatewayFullLink('')).toBeNull();
  });

  test('classifyGatewayProbe never reports success for a bare 404 when a token is configured', () => {
    expect(classifyGatewayProbe({ status: 200, ok: true, hasCredentials: true, latencyMs: 12 })).toMatchObject({ success: true });
    expect(classifyGatewayProbe({ status: 500, ok: false }).success).toBe(false);

    // Anonymous gateway: 404 still means the gateway answered.
    expect(classifyGatewayProbe({ status: 404, ok: false, hasCredentials: false })).toMatchObject({ success: true });

    // Authenticated gateway: bare 404 is inconclusive, an anonymous probe is required.
    expect(classifyGatewayProbe({ status: 404, ok: false, hasCredentials: true })).toMatchObject({ needAnonymousProbe: true });

    const authed = classifyGatewayProbe({ status: 404, ok: false, hasCredentials: true, anonymousStatus: 401 });
    expect(authed.success).toBe(true);
    expect(authed.message).toContain('鉴权已生效');

    const anon404 = classifyGatewayProbe({ status: 404, ok: false, hasCredentials: true, anonymousStatus: 404 });
    expect(anon404.success).toBe(false);
    expect(anon404.message).toContain('无法确认密钥');

    const anon200 = classifyGatewayProbe({ status: 404, ok: false, hasCredentials: true, anonymousStatus: 200 });
    expect(anon200.success).toBe(false);
    expect(anon200.message).toContain('未启用鉴权');
  });
});
