/** P6-23 — `map-info` và `identify`. Fixture tự dựng, không phải dữ liệu thật. */

import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import request from 'supertest';
import type { Pool } from 'pg';

import { DENSE_TILE_OBJECTS, mapCacheKey, vectorMinZoom } from '../src/read/mapInfo.js';

import { REPO_URL } from './bigDrawing.js';
import { circleEntity, lineEntity, pointEntity, textEntity } from './factories.js';
import { createTestApp, testPool } from './helpers.js';
import { getBinary, prepareRepo, pushLayers, type LayerFixture } from './rasterFixtures.js';

const id = (n: number): string => `${n.toString(16).padStart(8, '0')}-7b1e-4d2a-9c55-0a1b2c3d4e5f`;
const GEOREF = { epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 30, scale: 2 };

let pool: Pool;
let app: ReturnType<typeof createTestApp>;
let account: { authorId: number; cookie: string };

beforeAll(() => {
  pool = testPool();
  app = createTestApp(pool);
});

afterAll(async () => {
  await pool.end();
});

beforeEach(async () => {
  account = await prepareRepo(pool, app);
});

const get = (path: string, query: Record<string, string> = {}) =>
  request(app).get(`${REPO_URL}/${path}`).query(query).set('Cookie', account.cookie);

async function setGeoref(): Promise<void> {
  const response = await request(app).patch(REPO_URL).set('Cookie', account.cookie).send({ georef: GEOREF });
  expect(response.status).toBe(200);
}

/** Vị trí WGS 84 của một điểm bản vẽ, PostGIS tính độc lập với mã đang thử. */
async function lonLat(x: number, y: number): Promise<[number, number]> {
  const angle = (GEOREF.rotationDeg * Math.PI) / 180;
  const east = GEOREF.originX + GEOREF.scale * (x * Math.cos(angle) - y * Math.sin(angle));
  const north = GEOREF.originY + GEOREF.scale * (x * Math.sin(angle) + y * Math.cos(angle));
  const result = await pool.query<{ x: number; y: number }>(
    `SELECT ST_X(p) AS x, ST_Y(p) AS y
       FROM (SELECT ST_Transform(ST_SetSRID(ST_MakePoint($1, $2), ${GEOREF.epsg}), 4326) AS p) s`,
    [east, north],
  );
  const row = result.rows[0] as { x: number; y: number };
  return [row.x, row.y];
}

describe('map-info', () => {
  it('trả commit, số object, khung bao của đúng ref; bản vẽ nhỏ thì vectorMinZoom là null', async () => {
    const first = await pushLayers(app, account, [
      { name: 'A', objects: [[id(1), lineEntity(-100, 20, 300, 40)], [id(2), circleEntity(500, 500, 10)]] },
    ]);
    const second = await pushLayers(app, account, [{ name: 'A', objects: [[id(1), lineEntity(-100, 20, 300, 40)]] }], {
      parent: first,
    });
    const head = await get('map-info');
    expect(head.status).toBe(200);
    expect(head.body).toEqual({
      commit: second,
      objectCount: 1,
      bbox: [-100, 20, 300, 40],
      vectorMinZoom: null,
      cacheKey: expect.stringMatching(/^[0-9a-f]{16}$/),
    });
    const old = await get('map-info', { ref: first });
    expect(old.body.commit).toBe(first);
    expect(old.body.objectCount).toBe(2);
    expect(old.body.bbox).toEqual([-100, 20, 510, 510]);
    expect((await get('map-info', { ref: 'khong-co' })).status).toBe(404);
  });

  it('ref không có object nào: bbox null', async () => {
    await pushLayers(app, account, [{ name: 'A', objects: [] }]);
    const response = await get('map-info');
    expect(response.body).toMatchObject({ objectCount: 0, bbox: null, vectorMinZoom: null });
  });

  it('crs=EPSG:4326: 409 khi chưa có vị trí, có rồi thì bbox là kinh độ, vĩ độ', async () => {
    await pushLayers(app, account, [{ name: 'A', objects: [[id(1), lineEntity(0, 0, 1000, 0)]] }]);
    expect((await get('map-info', { crs: 'EPSG:4326' })).status).toBe(409);
    expect((await get('map-info', { crs: 'EPSG:3857' })).status).toBe(422);
    await setGeoref();
    const from = await lonLat(0, 0);
    const to = await lonLat(1000, 0);
    const response = await get('map-info', { crs: 'EPSG:4326' });
    const bbox = response.body.bbox as number[];
    [from[0], from[1], to[0], to[1]].forEach((value, i) => expect(bbox[i]).toBeCloseTo(value, 8));
  });
});

