/** Trang chủ — `GET /me/dashboard`. DB thật; dữ liệu là fixture tự dựng. */

import type { Pool } from 'pg';
import request from 'supertest';
import { afterAll, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';

import { resetRateLimit } from '../src/auth/rateLimit.js';
import { countTreeObjects } from '../src/git/treeObjects.js';
import type { DashboardOut } from '../src/read/dashboard.js';
import { setCollaborator } from '../src/repos/collaborators.js';
import { createRepo } from '../src/repos/repository.js';

import { commitOf, oidAt } from './bigDrawing.js';
import { blobOf, lineEntity, type FactoryObject } from './factories.js';
import { createTestApp, createTestUser, resetDb, testPool } from './helpers.js';
import { loginCookie } from './rasterFixtures.js';

const PASSWORD = 'mat-khau-123456';

describe('trang chủ', () => {
  let pool: Pool;
  let app: ReturnType<typeof createTestApp>;
  let chu: number;
  let ngoai: number;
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
    chu = (await createTestUser(pool, { login: 'chu', password: PASSWORD })).id;
    ngoai = (await createTestUser(pool, { login: 'ngoai', password: PASSWORD })).id;
    await createTestUser(pool, { login: 'boss', password: PASSWORD, isSiteAdmin: true });
    cookie = await loginCookie(app, 'chu');
  });

  async function makeRepo(name: string, ownerId = chu, visibility: 'private' | 'public' = 'private'): Promise<number> {
    const repo = await createRepo(pool, { ownerId, ownerKind: 'user', name, visibility, units: 'm', orgId: null });
    if (repo === undefined) throw new Error('không tạo được kho');
    return repo.id;
  }

  async function dashboard(as = cookie): Promise<DashboardOut> {
    const response = await request(app).get('/api/v1/me/dashboard').set('Cookie', as);
    expect(response.status).toBe(200);
    return response.body as DashboardOut;
  }

  /** Đẩy commit qua API; `xs` là hoành độ của từng object, theo thứ tự oid. */
  async function push(
    repo: string,
    ref: string,
    xs: readonly number[],
    options: { parent?: string; old?: string | null; as?: string; authorId?: number } = {},
  ): Promise<string> {
    const { parent, old = parent ?? null, as = cookie, authorId = chu } = options;
    const blobs = xs.map((x) => blobOf(lineEntity(x, 0, x + 1, 1)));
    const half = Math.ceil(xs.length / 2);
    const entries = blobs.map((blob, i) => [oidAt(i), blob.hash] as const);
    const { objects, commit } = commitOf({
      authorId,
      layers: [
        { name: 'A', objects: entries.slice(0, half) },
        { name: 'B', objects: entries.slice(half) },
      ],
      parents: parent === undefined ? [] : [parent],
      message: `c ${xs.join(',').slice(0, 40)}`,
    });
    const unique = [...new Map([...blobs, ...objects].map((o): [string, FactoryObject] => [o.hash, o])).values()];
    const sent = await request(app).post(`/api/v1/repos/${repo}/git/objects`).set('Cookie', as).send({ objects: unique });
    expect(sent.status).toBe(200);
    const moved = await request(app)
      .post(`/api/v1/repos/${repo}/git/refs/update`)
      .set('Cookie', as)
      .send({ ref: `refs/heads/${ref}`, old, new: commit });
    expect(moved.status).toBe(200);
    return commit;
  }

  async function openPull(repo: string, head: string): Promise<void> {
    const response = await request(app)
      .post(`/api/v1/repos/${repo}/pulls`)
      .set('Cookie', cookie)
      .send({ title: `PR ${head}`, head, base: 'main' });
    expect(response.status).toBe(201);
  }

  async function flag(repoId: number, target: number, source: number, commit: string, resolved = false): Promise<void> {
    await pool.query(
      `INSERT INTO impact_flags (repo_id, target_oid, source_oid, source_commit, distance, resolved_commit)
       VALUES ($1, $2, $3, $4, 1, $5)`,
      [repoId, oidAt(target), oidAt(source), commit, resolved ? commit : null],
    );
  }

  it('chưa đăng nhập thì 401; chưa có gì thì rỗng', async () => {
    expect((await request(app).get('/api/v1/me/dashboard')).status).toBe(401);
    expect(await dashboard()).toEqual({
      thumbnailKey: expect.stringMatching(/^.{1,64}$/) as string,
      recent: [],
      attention: { openPullCount: 0, pulls: [], reviews: [], unreadNotifications: 0 },
    });
  });

  it('bản vẽ gần đây: nhánh mặc định đổi sau cùng đứng trước, bỏ kho chưa có commit, tối đa 6', async () => {
    for (let i = 0; i < 8; i += 1) {
      await makeRepo(`kho-${i}`);
      if (i !== 7) await push(`chu/kho-${i}`, 'main', [i]);
    }
    const first = await push('chu/kho-0', 'phu', [5, 6]);
    expect((await dashboard()).recent.map((r) => r.repo.name)).toEqual(['kho-6', 'kho-5', 'kho-4', 'kho-3', 'kho-2', 'kho-1']);

    const collaborator = await loginCookie(app, 'ngoai');
    const kho1 = (await pool.query<{ id: number }>("SELECT id FROM repos WHERE name = 'kho-1'")).rows[0]?.id as number;
    await setCollaborator(pool, kho1, ngoai, 'write', false);
    const old = (await dashboard()).recent.at(-1)?.commit as string;
    const commit = await push('chu/kho-1', 'main', [1, 2, 3], { parent: old, as: collaborator, authorId: ngoai });
    const [latest] = (await dashboard()).recent;
    expect(latest).toMatchObject({
      repo: { owner: 'chu', name: 'kho-1', fullName: 'chu/kho-1' },
      visibility: 'private',
      commit,
      objectCount: 3,
      updatedBy: { id: ngoai, login: 'ngoai' },
      openReviewCount: 0,
    });
    expect(Math.abs(Date.now() - Date.parse(latest?.updatedAt ?? ''))).toBeLessThan(60_000);
    expect(first).toMatch(/^[0-9a-f]{64}$/);
  });

  it('đếm object từ cỡ bucket khớp với số object thật, không đọc thân bucket', async () => {
    const a = await makeRepo('a');
    const b = await makeRepo('b');
    const sizes = [700, 1];
    const roots: string[] = [];
    for (const [i, name] of ['a', 'b'].entries()) {
      const commit = await push(`chu/${name}`, 'main', Array.from({ length: sizes[i] as number }, (_, x) => x));
      roots.push((await pool.query<{ tree: string }>('SELECT tree FROM commits WHERE hash = $1', [commit])).rows[0]?.tree as string);
    }
    const trees = [
      { repoId: a, root: roots[0] as string },
      { repoId: b, root: roots[1] as string },
      { repoId: a, root: roots[0] as string },
    ];
    const query = vi.spyOn(pool, 'query');
    expect(await countTreeObjects(pool, trees)).toEqual([700, 1, 700]);
    expect(query).toHaveBeenCalledTimes(3);
    query.mockRestore();
    expect(await countTreeObjects(pool, [])).toEqual([]);
  });

  it('pull request: xung đột trước, rồi mới nhất; mất nhánh thì null; đếm cả phần không liệt kê', async () => {
    await makeRepo('repo');
    const base = await push('chu/repo', 'main', [0, 10]);
    await push('chu/repo', 'dung', [1, 10], { parent: base, old: null });
    await openPull('chu/repo', 'dung');
    for (const [i, name] of ['s1', 's2', 's3', 's4', 'mat'].entries()) {
      await push('chu/repo', name, [0, 20 + i], { parent: base, old: null });
      await openPull('chu/repo', name);
    }
    await push('chu/repo', 'main', [2, 10], { parent: base });
    await pool.query("DELETE FROM refs WHERE name = 'refs/heads/mat'");
    const { attention } = await dashboard();
    expect(attention.openPullCount).toBe(6);
    expect(attention.pulls.map((p) => [p.title, p.mergeable])).toEqual([
      ['PR dung', false],
      ['PR mat', null],
      ['PR s4', true],
      ['PR s3', true],
      ['PR s2', true],
    ]);
    expect(attention.pulls[0]).toMatchObject({ number: 1, repo: { fullName: 'chu/repo' } });
  });

  it('cần xem lại: đếm object đích và cặp gây ra khác nhau, bỏ cờ đã xem', async () => {
    const a = await makeRepo('a');
    const b = await makeRepo('b');
    await push('chu/b', 'main', [1]);
    await flag(a, 1, 10, 'x');
    await flag(b, 1, 10, 'x');
    await flag(b, 2, 10, 'x');
    await flag(b, 2, 11, 'x');
    await flag(b, 3, 12, 'y', true);
    const { attention, recent } = await dashboard();
    expect(attention.reviews).toEqual([
      { repo: { owner: 'chu', name: 'b', fullName: 'chu/b' }, objectCount: 2, causeCount: 2 },
      { repo: { owner: 'chu', name: 'a', fullName: 'chu/a' }, objectCount: 1, causeCount: 1 },
    ]);
    expect(recent[0]?.openReviewCount).toBe(2);
  });

  it('quyền: Read thấy bản vẽ nhưng không có việc phải làm; site admin không thấy thêm', async () => {
    const repo = await makeRepo('repo');
    const base = await push('chu/repo', 'main', [0]);
    await push('chu/repo', 'sua', [1], { parent: base, old: null });
    await openPull('chu/repo', 'sua');
    await flag(repo, 1, 2, 'x');
    for (const account of ['ngoai', 'boss']) {
      const hidden = await dashboard(await loginCookie(app, account));
      expect(hidden.recent).toEqual([]);
      expect(hidden.attention).toEqual({ openPullCount: 0, pulls: [], reviews: [], unreadNotifications: 0 });
    }

    await setCollaborator(pool, repo, ngoai, 'read', false);
    const reader = await loginCookie(app, 'ngoai');
    const seen = await dashboard(reader);
    expect(seen.recent).toHaveLength(1);
    expect(seen.recent[0]?.openReviewCount).toBe(1);
    expect(seen.attention).toMatchObject({ openPullCount: 0, pulls: [], reviews: [] });

    await setCollaborator(pool, repo, ngoai, 'write', false);
    const writer = await dashboard(reader);
    expect(writer.attention.pulls).toHaveLength(1);
    expect(writer.attention.reviews).toHaveLength(1);
  });

  it('thông báo chưa đọc: chỉ của mình, chưa đọc, ở kho còn đọc được', async () => {
    const mine = await makeRepo('repo');
    const hidden = await makeRepo('kin', ngoai);
    for (const [account, repo, read] of [[chu, mine, false], [chu, mine, true], [chu, hidden, false], [ngoai, mine, false]] as const) {
      await pool.query('INSERT INTO notifications (account_id, repo_id, kind, read_at) VALUES ($1, $2, $3, $4)', [
        account,
        repo,
        'push',
        read ? new Date() : null,
      ]);
    }
    expect((await dashboard()).attention.unreadNotifications).toBe(1);
  });

  it('số truy vấn không tăng theo số kho; kết quả gộp dùng lại bộ nhớ', async () => {
    const fill = async (from: number, to: number): Promise<void> => {
      for (let i = from; i < to; i += 1) {
        const repo = await makeRepo(`kho-${i}`);
        const base = await push(`chu/kho-${i}`, 'main', [0]);
        await push(`chu/kho-${i}`, 'sua', [0, 1], { parent: base, old: null });
        await openPull(`chu/kho-${i}`, 'sua');
        await flag(repo, 1, 2, 'x');
      }
    };
    const countQueries = async (): Promise<number> => {
      await dashboard();
      const query = vi.spyOn(pool, 'query');
      await dashboard();
      const calls = query.mock.calls.length;
      query.mockRestore();
      return calls;
    };
    await fill(0, 2);
    const few = await countQueries();
    await fill(2, 14);
    expect(await countQueries()).toBe(few);
    expect(few).toBeLessThanOrEqual(15);
    console.log(`GET /me/dashboard: ${few} truy van`);
  }, 60_000);
});
