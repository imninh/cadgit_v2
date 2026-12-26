/** quyền xem kho tổ chức, giới hạn đăng nhập, sửa kho, site admin cuối, đua PR, gửi mail lỗi, `\u0000`, dữ liệu hỏng. */

import { afterAll, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import request from 'supertest';
import type { Express } from 'express';
import type { Pool } from 'pg';

import { MAX_FAILURES, enforceRateLimit, rateLimitSizes, recordFailure, resetRateLimit, resetRateLimits } from '../src/auth/rateLimit.js';
import { resetMailTransporter } from '../src/mail/mailer.js';
import { bodyTailJsonbSql, bodyTypeSql } from '../src/read/blobTail.js';

import { commitOf, oidAt, REPO_URL, setRef, upload } from './bigDrawing.js';
import { blobOf, lineEntity, textEntity, type FactoryObject } from './factories.js';
import { createTestApp, createTestUser, resetDb, testPool } from './helpers.js';

const PASSWORD = 'mat-khau-123456';

let pool: Pool;
let app: Express;

beforeAll(() => {
  pool = testPool();
  app = createTestApp(pool);
});

afterAll(async () => {
  resetMailTransporter();
  await pool.end();
});

beforeEach(async () => {
  await resetDb(pool);
  resetRateLimit();
  resetRateLimits();
});

/** Tạo tài khoản rồi đăng nhập; trả id và cookie. */
async function userOf(login: string, options: { isSiteAdmin?: boolean } = {}): Promise<{ id: number; cookie: string }> {
  const { id } = await createTestUser(pool, { login, password: PASSWORD, ...options });
  const response = await request(app).post('/api/v1/auth/login').send({ username: login, password: PASSWORD });
  expect(response.status).toBe(200);
  return { id, cookie: String(response.headers['set-cookie']) };
}

const post = (cookie: string, path: string, body: object) =>
  request(app).post(`/api/v1${path}`).set('Cookie', cookie).send(body);
const patch = (cookie: string, path: string, body: object, to: Express = app) =>
  request(to).patch(`/api/v1${path}`).set('Cookie', cookie).send(body);

async function made(response: request.Test): Promise<request.Response> {
  const result = await response;
  expect(result.status).toBe(201);
  return result;
}

describe('kho cua to chuc (muc 5)', () => {
  it('chi liet ke kho nguoi goi doc duoc; so truy van khong tang theo so kho', async () => {
    const owner = await userOf('chu');
    const outsider = await userOf('ngoai');
    const member = await userOf('thanh-vien');
    await made(post(owner.cookie, '/orgs', { login: 'cty' }));
    await pool.query(`UPDATE organizations SET default_repo_permission = 'none'`);
    await pool.query(`INSERT INTO org_members (org_id, user_id, role) SELECT id, $1, 'member' FROM accounts WHERE login = 'cty'`, [member.id]);
    const add = (name: string, visibility: string) =>
      made(post(owner.cookie, '/orgs/cty/repos', { name, units: 'm', visibility }));
    await add('kin', 'private');
    await add('mo', 'public');
    const list = (cookie: string) => request(app).get('/api/v1/orgs/cty/repos').set('Cookie', cookie);
    const names = (response: request.Response) =>
      (response.body as Array<{ name: string; myPermission: string }>).map((r) => `${r.name}:${r.myPermission}`).sort();

    expect((await list(outsider.cookie)).status).toBe(404);
    expect(names(await list(member.cookie))).toEqual(['mo:read']);
    expect(names(await list(owner.cookie))).toEqual(['kin:admin', 'mo:admin']);

    const queries = async () => {
      const spy = vi.spyOn(pool, 'query');
      await list(owner.cookie);
      const count = spy.mock.calls.length;
      spy.mockRestore();
      return count;
    };
    const few = await queries();
    for (let i = 0; i < 6; i += 1) await add(`them-${i}`, 'private');
    expect(await queries()).toBe(few);
  });
});

describe('gioi han dang nhap sai (muc 6)', () => {
  it('qua gioi han thi mat khau dung cung 429, ke ca khi gui cung luc; het cua so thi vao duoc', async () => {
    await createTestUser(pool, { login: 'bido', password: PASSWORD });
    const login = (password: string) =>
      request(app).post('/api/v1/auth/login').send({ username: 'bido', password });
    const wrong = await Promise.all(Array.from({ length: 20 }, () => login('sai-roi')));
    expect(wrong.filter((r) => r.status === 401)).toHaveLength(MAX_FAILURES);

    const right = await login(PASSWORD);
    expect(right.status).toBe(429);
    expect(right.body.error.code).toBe('rate_limited');
    expect(Number(right.headers['retry-after'])).toBeGreaterThan(0);

    const later = vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 61 * 60 * 1000);
    try {
      expect((await login(PASSWORD)).status).toBe(200);
    } finally {
      later.mockRestore();
    }
  });

  it('khoa het han duoc don khoi hai bo dem', () => {
    const clock = vi.spyOn(Date, 'now');
    try {
      const start = 1_800_000_000_000;
      clock.mockReturnValue(start);
      for (let i = 0; i < 50; i += 1) {
        recordFailure(`ten-${i}`, '10.0.0.1');
        enforceRateLimit(`khoa-${i}`, 3, 1000, 'x');
      }
      expect(rateLimitSizes()).toEqual({ failures: 50, generic: 50 });
      clock.mockReturnValue(start + 2 * 60 * 60 * 1000);
      recordFailure('moi', '10.0.0.1');
      enforceRateLimit('moi', 3, 1000, 'x');
      expect(rateLimitSizes()).toEqual({ failures: 1, generic: 1 });
    } finally {
      clock.mockRestore();
    }
  });
});

