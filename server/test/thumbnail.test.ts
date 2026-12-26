/** Ảnh thu nhỏ của bản vẽ — `GET /repos/{owner}/{repo}/thumbnail`. Fixture tự dựng. */

import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { LAYER_FALLBACK_PALETTE, paletteIndex } from '@cadgit/core';
import type { Pool } from 'pg';
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';

import { categoryColors } from '../src/read/raster/service.js';
import { DrawWorkerPool } from '../src/read/raster/workerPool.js';

import { oidAt } from './bigDrawing.js';
import { lineEntity, pointEntity } from './factories.js';
import { createTestApp, testPool } from './helpers.js';
import { decodePng, getBinary, loginCookie, prepareRepo, pushLayers, withProps, type Pixel } from './rasterFixtures.js';

const props = (color: string) => ({ color, linetype: 'continuous', lineweight: 'default' });
const RED: Pixel = [255, 0, 0, 255];

/** 121 đoạn ngang dài 60, tâm rải đều trên vuông 1.000 × 1.000 ở quanh (500, 500). */
const grid = Array.from({ length: 121 }, (_, i) => {
  const x = (i % 11) * 100;
  const y = Math.floor(i / 11) * 100;
  return [oidAt(i), lineEntity(x - 30, y, x + 30, y)] as const;
});

