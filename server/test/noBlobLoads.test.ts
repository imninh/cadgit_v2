/**
 * server không nạp thân blob khi chỉ cần mã băm.
 */

import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import type { Express } from 'express';
import request from 'supertest';
import type { Pool } from 'pg';

import { findUserByLogin } from '../src/accounts/repository.js';
import { resetRateLimit } from '../src/auth/rateLimit.js';
import { SnapshotCache, snapshotCache, snapshotOf } from '../src/read/snapshotCache.js';
import { createRepo } from '../src/repos/repository.js';

import { commitOf, countBodies, lineBlobs, oidAt, REPO_URL, setRef, upload, watchRows } from './bigDrawing.js';
import { blobOf, circleEntity, lineEntity, type FactoryObject } from './factories.js';
import { createTestApp, createTestUser, resetDb, testPool } from './helpers.js';

const OBJECT_COUNT = 5000;

describe('khong nap than blob khi chi can ma bam', () => {
  let pool: Pool;
  let app: Express;
  let cookie: string;
  let authorId: number;
  let repoId: number;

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
    snapshotCache.clear();
    await createTestUser(pool, { login: 'chu', password: 'mat-khau-123456' });
    const owner = await findUserByLogin(pool, 'chu');
    if (owner === undefined) throw new Error('thieu user');
    authorId = owner.id;
    const repo = await createRepo(pool, {
      ownerId: owner.id,
      ownerKind: 'user',
      name: 'repo',
      visibility: 'private',
      units: 'm',
      orgId: null,
    });
    if (repo === undefined) throw new Error('thieu repo');
    repoId = repo.id;
    const login = await request(app)
      .post('/api/v1/auth/login')
      .send({ username: 'chu', password: 'mat-khau-123456' });
    cookie = String(login.headers['set-cookie']);
  });

  const entriesOf = (blobs: readonly FactoryObject[]): Array<[string, string]> =>
    blobs.map((blob, i) => [oidAt(i), blob.hash]);

  /** Commit gốc 5.000 object, rồi commit thứ hai sửa đúng một object (chưa gửi). */
  async function bigHistory() {
    const blobs = lineBlobs(OBJECT_COUNT);
    const entries = entriesOf(blobs);
    const first = commitOf({ authorId, layers: [{ name: 'A', objects: entries }], parents: [], message: 'c1' });
    await upload(app, cookie, [...blobs, ...first.objects]);

    const changed = blobOf(circleEntity(5, 5, 2));
    const nextEntries: Array<[string, string]> = [[oidAt(0), changed.hash], ...entries.slice(1)];
    const second = commitOf({
      authorId,
      layers: [{ name: 'A', objects: nextEntries }],
      parents: [first.commit],
      message: 'c2',
    });
    return { first, second, changed, hashes: new Set([...blobs.map((blob) => blob.hash), changed.hash]) };
  }

  async function fetchFrom(body: Record<string, unknown>) {
    const response = await request(app).post(`${REPO_URL}/git/fetch`).set('Cookie', cookie).send(body);
    expect(response.status).toBe(200);
    return response.body as {
      objects: Array<{ hash: string; kind: string; body: string }>;
      commits: string[];
      complete: boolean;
    };
  }

  it('mo snapshot 5.000 object: khong doc than blob nao', async () => {
    const { first, hashes } = await bigHistory();
    await setRef(app, cookie, 'refs/heads/main', null, first.commit);

    const layers = await countBodies(hashes, () =>
      request(app).get(`${REPO_URL}/layers`).set('Cookie', cookie),
    );
    expect(layers.result.status).toBe(200);
    expect(layers.result.body[0].objectCount).toBe(OBJECT_COUNT);
    expect(layers.bodies).toBe(0);

    const stats = await countBodies(hashes, () =>
      request(app).get(`${REPO_URL}/stats`).set('Cookie', cookie),
    );
    expect(stats.result.status).toBe(200);
    expect(stats.result.body.objectTypes).toEqual([{ type: 'Line', count: OBJECT_COUNT }]);
    expect(stats.bodies).toBe(0);
  }, 60000);

  it('nhan commit sua 1 object tren cay 5.000: chi doc than blob da doi', async () => {
    const { second, changed, hashes } = await bigHistory();
    const { bodies } = await countBodies(hashes, () => upload(app, cookie, [changed, ...second.objects]));
    expect(bodies).toBeLessThanOrEqual(1);

    const changes = await pool.query<{ oid: string; change: string; type: string }>(
      'SELECT oid, change, type FROM commit_changes WHERE commit_hash = $1',
      [second.commit],
    );
    expect(changes.rows).toEqual([{ oid: oidAt(0), change: 'modify', type: 'Circle' }]);
  }, 60000);

  it('fetch commit moi voi have = cha: chi doc dung 1 than blob, tra dung phan moi', async () => {
    const { first, second, changed, hashes } = await bigHistory();
    await upload(app, cookie, [changed, ...second.objects]);

    const { result, bodies } = await countBodies(hashes, () =>
      fetchFrom({ want: [second.commit], have: [first.commit] }),
    );
    expect(bodies).toBe(1);
    expect(result.commits).toEqual([second.commit]);
    expect(result.complete).toBe(true);
    // Blob, bucket, layer tree, root, commit: moi loai dung mot.
    expect(result.objects.map((object) => object.kind)).toEqual(['blob', 'tree', 'tree', 'tree', 'commit']);
    expect(result.objects[0]).toEqual({ hash: changed.hash, kind: 'blob', body: changed.body });
  }, 60000);

  it('fetch chia lo: chi doc than blob cua cac commit duoc tra', async () => {
    const hashes = new Set<string>();
    const commits: string[] = [];
    for (let i = 0; i < 12; i += 1) {
      const blobs = Array.from({ length: 50 }, (_, j) => blobOf(lineEntity(i, j, i + 1, j + 1)));
      for (const blob of blobs) hashes.add(blob.hash);
      const next = commitOf({
        authorId,
        layers: [{ name: 'A', objects: entriesOf(blobs) }],
        parents: commits.slice(-1),
        message: `c${i}`,
      });
      await upload(app, cookie, [...blobs, ...next.objects]);
      commits.push(next.commit);
    }

    const { result, bodies } = await countBodies(hashes, () =>
      fetchFrom({ want: [commits[11]], have: [], maxBytes: 1 }),
    );
    expect(result.commits).toEqual([commits[0]]);
    expect(result.complete).toBe(false);
    expect(bodies).toBe(50);
  }, 60000);

  it('X_have chi gom cay cua commit trong have, khong di nguoc lich su (protocol §5)', async () => {
    const a = blobOf(lineEntity(0, 0, 1, 1));
    const b = blobOf(lineEntity(2, 2, 3, 3));
    const withA = [{ name: 'A', objects: [[oidAt(0), a.hash], [oidAt(1), b.hash]] as Array<[string, string]> }];
    const withoutA = [{ name: 'A', objects: [[oidAt(1), b.hash]] as Array<[string, string]> }];
    const c1 = commitOf({ authorId, layers: withA, parents: [], message: 'c1' });
    const c2 = commitOf({ authorId, layers: withoutA, parents: [c1.commit], message: 'c2 xoa a' });
    const c3 = commitOf({ authorId, layers: withA, parents: [c2.commit], message: 'c3 them lai a' });
    await upload(app, cookie, [a, b, ...c1.objects, ...c2.objects, ...c3.objects]);

    const fromTip = await fetchFrom({ want: [c3.commit], have: [c2.commit] });
    expect(fromTip.commits).toEqual([c3.commit]);
    expect(fromTip.objects.map((object) => object.hash)).toContain(a.hash);
    expect(fromTip.objects.map((object) => object.hash)).not.toContain(b.hash);

    // Client liet ke ca c1 thi server biet client da co cay cua c1.
    const fromBoth = await fetchFrom({ want: [c3.commit], have: [c1.commit, c2.commit] });
    expect(fromBoth.objects.map((object) => object.hash)).toEqual([c3.commit]);
  });

  it('8 yeu cau dong thoi cua cung mot cay: mot luot nap', async () => {
    const { first } = await bigHistory();
    const cache = new SnapshotCache();
    const { result, bodies } = await countBodies(new Set([first.root]), () =>
      Promise.all(Array.from({ length: 8 }, () => snapshotOf(pool, repoId, first.root, cache))),
    );
    expect(bodies).toBe(1);
    expect(new Set(result).size).toBe(1);

    // Cung qua HTTP.
    await setRef(app, cookie, 'refs/heads/main', null, first.commit);
    snapshotCache.clear();
    const http = await countBodies(new Set([first.root]), () =>
      Promise.all(
        Array.from({ length: 8 }, () => request(app).get(`${REPO_URL}/layers`).set('Cookie', cookie)),
      ),
    );
    expect(http.result.map((response) => response.status)).toEqual(Array(8).fill(200));
    expect(http.bodies).toBe(1);
  }, 60000);

  it('luot nap loi thi khong bi giu lai: goi lai van nap duoc', async () => {
    const { first } = await bigHistory();
    const cache = new SnapshotCache();
    await pool.query('ALTER TABLE objects RENAME TO objects_tam');
    try {
      const failed = await Promise.allSettled([
        snapshotOf(pool, repoId, first.root, cache),
        snapshotOf(pool, repoId, first.root, cache),
      ]);
      expect(failed.map((entry) => entry.status)).toEqual(['rejected', 'rejected']);
    } finally {
      await pool.query('ALTER TABLE objects_tam RENAME TO objects');
    }
    const snapshot = await snapshotOf(pool, repoId, first.root, cache);
    expect(Object.keys(snapshot.objects)).toHaveLength(OBJECT_COUNT);
  }, 60000);

  it('so object theo kieu dem theo object, ke ca khi hai object chung mot blob', async () => {
    const line = blobOf(lineEntity(0, 0, 1, 1));
    const circle = blobOf(circleEntity(0, 0, 1));
    const only = commitOf({
      authorId,
      layers: [
        { name: 'A', objects: [[oidAt(0), line.hash], [oidAt(1), line.hash]] },
        { name: 'B', objects: [[oidAt(2), circle.hash]] },
      ],
      parents: [],
      message: 'c1',
    });
    await upload(app, cookie, [line, circle, ...only.objects]);
    await setRef(app, cookie, 'refs/heads/main', null, only.commit);
    const stats = await request(app).get(`${REPO_URL}/stats`).set('Cookie', cookie);
    expect(stats.body.objectCount).toBe(3);
    expect(stats.body.objectTypes).toEqual([
      { type: 'Line', count: 2 },
      { type: 'Circle', count: 1 },
    ]);
  });

  it('cache gioi han theo tong so object, luon giu muc moi nhat', () => {
    const snapshotWith = (root: string, count: number) => ({
      root,
      layers: {},
      objects: Object.fromEntries(
        Array.from({ length: count }, (_, i) => [oidAt(i), { layer: 'A', blob: 'b' }]),
      ),
    });
    const cache = new SnapshotCache(100, 1000);
    cache.set('a', snapshotWith('a', 400));
    cache.set('b', snapshotWith('b', 400));
    expect(cache.size).toBe(2);
    cache.set('c', snapshotWith('c', 400));
    expect(cache.get('a')).toBeUndefined();
    expect(cache.get('b')).toBeDefined();
    // Mot ban ve lon hon gioi han van duoc giu (neu khong thi moi yeu cau deu nap lai).
    cache.set('lon', snapshotWith('lon', 5000));
    expect(cache.size).toBe(1);
    expect(cache.get('lon')).toBeDefined();
    // Thay muc cu khong cong don trong so.
    cache.set('lon', snapshotWith('lon', 300));
    cache.set('d', snapshotWith('d', 300));
    expect(cache.size).toBe(2);
  });

  it('bo dem than blob dung: doc thang bang SQL thi dem duoc', async () => {
    const blobs = lineBlobs(3);
    const only = commitOf({ authorId, layers: [{ name: 'A', objects: entriesOf(blobs) }], parents: [], message: 'c' });
    await upload(app, cookie, [...blobs, ...only.objects]);
    const { bodies } = await countBodies(new Set(blobs.map((blob) => blob.hash)), async () => {
      await pool.query('SELECT hash, body FROM objects');
      const client = await pool.connect();
      try {
        await client.query('SELECT hash, body FROM objects');
      } finally {
        client.release();
      }
    });
    expect(bodies).toBe(6);
    let rowsSeen = 0;
    await watchRows((rows) => { rowsSeen += rows.length; }, () => pool.query('SELECT 1'));
    expect(rowsSeen).toBe(1);
  });
});
