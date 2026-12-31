/**
 * Phân trang thay đổi của commit, so sánh, chi tiết PR; giới hạn của diff
 * GeoJSON và `/features`. DB thật, dữ liệu tự dựng.
 */

import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import request from 'supertest';
import type { Express } from 'express';
import type { Pool } from 'pg';

import { compareCodePoints, diffTrees, type Change, type DiffResult } from '@cadgit/core';

import { findUserByLogin } from '../src/accounts/repository.js';
import { resetRateLimit } from '../src/auth/rateLimit.js';
import { loadTreeClosure } from '../src/git/commitIngest.js';
import { MAX_DIFF_CHANGES } from '../src/read/changePage.js';
import { MAX_FEATURES } from '../src/read/features.js';
import { createRepo } from '../src/repos/repository.js';

import { REPO_URL, commitOf, oidAt, setRef, upload, watchRows } from './bigDrawing.js';
import { blobOf, lineEntity } from './factories.js';
import { createTestApp, createTestUser, resetDb, testPool } from './helpers.js';
import { buildSampleHistory, type LayerSpec } from './readFixtures.js';

type Entry = readonly [string, string];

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
  await createTestUser(pool, { login: 'chu', password: 'mat-khau-123456' });
  const owner = await findUserByLogin(pool, 'chu');
  if (owner === undefined) throw new Error('thieu user');
  authorId = owner.id;
  const repo = await createRepo(pool, {
    ownerId: owner.id, ownerKind: 'user', name: 'repo', visibility: 'private', units: 'm', orgId: null,
  });
  if (repo === undefined) throw new Error('khong tao duoc repo');
  repoId = repo.id;
  const login = await request(app).post('/api/v1/auth/login').send({ username: 'chu', password: 'mat-khau-123456' });
  cookie = String(login.headers['set-cookie']);
});

async function get(path: string, query: Record<string, string | number> = {}) {
  resetRateLimit();
  return request(app).get(`${REPO_URL}${path}`).query(query).set('Cookie', cookie);
}

const BLOBS = Array.from({ length: 12 }, (_, i) => blobOf(lineEntity(i, 0, i + 1, 1)));
const blob = (index: number): string => (BLOBS[index] as (typeof BLOBS)[number]).hash;

/** Gửi một commit, trả mã băm. */
async function push(layers: readonly LayerSpec[], parents: readonly string[], message: string): Promise<string> {
  const built = commitOf({ authorId, layers, parents, message });
  await upload(app, cookie, [...BLOBS, ...built.objects]);
  return built.commit;
}

/** So hai cây ĐẦY ĐỦ bằng `core-ts`, không qua bảng `commit_changes`. */
async function diffByTrees(hash: string): Promise<DiffResult> {
  const row = await pool.query<{ tree: string; parent: string | null }>(
    `SELECT c.tree, (SELECT p.tree FROM commits p WHERE p.repo_id = c.repo_id AND p.hash = c.parents[1]) AS parent
       FROM commits c WHERE c.repo_id = $1 AND c.hash = $2`,
    [repoId, hash],
  );
  const { tree, parent } = row.rows[0] as { tree: string; parent: string | null };
  const client = await pool.connect();
  try {
    const store = await loadTreeClosure(client, repoId, parent === null ? [tree] : [parent, tree], true);
    return diffTrees(parent, tree, (key) => store.get(key));
  } finally {
    client.release();
  }
}

/** Thứ tự của hợp đồng: layer KEY (mới, không có thì cũ) rồi oid. */
function inOrder(changes: readonly Change[]): Change[] {
  const key = (change: Change): string => change.newLayer ?? change.oldLayer ?? '';
  return [...changes].sort((a, b) => compareCodePoints(key(a), key(b)) || compareCodePoints(a.oid, b.oid));
}

/** Đọc hết các trang rồi nối lại. */
async function allPages(path: string, limit: number, query: Record<string, string> = {}): Promise<Array<Change & { type?: string }>> {
  const out: Array<Change & { type?: string }> = [];
  for (;;) {
    const response = await get(path, { ...query, limit, offset: out.length });
    expect(response.status).toBe(200);
    expect(response.body.changes.length).toBeLessThanOrEqual(limit);
    out.push(...response.body.changes);
    if (response.body.changes.length === 0) {
      expect(out).toHaveLength(response.body.totalChanges);
      return out;
    }
  }
}

function withoutType(changes: ReadonlyArray<Change & { type?: string }>): Change[] {
  return changes.map(({ type: _type, ...change }) => change);
}

