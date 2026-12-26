/**
 * truy vấn hình của diff chạy qua `queryWithoutParallel` (cùng lý do
 * hết `/dev/shm` như `/features`), không gọi `pool.query` trực tiếp.
 */

import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';
import type { Pool } from 'pg';

import type { Change } from '@cadgit/core';

import { diffGeoJson } from '../src/read/diffGeo.js';

import { testPool } from './helpers.js';

describe('diffGeoJson truy vấn không song song', () => {
  let pool: Pool;

  beforeAll(() => {
    pool = testPool();
  });

  afterAll(async () => {
    await pool.end();
  });

  it('mượn một kết nối, đặt max_parallel_workers_per_gather = 0 trong transaction chỉ đọc', async () => {
    const direct = vi.spyOn(pool, 'query');
    const sent: string[] = [];
    const realConnect = pool.connect.bind(pool) as () => Promise<{
      query: (text: string, values?: unknown[]) => Promise<unknown>;
      release: () => void;
    }>;
    const connect = vi.spyOn(pool, 'connect').mockImplementation((async () => {
      const client = await realConnect();
      const original = client.query.bind(client);
      client.query = (text: string, values?: unknown[]) => {
        sent.push(text.trim().split(/\s+/).slice(0, 7).join(' '));
        return original(text, values);
      };
      return client;
    }) as never);

    const change = {
      oid: '11111111-7b1e-4d2a-9c55-0a1b2c3d4e5f',
      change: 'add',
      oldLayer: null,
      newLayer: 'A',
      oldBlob: null,
      newBlob: 'a'.repeat(64),
    } as unknown as Change;
    const result = await diffGeoJson(pool, 1, [change]);

    expect(result.added.features).toEqual([]);
    expect(connect).toHaveBeenCalledTimes(1);
    expect(direct).not.toHaveBeenCalled();
    expect(sent).toContain('BEGIN READ ONLY');
    expect(sent).toContain('SET LOCAL max_parallel_workers_per_gather = 0');
    expect(sent.at(-1)).toBe('COMMIT');
    vi.restoreAllMocks();
  });
});
