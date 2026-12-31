/**
 * Merge pull request gộp riêng hình dạng và thuộc tính của cùng một object
 * (`spec/protocol.md` §6.10). DB thật (cadgit_test); bản vẽ là FIXTURE tự dựng.
 */

import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import request from 'supertest';
import type { Express } from 'express';
import type { Pool } from 'pg';

import {
  entityToBlob,
  flatten,
  hashObject,
  mergeContents,
  mergeSnapshots,
  parseCommitBody,
  type ObjectKind,
  type Snapshot,
} from '@cadgit/core';

import { mergeStoredContents } from '../src/pulls/mergeContents.js';

import { REPO_URL, countBodies, watchRows } from './bigDrawing.js';
import { createTestApp, testPool } from './helpers.js';
import { Drawing, coloredLine, line, oidOf, updateRefHttp } from './impactFixtures.js';
import { decodePng, getBinary, prepareRepo } from './rasterFixtures.js';

const WALL = 'HIEN_TRANG_TUONG';
const DOOR = 'THIET_KE_CUA';
const blobOf = (entity: unknown): { hash: string; body: string } => entityToBlob(entity as never);

let pool: Pool;
let app: Express;
let account: { authorId: number; cookie: string };

beforeAll(() => {
  pool = testPool();
  app = createTestApp(pool);
});

afterAll(async () => {
  await pool.end();
});

beforeEach(async () => {
  account = await prepareRepo(pool, app);
});

const get = (path: string): request.Test => request(app).get(`${REPO_URL}/${path}`).set('Cookie', account.cookie);
const post = (path: string, body: object = {}): request.Test =>
  request(app).post(`${REPO_URL}/${path}`).set('Cookie', account.cookie).send(body);

const push = (drawing: Drawing, parents: readonly string[], message: string): Promise<string> =>
  drawing.push(app, account.cookie, account.authorId, parents, message);

/** Số dòng của mọi bảng mà một lượt merge ghi vào. */
async function rowCounts(): Promise<Record<string, number>> {
  const counts: Record<string, number> = {};
  for (const table of ['objects', 'blob_geom', 'commits', 'commit_changes', 'refs', 'events']) {
    const result = await pool.query<{ n: string }>(`SELECT count(*) AS n FROM ${table}`);
    counts[table] = Number(result.rows[0]?.n);
  }
  return counts;
}

async function storedBlob(hash: string): Promise<{ objects: number; geometries: number }> {
  const result = await pool.query<{ objects: string; geometries: string }>(
    `SELECT (SELECT count(*) FROM objects WHERE hash = $1 AND kind = 'blob') AS objects,
            (SELECT count(*) FROM blob_geom WHERE hash = $1) AS geometries`,
    [hash],
  );
  return { objects: Number(result.rows[0]?.objects), geometries: Number(result.rows[0]?.geometries) };
}

/** Tạo `main` và `feature` cùng tách từ `base`, rồi mở pull request số 1. */
async function openPull(base: Drawing, ours: Drawing, theirs: Drawing): Promise<{ root: string; main: string; head: string }> {
  const root = await push(base, [], 'goc');
  expect(await updateRefHttp(app, account.cookie, 'main', null, root)).toBe(200);
  const main = await push(ours, [root], 'sua tren main');
  expect(await updateRefHttp(app, account.cookie, 'main', root, main)).toBe(200);
  const head = await push(theirs, [root], 'sua tren nhanh');
  expect(await updateRefHttp(app, account.cookie, 'feature', null, head)).toBe(200);
  const opened = await post('pulls', { title: 'PR thu', head: 'feature', base: 'main' });
  expect(opened.status).toBe(201);
  return { root, main, head };
}

