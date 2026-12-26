/**
 * Số đo P6-18: tải toàn bộ GeoJSON (`/features`) so với vector tile cho một
 * khung nhìn, trên **fixture tự dựng** 50.000 polyline (16 đỉnh mỗi hình,
 * lưới 224 × 224 trải trên khoảng 10 km). Không phải dữ liệu thật: kho demo
 * lớn nhất chỉ khoảng 3.000 object.
 *
 * Dữ liệu chèn thẳng vào DB (như mapPerf.test.ts) để chỉ đo phần đọc.
 */

import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import request from 'supertest';
import type { Pool } from 'pg';

import { canonicalize } from '@cadgit/core';

import { resetRateLimit } from '../src/auth/rateLimit.js';
import { createRepo } from '../src/repos/repository.js';
import { findUserByLogin } from '../src/accounts/repository.js';

import { createTestApp, createTestUser, resetDb, testPool } from './helpers.js';

const COUNT = 50_000;
const SIDE = 224;
const STEP = 45;
const PROPS = { color: 'aci:7', linetype: 'continuous', lineweight: 'default' };
const BODY =
  '{"geom":{"closed":false,"vertices":[]},"props":{"color":"bylayer","linetype":"bylayer","lineweight":"bylayer"},"type":"LWPolyline","v":1}';

function literal(value: string): string {
  return `'${value.replace(/'/g, "''")}'`;
}