describe('sua kho ban ve (muc 7)', () => {
  it('ten trung 409, ten sai 422', async () => {
    const { cookie } = await userOf('chu');
    for (const name of ['repo', 'da-co']) await made(post(cookie, '/repos', { name, units: 'm', visibility: 'private' }));
    const taken = await patch(cookie, '/repos/chu/repo', { name: 'DA-CO' });
    expect(taken.status).toBe(409);
    expect(taken.body.error.code).toBe('conflict');
    for (const name of ['co dau cach', 'a/b', '']) {
      const bad = await patch(cookie, '/repos/chu/repo', { name });
      expect(bad.status).toBe(422);
      expect(bad.body.error.details.fields[0].path).toBe('name');
    }
    expect((await patch(cookie, '/repos/chu/repo', { name: 'repo' })).status).toBe(200);
  });

  it('nhanh mac dinh phai co that; kho rong thi nhan moi ten hop le', async () => {
    const { id, cookie } = await userOf('chu');
    await made(post(cookie, '/repos', { name: 'repo', units: 'm', visibility: 'private' }));
    const set = (defaultBranch: string) => patch(cookie, '/repos/chu/repo', { defaultBranch });
    expect((await set('chua-co')).body.defaultBranch).toBe('chua-co');
    expect((await set('co dau cach')).status).toBe(422);
    expect((await set('')).status).toBe(422);

    const blob = blobOf(lineEntity(0, 0, 1, 1));
    const first = commitOf({ authorId: id, layers: [{ name: 'A', objects: [[oidAt(0), blob.hash]] }], parents: [], message: 'c' });
    await upload(app, cookie, [blob, ...first.objects]);
    await setRef(app, cookie, 'refs/heads/main', null, first.commit);
    const missing = await set('khong-co');
    expect(missing.status).toBe(422);
    expect(missing.body.error.details.fields[0].path).toBe('defaultBranch');
    // Gửi lại giá trị đang có thì không chặn việc sửa mô tả.
    expect((await patch(cookie, '/repos/chu/repo', { defaultBranch: 'chua-co', description: 'x' })).status).toBe(200);
    const full = await set('refs/heads/main');
    expect(full.status).toBe(200);
    expect(full.body.defaultBranch).toBe('main');
  });
});

describe('site admin cuoi cung va ten hien thi (muc 10, 11)', () => {
  it('khong khoa, khong ha quyen, khong tu xoa duoc site admin cuoi cung', async () => {
    const admin = await userOf('sep', { isSiteAdmin: true });
    for (const body of [{ disabled: true }, { isSiteAdmin: false }]) {
      const response = await patch(admin.cookie, '/admin/users/sep', body);
      expect(response.status).toBe(422);
    }
    const remove = () => request(app).delete('/api/v1/me').set('Cookie', admin.cookie).send({ password: PASSWORD });
    expect((await remove()).status).toBe(422);

    await userOf('sep2', { isSiteAdmin: true });
    expect((await remove()).status).toBe(202);
  });

  it('hai site admin ha quyen nhau cung luc: con lai dung mot', async () => {
    const a = await userOf('sep', { isSiteAdmin: true });
    const b = await userOf('sep2', { isSiteAdmin: true });
    const results = await Promise.all([
      patch(a.cookie, '/admin/users/sep2', { isSiteAdmin: false }),
      patch(b.cookie, '/admin/users/sep', { isSiteAdmin: false }),
    ]);
    // Người đến sau bị chặn: 422 (đã qua kiểm quyền) hoặc 403 (vừa mất quyền).
    expect(results.map((r) => r.status).sort()[0]).toBe(200);
    expect(results.filter((r) => r.status === 200)).toHaveLength(1);
    const left = await pool.query('SELECT 1 FROM users WHERE is_site_admin AND disabled_at IS NULL');
    expect(left.rows).toHaveLength(1);
  });

  it('doi ten hien thi cua nguoi khac', async () => {
    const admin = await userOf('sep', { isSiteAdmin: true });
    await userOf('nhanvien');
    const response = await patch(admin.cookie, '/admin/users/nhanvien', { displayName: 'Nhân Viên' });
    expect(response.status).toBe(200);
    expect(response.body.displayName).toBe('Nhân Viên');
  });
});

