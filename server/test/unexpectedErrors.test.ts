/**
 * lỗi không mong đợi khi push, đổi ref, merge phải có trong
 * log kèm mã yêu cầu; phản hồi cho client giữ nguyên. Lỗi tạo bằng cách đổi tên
 * bảng thật trong DB test, không mock.
 */

import { afterAll, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Express } from 'express';
import request from 'supertest';
import type { Pool } from 'pg';

import { findUserByLogin } from '../src/accounts/repository.js';
import { resetRateLimit } from '../src/auth/rateLimit.js';
import { createRepo } from '../src/repos/repository.js';

import { commitOf, oidAt, REPO_URL, setRef, upload } from './bigDrawing.js';
import { blobOf, lineEntity } from './factories.js';
import { createTestApp, createTestUser, resetDb, testPool } from './helpers.js';

const INTERNAL = { error: { code: 'internal', message: 'Lỗi máy chủ.' } };

describe('loi khong mong doi duoc ghi log (P3-16, C7)', () => {
  let pool: Pool;
  let app: Express;
  let cookie: string;
  let authorId: number;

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

  const blob = blobOf(lineEntity(0, 0, 1, 1));
  const other = blobOf(lineEntity(0, 0, 2, 2));

  function commitWith(hash: string, parents: readonly string[], message: string) {
    return commitOf({ authorId, layers: [{ name: 'A', objects: [[oidAt(0), hash]] }], parents, message });
  }

  /** Chạy yêu cầu khi `table` không tồn tại; trả phản hồi và các dòng log. */
  async function withoutTable(table: string, send: () => request.Test) {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    await pool.query(`ALTER TABLE ${table} RENAME TO ${table}_tam`);
    try {
      const response = await send().set('Cookie', cookie).set('X-Request-Id', 'ma-yeu-cau-1');
      return { response, lines: [...log.mock.calls] };
    } finally {
      await pool.query(`ALTER TABLE ${table}_tam RENAME TO ${table}`);
      log.mockRestore();
    }
  }

  function expectLogged(lines: unknown[][], table: string): void {
    const line = lines.find((entry) => String(entry[0]).includes('ma-yeu-cau-1'));
    expect(line, 'phai co dong log kem ma yeu cau').toBeDefined();
    const cause = line?.[1];
    expect(cause).toBeInstanceOf(Error);
    expect((cause as Error).message).toContain(`"${table}"`);
  }

  it('push: loi DB duoc ghi log, phan hoi khong doi', async () => {
    const first = commitWith(blob.hash, [], 'c1');
    const { response, lines } = await withoutTable('commit_changes', () =>
      request(app).post(`${REPO_URL}/git/objects`).send({ objects: [blob, ...first.objects] }),
    );
    expect(response.status).toBe(500);
    expect(response.body).toEqual(INTERNAL);
    expectLogged(lines, 'commit_changes');
  });

  it('doi ref: loi DB duoc ghi log, phan hoi khong doi', async () => {
    const first = commitWith(blob.hash, [], 'c1');
    await upload(app, cookie, [blob, ...first.objects]);
    const { response, lines } = await withoutTable('ref_log', () =>
      request(app)
        .post(`${REPO_URL}/git/refs/update`)
        .send({ ref: 'refs/heads/main', old: null, new: first.commit }),
    );
    expect(response.status).toBe(500);
    expect(response.body).toEqual(INTERNAL);
    expectLogged(lines, 'ref_log');
  });

  it('merge: loi DB duoc ghi log, phan hoi khong doi', async () => {
    const first = commitWith(blob.hash, [], 'c1');
    const second = commitWith(other.hash, [first.commit], 'c2');
    await upload(app, cookie, [blob, other, ...first.objects, ...second.objects]);
    await setRef(app, cookie, 'refs/heads/main', null, first.commit);
    await setRef(app, cookie, 'refs/heads/sua', null, second.commit);
    const opened = await request(app)
      .post(`${REPO_URL}/pulls`)
      .set('Cookie', cookie)
      .send({ title: 'PR', head: 'sua', base: 'main' });
    expect(opened.status).toBe(201);
    const { response, lines } = await withoutTable('objects', () =>
      request(app).post(`${REPO_URL}/pulls/${opened.body.number}/merge`),
    );
    expect(response.status).toBe(500);
    expect(response.body).toEqual(INTERNAL);
    expectLogged(lines, 'objects');
  });

  it('loi 4xx khong ghi log', async () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    try {
      const response = await request(app)
        .post(`${REPO_URL}/git/objects`)
        .set('Cookie', cookie)
        .send({ objects: [{ ...blob, hash: '0'.repeat(64) }] });
      expect(response.status).toBe(422);
      expect(log).not.toHaveBeenCalled();
    } finally {
      log.mockRestore();
    }
  });
});
