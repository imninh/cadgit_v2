import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { CATALOG_PATH, SRC_DIR, scanErrorCatalog } from '../scripts/scan-error-codes.js';

describe('error-codes.json', () => {
  it('khop voi ma nguon: chay `npm run scan:errors` neu test nay do', () => {
    const committed = JSON.parse(readFileSync(CATALOG_PATH, 'utf8')) as unknown;
    expect(committed).toEqual(scanErrorCatalog(SRC_DIR));
  });

  it('quet duoc cac ma loi va cau loi theo truong co ban', () => {
    const catalog = scanErrorCatalog(SRC_DIR);
    for (const code of ['validation_failed', 'not_found', 'rate_limited', 'bad_request', 'payload_too_large']) {
      expect(catalog.codes).toContain(code);
    }
    expect(catalog.fieldMessages).toContain('Thiếu tên đăng nhập.');
    expect(catalog.fieldMessages.length).toBeGreaterThan(50);
  });
});
