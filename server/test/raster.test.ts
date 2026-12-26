/**
 * P6-23 — ô ảnh PNG: hình, màu, mép ô, quyền, cache.
 *
 * Fixture tự dựng (không phải dữ liệu thật). Lưới mô hình: ở z = 10 mỗi ô rộng
 * 1.024 đơn vị, tức 2 đơn vị một điểm ảnh; hàng ảnh đầu tiên là phía bắc.
 */

import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import request from 'supertest';
import type { Pool } from 'pg';

import { drawStyle } from '../src/read/raster/service.js';
import { DrawWorkerPool } from '../src/read/raster/workerPool.js';

import { REPO_URL } from './bigDrawing.js';
import { circleEntity, lineEntity, pointEntity, textEntity } from './factories.js';
import { createTestApp, testPool } from './helpers.js';
import { decodePng, getBinary, loginCookie, prepareRepo, pushLayers, withProps, type Pixel } from './rasterFixtures.js';

const id = (n: number): string => `${n.toString(16).padStart(8, '0')}-7b1e-4d2a-9c55-0a1b2c3d4e5f`;
const props = (color: string, linetype = 'continuous') => ({ color, linetype, lineweight: 'default' });

const RED: Pixel = [255, 0, 0, 255];
const BLACK: Pixel = [0, 0, 0, 255];
const WHITE: Pixel = [255, 255, 255, 255];
const BLUE: Pixel = [0, 0, 255, 255];
const CLEAR: Pixel = [0, 0, 0, 0];