describe('quyen team tren kho ngoai to chuc (muc 12)', () => {
  it('kho khong doc duoc: 404 giong kho khong ton tai; kho doc duoc: 422', async () => {
    const owner = await userOf('chu');
    const other = await userOf('nguoi-khac');
    await made(post(owner.cookie, '/orgs', { login: 'cty' }));
    await made(post(owner.cookie, '/orgs/cty/teams', { name: 'Doi A', slug: 'doi-a' }));
    await made(post(other.cookie, '/repos', { name: 'kin', units: 'm', visibility: 'private' }));
    await made(post(other.cookie, '/repos', { name: 'mo', units: 'm', visibility: 'public' }));
    const url = (repo: string) => `/api/v1/orgs/cty/teams/doi-a/repos/nguoi-khac/${repo}`;
    const put = (repo: string) => request(app).put(url(repo)).set('Cookie', owner.cookie).send({ permission: 'read' });
    const remove = (repo: string) => request(app).delete(url(repo)).set('Cookie', owner.cookie);

    const hidden = await put('kin');
    const missing = await put('khong-co');
    expect(hidden.status).toBe(404);
    expect(hidden.body).toEqual(missing.body);
    expect((await put('mo')).status).toBe(422);
    const hiddenRemoval = await remove('kin');
    expect(hiddenRemoval.status).toBe(404);
    expect(hiddenRemoval.body).toEqual((await remove('khong-co')).body);
  });
});

describe('gui mail (muc 14)', () => {
  it('doi email: qua 5 lan mot gio thi 429', async () => {
    const { cookie } = await userOf('doi');
    const change = () => patch(cookie, '/me/email', { email: 'moi@example.test', password: 'sai-mat-khau' });
    for (let i = 0; i < 5; i += 1) expect((await change()).status).toBe(401);
    const limited = await change();
    expect(limited.status).toBe(429);
    expect(Number(limited.headers['retry-after'])).toBeGreaterThan(0);
  });

  it('may chu mail khong chay: doi email bao ro va email giu nguyen, gui lai van 204', async () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const broken = createTestApp(pool, undefined, {
      smtp: { host: '127.0.0.1', port: 1, secure: false, user: '', password: '' },
    });
    try {
      const { cookie } = await userOf('doi');
      const failed = await patch(cookie, '/me/email', { email: 'moi@example.test', password: PASSWORD }, broken);
      expect(failed.status).toBe(503);
      expect(failed.body.error.message).toContain('Chưa gửi được mail xác thực');
      const me = await request(app).get('/api/v1/me').set('Cookie', cookie);
      expect(me.body.email).toBe('doi@example.test');

      await pool.query("UPDATE users SET email_verified_at = NULL WHERE email = 'doi@example.test'");
      const resent = await request(broken).post('/api/v1/auth/email/resend').set('Cookie', cookie);
      expect(resent.status).toBe(204);
      expect(log).toHaveBeenCalled();
    } finally {
      log.mockRestore();
      resetMailTransporter();
    }
  });
});

