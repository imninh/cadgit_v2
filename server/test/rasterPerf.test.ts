/**
 * Số đo P6-23: ô ảnh vẽ lần đầu, đọc cache, kích thước so với MVT cùng vùng, và
 * `map-info`, trên **fixture tự dựng** 50.000 object (không phải dữ liệu thật):
 * nhà khép kín, đường gấp khúc, điểm, trên năm layer, trải khoảng 10 km.
 *
 * Đặt `RASTER_SAMPLES_DIR` để ghi ảnh mẫu ra thư mục đó.
 */

import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { gzipSync } from 'node:zlib';

import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';
import request from 'supertest';
import type { Pool } from 'pg';

import { createCanvas, loadImage } from '@napi-rs/canvas';

import { DrawWorkerPool } from '../src/read/raster/workerPool.js';

import { REPO_URL } from './bigDrawing.js';
import { createTestApp, testPool } from './helpers.js';
import { cityLayers, getBinary, prepareRepo, pushLayers } from './rasterFixtures.js';

const COUNT = 50_000;
const ZOOM = 8;
const TILES = [0, 1, 2].flatMap((x) => [2, 1, 0].map((y) => ({ x, y })));

describe('so do o anh (P6-23, fixture 50.000 object)', () => {
  let pool: Pool;
  let app: ReturnType<typeof createTestApp>;
  let account: { authorId: number; cookie: string };
  let cacheDir: string;

  beforeAll(async () => {
    pool = testPool();
    cacheDir = await mkdtemp(join(tmpdir(), 'cadgit-raster-perf-'));
    app = createTestApp(pool, undefined, { rasterCache: { dir: cacheDir, maxBytes: 256 * 1024 * 1024 } });
    account = await prepareRepo(pool, app);
    await pushLayers(app, account, cityLayers(COUNT));
    // Dựng snapshot trước để mọi cách đo cùng điều kiện.
    await request(app).get(`${REPO_URL}/stats`).set('Cookie', account.cookie);
  }, 300_000);

  afterAll(async () => {
    vi.restoreAllMocks();
    await pool.end();
    await rm(cacheDir, { recursive: true, force: true });
  });

  type Load = { ms: number; bytes: number; slowest: number; tiles: number; bodies: Array<{ x: number; y: number; body: Buffer }> };

  async function load(kind: string, query: Record<string, string> = {}): Promise<Load> {
    const out: Load = { ms: 0, bytes: 0, slowest: 0, tiles: 0, bodies: [] };
    const started = performance.now();
    for (const { x, y } of TILES) {
      const one = performance.now();
      const response = await getBinary(app, `${kind}/${ZOOM}/${x}/${y}`, query, account.cookie);
      out.slowest = Math.max(out.slowest, performance.now() - one);
      expect([200, 204]).toContain(response.status);
      if (response.status === 200) {
        out.tiles += 1;
        out.bytes += response.body.length;
        out.bodies.push({ x, y, body: response.body });
      }
    }
    out.ms = performance.now() - started;
    return out;
  }

  async function sample(name: string, background: string, tiles: Load): Promise<void> {
    const dir = process.env.RASTER_SAMPLES_DIR;
    if (dir === undefined || dir === '') return;
    await mkdir(dir, { recursive: true });
    const canvas = createCanvas(3 * 512, 3 * 512);
    const context = canvas.getContext('2d');
    context.fillStyle = background;
    context.fillRect(0, 0, canvas.width, canvas.height);
    for (const { x, y, body } of tiles.bodies) context.drawImage(await loadImage(body), x * 512, (2 - y) * 512);
    // Cắt góc đông bắc của bản vẽ, có mép ô ở x = 1024 và y = 512.
    const crop = createCanvas(800, 700);
    crop.getContext('2d').drawImage(canvas, -700, -200);
    await writeFile(join(dir, name), crop.toBuffer('image/png'));
  }

  it('toàn cảnh: ảnh nhẹ hơn MVT, đọc cache không vẽ lại', async () => {
    const draw = vi.spyOn(DrawWorkerPool.prototype, 'draw');
    const vector = await load('tiles');
    const first = await load('raster');
    const drawn = draw.mock.calls.length;
    const cached = await load('raster');
    expect(draw.mock.calls.length).toBe(drawn);
    const dark = await load('raster', { theme: 'dark' });

    const infoStarted = performance.now();
    const info = await request(app).get(`${REPO_URL}/map-info`).set('Cookie', account.cookie);
    const infoMs = performance.now() - infoStarted;
    expect(info.body.objectCount).toBe(COUNT);

    const identifyStarted = performance.now();
    const hit = await request(app).get(`${REPO_URL}/identify`).query({ x: 4500, y: 4500, tolerance: 32 }).set('Cookie', account.cookie);
    const identifyMs = performance.now() - identifyStarted;
    expect(hit.status).toBe(200);

    const line = (label: string, value: Load): string =>
      `[P6-23] ${label}: ${value.tiles} o, ${value.ms.toFixed(0)} ms (o cham nhat ${value.slowest.toFixed(0)} ms), ${value.bytes} byte`;
    console.log(
      [
        line(`MVT z=${ZOOM}`, vector),
        // Server nén MVT khi gửi, còn PNG thì không: đây mới là số byte đi trên mạng.
        `[P6-23] MVT nen gzip: ${vector.bodies.reduce((sum, tile) => sum + gzipSync(tile.body).length, 0)} byte`,
        line('PNG lan dau (sang)', first),
        line('PNG tu cache', cached),
        line('PNG lan dau (toi)', dark),
        `[P6-23] so lan ve khoi cho 9 o: ${drawn}`,
        `[P6-23] map-info ${infoMs.toFixed(0)} ms: ${JSON.stringify(info.body)}`,
        `[P6-23] identify ${identifyMs.toFixed(0)} ms`,
      ].join('\n'),
    );
    await sample('overview-light.png', '#ffffff', first);
    await sample('overview-dark.png', '#0d1117', dark);

    expect(first.bytes).toBeLessThan(vector.bytes);
    expect(cached.ms).toBeLessThan(first.ms);
    // Dưới mức này web dùng ảnh; phải nằm trên mức toàn cảnh vừa đo.
    expect(info.body.vectorMinZoom).toBeGreaterThan(ZOOM);
  }, 300_000);
});
