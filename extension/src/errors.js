export const ERROR_CODES = Object.freeze({
  VAULT_LOCKED: 'VAULT_LOCKED',
  GATEWAY_UNCONFIGURED: 'ERR_GATEWAY_UNCONFIGURED',
  HOST_PERMISSION_MISSING: 'ERR_HOST_PERMISSION_MISSING',
  TOKEN_MISSING: 'ERR_TOKEN_MISSING',
  GATEWAY_AUTH_FAILED: 'ERR_GATEWAY_AUTH_FAILED',
  CROSS_ORIGIN_REDIRECT: 'ERR_CROSS_ORIGIN_REDIRECT',
  OPAQUE_REDIRECT: 'ERR_OPAQUE_REDIRECT',
  REDIRECT_LIMIT: 'ERR_REDIRECT_LIMIT',
  REDIRECT_NO_LOCATION: 'ERR_REDIRECT_NO_LOCATION',
  INVALID_CID: 'ERR_INVALID_CID',
  INVALID_IPNS: 'ERR_INVALID_IPNS',
  IPNS_RESOLVE_FAILED: 'ERR_IPNS_RESOLVE_FAILED',
  IPNS_NO_CID: 'ERR_IPNS_NO_CID',
  IPNS_TIMEOUT: 'ERR_IPNS_TIMEOUT',
  DNR_UNAVAILABLE: 'ERR_DNR_UNAVAILABLE',
  UNKNOWN: 'ERR_UNKNOWN'
});

export class CidDockError extends Error {
  constructor(code, message, params = {}) {
    super(message || code);
    this.name = 'CidDockError';
    this.code = code || ERROR_CODES.UNKNOWN;
    this.params = params || {};
  }
}

export function isSecurityOrAuthError(err) {
  if (!err || typeof err !== 'object') return false;
  return (
    err.code === ERROR_CODES.CROSS_ORIGIN_REDIRECT ||
    err.code === ERROR_CODES.OPAQUE_REDIRECT ||
    err.code === ERROR_CODES.REDIRECT_LIMIT ||
    err.code === ERROR_CODES.GATEWAY_AUTH_FAILED
  );
}