describe('du lieu ban ve', () => {
  let cookie: string;
  let authorId: number;

  beforeEach(async () => {
    ({ id: authorId, cookie } = await userOf('chu'));
    await made(post(cookie, '/repos', { name: 'repo', units: 'm', visibility: 'private' }));
  });

  async function push(branch: string, blobs: readonly FactoryObject[], parents: string[] = []): Promise<string> {
    const commit = commitOf({
      authorId,
      layers: [{ name: 'A', objects: blobs.map((blob, i) => [oidAt(i), blob.hash] as const) }],
      parents,
      message: branch,
    });
    await upload(app, cookie, [...blobs, ...commit.objects]);
    await setRef(app, cookie, `refs/heads/${branch}`, null, commit.commit);
    return commit.commit;
  }
  const get = (path: string) => request(app).get(`${REPO_URL}${path}`).set('Cookie', cookie);

  it('mot object chua \\u0000 khong lam hong route doc nao (muc 15)', async () => {
    const odd = { color: 'aci:1', linetype: 'la\\u0000', lineweight: 'bylayer' };
    const line = lineEntity(0, 0, 100, 100) as Record<string, unknown>;
    const first = await push('main', [blobOf(lineEntity(0, 0, 50, 50))]);
    const second = await push(
      'sua',
      [blobOf({ ...line, props: odd }), blobOf(textEntity(10, 10, 'a\u0000b')), blobOf(lineEntity(1, 1, 90, 90))],
      [first],
    );
    const features = await get('/features?ref=sua');
    expect(features.status).toBe(200);
    expect(features.body.features.map((f: { properties: { type: string } }) => f.properties.type).sort()).toEqual([
      'Line', 'Line', 'Text',
    ]);
    const tile = await get('/tiles/10/0/0?ref=sua').buffer(true).parse((res, done) => {
      const chunks: Buffer[] = [];
      res.on('data', (chunk: Buffer) => chunks.push(chunk));
      res.on('end', () => done(null, Buffer.concat(chunks)));
    });
    expect(tile.status).toBe(200);
    expect((tile.body as Buffer).toString('latin1')).toContain('la\\u0000');
    for (const path of [`/commits/${second}/diff`, `/compare/${first}...${second}`, '/stats?ref=sua', '/layers?ref=sua']) {
      const response = await get(path);
      expect(response.status, path).toBe(200);
    }
  });

  it('bieu thuc SQL doc props giu nguyen dau gach cheo (muc 15)', async () => {
    const read = async (linetype: string) => {
      const { body } = blobOf({ ...(lineEntity(0, 0, 1, 1) as object), props: { color: 'bylayer', linetype, lineweight: 'bylayer' } });
      const result = await pool.query<{ linetype: string; type: string }>(
        `SELECT ${bodyTailJsonbSql('$1::text')} -> 'props' ->> 'linetype' AS linetype, ${bodyTypeSql('$1::text')} AS type`,
        [body],
      );
      expect(result.rows[0]?.type).toBe('Line');
      return result.rows[0]?.linetype;
    };
    for (const linetype of ['a\\b\\\\c"dé', 'x\\u0000y', ',"props":']) expect(await read(linetype)).toBe(linetype);
  });

  async function twoBranches(): Promise<string> {
    const base = await push('main', [blobOf(lineEntity(0, 0, 1, 1))]);
    await push('sua', [blobOf(lineEntity(0, 0, 2, 2))], [base]);
    await push('tot', [blobOf(lineEntity(0, 0, 3, 3))], [base]);
    for (const head of ['sua', 'tot']) await made(post(cookie, '/repos/chu/repo/pulls', { title: head, head, base: 'main' }));
    return base;
  }

  it('PR thu gop hong tra mergeable null, danh sach va dashboard van chay (muc 16)', async () => {
    const base = await twoBranches();
    const commit = commitOf({ authorId, layers: [{ name: 'A', objects: [[oidAt(9), blobOf(lineEntity(0, 0, 9, 9)).hash]] }], parents: [base], message: 'hong' });
    await upload(app, cookie, [blobOf(lineEntity(0, 0, 9, 9)), ...commit.objects]);
    await pool.query('DELETE FROM objects WHERE hash = $1', [commit.root]);
    await pool.query("UPDATE refs SET commit_hash = $1 WHERE name = 'refs/heads/sua'", [commit.commit]);
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    try {
      const list = await get('/pulls');
      expect(list.status).toBe(200);
      const items = (Array.isArray(list.body) ? list.body : list.body.pulls) as Array<{ title: string; mergeable: boolean | null }>;
      expect(items.map((p) => [p.title, p.mergeable]).sort()).toEqual([['sua', null], ['tot', true]]);
      const board = await request(app).get('/api/v1/me/dashboard').set('Cookie', cookie);
      expect(board.status).toBe(200);
      const pulls = board.body.attention.pulls as Array<{ title: string; mergeable: boolean | null }>;
      expect(pulls.map((p) => [p.title, p.mergeable]).sort()).toEqual([['sua', null], ['tot', true]]);
      expect(log.mock.calls.some((call) => String(call[0]).includes('refs/heads/sua'))).toBe(true);
    } finally {
      log.mockRestore();
    }
  });

  it('dong PR trong luc merge dang chay: PR van la merged (muc 9)', async () => {
    await twoBranches();
    const client = await pool.connect();
    try {
      await client.query('BEGIN');
      await client.query('SELECT 1 FROM pull_requests WHERE number = 1 FOR UPDATE');
      const closing = patch(cookie, '/repos/chu/repo/pulls/1', { state: 'closed' }).then((response) => response);
      // Đợi yêu cầu đóng thật sự đứng chờ khóa hàng.
      await vi.waitFor(async () => {
        const waiting = await pool.query("SELECT 1 FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()");
        expect(waiting.rows.length).toBeGreaterThan(0);
      }, 5000);
      await client.query("UPDATE pull_requests SET state = 'merged', merged_at = now() WHERE number = 1");
      await client.query('COMMIT');
      expect((await closing).status).toBe(422);
    } finally {
      client.release();
    }
    const state = await pool.query<{ state: string }>('SELECT state FROM pull_requests WHERE number = 1');
    expect(state.rows[0]?.state).toBe('merged');
  });
});