describe('so do tile va GeoJSON (P6-18, fixture 50.000 object)', () => {
  let pool: Pool;
  let app: ReturnType<typeof createTestApp>;
  let cookie: string;

  beforeAll(() => {
    pool = testPool();
    app = createTestApp(pool);
  });

  afterAll(async () => {
    await pool.end();
  });

  beforeEach(async () => {
    await resetDb(pool);
    resetRateLimit();
    await createTestUser(pool, { login: 'chu', password: 'mat-khau-123456' });
    const owner = await findUserByLogin(pool, 'chu');
    if (owner === undefined) throw new Error('thieu user');
    await createRepo(pool, {
      ownerId: owner.id,
      ownerKind: 'user',
      name: 'repo',
      visibility: 'private',
      units: 'm',
      orgId: null,
    });
    const login = await request(app)
      .post('/api/v1/auth/login')
      .send({ username: 'chu', password: 'mat-khau-123456' });
    cookie = String(login.headers['set-cookie']);
  });

  async function seed(): Promise<void> {
    const repoResult = await pool.query<{ id: string }>(
      `SELECT r.id FROM repos r JOIN accounts a ON a.id = r.owner_id
        WHERE a.login = 'chu' AND r.name = 'repo'`,
    );
    const repo = Number(repoResult.rows[0]?.id);
    await pool.query(
      `INSERT INTO objects (repo_id, hash, kind, body, size)
       SELECT $1, lpad(to_hex(i), 64, '0'), 'blob', $3, octet_length($3)
         FROM generate_series(1, $2) i`,
      [repo, COUNT, BODY],
    );
    // Mỗi hình: đường gấp khúc 16 đỉnh, rộng 40, biên độ 8, đặt theo lưới.
    await pool.query(
      `INSERT INTO blob_geom (repo_id, hash, geom, bbox)
       SELECT $1, lpad(to_hex(i), 64, '0'), g, ST_Envelope(g)
         FROM (
           SELECT i, ST_MakeLine(ARRAY(
                    SELECT ST_MakePoint(((i - 1) % $3) * $4 + k * (40.0 / 15),
                                        ((i - 1) / $3) * $4 + 8 * sin(k + i))
                      FROM generate_series(0, 15) k)) AS g
             FROM generate_series(1, $2) i
         ) s`,
      [repo, COUNT, SIDE, STEP],
    );
    const pairs: Array<[string, string]> = [];
    for (let i = 1; i <= COUNT; i += 1) {
      const digest = `${i.toString(16).padStart(32, '0')}${'0'.repeat(32)}`;
      pairs.push([
        `${digest.slice(0, 8)}-${digest.slice(8, 12)}-4${digest.slice(13, 16)}-8${digest.slice(17, 20)}-${digest.slice(20, 32)}`,
        i.toString(16).padStart(64, '0'),
      ]);
    }
    pairs.sort((a, b) => (a[0] < b[0] ? -1 : 1));
    const byPrefix = new Map<string, Array<[string, string]>>();
    for (const pair of pairs) {
      const prefix = pair[0].slice(0, 2);
      const list = byPrefix.get(prefix) ?? [];
      list.push(pair);
      byPrefix.set(prefix, list);
    }
    const treeRows: string[] = [];
    const bucketEntries: Array<[string, string]> = [];
    let index = 0;
    for (const prefix of [...byPrefix.keys()].sort()) {
      const body = canonicalize({ objects: byPrefix.get(prefix) ?? [], t: 'bucket', v: 1 });
      const hash = `b${(index + 1).toString(16).padStart(63, '0')}`;
      treeRows.push(`('${hash}', 'tree', ${literal(body)}, ${Buffer.byteLength(body, 'utf8')})`);
      bucketEntries.push([prefix, hash]);
      index += 1;
    }
    const layerBody = canonicalize({ buckets: bucketEntries, name: 'A', props: PROPS, t: 'layer', v: 1 });
    const layerHash = `c${(index + 1).toString(16).padStart(63, '0')}`;
    treeRows.push(`('${layerHash}', 'tree', ${literal(layerBody)}, ${Buffer.byteLength(layerBody, 'utf8')})`);
    const rootBody = canonicalize({ layers: [['A', layerHash]], t: 'root', v: 1 });
    const rootHash = `d${(index + 2).toString(16).padStart(63, '0')}`;
    treeRows.push(`('${rootHash}', 'tree', ${literal(rootBody)}, ${Buffer.byteLength(rootBody, 'utf8')})`);
    await pool.query(
      `INSERT INTO objects (repo_id, hash, kind, body, size)
       SELECT $1, hash, kind, body, size FROM (VALUES ${treeRows.join(', ')}) t(hash, kind, body, size)`,
      [repo],
    );
    const commitHash = 'e'.repeat(64);
    await pool.query(
      `INSERT INTO commits (repo_id, hash, tree, parents, author_id, author_name, message, authored_at, generation)
       VALUES ($1, $2, $3, '{}', 1, 'Chu', 'c1', now(), 0)`,
      [repo, commitHash, rootHash],
    );
    await pool.query('INSERT INTO refs (repo_id, name, commit_hash) VALUES ($1, $2, $3)', [
      repo,
      'refs/heads/main',
      commitHash,
    ]);
  }

  async function fetchTiles(z: number, xs: number[], ys: number[]): Promise<{ ms: number; bytes: number; tiles: number; slowest: number }> {
    let bytes = 0;
    let tiles = 0;
    let slowest = 0;
    const started = Date.now();
    for (const x of xs) {
      for (const y of ys) {
        const one = Date.now();
        const response = await request(app)
          .get(`/api/v1/repos/chu/repo/tiles/${z}/${x}/${y}`)
          .set('Cookie', cookie)
          .buffer(true)
          .parse((res, callback) => {
            const chunks: Buffer[] = [];
            res.on('data', (chunk: Buffer) => chunks.push(chunk));
            res.on('end', () => callback(null, Buffer.concat(chunks)));
          });
        slowest = Math.max(slowest, Date.now() - one);
        expect([200, 204]).toContain(response.status);
        if (response.status === 200) {
          bytes += (response.body as Buffer).length;
          tiles += 1;
        }
      }
    }
    return { ms: Date.now() - started, bytes, tiles, slowest };
  }

  it('toàn cảnh và phóng gần: tile nhẹ hơn tải toàn bộ GeoJSON', async () => {
    await seed();
    // Dựng snapshot trước (cache theo root) để hai cách đo cùng điều kiện.
    await request(app).get('/api/v1/repos/chu/repo/stats').set('Cookie', cookie);

    const started = Date.now();
    const all = await request(app).get('/api/v1/repos/chu/repo/features').set('Cookie', cookie);
    const featuresMs = Date.now() - started;
    expect(all.status).toBe(200);
    expect((all.body.features as unknown[]).length).toBe(COUNT);
    const featuresBytes = Buffer.byteLength(all.text, 'utf8');

    // Toàn cảnh (khoảng 10 km trong khung 1.000 px): z=8, cạnh ô 4.096, 3 × 3 ô.
    const overview = await fetchTiles(8, [0, 1, 2], [0, 1, 2]);
    // Phóng gần (khoảng 500 m): z=12, cạnh ô 256, 2 × 2 ô quanh tâm.
    const zoomed = await fetchTiles(12, [19, 20], [19, 20]);

    console.log(
      `[P6-18] fixture ${COUNT} object: /features ${featuresMs} ms, ${featuresBytes} byte`,
    );
    console.log(
      `[P6-18] tile toan canh z=8: ${overview.tiles} o, ${overview.ms} ms (cham nhat ${overview.slowest} ms), ${overview.bytes} byte`,
    );
    console.log(
      `[P6-18] tile phong gan z=12: ${zoomed.tiles} o, ${zoomed.ms} ms (cham nhat ${zoomed.slowest} ms), ${zoomed.bytes} byte`,
    );
    expect(overview.tiles).toBeGreaterThan(0);
    expect(overview.bytes).toBeLessThan(featuresBytes);
    expect(zoomed.bytes).toBeLessThan(overview.bytes);
  }, 300000);
});