describe('pull request: mot ben doi mau, ben kia doi hinh cung object', () => {
  const base = (): Drawing =>
    new Drawing()
      .set(oidOf(1), WALL, line(0, 0, 10, 0))
      .set(oidOf(2), DOOR, line(4, 5.5, 5, 5.5)); // chỉ gần hình MỚI của tường
  const merged = blobOf(coloredLine(0, 5, 10, 5, 'aci:1'));

  async function open(): Promise<{ root: string; main: string; head: string }> {
    return openPull(
      base(),
      base().set(oidOf(1), WALL, coloredLine(0, 0, 10, 0, 'aci:1')),
      base().set(oidOf(1), WALL, line(0, 5, 10, 5)),
    );
  }

  it('chi xem thi mergeable = true va khong ghi gi vao DB', async () => {
    await open();
    const before = await rowCounts();

    // App mới: bộ nhớ `mergeable` trống nên phép thử thật sự chạy lại.
    const fresh = createTestApp(pool);
    const detail = await request(fresh).get(`${REPO_URL}/pulls/1`).set('Cookie', account.cookie);
    expect(detail.status).toBe(200);
    expect(detail.body).toMatchObject({ mergeable: true, ahead: 1, behind: 1 });
    expect(detail.body).not.toHaveProperty('conflicts');
    const list = await get('pulls');
    expect(list.body[0].mergeable).toBe(true);

    expect(await rowCounts()).toEqual(before);
    expect(await storedBlob(merged.hash)).toEqual({ objects: 0, geometries: 0 });
  });

  it('merge xong moi duong doc deu thay hinh va mau moi', async () => {
    const { main, head } = await open();
    const rule = await post('impact-rules', { sourcePattern: 'HIEN_TRANG_*', targetPattern: 'THIET_KE_*', distance: 1 });
    expect(rule.status).toBe(201);

    const response = await post('pulls/1/merge');
    expect(response.status).toBe(200);
    expect(response.body.state).toBe('merged');
    const commit = String(response.body.mergeCommit);
    expect(await storedBlob(merged.hash)).toEqual({ objects: 1, geometries: 1 });

    // Clone lại từ đầu: mọi mã băm khớp thân, cây trỏ tới blob gộp.
    const fetched = await post('git/fetch', { want: [commit], have: [] });
    expect(fetched.status).toBe(200);
    expect(fetched.body.complete).toBe(true);
    const objects = fetched.body.objects as Array<{ hash: string; kind: ObjectKind; body: string }>;
    for (const object of objects) expect(hashObject(object.kind, object.body)).toBe(object.hash);
    const store = new Map(objects.map((object) => [object.hash, object]));
    const parsed = parseCommitBody(String(store.get(commit)?.body));
    expect(parsed.parents).toEqual([main, head]);
    const snapshot = flatten(parsed.tree, (hash) => store.get(hash));
    expect(snapshot.objects[oidOf(1)]).toEqual({ layer: WALL, blob: merged.hash });
    expect(store.get(merged.hash)?.body).toBe(merged.body);

    const features = await get('features?ref=main');
    expect(features.status).toBe(200);
    const wall = features.body.features.find((item: any) => item.properties.oid === oidOf(1));
    expect(wall.geometry).toEqual({ type: 'LineString', coordinates: [[0, 5], [10, 5]] });
    expect(wall.properties).toMatchObject({ blob: merged.hash, type: 'Line' });

    // `/features` không trả màu; màu kiểm qua ảnh vẽ từ chính blob đó.
    const thumbnail = await getBinary(app, 'thumbnail', { ref: 'main' }, account.cookie);
    expect(thumbnail.status).toBe(200);
    const png = await decodePng(thumbnail.body);
    let red = 0;
    for (let y = 0; y < png.height; y += 1) {
      for (let x = 0; x < png.width; x += 1) {
        const [r, g, b, a] = png.at(x, y);
        if (a > 127 && r === 255 && g === 0 && b === 0) red += 1;
      }
    }
    expect(red).toBeGreaterThan(100);

    const history = await get(`objects/${oidOf(1)}/history?ref=main`);
    expect(history.status).toBe(200);
    expect(history.body[0]).toMatchObject({ change: 'modify', layer: WALL, blob: merged.hash, type: 'Line' });
    expect(history.body[0].commit.hash).toBe(commit);

    const diff = await get(`commits/${commit}/diff`);
    expect(diff.status).toBe(200);
    expect(JSON.stringify(diff.body)).toContain('[[0,5],[10,5]]');

    const compare = await get(`compare/${main}...main?format=geojson`);
    expect(compare.status).toBe(200);
    expect(JSON.stringify(compare.body.modifiedNew)).toContain('[[0,5],[10,5]]');

    // Ô 18/0/1 phủ x 0..4, y 4..8: chỉ hình mới của tường (y = 5) đi qua, hình cũ (y = 0) thì không.
    const tile = await getBinary(app, 'tiles/18/0/1', { ref: 'main' }, account.cookie);
    expect(tile.status).toBe(200);
    expect(tile.body.includes(oidOf(1))).toBe(true);
    const raster = await getBinary(app, 'raster/18/0/1', { ref: 'main' }, account.cookie);
    expect(raster.status).toBe(200);
    // 128 điểm ảnh một đơn vị; y = 5 nằm ở hàng (8 - 5) * 128.
    expect((await decodePng(raster.body)).at(256, 384)).toEqual([255, 0, 0, 255]);

    // Cửa chỉ gần hình mới của tường: có cờ nghĩa là `blob_geom` mới đã được dùng.
    const flags = await get('impact-flags?state=open');
    expect(flags.body.flags).toHaveLength(1);
    expect(flags.body.flags[0]).toMatchObject({ targetOid: oidOf(2), sourceOid: oidOf(1), sourceCommit: commit });
  });

  it('nhanh dich doi giua chung: 409, khong de lai blob hay blob_geom; merge lai thi duoc', async () => {
    const { main } = await open();
    const next = await push(
      base().set(oidOf(1), WALL, coloredLine(0, 0, 10, 0, 'aci:1')).set(oidOf(3), DOOR, line(80, 80, 81, 80)),
      [main],
      'main di tiep',
    );
    const before = await rowCounts();

    // Giữ khóa dòng `refs`: lượt merge đọc main cũ, ghi blob, rồi chờ ở bước đẩy ref.
    const holder = await pool.connect();
    let pending: Promise<request.Response> | undefined;
    try {
      await holder.query('BEGIN');
      await holder.query(`UPDATE refs SET commit_hash = $1 WHERE name = 'refs/heads/main'`, [next]);
      pending = post('pulls/1/merge').then((result) => result);
      await waitForBlockedQuery();
      await holder.query('COMMIT');
    } finally {
      // Test hỏng giữa chừng cũng phải nhả khóa và đợi lượt merge, không để lọt sang test sau.
      await holder.query('ROLLBACK');
      holder.release();
      await pending;
    }
    const response = await pending;
    expect(response.status).toBe(409);
    expect(response.body.error.code).toBe('non_fast_forward');
    expect(await rowCounts()).toEqual(before);
    expect(await storedBlob(merged.hash)).toEqual({ objects: 0, geometries: 0 });

    expect((await post('pulls/1/merge')).status).toBe(200);
    expect(await storedBlob(merged.hash)).toEqual({ objects: 1, geometries: 1 });
  });
});

