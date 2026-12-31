/** `GET …/raster/{z}/{x}/{y}/objects`. Fixture tự dựng, không phải dữ liệu thật. */

import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import request from 'supertest';
import type { Pool } from 'pg';

import { REPO_URL } from './bigDrawing.js';
import { circleEntity, lineEntity, pointEntity, textEntity } from './factories.js';
import { createTestApp, testPool } from './helpers.js';
import { getBinary, loginCookie, prepareRepo, pushLayers } from './rasterFixtures.js';

const id = (n: number): string => `${n.toString(16).padStart(8, '0')}-7b1e-4d2a-9c55-0a1b2c3d4e5f`;

interface Listing {
  readonly objectCount: number;
  readonly objects: Array<{ readonly oid: string; readonly layer: string; readonly kind: string }>;
}

describe('danh sách object của ô ảnh', () => {
  let pool: Pool;
  let app: ReturnType<typeof createTestApp>;
  let account: { authorId: number; cookie: string };
  let cacheDir: string;
  let commit: string;

  beforeAll(() => {
    pool = testPool();
  });

  afterAll(async () => {
    await pool.end();
  });

  beforeEach(async () => {
    cacheDir = await mkdtemp(join(tmpdir(), 'cadgit-tile-objects-'));
    app = createTestApp(pool, undefined, { rasterCache: { dir: cacheDir, maxBytes: 64 * 1024 * 1024 } });
    account = await prepareRepo(pool, app);
    commit = await pushLayers(app, account, [
      { name: 'Nhà', objects: [[id(9), circleEntity(500, 500, 50)], [id(2), lineEntity(100, 100, 900, 100)]] },
      { name: 'Bay', objects: [[id(5), textEntity(300, 300, 'chữ')], [id(1), pointEntity(700, 700)]] },
      // Hộp bao phủ ô (1, 1) nhưng nét không đi qua ô đó.
      { name: 'Cheo', objects: [[id(7), lineEntity(0, 1500, 1500, 0)]] },
      { name: 'Xa', objects: [[id(8), pointEntity(9000, 9000)]] },
    ]);
  });

  afterEach(async () => {
    await rm(cacheDir, { recursive: true, force: true });
  });

  const get = (path: string, query: Record<string, string> = {}, cookie: string | null = account.cookie) => {
    const call = request(app).get(`${REPO_URL}/raster/${path}`).query(query);
    return cookie === null ? call : call.set('Cookie', cookie);
  };

  async function list(tile: string, query: Record<string, string> = {}): Promise<Listing> {
    const response = await get(`${tile}/objects`, query);
    expect(response.status).toBe(200);
    return response.body as Listing;
  }

  it('đủ id, KEY của layer và kiểu; xếp theo layer rồi oid', async () => {
    expect(await list('10/0/0')).toEqual({
      objectCount: 5,
      objects: [
        { oid: id(1), layer: 'BAY', kind: 'Point' },
        { oid: id(5), layer: 'BAY', kind: 'Text' },
        { oid: id(7), layer: 'CHEO', kind: 'Line' },
        // KEY chỉ viết hoa chữ ASCII.
        { oid: id(2), layer: 'NHà', kind: 'Line' },
        { oid: id(9), layer: 'NHà', kind: 'Circle' },
      ],
    });
    expect(await list('10/500/500')).toEqual({ objectCount: 0, objects: [] });
  });

  it('nối các trang lại bằng cả danh sách, không trùng', async () => {
    const full = await list('10/0/0');
    const joined: Listing['objects'] = [];
    for (let offset = 0; offset < full.objectCount; offset += 2) {
      const page = await list('10/0/0', { offset: String(offset), limit: '2' });
      expect(page.objectCount).toBe(5);
      joined.push(...page.objects);
    }
    expect(joined).toEqual(full.objects);
    expect(new Set(joined.map((object) => object.oid)).size).toBe(5);
    expect(await list('10/0/0', { offset: '5' })).toEqual({ objectCount: 5, objects: [] });
  });

  it('Cadgit-Object-Count của ảnh bằng objectCount, cả khi ảnh trống', async () => {
    const image = async (path: string, query: Record<string, string> = {}) =>
      getBinary(app, `raster/${path}`, query, account.cookie);
    for (const query of [{}, { layers: 'BAY' }] as Array<Record<string, string>>) {
      const shown = await image('10/0/0', query);
      expect(shown.status).toBe(200);
      expect(shown.headers['cadgit-object-count']).toBe(String((await list('10/0/0', query)).objectCount));
    }
    // Chỉ hộp bao chạm ô: không có nét nào nhưng số object vẫn lớn hơn 0.
    const touched = await image('10/1/1');
    expect(touched.status).toBe(204);
    expect(touched.headers['cadgit-object-count']).toBe('1');
    expect((await list('10/1/1')).objects.map((object) => object.oid)).toEqual([id(7)]);
    const empty = await image('10/2/2');
    expect(empty.status).toBe(204);
    expect(empty.headers['cadgit-object-count']).toBe('0');
  });

  it('EPSG:3857: mức 0, 1, 2 (khối nhỏ hơn 4 × 4) và mức sâu đều đúng số object', async () => {
    const patched = await request(app)
      .patch(REPO_URL)
      .set('Cookie', account.cookie)
      .send({ georef: { epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 0, scale: 1 } });
    expect(patched.status).toBe(200);
    const crs = { crs: 'EPSG:3857' };
    // Kinh độ khoảng 105,8, vĩ độ khoảng 21: xin các mức xen kẽ, đọc ngược lại để thử khóa của danh sách.
    for (const tile of ['0/0/0', '1/1/0', '2/3/1', '1/1/0', '0/0/0']) {
      const response = await getBinary(app, `raster/${tile}`, crs, account.cookie);
      expect(response.status, tile).toBe(200);
      expect(response.headers['cadgit-object-count'], tile).toBe('6');
      expect((await list(tile, crs)).objectCount, tile).toBe(6);
    }
    expect((await list('2/0/0', crs)).objectCount).toBe(0);
  });

  it('lọc theo layers, không phân biệt hoa thường', async () => {
    const filtered = await list('10/0/0', { layers: 'cheo,nhÀ' });
    expect(filtered.objects.map((object) => object.oid)).toEqual([id(7), id(2), id(9)]);
    expect(await list('10/0/0', { layers: 'KHONG-CO' })).toEqual({ objectCount: 0, objects: [] });
  });

  it('tham số sai 422, chưa có vị trí địa lý 409, ref lạ 404', async () => {
    for (const query of [{ limit: '0' }, { limit: '5001' }, { limit: 'x' }, { offset: '-1' }, { crs: 'EPSG:4326' }]) {
      const response = await get('10/0/0/objects', query as unknown as Record<string, string>);
      expect(response.status, JSON.stringify(query)).toBe(422);
    }
    expect((await get('25/0/0/objects')).status).toBe(422);
    const missing = await get('10/0/0/objects', { crs: 'EPSG:3857' });
    expect(missing.status).toBe(409);
    expect(missing.body.error.code).toBe('georef_missing');
    expect((await get('10/0/0/objects', { ref: 'khong-co' })).status).toBe(404);
  });

  it('kho private: người ngoài và khách nhận 404 kể cả khi danh sách và ảnh đã nằm trong cache', async () => {
    expect((await get('10/0/0', { ref: commit })).status).toBe(200);
    expect((await get('10/0/0/objects', { ref: commit })).status).toBe(200);
    const outsider = await loginCookie(app, 'ngoai');
    for (const cookie of [outsider, null]) {
      expect((await get('10/0/0/objects', { ref: commit }, cookie)).status).toBe(404);
      const image = await get('10/0/0', { ref: commit }, cookie);
      expect(image.status).toBe(404);
      expect(image.headers['cadgit-object-count']).toBeUndefined();
    }
  });

  it('object của commit cũ không lọt vào danh sách của commit mới; ETag theo commit và trang', async () => {
    const next = await pushLayers(app, account, [{ name: 'Bay', objects: [[id(3), pointEntity(700, 700)]] }], { parent: commit });
    expect((await list('10/0/0', { ref: next })).objects.map((object) => object.oid)).toEqual([id(3)]);
    expect((await list('10/0/0', { ref: commit })).objectCount).toBe(5);

    const byHash = await get('10/0/0/objects', { ref: commit });
    expect(byHash.headers['cache-control']).toBe('private, max-age=86400, immutable');
    const byBranch = await get('10/0/0/objects');
    expect(byBranch.headers['cache-control']).toBe('private, no-cache');
    const again = await get('10/0/0/objects').set('If-None-Match', String(byBranch.headers.etag));
    expect(again.status).toBe(304);
    const paged = await get('10/0/0/objects', { limit: '1' });
    expect(paged.headers.etag).not.toBe(byBranch.headers.etag);
  });
});