describe('cacheKey và tham số k', () => {
  const line: LayerFixture = { name: 'A', objects: [[id(1), lineEntity(100, 500, 900, 500)]] };
  const cacheKey = async (query: Record<string, string> = {}): Promise<string> =>
    (await get('map-info', query)).body.cacheKey as string;

  it('đổi khi vị trí địa lý của kho đổi, dù commit không đổi; hỏi lại thì giữ nguyên', async () => {
    const commit = await pushLayers(app, account, [line]);
    const before = await cacheKey();
    expect(await cacheKey({ ref: commit })).toBe(before);
    await setGeoref();
    const placed = await cacheKey();
    expect(placed).not.toBe(before);
    expect(await cacheKey({ crs: 'EPSG:4326' })).toBe(placed);
    const moved = await request(app)
      .patch(REPO_URL)
      .set('Cookie', account.cookie)
      .send({ georef: { ...GEOREF, originX: GEOREF.originX + 1 } });
    expect(moved.status).toBe(200);
    const after = await get('map-info');
    expect(after.body.commit).toBe(commit);
    expect(after.body.cacheKey).not.toBe(placed);
  });

  it('đổi khi thuộc tính hiển thị của layer đổi; thêm object thì không đổi', async () => {
    const props = { color: 'aci:1', linetype: 'continuous', lineweight: 'default' };
    const first = await pushLayers(app, account, [{ ...line, props }]);
    const red = await cacheKey();
    const second = await pushLayers(
      app,
      account,
      [{ ...line, props, objects: [...line.objects, [id(2), lineEntity(0, 0, 1, 1)]] }],
      { parent: first },
    );
    expect(await cacheKey()).toBe(red);
    await pushLayers(app, account, [{ ...line, props: { ...props, color: 'aci:3' } }], { parent: second });
    expect(await cacheKey()).not.toBe(red);
  });

  it('đổi theo phiên bản bộ vẽ; không phụ thuộc thứ tự layer', () => {
    const a = { name: 'A', props: { color: 'aci:1' } };
    const b = { name: 'B', props: { color: 'aci:2' } };
    expect(mapCacheKey({ A: a, B: b } as never, null, 1)).toBe(mapCacheKey({ B: b, A: a } as never, null, 1));
    expect(mapCacheKey({ A: a } as never, null, 1)).not.toBe(mapCacheKey({ A: a } as never, null, 2));
    // Phiên bản nội dung ô vector cũng là một phần của khóa.
    expect(mapCacheKey({ A: a } as never, null, 1, 1)).not.toBe(mapCacheKey({ A: a } as never, null, 1, 2));
  });

  it.each(['tiles', 'raster'])('/%s nhận k và bỏ qua nó: cùng nội dung, cùng ETag', async (kind) => {
    const commit = await pushLayers(app, account, [line]);
    const plain = await getBinary(app, `${kind}/10/0/0`, { ref: commit }, account.cookie);
    const keyed = await getBinary(app, `${kind}/10/0/0`, { ref: commit, k: await cacheKey() }, account.cookie);
    const other = await getBinary(app, `${kind}/10/0/0`, { ref: commit, k: 'gi-cung-duoc' }, account.cookie);
    expect(plain.status).toBe(200);
    for (const response of [keyed, other]) {
      expect(response.status).toBe(200);
      expect(response.body.equals(plain.body)).toBe(true);
      expect(response.headers.etag).toBe(plain.headers.etag);
      expect(response.headers['cache-control']).toContain('immutable');
    }
  });
});