/** Đợi tới khi lượt merge **đã ghi `blob_geom`** và đang chờ khóa dòng `refs`. */
async function waitForBlockedQuery(): Promise<void> {
  for (let attempt = 0; attempt < 200; attempt += 1) {
    const result = await pool.query<{ n: string }>(
      `SELECT count(*) AS n FROM pg_stat_activity a
        WHERE a.datname = current_database() AND a.wait_event_type = 'Lock' AND a.query LIKE '%FROM refs%FOR UPDATE%'
          AND EXISTS (SELECT 1 FROM pg_locks l
                       WHERE l.pid = a.pid AND l.relation = 'blob_geom'::regclass AND l.mode = 'RowExclusiveLock')`,
    );
    if (Number(result.rows[0]?.n) > 0) return;
    await new Promise((resolve) => setTimeout(resolve, 25));
  }
  throw new Error('luot merge khong cho khoa refs');
}

describe('pull request: xung dot that van la xung dot', () => {
  it('hai ben cung doi hinh: 409 va liet ke nhu truoc', async () => {
    const base = new Drawing().set(oidOf(1), WALL, line(0, 0, 10, 0));
    await openPull(
      base,
      base.clone().set(oidOf(1), WALL, line(0, 0, 20, 0)),
      base.clone().set(oidOf(1), WALL, line(0, 0, 30, 0)),
    );
    const expected = [{ oid: oidOf(1), layer: null, kind: 'edit-edit' }];
    const detail = await get('pulls/1');
    expect(detail.body.mergeable).toBe(false);
    expect(detail.body.conflicts).toEqual(expected);

    const merge = await post('pulls/1/merge');
    expect(merge.status).toBe(409);
    expect(merge.body.error.code).toBe('merge_conflict');
    expect(merge.body.error.details).toEqual({ conflicts: expected, count: 1 });
  });

  it('vua co object gop duoc vua co xung dot: chi liet ke xung dot that, khong ghi gi', async () => {
    const base = new Drawing()
      .set(oidOf(1), WALL, line(0, 0, 10, 0))
      .set(oidOf(2), WALL, line(0, 1, 10, 1))
      .set(oidOf(3), WALL, line(0, 2, 10, 2));
    const ours = base
      .clone()
      .set(oidOf(1), WALL, coloredLine(0, 0, 10, 0, 'aci:1'))
      .set(oidOf(2), WALL, line(0, 1, 20, 1))
      .set(oidOf(3), WALL, coloredLine(0, 2, 10, 2, 'aci:3'));
    const theirs = base
      .clone()
      .set(oidOf(1), WALL, line(0, 0, 40, 0))
      .set(oidOf(2), WALL, line(0, 1, 30, 1))
      .set(oidOf(3), WALL, line(0, 2, 40, 2));
    await openPull(base, ours, theirs);
    const before = await rowCounts();

    const expected = [{ oid: oidOf(2), layer: null, kind: 'edit-edit' }];
    expect((await get('pulls/1')).body.conflicts).toEqual(expected);
    const merge = await post('pulls/1/merge');
    expect(merge.status).toBe(409);
    expect(merge.body.error.details).toEqual({ conflicts: expected, count: 1 });
    expect(await rowCounts()).toEqual(before);
  });
});

