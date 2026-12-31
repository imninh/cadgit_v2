/**
 * Ô ảnh PNG: hình, màu, mép ô, quyền, cache.
 *
 * Fixture tự dựng (không phải dữ liệu thật). Lưới mô hình: ở z = 10 mỗi ô rộng
 * 1.024 đơn vị, tức 2 đơn vị một điểm ảnh; hàng ảnh đầu tiên là phía bắc.
 */

import { mkdtemp, readFile, readdir, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import request from 'supertest';
import type { Pool } from 'pg';

import { drawStyle } from '../src/read/raster/service.js';
import { DrawWorkerPool } from '../src/read/raster/workerPool.js';
import { blockCells } from '../src/read/tileIndex.js';

import { REPO_URL } from './bigDrawing.js';
import { circleEntity, lineEntity, pointEntity, textEntity } from './factories.js';
import { createTestApp, testPool } from './helpers.js';
import { decodePng, getBinary, loginCookie, prepareRepo, pushLayers, withProps, type LayerFixture, type Pixel } from './rasterFixtures.js';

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

/** Sau một commit chỉ ô chứa object đổi được vẽ lại. Fixture tự dựng. */
describe('dùng lại ảnh theo nội dung ô', () => {
  let pool: Pool;
  let app: ReturnType<typeof createTestApp>;
  let account: { authorId: number; cookie: string };
  let cacheDir: string;

  beforeAll(() => {
    pool = testPool();
  });

  afterAll(async () => {
    await pool.end();
  });

  beforeEach(async () => {
    cacheDir = await mkdtemp(join(tmpdir(), 'cadgit-raster-reuse-'));
    app = appWith(cacheDir);
    account = await prepareRepo(pool, app);
  });

  afterEach(async () => {
    vi.restoreAllMocks();
    await rm(cacheDir, { recursive: true, force: true });
  });

  const appWith = (dir: string) => createTestApp(pool, undefined, { rasterCache: { dir, maxBytes: 64 * 1024 * 1024 } });
  const raster = (path: string, query: Record<string, string> = {}) => getBinary(app, `raster/${path}`, query, account.cookie);
  /** Đường ngang nằm gọn trong ô (x, y) của mức 10, ở độ cao `at` trong ô. */
  const inTile = (x: number, y: number, at = 500) => lineEntity(x * 1024 + 100, y * 1024 + at, x * 1024 + 900, y * 1024 + at);
  const red = (objects: LayerFixture['objects'], name = 'Do'): LayerFixture => ({ name, props: props('aci:1'), objects });
  const push = (layers: readonly LayerFixture[], parent?: string) =>
    pushLayers(app, account, layers, parent === undefined ? {} : { parent });

  /** Mọi tệp trong cache: ô ảnh (PNG, hoặc rỗng) và danh sách ô (JSON). */
  async function cacheFiles(): Promise<Array<{ path: string; body: Buffer }>> {
    const names = await readdir(cacheDir, { recursive: true, withFileTypes: true });
    return Promise.all(
      names
        .filter((entry) => entry.isFile())
        .map(async (entry) => {
          const path = join(entry.parentPath, entry.name);
          return { path, body: await readFile(path) };
        }),
    );
  }
  /** Chênh lệch lớn nhất của một kênh màu giữa hai ảnh 512 × 512. */
  async function largestDifference(left: Buffer, right: Buffer): Promise<number> {
    const [a, b] = [await decodePng(left), await decodePng(right)];
    let largest = 0;
    for (let y = 0; y < 512; y += 1) {
      for (let x = 0; x < 512; x += 1) {
        const other = b.at(x, y);
        a.at(x, y).forEach((value, channel) => {
          largest = Math.max(largest, Math.abs(value - (other[channel] as number)));
        });
      }
    }
    return largest;
  }
  const isList = ({ body }: { body: Buffer }): boolean => body[0] === '['.charCodeAt(0);

  /** Xin cả khối của ô (z, x, y) ở `ref`; trả ảnh từng ô, các ô đã phải vẽ, và số lượt vẽ. */
  async function view(ref: string, tile = { z: 10, x: 0, y: 0, crs: 'model' as 'model' | 'EPSG:3857' }) {
    const draw = vi.spyOn(DrawWorkerPool.prototype, 'draw');
    draw.mockClear();
    const cells = blockCells(tile);
    const bodies = new Map<string, Buffer>();
    for (const { x, y } of cells) {
      const response = await raster(`${tile.z}/${x}/${y}`, { ref, crs: tile.crs });
      expect([200, 204]).toContain(response.status);
      bodies.set(`${x}/${y}`, response.body);
    }
    const drawn = draw.mock.calls.flatMap(([job]) =>
      cells.filter((_, position) => job.wanted?.[position] === true).map(({ x, y }) => `${x}/${y}`),
    );
    return { bodies, drawn: drawn.sort(), calls: draw.mock.calls.length };
  }

  it('object dời từ ô A sang ô D: chỉ vẽ A và D trong một lượt, B và C giữ nguyên từng byte', async () => {
    const still: LayerFixture['objects'] = [[id(2), inTile(0, 0, 300)], [id(3), inTile(1, 0)], [id(4), inTile(0, 1)]];
    const first = await push([red([[id(1), inTile(0, 0, 500)], ...still])]);
    const before = await view(first);
    expect(before.calls).toBe(1);
    expect(before.drawn).toEqual(['0/0', '0/1', '1/0']);
    const second = await push([red([[id(1), inTile(1, 1, 500)], ...still])], first);
    const after = await view(second);
    expect(after.calls).toBe(1);
    expect(after.drawn).toEqual(['0/0', '1/1']);
    for (const same of ['1/0', '0/1']) expect(after.bodies.get(same)?.equals(before.bodies.get(same) as Buffer)).toBe(true);
    // Tọa độ trong ô (x, y) → điểm ảnh (x / 2, (1024 - y) / 2).
    expect((await decodePng(before.bodies.get('0/0') as Buffer)).at(250, 262)).toEqual(RED);
    const left = await decodePng(after.bodies.get('0/0') as Buffer);
    expect(left.at(250, 262)).toEqual(CLEAR);
    expect(left.at(250, 362)).toEqual(RED);
    expect((await decodePng(after.bodies.get('1/1') as Buffer)).at(250, 262)).toEqual(RED);
    // Quay lại commit cũ: ảnh cũ còn nguyên.
    expect((await view(first)).calls).toBe(0);
  });

  it('đổi ở khối khác: khối này không vẽ lại ô nào', async () => {
    const first = await push([red([[id(1), inTile(0, 0)], [id(2), inTile(9, 0)]])]);
    const before = await view(first);
    const second = await push([red([[id(1), inTile(0, 0)], [id(2), inTile(9, 1)]])], first);
    const after = await view(second);
    expect(after.calls).toBe(0);
    expect(after.bodies).toEqual(before.bodies);
  });

  it('thêm, xóa, chuyển layer chỉ vẽ lại ô chứa object; đổi màu layer chỉ vẽ lại ô có layer đó', async () => {
    const [a, b, c, d]: LayerFixture['objects'] = [
      [id(1), inTile(0, 0)],
      [id(2), inTile(1, 0)],
      [id(3), inTile(2, 2)],
      [id(4), inTile(2, 2, 700)],
    ] as const;
    if (a === undefined || b === undefined || c === undefined || d === undefined) throw new Error('thieu fixture');
    const blue = (objects: LayerFixture['objects'], color = 'aci:5'): LayerFixture => ({ name: 'Xanh', props: props(color), objects });
    let head = await push([red([a, c]), blue([b])]);
    expect((await view(head)).drawn).toEqual(['0/0', '1/0', '2/2']);
    const step = async (layers: readonly LayerFixture[]) => {
      head = await push(layers, head);
      return view(head);
    };
    expect((await step([red([a, c, d]), blue([b])])).drawn).toEqual(['2/2']);
    // Xóa object khác object vừa thêm, để ô có nội dung chưa từng vẽ.
    expect((await step([red([a, d]), blue([b])])).drawn).toEqual(['2/2']);
    expect((await step([red([d]), blue([a, b])])).drawn).toEqual(['0/0']);
    expect((await step([red([d]), blue([a, b], 'aci:3')])).drawn).toEqual(['0/0', '1/0']);
  });

  it('mất một tệp ảnh: xin ô đó cùng lúc với ô bên cạnh, cả hai vẫn đủ hình', async () => {
    const commit = await push([red([[id(1), inTile(0, 0)], [id(2), inTile(1, 0, 300)]])]);
    const { bodies } = await view(commit);
    const lost = (await cacheFiles()).find(({ body }) => body.equals(bodies.get('0/0') as Buffer));
    await rm(lost?.path as string);
    const [again, neighbour] = await Promise.all([raster('10/0/0', { ref: commit }), raster('10/1/0', { ref: commit })]);
    expect([again.status, neighbour.status]).toEqual([200, 200]);
    // Skia gộp nhiều nét trong một lượt `stroke()`: vẽ riêng một ô thì vài điểm ảnh ở đầu nét lệch vài phần 255.
    expect(await largestDifference(again.body, bodies.get('0/0') as Buffer)).toBeLessThanOrEqual(8);
    expect((await decodePng(again.body)).at(250, 262)).toEqual(RED);
    expect(neighbour.body.equals(bodies.get('1/0') as Buffer)).toBe(true);
    // Ảnh vừa vẽ lại đã nằm trong cache.
    expect((await view(commit)).calls).toBe(0);
  });

  it('tệp danh sách hỏng, sai số ô hay mất: dựng lại, vẫn đúng ảnh cũ', async () => {
    const commit = await push([red([[id(1), inTile(0, 0)]])]);
    const good = await raster('10/0/0', { ref: commit });
    const list = (await cacheFiles()).find(isList) as { path: string; body: Buffer };
    const draw = vi.spyOn(DrawWorkerPool.prototype, 'draw');
    const cell = '{"count":1,"digest":"khong phai ma bam"}';
    for (const broken of ['{hỏng', '[]', '{"count":1}', `[${Array(16).fill(cell).join(',')}]`, null]) {
      if (broken === null) await rm(list.path);
      else await writeFile(list.path, broken);
      const response = await raster('10/0/0', { ref: commit });
      expect(response.status, String(broken)).toBe(200);
      expect(response.body.equals(good.body), String(broken)).toBe(true);
      expect(response.headers['cadgit-object-count']).toBe('1');
      expect(await readFile(list.path)).toEqual(list.body);
    }
    expect(draw).not.toHaveBeenCalled();
  });

  it('xin ô ở vùng trống không ghi tệp nào', async () => {
    const commit = await push([red([[id(1), inTile(0, 0)]])]);
    const response = await raster('10/-500/700', { ref: commit });
    expect(response.status).toBe(204);
    expect(response.headers['cadgit-object-count']).toBe('0');
    expect(await cacheFiles()).toEqual([]);
  });

  it('nét đứt dài hơn 64 ô khớp nhau giữa ô dùng lại và ô vẽ mới', async () => {
    const long: LayerFixture = {
      name: 'Dai',
      props: props('aci:7', 'dashed'),
      objects: [[id(1), lineEntity(-50_003, 480, 50_000, 530)]],
    };
    const first = await push([long, red([[id(2), inTile(1, 0, 300)]])]);
    await view(first);
    const second = await push([long, red([[id(2), inTile(1, 0, 700)]])], first);
    const mixed = await view(second);
    expect(mixed.drawn).toEqual(['1/0']);
    // So với khi vẽ cả khối một lượt, từ cache trống.
    const otherDir = await mkdtemp(join(tmpdir(), 'cadgit-raster-fresh-'));
    try {
      app = appWith(otherDir);
      const fresh = await view(second);
      expect(fresh.drawn).toEqual(['0/0', '1/0', '2/0', '3/0']);
      for (const tile of fresh.drawn) {
        expect(mixed.bodies.get(tile)?.equals(fresh.bodies.get(tile) as Buffer), tile).toBe(true);
      }
    } finally {
      await rm(otherDir, { recursive: true, force: true });
    }
  });

  it('EPSG:3857: dời object chỉ vẽ lại ô của nó; đổi vị trí địa lý thì vẽ lại hết', async () => {
    const georef = { epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 0, scale: 1 };
    const place = async (originX: number): Promise<void> => {
      const response = await request(app).patch(REPO_URL).set('Cookie', account.cookie).send({ georef: { ...georef, originX } });
      expect(response.status).toBe(200);
    };
    await place(georef.originX);
    const z = 15;
    const half = 20037508.342789244;
    const size = (2 * half) / 2 ** z;
    const at = await pool.query<{ x: number; y: number }>(
      `SELECT ST_X(p) AS x, ST_Y(p) AS y FROM (SELECT ST_Transform(ST_SetSRID(ST_MakePoint(580000, 2320000), 32648), 3857) AS p) s`,
    );
    const origin = at.rows[0] as { x: number; y: number };
    const [corner] = blockCells({
      z,
      x: Math.floor((origin.x + half) / size),
      y: Math.floor((half - origin.y) / size),
      crs: 'EPSG:3857',
    });
    if (corner === undefined) throw new Error('thieu o');
    /** Đoạn thẳng 100 đơn vị ở giữa ô thứ (dx, dy) của khối, PostGIS đổi ngược về tọa độ bản vẽ. */
    const inCell = async (dx: number, dy: number, up = 0) => {
      const found = await pool.query<{ x: number; y: number }>(
        `SELECT ST_X(p) - 580000 AS x, ST_Y(p) - 2320000 AS y
           FROM (SELECT ST_Transform(ST_SetSRID(ST_MakePoint($1::float8, $2::float8), 3857), 32648) AS p) s`,
        [(corner.x + dx + 0.5) * size - half, half - (corner.y + dy + 0.5) * size],
      );
      const { x, y } = found.rows[0] as { x: number; y: number };
      return lineEntity(x, y + up, x + 100, y + up);
    };
    const name = (dx: number, dy: number): string => `${corner.x + dx}/${corner.y + dy}`;
    const tile = { z, x: corner.x, y: corner.y, crs: 'EPSG:3857' as const };
    const still: LayerFixture['objects'] = [
      [id(2), await inCell(0, 0, 200)],
      [id(3), await inCell(1, 0)],
      [id(4), await inCell(0, 1)],
    ];
    const first = await push([red([[id(1), await inCell(0, 0)], ...still])]);
    expect((await view(first, tile)).drawn).toEqual([name(0, 0), name(0, 1), name(1, 0)].sort());
    const second = await push([red([[id(1), await inCell(1, 1)], ...still])], first);
    expect((await view(second, tile)).drawn).toEqual([name(0, 0), name(1, 1)].sort());
    await place(georef.originX + 1);
    expect((await view(second, tile)).drawn).toEqual([name(0, 0), name(0, 1), name(1, 0), name(1, 1)].sort());
  });

  it('đọc hộp bao lỗi: ô ảnh trả 500 không được giữ, push vẫn chạy và không ghi gì vào cache', async () => {
    // Tọa độ không trùng test nào khác: bảng hộp bao đi theo mã băm cây, dùng lại được thì không hỏi DB nữa.
    const first = await push([red([[id(1), inTile(0, 0, 511)]])]);
    expect(await cacheFiles()).toEqual([]);

    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const connect = pool.connect.bind(pool) as (...args: unknown[]) => unknown;
    let broken = 0;
    const fault = vi.spyOn(pool, 'connect').mockImplementation(((...args: unknown[]) => {
      // Chỉ `queryWithoutParallel`; push cũng mượn kết nối nhưng không đi qua đó.
      if (args.length === 0 && new Error().stack?.includes('serialQuery') === true) {
        broken += 1;
        return Promise.reject(new Error('mất kết nối'));
      }
      return connect(...args);
    }) as never);
    const failed = await raster('10/0/0', { ref: first });
    expect(failed.status).toBe(500);
    expect(failed.headers['cache-control']).toBe('no-store');
    expect(broken).toBe(1);
    expect(log).toHaveBeenCalled();

    const second = await push([red([[id(1), inTile(0, 0, 711)]])], first);
    const refs = await request(app).get(`${REPO_URL}/git/refs`).set('Cookie', account.cookie);
    expect(JSON.stringify(refs.body)).toContain(second);
    expect(broken).toBe(1);
    expect(await cacheFiles()).toEqual([]);

    fault.mockRestore();
    for (const ref of [first, second]) expect((await raster('10/0/0', { ref })).status).toBe(200);
    expect((await cacheFiles()).filter(isList)).toHaveLength(2);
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