const square = {
  type: 'LWPolyline',
  geom: {
    vertices: [
      [200, 700, 0, 0, 0],
      [400, 700, 0, 0, 0],
      [400, 900, 0, 0, 0],
      [200, 900, 0, 0, 0],
    ],
    closed: true,
  },
  props: { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' },
};

describe('ô ảnh PNG', () => {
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
    cacheDir = await mkdtemp(join(tmpdir(), 'cadgit-raster-'));
    app = createTestApp(pool, undefined, { rasterCache: { dir: cacheDir, maxBytes: 64 * 1024 * 1024 } });
    account = await prepareRepo(pool, app);
    commit = await pushLayers(app, account, [
      {
        name: 'Do',
        props: props('aci:1'),
        objects: [
          [id(1), lineEntity(100, 500, 900, 500)],
          [id(2), withProps(lineEntity(100, 300, 900, 300), { color: 'rgb:0,0,255' })],
          [id(3), square],
        ],
      },
      { name: 'Bay', props: props('aci:7'), objects: [[id(4), lineEntity(100, 100, 900, 100)]] },
      // Chéo qua mép ô x = 3|4, cũng là mép khối 4 × 4 ô.
      { name: 'Cheo', props: props('aci:1'), objects: [[id(5), lineEntity(3596, 200, 4596, 700)]] },
      { name: 'Nho', props: props('aci:1'), objects: [[id(6), circleEntity(10000, 500, 0.5)]] },
      { name: 'Chu', props: props('aci:1'), objects: [[id(7), textEntity(20000, 500, 'chỉ có chữ')]] },
      { name: 'Diem', props: props('aci:1'), objects: [[id(8), pointEntity(30000, 500)]] },
    ]);
  });

  afterEach(async () => {
    vi.restoreAllMocks();
    await rm(cacheDir, { recursive: true, force: true });
  });

  const raster = (path: string, query: Record<string, string> = {}, cookie: string | null = account.cookie) =>
    getBinary(app, `raster/${path}`, query, cookie);

  async function image(path: string, query: Record<string, string> = {}) {
    const response = await raster(path, query);
    expect(response.status).toBe(200);
    expect(response.headers['content-type']).toBe('image/png');
    return decodePng(response.body);
  }

  it('nét nằm đúng chỗ, đúng màu layer và màu riêng, chỗ trống trong suốt', async () => {
    const png = await image('10/0/0');
    expect([png.width, png.height]).toEqual([512, 512]);
    // Tọa độ bản vẽ (x, y) → điểm ảnh (x / 2, (1024 - y) / 2).
    expect(png.at(250, 262)).toEqual(RED);
    expect(png.at(250, 362)).toEqual(BLUE);
    expect(png.at(250, 412 + 50)).toEqual(BLACK);
    expect(png.at(250, 300)).toEqual(CLEAR);
    expect(png.at(20, 262)).toEqual(CLEAR);
    expect(png.at(480, 262)).toEqual(CLEAR);
    // Vùng kín: viền đục, bên trong tô nhạt 8% (0,08 × 255 = 20,4).
    expect(png.at(100, 110)).toEqual(RED);
    const inside = png.at(150, 110);
    expect(inside.slice(0, 3)).toEqual([255, 0, 0]);
    expect(inside[3]).toBe(20);
  });

  it('theme đổi màu ACI 7, không đổi màu đã đủ tương phản', async () => {
    const dark = await image('10/0/0', { theme: 'dark' });
    expect(dark.at(250, 462)).toEqual(WHITE);
    expect(dark.at(250, 262)).toEqual(RED);
  });

  it('nét qua mép hai ô kề nhau (khác khối vẽ) không đứt, không lệch', async () => {
    const left = await image('10/3/0');
    const right = await image('10/4/0');
    // Tại x = 4096: y = 200 + 500 / 1000 * 500 = 450 → hàng 287.
    const rowsOf = (png: Awaited<ReturnType<typeof image>>, column: number) =>
      Array.from({ length: 512 }, (_, y) => y).filter((y) => png.at(column, y)[3] > 127);
    const before = rowsOf(left, 511);
    const after = rowsOf(right, 0);
    expect(before.length).toBeGreaterThan(0);
    expect(Math.abs((before[0] as number) - 286)).toBeLessThanOrEqual(1);
    expect(before.filter((y) => after.includes(y)).length).toBeGreaterThan(0);
  });

  it('object dưới một điểm ảnh và Point và chữ vẽ thành chấm; ô trống trả 204', async () => {
    // Hình tròn rộng 1 đơn vị, điểm ảnh rộng 2 đơn vị: tâm (10000, 500).
    const dot = await image('10/9/0');
    expect(dot.at((10000 - 9 * 1024) / 2, 262)).toEqual(RED);
    expect(dot.at((10000 - 9 * 1024) / 2 + 6, 262)).toEqual(CLEAR);
    const point = await image('10/29/0');
    expect(point.at((30000 - 29 * 1024) / 2, 262)).toEqual(RED);
    const text = await image('10/19/0');
    expect(text.at((20000 - 19 * 1024) / 2, 262)).toEqual(RED);
    expect(text.at((20000 - 19 * 1024) / 2 + 6, 262)).toEqual(CLEAR);
    expect((await raster('10/1/1')).status).toBe(204);
    expect((await raster('10/-500/700')).status).toBe(204);
  });

  it('nền của vùng lớn nằm dưới, vùng nhỏ nằm trên, mọi nền nằm dưới mọi nét, không theo thứ tự layer', async () => {
    const box = (x: number, y: number, size: number, color: string): unknown =>
      withProps(
        {
          type: 'LWPolyline',
          geom: {
            vertices: [[x, y], [x + size, y], [x + size, y + size], [x, y + size]].map(([px, py]) => [px, py, 0, 0, 0]),
            closed: true,
          },
          props: { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' },
        },
        { color },
      );
    // Layer Z vẽ sau A; vùng lớn (đỏ, rộng hơn 64 ô nên bị cắt theo khối) ở Z, vùng nhỏ (xanh) và đường (đen) ở A.
    await pushLayers(app, account, [
      { name: 'A', objects: [[id(1), box(200, 200, 600, 'rgb:0,0,255')], [id(2), withProps(lineEntity(300, 500, 700, 500), { color: 'aci:7' })]] },
      { name: 'Z', objects: [[id(3), box(-50000, -50000, 100000, 'rgb:255,0,0')]] },
    ], { parent: commit });
    const png = await image('10/0/0');
    expect(png.at(250, 262)).toEqual(BLACK);
    const [red, , blue, alpha] = png.at(250, 200);
    // Hai lớp 8% chồng nhau; lớp trên cùng (xanh) đậm hơn lớp dưới.
    expect(alpha).toBeGreaterThan(35);
    expect(alpha).toBeLessThan(43);
    expect(blue).toBeGreaterThan(red as number);
  });

  it('lọc theo layers', async () => {
    const png = await image('10/0/0', { layers: 'bay' });
    expect(png.at(250, 462)).toEqual(BLACK);
    expect(png.at(250, 262)).toEqual(CLEAR);
    expect((await raster('10/0/0', { layers: 'KHONG-CO' })).status).toBe(204);
  });

  it('hai yêu cầu cùng ô chỉ vẽ một lần; lần sau, ô cùng khối và server mới đọc cache', async () => {
    const draw = vi.spyOn(DrawWorkerPool.prototype, 'draw');
    const [first, second] = await Promise.all([raster('10/0/0'), raster('10/0/0')]);
    expect(first.status).toBe(200);
    expect(second.body.equals(first.body)).toBe(true);
    expect(draw).toHaveBeenCalledTimes(1);

    expect((await raster('10/0/0')).body.equals(first.body)).toBe(true);
    expect((await raster('10/3/0')).status).toBe(200);
    expect((await raster('10/1/1')).status).toBe(204);
    expect(draw).toHaveBeenCalledTimes(1);

    // Tiến trình khác dùng chung thư mục cache.
    app = createTestApp(pool, undefined, { rasterCache: { dir: cacheDir, maxBytes: 64 * 1024 * 1024 } });
    expect((await raster('10/0/0')).body.equals(first.body)).toBe(true);
    expect(draw).toHaveBeenCalledTimes(1);

    expect((await raster('10/0/0', { theme: 'dark' })).status).toBe(200);
    expect((await raster('10/0/0', { layers: 'DO' })).status).toBe(200);
    expect(draw).toHaveBeenCalledTimes(3);
  });

  it('khóa cache theo cây: commit khác cùng cây dùng lại ảnh, cây khác thì vẽ lại', async () => {
    const draw = vi.spyOn(DrawWorkerPool.prototype, 'draw');
    const layer = (y: number) => [
      { name: 'Do', props: props('aci:1'), objects: [[id(1), lineEntity(100, y, 900, y)]] as const },
    ];
    const second = await pushLayers(app, account, layer(500), { parent: commit });
    const third = await pushLayers(app, account, layer(700), { parent: second });
    const fourth = await pushLayers(app, account, layer(500), { parent: third, message: 'quay lại' });
    const old = await image('10/0/0', { ref: second });
    expect(old.at(250, 262)).toEqual(RED);
    const changed = await image('10/0/0', { ref: third });
    expect(changed.at(250, 262)).toEqual(CLEAR);
    expect(changed.at(250, 162)).toEqual(RED);
    expect(draw).toHaveBeenCalledTimes(2);
    expect((await image('10/0/0', { ref: fourth })).at(250, 262)).toEqual(RED);
    expect(draw).toHaveBeenCalledTimes(2);
  });

  it('kho private: người không có quyền nhận 404 kể cả khi ô đã nằm trong cache', async () => {
    expect((await raster('10/0/0', { ref: commit })).status).toBe(200);
    const outsider = await loginCookie(app, 'ngoai');
    for (const cookie of [outsider, null]) {
      expect((await raster('10/0/0', { ref: commit }, cookie)).status).toBe(404);
      for (const path of ['map-info', 'identify?x=1&y=1&tolerance=1']) {
        const call = request(app).get(`${REPO_URL}/${path}`);
        const response = await (cookie === null ? call : call.set('Cookie', cookie));
        expect(response.status).toBe(404);
      }
    }
  });

  it('Cache-Control theo ref, ETag trả 304', async () => {
    const byHash = await raster('10/0/0', { ref: commit });
    expect(byHash.headers['cache-control']).toBe('private, max-age=31536000, immutable');
    const byBranch = await raster('10/0/0');
    expect(byBranch.headers['cache-control']).toBe('private, no-cache');
    const again = await request(app)
      .get(`${REPO_URL}/raster/10/0/0`)
      .set('Cookie', account.cookie)
      .set('If-None-Match', String(byBranch.headers.etag));
    expect(again.status).toBe(304);
    const dark = await raster('10/0/0', { theme: 'dark' });
    expect(dark.headers.etag).not.toBe(byBranch.headers.etag);
  });

  it('vẽ lỗi: trả 500 không cho trình duyệt giữ, không ghi vào cache, lần sau vẽ lại được', async () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    vi.spyOn(DrawWorkerPool.prototype, 'draw').mockRejectedValueOnce(new Error('luồng vẽ chết'));
    const failed = await raster('10/0/0', { ref: commit });
    expect(failed.status).toBe(500);
    expect(failed.headers['cache-control']).toBe('no-store');
    expect(log).toHaveBeenCalled();
    expect((await raster('10/0/0', { ref: commit })).status).toBe(200);
  });

  it('tham số sai trả 422, chưa có vị trí địa lý trả 409, ref lạ trả 404', async () => {
    expect((await raster('25/0/0')).status).toBe(422);
    expect((await raster('10/a/0')).status).toBe(422);
    expect((await raster('10/0/0', { theme: 'blue' })).status).toBe(422);
    expect((await raster('10/0/0', { crs: 'EPSG:4326' })).status).toBe(422);
    expect((await raster('10/0/0', { crs: 'EPSG:3857' })).status).toBe(409);
    expect((await raster('10/0/0', { ref: 'khong-co' })).status).toBe(404);
  });

  it('EPSG:3857: ảnh khớp lưới XYZ, thấy được từ mức z = 0', async () => {
    const patched = await request(app)
      .patch(REPO_URL)
      .set('Cookie', account.cookie)
      .send({ georef: { epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 0, scale: 1 } });
    expect(patched.status).toBe(200);
    // Đầu nút trái của đường đỏ: hỏi PostGIS vị trí thật rồi đổi sang ô và điểm ảnh.
    const place = await pool.query<{ x: number; y: number }>(
      `SELECT ST_X(p) AS x, ST_Y(p) AS y
         FROM (SELECT ST_Transform(ST_SetSRID(ST_MakePoint(580500, 2320500), 32648), 3857) AS p) s`,
    );
    const { x, y } = place.rows[0] as { x: number; y: number };
    const half = 20037508.342789244;
    const z = 15;
    const tile = (2 * half) / 2 ** z;
    const column = (x + half) / tile;
    const row = (half - y) / tile;
    const png = await image(`${z}/${Math.floor(column)}/${Math.floor(row)}`, { crs: 'EPSG:3857' });
    const px = Math.floor((column % 1) * 512);
    const py = Math.floor((row % 1) * 512);
    expect([py - 1, py, py + 1].some((line) => png.at(px, line)[0] === 255 && png.at(px, line)[3] === 255)).toBe(true);

    for (const level of [0, 1, 2, 4]) {
      const size = (2 * half) / 2 ** level;
      const path = `${level}/${Math.floor((x + half) / size)}/${Math.floor((half - y) / size)}`;
      expect((await raster(path, { crs: 'EPSG:3857' })).status, path).toBe(200);
    }
  });
});

