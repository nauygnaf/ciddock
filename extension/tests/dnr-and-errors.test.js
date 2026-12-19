import { buildGatewayDnrRule, GATEWAY_DNR_RULE_ID } from '../src/background.js';
import { CidDockError, ERROR_CODES, isSecurityOrAuthError } from '../src/errors.js';

describe('declarativeNetRequest gateway auth rule', () => {
  test('scopes custom auth headers strictly to gateway hostname and /ipfs/ path', () => {
    const rule = buildGatewayDnrRule('https://my-gw.mypinata.cloud', [
      { name: 'x-pinata-gateway-token', value: 'secret-demo-token' }
    ]);

    expect(rule).not.toBeNull();
    expect(rule.id).toBe(GATEWAY_DNR_RULE_ID);
    expect(rule.condition.requestDomains).toEqual(['my-gw.mypinata.cloud']);
    expect(rule.condition.urlFilter).toBe('|https://my-gw.mypinata.cloud/ipfs/');
    // Must not attach to xmlhttprequest so anonymous probe fetches remain unauthenticated
    expect(rule.condition.resourceTypes).toEqual(['main_frame', 'other']);
    expect(rule.action.type).toBe('modifyHeaders');
    expect(rule.action.requestHeaders).toEqual([
      { header: 'x-pinata-gateway-token', operation: 'set', value: 'secret-demo-token' }
    ]);
  });

  test('returns null for public gateways with no auth headers', () => {
    expect(buildGatewayDnrRule('https://ipfs.io', [])).toBeNull();
  });
});

describe('structured extension errors', () => {
  test('classifies security and auth errors by code rather than localized message text', () => {
    const redirectErr = new CidDockError(ERROR_CODES.CROSS_ORIGIN_REDIRECT, 'arbitrary English text');
    const authErr = new CidDockError(ERROR_CODES.GATEWAY_AUTH_FAILED, 'HTTP 401', { status: 401 });
    const genericErr = new CidDockError(ERROR_CODES.INVALID_CID, 'bad cid');

    expect(isSecurityOrAuthError(redirectErr)).toBe(true);
    expect(isSecurityOrAuthError(authErr)).toBe(true);
    expect(isSecurityOrAuthError(genericErr)).toBe(false);
  });
});
