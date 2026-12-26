/** nén phản hồi JSON và MVT, không nén PNG. */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import type { Express } from 'express';
import request from 'supertest';
import type { Pool } from 'pg';

import { findUserByLogin } from '../src/accounts/repository.js';
import { createRepo } from '../src/repos/repository.js';

import { commitOf, lineBlobs, oidAt, REPO_URL, setRef, upload } from './bigDrawing.js';
import { createTestApp, createTestUser, resetDb, testPool } from './helpers.js';

describe('nen phan hoi (P3-16, C9)', () => {
  let pool: Pool;
  let app: Express;
  let cookie: string;

  beforeAll(async () => {
    pool = testPool();
    app = createTestApp(pool, (target) => {
      target.get('/api/v1/__png', (_req, res) => {
        res.type('image/png').send(Buffer.alloc(20000));
      });
    });
    await resetDb(pool);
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
    const blobs = lineBlobs(300);
    const only = commitOf({
      authorId: owner.id,
      layers: [{ name: 'A', objects: blobs.map((blob, i) => [oidAt(i), blob.hash] as [string, string]) }],
      parents: [],
      message: 'c1',
    });
    await upload(app, cookie, [...blobs, ...only.objects]);
    await setRef(app, cookie, 'refs/heads/main', null, only.commit);
  });

  afterAll(async () => {
    await pool.end();
  });

  const get = (path: string, encoding: string) =>
    request(app).get(path).set('Cookie', cookie).set('Accept-Encoding', encoding).buffer(true)
      .parse((res, callback) => {
        const chunks: Buffer[] = [];
        res.on('data', (chunk: Buffer) => chunks.push(Buffer.from(chunk)));
        res.on('end', () => callback(null, Buffer.concat(chunks)));
      });

  it.each([
    ['JSON', `${REPO_URL}/features`],
    // O 256 x 256 don vi: doan thang dai 1 don vi con lon hon mot diem anh.
    ['MVT', `${REPO_URL}/tiles/12/0/0`],
  ])('%s: nen khi client nhan gzip, noi dung giu nguyen', async (_name, path) => {
    const plain = await get(path, 'identity');
    expect(plain.status).toBe(200);
    expect(plain.headers['content-encoding']).toBeUndefined();
    const plainBody = plain.body as Buffer;
    expect(plainBody.length).toBeGreaterThan(1024);

    // superagent tu giai nen gzip truoc khi goi bo doc.
    const zipped = await get(path, 'gzip');
    expect(zipped.status).toBe(200);
    expect(zipped.headers['content-encoding']).toBe('gzip');
    expect(zipped.headers.vary).toContain('Accept-Encoding');
    expect(zipped.headers['content-type']).toBe(plain.headers['content-type']);
    expect((zipped.body as Buffer).equals(plainBody)).toBe(true);
  });

  it('PNG khong nen', async () => {
    const response = await get('/api/v1/__png', 'gzip');
    expect(response.status).toBe(200);
    expect(response.headers['content-encoding']).toBeUndefined();
    expect((response.body as Buffer).length).toBe(20000);
  });
});