describe('ảnh thu nhỏ', () => {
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
    cacheDir = await mkdtemp(join(tmpdir(), 'cadgit-thumb-'));
    app = createTestApp(pool, undefined, { rasterCache: { dir: cacheDir, maxBytes: 64 * 1024 * 1024 } });
    account = await prepareRepo(pool, app);
  });
  afterEach(async () => {
    vi.restoreAllMocks();
    await rm(cacheDir, { recursive: true, force: true });
  });

  const get = (query: Record<string, string> = {}, cookie: string | null = account.cookie) =>
    getBinary(app, 'thumbnail', query, cookie);

  /** Hộp bao các điểm ảnh có màu. */
  async function drawnBox(query: Record<string, string> = {}) {
    const response = await get(query);
    expect(response.status).toBe(200);
    expect(response.headers['content-type']).toBe('image/png');
    const png = await decodePng(response.body);
    expect([png.width, png.height]).toEqual([512, 512]);
    let [left, top, right, bottom] = [512, 512, -1, -1];
    for (let y = 0; y < 512; y += 1) {
      for (let x = 0; x < 512; x += 1) {
        if (png.at(x, y)[3] === 0) continue;
        left = Math.min(left, x);
        top = Math.min(top, y);
        right = Math.max(right, x);
        bottom = Math.max(bottom, y);
      }
    }
    return { png, left, top, right, bottom };
  }

  it('bản vẽ choán gần hết khung dù có vài object nằm rất xa', async () => {
    await pushLayers(app, account, [
      {
        name: 'Do',
        props: props('aci:1'),
        objects: [...grid, [oidAt(500), pointEntity(9e6, 9e6)], [oidAt(501), lineEntity(-4e6, 0, -4e6 + 5, 0)]],
      },
    ]);
    const { left, top, right, bottom } = await drawnBox();
    // Rộng 1.060 trong khung 1.144,8: lề 4% của 1.060, tức khoảng 19 điểm ảnh.
    expect(left).toBeGreaterThanOrEqual(15);
    expect(left).toBeLessThanOrEqual(22);
    expect(right).toBeGreaterThanOrEqual(489);
    expect(right).toBeLessThanOrEqual(496);
    expect(Math.abs(top + bottom - 511)).toBeLessThanOrEqual(3);
  });

  it('một điểm và một đoạn thẳng nằm giữa ảnh', async () => {
    const point = await pushLayers(app, account, [
      { name: 'Do', props: props('aci:1'), objects: [[oidAt(1), pointEntity(587_000, 2_325_000)]] },
    ]);
    const dot = await drawnBox();
    expect(Math.abs(dot.left + dot.right - 511)).toBeLessThanOrEqual(3);
    expect(Math.abs(dot.top + dot.bottom - 511)).toBeLessThanOrEqual(3);

    await pushLayers(
      app,
      account,
      [{ name: 'Do', props: props('aci:1'), objects: [[oidAt(2), lineEntity(100, 50, 300, 50)]] }],
      { parent: point },
    );
    const line = await drawnBox();
    // Nét mảnh lệch lưới điểm ảnh nên mép không đục hẳn.
    const [r, g, b, a] = line.png.at(256, Math.round((line.top + line.bottom) / 2));
    expect([r, g, b]).toEqual([255, 0, 0]);
    expect(a).toBeGreaterThan(127);
    // Rộng 70% khung: 358 điểm ảnh.
    expect(line.left).toBeGreaterThan(70);
    expect(line.right).toBeLessThan(442);
    expect(line.right - line.left).toBeGreaterThan(350);
    expect(Math.abs(line.top + line.bottom - 511)).toBeLessThanOrEqual(3);
  });

  it('ACI 7 lấy màu phân loại theo layer, màu riêng của object vẫn giữ, ô ảnh không đổi', async () => {
    await pushLayers(app, account, [
      {
        name: 'NHA',
        props: props('aci:7'),
        objects: [
          [oidAt(1), lineEntity(0, 0, 100, 0)],
          [oidAt(2), withProps(lineEntity(0, 10, 100, 10), { color: 'aci:1' })],
          [oidAt(3), withProps(lineEntity(0, 20, 100, 20), { color: 'aci:7' })],
        ],
      },
      { name: 'DUONG', props: props('aci:7'), objects: [[oidAt(4), lineEntity(0, 30, 100, 30)]] },
    ]);
    const of = (key: string) => (LAYER_FALLBACK_PALETTE[paletteIndex(key, LAYER_FALLBACK_PALETTE.length)] as string).toUpperCase();
    const known = [of('DUONG'), of('NHA'), '#FF0000'];
    const channels = (hex: string) => [1, 3, 5].map((at) => Number.parseInt(hex.slice(at, at + 2), 16));
    /** Các màu gặp trên cột giữa, từ trên xuống; mép nét bán trong suốt làm tròn lệch vài đơn vị. */
    const colorsOf = async (theme: string): Promise<string[]> => {
      const { png } = await drawnBox({ theme });
      const colors: string[] = [];
      for (let y = 0; y < 512; y += 1) {
        const pixel = png.at(256, y);
        if (pixel[3] < 100) continue;
        const match = known.find((hex) => channels(hex).every((value, i) => Math.abs(value - (pixel[i] as number)) <= 3));
        colors.push(match ?? `lạ ${pixel.join(',')}`);
      }
      return [...new Set(colors)];
    };
    expect(of('NHA')).not.toBe(of('DUONG'));
    // Từ trên xuống: DUONG, object ACI 7 của NHA, object đỏ, object theo layer NHA.
    expect(await colorsOf('light')).toEqual(known);
    // Cả ba màu đã đủ tương phản với nền tối nên không đổi.
    expect(await colorsOf('dark')).toEqual(known);
    const tile = await decodePng((await getBinary(app, 'raster/10/0/0', {}, account.cookie)).body);
    expect(tile.at(25, 511)).toEqual([0, 0, 0, 255]);
  });

  it('layer ACI 7 không trùng nhóm sắc với nhau; layer không đặt màu giữ màu trên bản đồ', () => {
    const palette: readonly string[] = LAYER_FALLBACK_PALETTE;
    const layer = (name: string, color: string) => ({ name, props: props(color) });
    const keys = ['A', 'B', 'C', 'D', 'E', 'F'];
    const all = categoryColors(new Set(keys), Object.fromEntries(keys.map((key) => [key, layer(key, 'aci:7')])));
    expect(new Set(keys.map((key) => palette.indexOf(all.get(key) as string) % 6)).size).toBe(6);

    const mixed = categoryColors(new Set(['A', 'B', 'DO']), { A: layer('A', 'aci:7'), B: layer('B', 'bylayer'), DO: layer('DO', 'aci:1') });
    expect(mixed.get('B')).toBe(palette[paletteIndex('B', palette.length)]);
    expect(mixed.has('DO')).toBe(false);

    const many = Array.from({ length: 40 }, (_, i) => `L${i}`);
    const crowded = categoryColors(new Set(many), Object.fromEntries(many.map((key) => [key, layer(key, 'aci:7')])));
    expect(new Set(crowded.values()).size).toBe(16);
    expect(crowded.size).toBe(40);
  });

  it('bản vẽ hai điểm: hai chấm đủ to, không dính mép', async () => {
    await pushLayers(app, account, [
      { name: 'Do', props: props('aci:1'), objects: [[oidAt(1), pointEntity(0, 0)], [oidAt(2), pointEntity(10, 0)]] },
    ]);
    const { png, left, right, top, bottom } = await drawnBox();
    expect(left).toBeGreaterThan(60);
    expect(right).toBeLessThan(452);
    expect(bottom - top + 1).toBeGreaterThanOrEqual(10);
    expect(png.at(left + 5, (top + bottom) >> 1)).toEqual(RED);
    expect(png.at(256, (top + bottom) >> 1)[3]).toBe(0);
  });

  it('chỉ vẽ một lần rồi lấy từ cache, kể cả hai lượt cùng lúc và sau khi khởi động lại', async () => {
    const draw = vi.spyOn(DrawWorkerPool.prototype, 'draw');
    await pushLayers(app, account, [{ name: 'Do', props: props('aci:1'), objects: grid }]);
    const [a, b] = await Promise.all([get(), get()]);
    expect(a.body.equals(b.body)).toBe(true);
    app = createTestApp(pool, undefined, { rasterCache: { dir: cacheDir, maxBytes: 64 * 1024 * 1024 } });
    expect((await get()).body.equals(a.body)).toBe(true);
    expect(draw).toHaveBeenCalledTimes(1);
  });

  it('commit cố định thì trình duyệt giữ lâu dài; nhánh thì hỏi lại bằng ETag', async () => {
    const commit = await pushLayers(app, account, [{ name: 'Do', props: props('aci:1'), objects: grid }]);
    const pinned = await get({ ref: commit, k: 'bat-ky' });
    expect(pinned.headers['cache-control']).toBe('private, max-age=31536000, immutable');
    const branch = await get({ ref: 'main' });
    expect(branch.headers['cache-control']).not.toContain('immutable');
    expect(branch.headers.etag).toBe(pinned.headers.etag);
    expect((await get({ theme: 'dark' })).headers.etag).not.toBe(pinned.headers.etag);
  });

  it('không có hình thì 204', async () => {
    await pushLayers(app, account, [{ name: 'Chu', objects: [] }]);
    const empty = await get();
    expect(empty.status).toBe(204);
    expect(empty.body).toHaveLength(0);
  });

  it('không có quyền thì 404 dù ảnh đã nằm trong cache; ref lạ 404; theme lạ 422', async () => {
    const commit = await pushLayers(app, account, [{ name: 'Do', props: props('aci:1'), objects: grid }]);
    expect((await get({ ref: commit })).status).toBe(200);
    expect((await get({ ref: commit }, await loginCookie(app, 'ngoai'))).status).toBe(404);
    expect((await get({ ref: commit }, null)).status).toBe(404);
    expect((await get({ ref: 'khong-co' })).status).toBe(404);
    expect((await get({ theme: 'xanh' })).status).toBe(422);
  });
});