/** Commit gốc và commit sửa có đủ add, delete, modify, move, đổi thuộc tính layer, layer có dấu. */
async function pushVaried(): Promise<{ base: string; next: string }> {
  const at = (from: number, to: number, blobIndex: number): Entry[] =>
    Array.from({ length: to - from }, (_, i) => [oidAt(from + i), blob(blobIndex)] as const);
  const base = await push(
    [
      { name: 'Z', objects: at(0, 6, 0) },
      { name: 'Đường', objects: at(6, 12, 1) },
      { name: 'a_1', objects: at(12, 18, 2) },
    ],
    [],
    'goc',
  );
  const next = await push(
    [
      { name: 'Z', props: { color: 'aci:1', linetype: 'continuous', lineweight: 'default' }, objects: at(0, 3, 0) },
      { name: 'Đường', objects: [...at(6, 9, 3), ...at(9, 12, 1), ...at(3, 5, 0)] },
      // oid 12..14 vừa đổi nội dung vừa sang layer mới: phải là `modify`.
      { name: 'moi', objects: [...at(12, 15, 4), ...at(20, 24, 5)] },
    ],
    [base],
    'sua nhieu loai',
  );
  return { base, next };
}

describe('commit_changes khớp diffTrees', () => {
  it('commit thường, commit gốc, commit merge: mọi trang nối lại đúng bằng so hai cây', async () => {
    const history = await buildSampleHistory(app, cookie, authorId);
    const kinds = new Set<string>();
    for (const hash of history.commits) {
      const expected = await diffByTrees(hash);
      const detail = await get(`/commits/${hash}`);
      expect(withoutType(await allPages(`/commits/${hash}`, 1))).toEqual(inOrder(expected.changes));
      expect(detail.body.layerChanges).toEqual(expected.layerChanges);
      expect(detail.body.changeCount).toBe(expected.changes.length);
      for (const change of expected.changes) kinds.add(change.change);
    }
    expect(history.commits).toContain(history.merge);
    expect([...kinds].sort()).toEqual(['add', 'delete', 'modify']);
  });

  it('đổi layer, đổi cả layer lẫn nội dung, đổi thuộc tính layer, layer có dấu', async () => {
    const { base, next } = await pushVaried();
    for (const hash of [base, next]) {
      const expected = await diffByTrees(hash);
      const got = await allPages(`/commits/${hash}`, 4);
      expect(withoutType(got)).toEqual(inOrder(expected.changes));
      expect(got.every((change) => change.type === 'Line')).toBe(true);
      const detail = await get(`/commits/${hash}`);
      expect(detail.body.layerChanges).toEqual(expected.layerChanges);
    }
    const detail = await get(`/commits/${next}`, { limit: 1 });
    expect(detail.body.changeKinds).toEqual({ add: 4, delete: 4, modify: 6, move: 2 });
    expect(detail.body.totalChanges).toBe(16);
    expect(detail.body.changes).toHaveLength(1);
  });

  it('commit merge do server tạo từ pull request', async () => {
    const base = await push([{ name: 'A', objects: [[oidAt(1), blob(0)], [oidAt(2), blob(0)]] }], [], 'goc');
    const main = await push([{ name: 'A', objects: [[oidAt(1), blob(1)], [oidAt(2), blob(0)]] }], [base], 'main');
    const head = await push(
      [{ name: 'A', objects: [[oidAt(1), blob(0)]] }, { name: 'B', objects: [[oidAt(2), blob(0)], [oidAt(3), blob(2)]] }],
      [base],
      'nhanh',
    );
    await setRef(app, cookie, 'refs/heads/main', null, main);
    await setRef(app, cookie, 'refs/heads/nhanh', null, head);
    const opened = await request(app).post(`${REPO_URL}/pulls`).set('Cookie', cookie).send({ title: 'x', head: 'nhanh', base: 'main' });
    expect(opened.status).toBe(201);
    const merged = await request(app).post(`${REPO_URL}/pulls/1/merge`).set('Cookie', cookie);
    expect(merged.status).toBe(200);
    const hash = String(merged.body.mergeCommit);
    const expected = await diffByTrees(hash);
    const detail = await get(`/commits/${hash}`);
    expect(detail.body.isMerge).toBe(true);
    expect(detail.body.changeKinds).toEqual({ add: 1, delete: 0, modify: 0, move: 1 });
    expect(withoutType(detail.body.changes)).toEqual(inOrder(expected.changes));
    expect(detail.body.layerChanges).toEqual(expected.layerChanges);
  });

  it('không đọc bucket hay blob nào để trả chi tiết commit', async () => {
    const { next } = await pushVaried();
    const read: string[] = [];
    await watchRows((rows) => {
      for (const row of rows) if (typeof row.body === 'string') read.push(row.body);
    }, () => get(`/commits/${next}`));
    const kinds = read.map((body) => (JSON.parse(body) as { t?: string }).t);
    expect(kinds).toContain('layer');
    expect(kinds.every((kind) => kind === 'root' || kind === 'layer')).toBe(true);
  });
});