describe('vectorMinZoom', () => {
  /** Đếm thẳng mọi ô ở mỗi mức, để đối chiếu với cách chia tư. */
  function bruteForce(boxes: Float64Array): number {
    for (let z = 0; z <= 24; z += 1) {
      const size = 2 ** (20 - z);
      const counts = new Map<string, number>();
      let most = 0;
      for (let i = 0; i < boxes.length; i += 4) {
        const [minX, minY, maxX, maxY] = boxes.subarray(i, i + 4) as unknown as [number, number, number, number];
        for (let x = Math.floor(minX / size); x <= Math.floor(maxX / size); x += 1) {
          for (let y = Math.floor(minY / size); y <= Math.floor(maxY / size); y += 1) {
            const count = (counts.get(`${x}/${y}`) ?? 0) + 1;
            counts.set(`${x}/${y}`, count);
            most = Math.max(most, count);
          }
        }
      }
      if (most <= DENSE_TILE_OBJECTS) return z;
    }
    return 24;
  }

  function grid(count: number, step: number, offset: number, size: number): { boxes: Float64Array; extent: [number, number, number, number] } {
    const side = Math.ceil(Math.sqrt(count));
    const boxes = new Float64Array(count * 4);
    for (let i = 0; i < count; i += 1) {
      const x = offset + (i % side) * step;
      const y = offset + Math.floor(i / side) * step;
      boxes.set([x, y, x + size, y + size], i * 4);
    }
    const end = offset + (side - 1) * step + size;
    return { boxes, extent: [offset, offset, end, end] };
  }

  it('khớp với đếm trực tiếp, kể cả tọa độ âm và vượt một ô mức 0', () => {
    for (const { boxes, extent } of [grid(30_000, 45, 0, 30), grid(30_000, 7.3, -700, 9), grid(30_000, 20_000, -1_500_000, 50)]) {
      expect(vectorMinZoom(boxes, extent, 2 ** 20, 0)).toBe(bruteForce(boxes));
    }
  });

  it('object chồng khít lên nhau: dừng ở mức sâu nhất, không chạy vô hạn', () => {
    const boxes = new Float64Array(40_000);
    for (let i = 0; i < boxes.length; i += 4) boxes.set([-5e5, -5e5, 5e5, 5e5], i);
    expect(vectorMinZoom(boxes, [-5e5, -5e5, 5e5, 5e5], 2 ** 20, 0)).toBe(24);
  });
});

