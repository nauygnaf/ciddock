import { MESSAGES, getLang, setLang, t } from '../src/i18n.js';

describe('extension i18n', () => {
  test('zh and en dictionaries have identical key sets', () => {
    const zhKeys = Object.keys(MESSAGES.zh).sort();
    const enKeys = Object.keys(MESSAGES.en).sort();
    expect(enKeys).toEqual(zhKeys);
    for (const k of zhKeys) {
      expect(MESSAGES.zh[k].length).toBeGreaterThan(0);
      expect(MESSAGES.en[k].length).toBeGreaterThan(0);
    }
  });

  test('switches language and interpolates parameters', () => {
    setLang('en');
    expect(getLang()).toBe('en');
    expect(t('popup.batchBtn', { n: 3 })).toBe('Download (3) →');
    expect(t('popup.statusReady', { name: 'Pinata' })).toBe('Pinata · Sandbox Ready');
    expect(t('popup.statusReadyPassphrase', { name: 'Pinata' })).toBe('Pinata · Vault Unlocked');

    setLang('zh');
    expect(getLang()).toBe('zh');
    expect(t('popup.batchBtn', { n: 3 })).toBe('下载所选 (3) →');
  });
});