describe('phân trang và lọc', () => {
  it('commit và so sánh cho cùng thứ tự, cùng tổng; lọc layer tính cả layer cũ lẫn mới', async () => {
    const { base, next } = await pushVaried();
    const compare = `/compare/${base}...${next}`;
    const whole = await allPages(`/commits/${next}`, 5);
    expect(await allPages(compare, 3)).toEqual(withoutType(whole));

    for (const layer of ['Z', 'ĐƯỜNG', 'MOI', 'KHONG-CO']) {
      const expected = withoutType(whole).filter((change) => change.oldLayer === layer || change.newLayer === layer);
      for (const path of [`/commits/${next}`, compare]) {
        const page = await get(path, { layer, limit: 2 });
        expect(page.body.totalChanges).toBe(expected.length);
        const kinds = page.body.changeKinds as Record<string, number>;
        expect(Object.values(kinds).reduce((sum, n) => sum + n, 0)).toBe(expected.length);
        expect(withoutType(await allPages(path, 2, { layer }))).toEqual(expected);
      }
    }
    // Lọc không đổi `changeCount` của cả commit.
    expect((await get(`/commits/${next}`, { layer: 'Z' })).body.changeCount).toBe(16);
  });

  it('tham số sai -> 422; trang vượt cuối -> rỗng nhưng vẫn có tổng', async () => {
    const { base, next } = await pushVaried();
    for (const path of [`/commits/${next}`, `/compare/${base}...${next}`]) {
      const bad: Array<Record<string, string | number>> = [{ limit: 0 }, { limit: 1001 }, { offset: -1 }, { offset: 'x' }];
      for (const query of bad) {
        expect((await get(path, query)).status).toBe(422);
      }
      const past = await get(path, { offset: 1000 });
      expect(past.body).toMatchObject({ changes: [], totalChanges: 16 });
    }
  });
});

describe('giới hạn', () => {
  /** `count` object dùng chung một blob: cây đủ lớn mà nạp nhanh. */
  const many = (count: number, start = 0): Entry[] =>
    Array.from({ length: count }, (_, i) => [oidAt(start + i), blob(0)] as const);

  it('diff GeoJSON trên 20.000 thay đổi -> 409 diff_too_large, đúng 20.000 thì vẫn trả', async () => {
    const root = await push([{ name: 'A', objects: many(1) }], [], 'goc');
    const atLimit = await push([{ name: 'A', objects: many(1 + MAX_DIFF_CHANGES) }], [root], 'dung tran');
    const over = await push([{ name: 'A', objects: many(2 + MAX_DIFF_CHANGES) }], [root], 'qua tran');
    await setRef(app, cookie, 'refs/heads/main', null, root);
    await setRef(app, cookie, 'refs/heads/lon', null, over);

    const drawn = await get(`/commits/${atLimit}/diff`);
    expect(drawn.status).toBe(200);
    expect(drawn.body.added.features).toHaveLength(MAX_DIFF_CHANGES);

    for (const response of [
      await get(`/commits/${over}/diff`),
      await get('/compare/main...lon', { format: 'geojson' }),
    ]) {
      expect(response.status).toBe(409);
      expect(response.body.error.code).toBe('diff_too_large');
      expect(response.body.error.details).toEqual({ changeCount: MAX_DIFF_CHANGES + 1, max: MAX_DIFF_CHANGES });
    }

    // Danh sách vẫn đọc được, mặc định 500 dòng; chi tiết PR cũng vậy.
    const detail = await get(`/commits/${over}`);
    expect(detail.body.changes).toHaveLength(500);
    expect(detail.body.totalChanges).toBe(MAX_DIFF_CHANGES + 1);
    const opened = await request(app).post(`${REPO_URL}/pulls`).set('Cookie', cookie).send({ title: 'lon', head: 'lon', base: 'main' });
    expect(opened.status).toBe(201);
    const pull = await get('/pulls/1');
    expect(pull.body.changes).toHaveLength(500);
    expect(pull.body.totalChanges).toBe(MAX_DIFF_CHANGES + 1);
    expect(pull.body.changes).toEqual((await get('/compare/main...lon')).body.changes);
    const listed = await get('/pulls');
    expect(listed.body[0]).not.toHaveProperty('totalChanges');
    expect(listed.body[0]).not.toHaveProperty('changes');
  }, 120_000);

  it('/features trên 50.000 object -> 409 too_many_objects trước khi dựng hình; lọc xuống dưới trần thì trả', async () => {
    const commit = await push(
      [{ name: 'LON', objects: many(MAX_FEATURES) }, { name: 'NHO', objects: many(1, MAX_FEATURES) }],
      [],
      'lon',
    );
    await setRef(app, cookie, 'refs/heads/main', null, commit);

    let geometryRows = 0;
    const whole = await watchRows((rows) => {
      geometryRows += rows.filter((row) => 'geojson' in row).length;
    }, () => get('/features'));
    expect(whole.status).toBe(409);
    expect(whole.body.error).toMatchObject({
      code: 'too_many_objects',
      details: { objectCount: MAX_FEATURES + 1, max: MAX_FEATURES },
    });
    expect(geometryRows).toBe(0);

    // Blob 0 là đoạn (0,0)-(1,1): khung nhìn chứa nó vẫn khớp mọi object.
    expect((await get('/features', { bbox: '-1,-1,2,2' })).body.error.code).toBe('too_many_objects');
    const away = await get('/features', { bbox: '100,100,101,101' });
    expect(away.status).toBe(200);
    expect(away.body.features).toEqual([]);

    const small = await get('/features', { layers: 'NHO' });
    expect(small.status).toBe(200);
    expect(small.body.features).toHaveLength(1);
  }, 120_000);
});