describe('mergeStoredContents doc kho theo lo', () => {
  /** 12 object: số chia hết cho 3 là xung đột thật, còn lại gộp được. */
  async function snapshots(): Promise<{ result: ReturnType<typeof mergeSnapshots>; bodies: Map<string, string> }> {
    const bodies = new Map<string, string>();
    const sides = { base: {}, ours: {}, theirs: {} } as Record<string, Record<string, { layer: string; blob: string }>>;
    const drawings = { base: new Drawing(), ours: new Drawing(), theirs: new Drawing() } as Record<string, Drawing>;
    const set = (side: string, i: number, entity: unknown): void => {
      const blob = blobOf(entity);
      bodies.set(blob.hash, blob.body);
      sides[side]![oidOf(i)] = { layer: 'A', blob: blob.hash };
      drawings[side]!.set(oidOf(i), 'A', entity);
    };
    for (let i = 1; i <= 12; i += 1) {
      set('base', i, line(0, i, 10, i));
      set('ours', i, i % 3 === 0 ? line(0, i, 15, i) : coloredLine(0, i, 10, i, 'aci:1'));
      set('theirs', i, line(0, i, 20, i));
    }
    const root = await push(drawings.base!, [], 'goc');
    await push(drawings.ours!, [root], 'ours');
    await push(drawings.theirs!, [root], 'theirs');
    const layers = { A: { name: 'A', props: { color: 'aci:7', linetype: 'continuous', lineweight: 'default' } } };
    const snapshot = (side: string): Snapshot => ({ layers, objects: sides[side]! });
    return { result: mergeSnapshots(snapshot('base'), snapshot('ours'), snapshot('theirs')), bodies };
  }

  async function run(
    result: ReturnType<typeof mergeSnapshots>,
    limits?: { conflicts: number; bytes: number },
  ): Promise<Awaited<ReturnType<typeof mergeStoredContents>>> {
    const client = await pool.connect();
    try {
      const repo = await client.query<{ id: number }>('SELECT id FROM repos LIMIT 1');
      return await mergeStoredContents(client, Number(repo.rows[0]?.id), result, limits);
    } finally {
      client.release();
    }
  }

  it('moi cach chia lo cho cung ket qua voi mergeContents, moi lo mot truy van', async () => {
    const { result, bodies } = await snapshots();
    const expected = mergeContents(result, (hash) => bodies.get(hash));
    expect(expected.conflicts).toHaveLength(4);
    expect(expected.blobs).toHaveLength(8);

    const cases: Array<[{ conflicts: number; bytes: number } | undefined, number]> = [
      [undefined, 1],
      [{ conflicts: 5, bytes: 1e9 }, 3],
      [{ conflicts: 500, bytes: 1 }, 12],
    ];
    for (const [limits, batches] of cases) {
      let reads = 0;
      const actual = await watchRows((rows) => {
        if (rows.some((row) => typeof row.body === 'string')) reads += 1;
      }, () => run(result, limits));
      expect(actual).toEqual(expected);
      expect(reads).toBe(batches);
    }

    const { bodies: count } = await countBodies(new Set(bodies.keys()), () => run(result));
    expect(count).toBe(36);
  });

  it('kho thieu blob thi nem loi, khong bao xung dot', async () => {
    const { result } = await snapshots();
    await pool.query('DELETE FROM objects WHERE hash = $1', [blobOf(line(0, 1, 10, 1)).hash]);
    await expect(run(result)).rejects.toMatchObject({
      code: 'bad_object',
      details: { reason: 'missing_reference' },
    });
  });
});
