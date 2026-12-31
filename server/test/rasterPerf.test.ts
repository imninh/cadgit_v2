/**
 * Số đo ô ảnh vẽ lần đầu, đọc cache, kích thước so với MVT cùng vùng, và
 * `map-info`, trên **fixture tự dựng** 50.000 object (không phải dữ liệu thật):
 * nhà khép kín, đường gấp khúc, điểm, trên năm layer, trải khoảng 10 km.
 *
 * Đặt `RASTER_SAMPLES_DIR` để ghi ảnh mẫu ra thư mục đó.
 */

import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setFlagsFromString } from 'node:v8';
import { runInNewContext } from 'node:vm';
import { gzipSync } from 'node:zlib';

import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';
import request from 'supertest';
import type { Pool } from 'pg';

import { createCanvas, loadImage } from '@napi-rs/canvas';

import { DrawWorkerPool } from '../src/read/raster/workerPool.js';
import { resolveRef } from '../src/read/resolveRef.js';
import { snapshotOf } from '../src/read/snapshotCache.js';
import { objectBoxesOf } from '../src/read/tileIndex.js';

import { REPO_URL } from './bigDrawing.js';
import { pointEntity } from './factories.js';
import { createTestApp, testPool } from './helpers.js';
import { cityLayers, getBinary, prepareRepo, pushLayers } from './rasterFixtures.js';

const COUNT = 50_000;
const ZOOM = 8;
const TILES = [0, 1, 2].flatMap((x) => [2, 1, 0].map((y) => ({ x, y })));

describe('so do o anh (fixture 50.000 object)', () => {
  let pool: Pool;
  let app: ReturnType<typeof createTestApp>;
  let account: { authorId: number; cookie: string };
  let cacheDir: string;
  let commit: string;

  beforeAll(async () => {
    pool = testPool();
    cacheDir = await mkdtemp(join(tmpdir(), 'cadgit-raster-perf-'));
    app = createTestApp(pool, undefined, { rasterCache: { dir: cacheDir, maxBytes: 256 * 1024 * 1024 } });
    account = await prepareRepo(pool, app);
    commit = await pushLayers(app, account, cityLayers(COUNT));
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

  /** Bộ nhớ JS và bộ nhớ ngoài (`Float64Array`) sau khi dọn rác, tính theo MB. */
  function memoryMb(): number {
    setFlagsFromString('--expose_gc');
    (runInNewContext('gc') as () => void)();
    const { heapUsed, external } = process.memoryUsage();
    return (heapUsed + external) / 1024 / 1024;
  }

  // Chạy trước các phép đo khác: chưa có gì dựng bảng hộp bao.
  it('bảng hộp bao: thời gian và bộ nhớ', async () => {
    const repo = await pool.query<{ id: number }>('SELECT id FROM repos');
    const repoId = repo.rows[0]?.id as number;
    const snapshot = await snapshotOf(pool, repoId, (await resolveRef(pool, repoId, commit, 'refs/heads/main')).tree);
    const before = memoryMb();
    const started = performance.now();
    const index = await objectBoxesOf(pool, repoId, snapshot, 'model', null);
    const ms = performance.now() - started;
    const after = memoryMb();
    expect(index.boxes).toHaveLength(COUNT * 4);
    console.log(`bang hop bao ${COUNT} object: ${ms.toFixed(0)} ms, bo nho ${before.toFixed(1)} -> ${after.toFixed(1)} MB`);
  }, 60_000);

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
      `${label}: ${value.tiles} o, ${value.ms.toFixed(0)} ms (o cham nhat ${value.slowest.toFixed(0)} ms), ${value.bytes} byte`;
    console.log(
      [
        line(`MVT z=${ZOOM}`, vector),
        // Server nén MVT khi gửi, còn PNG thì không: đây mới là số byte đi trên mạng.
        `MVT nen gzip: ${vector.bodies.reduce((sum, tile) => sum + gzipSync(tile.body).length, 0)} byte`,
        line('PNG lan dau (sang)', first),
        line('PNG tu cache', cached),
        line('PNG lan dau (toi)', dark),
        `so lan ve khoi cho 9 o: ${drawn}`,
        `map-info ${infoMs.toFixed(0)} ms: ${JSON.stringify(info.body)}`,
        `identify ${identifyMs.toFixed(0)} ms`,
      ].join('\n'),
    );
    await sample('overview-light.png', '#ffffff', first);
    await sample('overview-dark.png', '#0d1117', dark);

    expect(first.bytes).toBeLessThan(vector.bytes);
    expect(cached.ms).toBeLessThan(first.ms);
    // Dưới mức này web dùng ảnh; phải nằm trên mức toàn cảnh vừa đo.
    expect(info.body.vectorMinZoom).toBeGreaterThan(ZOOM);
  }, 300_000);

  it('sau commit đổi một object: chỉ vẽ lại ô chứa object đó', async () => {
    const draw = vi.spyOn(DrawWorkerPool.prototype, 'draw');
    const layers = cityLayers(COUNT);
    // Cây ở giữa ô 8/0/0 (cạnh 4.096), dời đi một đơn vị.
    const moved = layers.map((layer) => {
      if (layer.name !== 'CAY') return layer;
      const at = layer.objects.findIndex(([, entity]) => {
        const [x = 0, y = 0] = (entity as { geom: { position: number[] } }).geom.position;
        return x > 1_500 && x < 2_500 && y > 1_500 && y < 2_500;
      });
      const [oid] = layer.objects[at] as (typeof layer.objects)[number];
      return { ...layer, objects: layer.objects.with(at, [oid, pointEntity(2001, 2001)]) };
    });
    const next = await pushLayers(app, account, moved, { parent: commit });
    draw.mockClear();
    const changed = await load('raster', { ref: next });
    const wanted = draw.mock.calls.map(([job]) => job.wanted?.filter(Boolean).length ?? 0);
    const again = await load('raster', { ref: next });
    const lines = [
      `cung toan canh sau commit mot object: ${changed.ms.toFixed(0)} ms (o cham nhat ${changed.slowest.toFixed(0)} ms), ve ${wanted.join('+')} o trong ${changed.tiles}`,
      `xem lai: ${again.ms.toFixed(0)} ms`,
    ];
    for (const zoom of [9, 10]) {
      const path = `${zoom}/1/1`;
      const listing = await request(app).get(`${REPO_URL}/raster/${path}/objects`).set('Cookie', account.cookie);
      const started = performance.now();
      const tile = await getBinary(app, `tiles/${path}`, { ref: next, small: 'point' }, account.cookie);
      const ms = performance.now() - started;
      expect(tile.status).toBe(200);
      lines.push(
        `o vector small=point ${path}: ${listing.body.objectCount} object, ${ms.toFixed(0)} ms, ${tile.body.length} byte (gzip ${gzipSync(tile.body).length})`,
      );
    }
    console.log(lines.join('\n'));
    expect(wanted).toEqual([1]);
  }, 300_000);
});