describe('identify', () => {
  const layers = (y: number): LayerFixture[] => [
    { name: 'Duong', objects: [[id(1), lineEntity(0, y, 100, y)], [id(2), lineEntity(0, 8, 100, 8)]] },
    { name: 'Diem', objects: [[id(3), pointEntity(50, 3)], [id(4), textEntity(50, 200, 'xa')]] },
  ];
  const at = (x: number, y: number, tolerance: number, extra: Record<string, string> = {}) =>
    get('identify', { x: String(x), y: String(y), tolerance: String(tolerance), ...extra });

  it('gần nhất trước, đúng dung sai, đúng layer', async () => {
    await pushLayers(app, account, layers(5));
    const all = await at(50, 4.5, 4);
    expect(all.status).toBe(200);
    expect(all.body).toEqual({
      tooMany: false,
      objects: [
        { oid: id(1), layer: 'DUONG', kind: 'Line', distance: 0.5 },
        { oid: id(3), layer: 'DIEM', kind: 'Point', distance: 1.5 },
        { oid: id(2), layer: 'DUONG', kind: 'Line', distance: 3.5 },
      ],
    });
    expect((await at(50, 4.5, 1)).body.objects.map((o: { oid: string }) => o.oid)).toEqual([id(1)]);
    expect((await at(50, 4.5, 4, { layers: 'diem' })).body.objects.map((o: { oid: string }) => o.oid)).toEqual([id(3)]);
    expect((await at(5000, 5000, 1)).body).toEqual({ tooMany: false, objects: [] });
  });

  it('nét trong dung sai trước, rồi nền của vùng nhỏ nhất dù viền vùng lớn gần hơn', async () => {
    await pushLayers(app, account, [
      {
        name: 'A',
        objects: [
          [id(1), circleEntity(0, 0, 1000)],
          // Điểm bấm (990, 0): viền vùng lớn cách 10, viền vùng nhỏ cách 50.
          [id(2), circleEntity(990, 0, 50)],
          [id(3), lineEntity(900, 3, 1100, 3)],
          [id(4), lineEntity(900, -1, 1100, -1)],
        ],
      },
    ]);
    const oids = async (tolerance: number) =>
      (await at(990, 0, tolerance)).body.objects.map((o: { oid: string }) => o.oid);
    expect(await oids(4)).toEqual([id(4), id(3), id(2), id(1)]);
    // Viền của vùng lớn lọt vào dung sai thì là nét, đứng trước nền của vùng nhỏ.
    expect(await oids(20)).toEqual([id(4), id(3), id(1), id(2)]);
  });

  it('trong vòng kín lồng nhau: vòng có viền gần hơn đứng trước', async () => {
    await pushLayers(app, account, [
      { name: 'A', objects: [[id(1), circleEntity(0, 0, 100)], [id(2), circleEntity(0, 0, 10)]] },
    ]);
    const response = await at(1, 0, 2);
    expect(response.body.objects.map((o: { oid: string }) => o.oid)).toEqual([id(2), id(1)]);
  });

  it('hình của commit cũ không lọt vào kết quả, dù có hơn 10 bản cũ gần hơn', async () => {
    const old = await pushLayers(app, account, [
      { name: 'Duong', objects: Array.from({ length: 30 }, (_, i) => [id(100 + i), lineEntity(0, 5 + i / 1000, 100, 5)] as const) },
    ]);
    const head = await pushLayers(app, account, layers(9), { parent: old });
    const now = await at(50, 5, 5);
    expect(now.body.objects.map((o: { oid: string }) => o.oid)).toEqual([id(3), id(2), id(1)]);
    const before = await at(50, 5, 5, { ref: old });
    expect(before.body.objects).toHaveLength(10);
    expect((await at(50, 5, 5, { ref: head })).body).toEqual(now.body);
  });

  it('quá 2.000 ứng viên thì tooMany và danh sách rỗng', async () => {
    const lines = (count: number) =>
      Array.from({ length: count }, (_, i) => [id(i), lineEntity(0, i / 1000, 10, 0)] as const);
    const exact = await pushLayers(app, account, [{ name: 'A', objects: lines(2000) }]);
    const limit = await at(5, 0, 50);
    expect(limit.body.tooMany).toBe(false);
    expect(limit.body.objects).toHaveLength(10);
    await pushLayers(app, account, [{ name: 'A', objects: lines(2001) }], { parent: exact });
    expect((await at(5, 0, 50)).body).toEqual({ tooMany: true, objects: [] });
  });

  it('crs=EPSG:4326: x, y, tolerance và distance theo độ', async () => {
    await pushLayers(app, account, layers(5));
    const [lon, lat] = await lonLat(50, 3);
    const query = { crs: 'EPSG:4326' };
    expect((await at(lon, lat, 1e-5, query)).status).toBe(409);
    await setGeoref();
    const near = await at(lon, lat, 1e-5, query);
    expect(near.body.objects[0]).toMatchObject({ oid: id(3), kind: 'Point' });
    expect(near.body.objects[0].distance).toBeLessThan(1e-9);
    expect((await at(lon + 1, lat, 1e-5, query)).body.objects).toEqual([]);
    expect((await at(-75, -30, 1e-5, query)).body).toEqual({ tooMany: false, objects: [] });
    expect((await at(200, lat, 1e-5, query)).status).toBe(422);
  });

  it('tham số thiếu hay sai trả 422', async () => {
    await pushLayers(app, account, layers(5));
    for (const query of [
      { x: '1', y: '1' },
      { x: '', y: '1', tolerance: '1' },
      { x: '1', y: 'abc', tolerance: '1' },
      { x: '1', y: '1', tolerance: '0' },
      { x: '1', y: '1', tolerance: '-1' },
      { x: '1', y: 'Infinity', tolerance: '1' },
    ]) {
      expect((await get('identify', query as Record<string, string>)).status, JSON.stringify(query)).toBe(422);
    }
  });
});
