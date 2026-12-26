/**
 * `/features` trên bản vẽ rất lớn từng trả 500 với lỗi PostgreSQL 53100
 * ("could not resize shared memory segment … No space left on device").
 *
 * Nguyên nhân: truy vấn `/features` nối `blob_geom` với `objects` (cột `body`
 * chứa cả đỉnh của hình) cho hàng chục nghìn blob. Planner chọn hash join song
 * song; bảng băm dùng chung giữa các worker nằm trong bộ nhớ chia sẻ động
 * (`/dev/shm`), mà container Postgres mặc định chỉ có 64 MB. Hai yêu cầu cùng
 * lúc (web gọi cả `crs=model` và `crs=EPSG:4326`) là đủ hết chỗ.
 *
 * **Fixture tự dựng, không phải dữ liệu thật**: 50.000 polyline (đúng trần của `/features`), thân blob mỗi
 * cái khoảng 2 KB (64 đỉnh), chèn thẳng vào DB như `tilesPerf.test.ts`.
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
const SIDE = 245;
const STEP = 45;
const PROPS = { color: 'aci:7', linetype: 'continuous', lineweight: 'default' };
const GEOREF = { epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 0, scale: 1 };

/** Thân blob cỡ thật: 64 đỉnh số nguyên (khoảng 2 KB), giống blob LWPolyline của plugin. */
function bodyOf(): string {
  const vertices: number[][] = [];
  for (let k = 0; k < 64; k += 1) vertices.push([123456789 + k * 1111, 987654321 - k * 2222, 0]);
  return canonicalize({
    geom: { closed: false, vertices },
    props: { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' },
    type: 'LWPolyline',
    v: 1,
  });
}

function literal(value: string): string {
  return `'${value.replace(/'/g, "''")}'`;
}

describe('/features trên fixture lớn không hết bộ nhớ chia sẻ', () => {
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
    const body = bodyOf();
    await pool.query(
      `INSERT INTO objects (repo_id, hash, kind, body, size)
       SELECT $1, lpad(to_hex(i), 64, '0'), 'blob', $3, octet_length($3)
         FROM generate_series(1, $2) i`,
      [repo, COUNT, body],
    );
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
    // Cho planner thấy đúng cỡ bảng (như sau autovacuum trên máy thật).
    await pool.query('ANALYZE objects');
    await pool.query('ANALYZE blob_geom');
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
      const bucket = canonicalize({ objects: byPrefix.get(prefix) ?? [], t: 'bucket', v: 1 });
      const hash = `b${(index + 1).toString(16).padStart(63, '0')}`;
      treeRows.push(`('${hash}', 'tree', ${literal(bucket)}, ${Buffer.byteLength(bucket, 'utf8')})`);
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

  it('gọi /features (model và WGS 84) cùng lúc vẫn trả 200 đủ object', async () => {
    await seed();
    const patch = await request(app).patch('/api/v1/repos/chu/repo').set('Cookie', cookie).send({ georef: GEOREF });
    expect(patch.status).toBe(200);
    // Dựng snapshot trước để các yêu cầu sau chạy cùng lúc ở phần truy vấn hình.
    await request(app).get('/api/v1/repos/chu/repo/stats').set('Cookie', cookie);

    const calls = [undefined, 'EPSG:4326', undefined, 'EPSG:4326'].map((crs) =>
      request(app)
        .get('/api/v1/repos/chu/repo/features')
        .query(crs === undefined ? {} : { crs })
        .set('Cookie', cookie),
    );
    const responses = await Promise.all(calls);
    for (const response of responses) {
      expect(response.status, String(response.text).slice(0, 300)).toBe(200);
      expect((response.body.features as unknown[]).length).toBe(COUNT);
    }
  }, 300000);
});