describe('quy tắc nét của ô ảnh', () => {
  const layer = { name: 'A', props: { color: 'aci:7', linetype: 'dashed', lineweight: 'default' } };

  it('bylayer lấy của layer, giá trị riêng thắng', () => {
    expect(drawStyle('A', layer, { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' }, 'light')).toEqual({
      color: '#000000',
      fillAlpha: 0.08,
      width: 2,
      dash: [8, 5],
    });
    expect(drawStyle('A', layer, { color: 'aci:7', linetype: 'continuous', lineweight: 'lw:100' }, 'dark')).toEqual({
      color: '#FFFFFF',
      fillAlpha: 0.08,
      width: 3,
      dash: [],
    });
  });

  it('màu chìm vào nền được kéo cho đủ tương phản như trên web', () => {
    // Vàng (ACI 2) trên nền trắng không đọc được: phải tối đi; trên nền tối giữ nguyên.
    expect(drawStyle('A', layer, { color: 'aci:2' }, 'dark').color).toBe('#FFFF00');
    expect(drawStyle('A', layer, { color: 'aci:2' }, 'light').color).not.toBe('#FFFF00');
  });
});

describe('nhóm luồng vẽ', () => {
  it('việc hỏng báo lỗi cho đúng yêu cầu đó, việc chờ sau vẫn chạy', async () => {
    const workers = new DrawWorkerPool(1);
    const job = (data: readonly Uint8Array[]) => ({
      tilePixels: 512,
      blockTiles: 1,
      left: 0,
      top: 512,
      pixelsPerUnit: 1,
      groups: [{ color: '#112233', fillAlpha: 0.2, width: 2, dash: [], data, areas: data.map(() => Buffer.alloc(8)) }],
    });
    const point = Buffer.alloc(21);
    point.writeUInt8(1, 0);
    point.writeUInt32LE(1, 1);
    point.writeDoubleLE(100, 5);
    point.writeDoubleLE(100, 13);
    const [bad, good, empty] = await Promise.allSettled([
      workers.draw(job([Uint8Array.of(9, 9, 9)])),
      workers.draw(job([point])),
      workers.draw(job([])),
    ]);
    expect(bad.status).toBe('rejected');
    expect(good.status === 'fulfilled' && good.value[0]).toBeInstanceOf(Uint8Array);
    expect(empty.status === 'fulfilled' && empty.value).toEqual([null]);
  });
});
