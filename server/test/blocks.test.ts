/** Khối chèn (`BlockReference`) qua các route đọc và ghi. Fixture tự dựng, không phải dữ liệu thật. */

import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import type { Express } from 'express';
import request from 'supertest';
import type { Pool } from 'pg';

import { canonicalize, hashObject } from '@cadgit/core';

import { REPO_URL } from './bigDrawing.js';
import { blobOf, blockEntity, circleEntity, lineEntity, pointEntity } from './factories.js';
import { createTestApp, testPool } from './helpers.js';
import { Drawing, line, oidOf, updateRefHttp } from './impactFixtures.js';
import { decodePng, getBinary, prepareRepo, pushLayers, withProps, type LayerFixture } from './rasterFixtures.js';

const id = (n: number): string => `${n.toString(16).padStart(8, '0')}-7b1e-4d2a-9c55-0a1b2c3d4e5f`;
const RED = [255, 0, 0, 255];
const GEOREF = { epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 0, scale: 1 };

const square = (x: number, y: number, size: number, closed = true): unknown => ({
  type: 'LWPolyline',
  geom: { vertices: [[x, y], [x + size, y], [x + size, y + size], [x, y + size]].map(([px, py]) => [px, py, 0, 0, 0]), closed },
  props: { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' },
});

describe('khối chèn trên máy chủ', () => {
  let pool: Pool;
  let app: Express;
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

  const get = (path: string, query: Record<string, unknown> = {}) =>
    request(app).get(`${REPO_URL}/${path}`).query(query).set('Cookie', account.cookie);
  const post = (path: string, body: object) => request(app).post(`${REPO_URL}/${path}`).set('Cookie', account.cookie).send(body);
  const layer = (name: string, ...objects: LayerFixture['objects']): LayerFixture => ({
    name,
    props: { color: 'aci:1', linetype: 'continuous', lineweight: 'default' },
    objects,
  });

  describe('nhận và đọc hình', () => {
    it('hộp bao phủ mọi phần; /features trả GeometryCollection theo thứ tự parts, closed khi có phần kín', async () => {
      await pushLayers(app, account, [
        layer(
          'KHOI',
          [id(1), blockEntity(100, 200, [circleEntity(0, 0, 5), lineEntity(50, 60, 70, 60)])],
          [id(2), blockEntity(100, 200, [lineEntity(0, 0, 1, 1), pointEntity(9, 9)])],
        ),
      ]);
      const boxes = await pool.query<{ box: string; geom: string }>('SELECT bbox::box2d::text AS box, geom::box2d::text AS geom FROM blob_geom ORDER BY 1');
      expect(boxes.rows.map((row) => row.box)).toEqual(['BOX(100 200,109 209)', 'BOX(95 195,170 260)']);
      for (const row of boxes.rows) expect(row.geom).toBe(row.box);

      const response = await get('features');
      expect(response.status).toBe(200);
      const byOid = new Map((response.body.features as any[]).map((feature) => [feature.properties.oid, feature]));
      expect(byOid.get(id(1)).geometry.type).toBe('GeometryCollection');
      expect(byOid.get(id(1)).geometry.geometries.map((part: any) => part.type)).toEqual(['Polygon', 'LineString']);
      expect(byOid.get(id(1)).geometry.geometries[1].coordinates).toEqual([[150, 260], [170, 260]]);
      expect(byOid.get(id(1)).properties).toMatchObject({ type: 'BlockReference', layer: 'KHOI', closed: true });
      expect(byOid.get(id(2)).properties).not.toHaveProperty('closed');
      // Khung chỉ chạm phần đường, không chạm vòng tròn.
      expect((await get('features', { bbox: '165,255,175,265' })).body.features).toHaveLength(1);
    });

    it('crs=EPSG:4326: mọi phần được đổi hệ, vòng ngoài ngược chiều kim đồng hồ', async () => {
      await pushLayers(app, account, [layer('KHOI', [id(1), blockEntity(0, 0, [square(0, 0, 100), pointEntity(50, 50)])])]);
      expect((await request(app).patch(REPO_URL).set('Cookie', account.cookie).send({ georef: GEOREF })).status).toBe(200);
      const { geometry } = (await get('features', { crs: 'EPSG:4326' })).body.features[0];
      expect(geometry.type).toBe('GeometryCollection');
      const ring = geometry.geometries.find((part: any) => part.type === 'Polygon').coordinates[0] as Array<[number, number]>;
      const twice = ring.slice(1).reduce((sum, [x, y], i) => sum + (ring[i] as [number, number])[0] * y - x * (ring[i] as [number, number])[1], 0);
      expect(twice).toBeGreaterThan(0);
      for (const [lon, lat] of [...ring, geometry.geometries.find((part: any) => part.type === 'Point').coordinates]) {
        expect(lon).toBeCloseTo(105.77, 2);
        expect(lat).toBeCloseTo(20.98, 2);
      }
    });

    it('diff GeoJSON có cả khối cũ và khối mới', async () => {
      const first = await pushLayers(app, account, [layer('KHOI', [id(1), blockEntity(0, 0, [square(0, 0, 10), pointEntity(5, 5)])])]);
      const second = await pushLayers(app, account, [layer('KHOI', [id(1), blockEntity(7, 0, [square(0, 0, 10), pointEntity(5, 5)])])], { parent: first });
      const { body } = await get(`commits/${second}/diff`);
      for (const set of ['modifiedOld', 'modifiedNew']) {
        expect(body[set].features).toHaveLength(1);
        expect(body[set].features[0].geometry.geometries).toHaveLength(2);
      }
    });

    it('khối sai schema và polyline 0 đỉnh bị từ chối với bad_schema', async () => {
      const good = JSON.parse(blobOf(blockEntity(0, 0, [pointEntity(0, 0), pointEntity(1, 0)])).body);
      const empty = JSON.parse(blobOf(square(0, 0, 1)).body);
      empty.geom.vertices = [];
      const bodies = [
        { ...good, geom: { ...good.geom, parts: [...good.geom.parts].reverse() } },
        { ...good, geom: { ...good.geom, parts: [] } },
        { ...good, geom: { ...good.geom, parts: [['LWPolyline', '0', { vertices: [] }, good.props]] } },
        empty,
      ].map((value) => canonicalize(value));
      for (const body of bodies) {
        const response = await post('git/objects', { objects: [{ kind: 'blob', body, hash: hashObject('blob', body) }] });
        expect(response.status).toBe(422);
        expect(response.body.error).toMatchObject({ code: 'bad_object', details: { reason: 'bad_schema' } });
      }
    });
  });

  describe('identify', () => {
    /** Ô vuông (0..100), đoạn thẳng ở x = 200, khoảng trống ở giữa. */
    const block = blockEntity(0, 0, [square(0, 0, 100), lineEntity(200, 0, 200, 100)]);
    const at = async (x: number, y: number, tolerance = 5) => {
      const response = await get('identify', { x, y, tolerance });
      expect(response.status).toBe(200);
      return (response.body.objects as Array<{ oid: string; kind: string; distance: number }>).map((item) => [item.oid, item.distance]);
    };

    it('trúng gần đường, gần viền và bên trong; trượt ở khoảng trống giữa các phần', async () => {
      await pushLayers(app, account, [layer('KHOI', [id(1), block])]);
      expect(await at(203, 50)).toEqual([[id(1), 3]]);
      expect(await at(104, 50)).toEqual([[id(1), 4]]);
      expect(await at(50, 50)).toEqual([[id(1), 0]]);
      expect(await at(150, 50)).toEqual([]);
    });

    it('thứ tự: nét của phần gần nhất trước, rồi nền có diện tích nhỏ hơn', async () => {
      await pushLayers(app, account, [
        layer('KHOI', [id(1), block]),
        layer('KHAC', [id(2), square(30, 30, 40)], [id(3), square(-500, -500, 1000)]),
      ]);
      // Sát viền của khối, bên trong vùng lớn.
      expect((await at(98, 10)).map(([oid]) => oid)).toEqual([id(1), id(3)]);
      // Chỉ trúng nền: vùng nhỏ, khối, vùng lớn.
      expect((await at(50, 50)).map(([oid]) => oid)).toEqual([id(2), id(1), id(3)]);
    });

    it('crs=EPSG:4326', async () => {
      await pushLayers(app, account, [layer('KHOI', [id(1), block])]);
      await request(app).patch(REPO_URL).set('Cookie', account.cookie).send({ georef: GEOREF });
      const { geometry } = (await get('features', { crs: 'EPSG:4326' })).body.features[0];
      const [x, y] = geometry.geometries.find((part: any) => part.type === 'LineString').coordinates[0];
      const hit = await get('identify', { x, y, tolerance: 0.00001, crs: 'EPSG:4326' });
      expect(hit.body.objects.map((item: any) => item.oid)).toEqual([id(1)]);
    });
  });

  describe('ô ảnh', () => {
    const image = async (path: string) => {
      const response = await getBinary(app, `raster/${path}`, {}, account.cookie);
      expect(response.status).toBe(200);
      return { count: response.headers['cadgit-object-count'], png: await decodePng(response.body) };
    };

    it('vẽ đủ các phần cách xa nhau; chỉ tô nền phần kín; khối là một object', async () => {
      // Ô 10/0/0 và 10/1/0: 2 đơn vị một điểm ảnh, tọa độ (x, y) ở điểm ảnh (x / 2, (1024 - y) / 2).
      await pushLayers(app, account, [
        layer('KHOI', [id(1), blockEntity(100, 100, [square(0, 0, 200), square(400, 0, 200, false), lineEntity(1200, 0, 1500, 0), circleEntity(700, 700, 0.4)])]),
      ]);
      const near = await image('10/0/0');
      expect(near.count).toBe('1');
      expect(near.png.at(100, 462)).toEqual(RED);
      expect(near.png.at(100, 412)[3]).toBe(20);
      expect(near.png.at(300, 462)).toEqual(RED);
      expect(near.png.at(300, 412)[3]).toBe(0);
      // Phần nhỏ hơn một điểm ảnh của khối lớn vẫn hiện thành chấm.
      expect(near.png.at(400, 112)[3]).toBeGreaterThan(100);
      const far = await image('10/1/0');
      expect(far.png.at((1450 - 1024) / 2, 462)).toEqual(RED);
    });

    it('phần suy biến trong khối lớn (một đỉnh, dài 0, vòng rất nhỏ) vẫn hiện thành chấm, như khi đứng riêng', async () => {
      const oneVertex = (x: number, y: number, closed: boolean): unknown => ({
        type: 'LWPolyline',
        geom: { vertices: [[x, y, 0, 0, 0]], closed },
        props: { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' },
      });
      await pushLayers(app, account, [
        layer(
          'KHOI',
          [id(1), blockEntity(0, 0, [square(100, 100, 100), oneVertex(500, 500, false), oneVertex(600, 500, true), lineEntity(700, 500, 700, 500), circleEntity(800, 500, 0.00001)])],
          [id(2), oneVertex(900, 500, false)],
        ),
      ]);
      const { png } = await image('10/0/0');
      for (const x of [500, 600, 700, 800, 900]) expect([x, png.at(x / 2, 262)[3]]).toEqual([x, expect.toSatisfy((alpha: number) => alpha > 100)]);
    });

    it('khối rất lớn (bị cắt theo khối ô) và khối dưới một điểm ảnh', async () => {
      await pushLayers(app, account, [
        layer('KHOI', [
          id(1),
          blockEntity(0, 0, [square(-60_000, -60_000, 120_000), lineEntity(-60_000, 500, 60_000, 500), circleEntity(500, 200, 50), pointEntity(800, 800), lineEntity(50_000, 50_000, 50_100, 50_000)]),
        ]),
        layer('NHO', [id(2), withProps(blockEntity(200, 900, [lineEntity(0, 0, 1, 0), pointEntity(0, 1)]), { color: 'rgb:0,0,255' })]),
      ]);
      const { png, count } = await image('10/0/0');
      expect(count).toBe('2');
      expect(png.at(250, 262)).toEqual(RED);
      expect(png.at(225, 412)[3]).toBeGreaterThan(200);
      expect(png.at(400, 112)).toEqual(RED);
      // Nền của ô vuông lớn phủ cả ô ảnh.
      expect(png.at(50, 50)[3]).toBe(20);
      expect(png.at(100, 62)[2]).toBeGreaterThan(240);
    });
  });

  it('ảnh hưởng không gian: khoảng cách tới phần gần nhất; đổi màu khối không sinh cờ', async () => {
    const rule = await post('impact-rules', { sourcePattern: 'NGUON', targetPattern: 'DICH', distance: 2 });
    expect(rule.status).toBe(201);
    const parts = [lineEntity(0, 0, 10, 0), lineEntity(100, 0, 110, 0)];
    const base = new Drawing()
      .set(oidOf(1), 'NGUON', blockEntity(0, 0, parts))
      .set(oidOf(2), 'DICH', line(100, 1.5, 110, 1.5))
      // Trong hộp bao của khối nhưng xa mọi phần.
      .set(oidOf(3), 'DICH', line(50, 0, 60, 0));
    const flags = async () => (await get('impact-flags', { state: 'open' })).body.flags as Array<Record<string, any>>;
    const c1 = await base.push(app, account.cookie, account.authorId, [], 'c1');
    expect(await updateRefHttp(app, account.cookie, 'main', null, c1)).toBe(200);

    const red = base.clone().set(oidOf(1), 'NGUON', blockEntity(0, 0, parts, { color: 'aci:1', linetype: 'bylayer', lineweight: 'bylayer' }));
    const c2 = await red.push(app, account.cookie, account.authorId, [c1], 'c2 doi mau');
    expect(await updateRefHttp(app, account.cookie, 'main', c1, c2)).toBe(200);
    expect(await flags()).toEqual([]);

    const moved = red.clone().set(oidOf(1), 'NGUON', blockEntity(0, 0.5, parts));
    const c3 = await moved.push(app, account.cookie, account.authorId, [c2], 'c3 doi khoi');
    expect(await updateRefHttp(app, account.cookie, 'main', c2, c3)).toBe(200);
    const open = await flags();
    expect(open.map((flag) => flag.targetOid)).toEqual([oidOf(2)]);
    expect(open[0]?.distance).toBeCloseTo(1, 6);
  });

  describe('polyline 0 đỉnh đã nằm trong kho từ bản cũ', () => {
    const legacy = (color: string, lineweight: string): string =>
      `{"geom":{"vertices":[]},"props":{"color":"${color}","linetype":"bylayer","lineweight":"${lineweight}"},"type":"LWPolyline","v":1}`;

    /** Ghi thẳng vào DB đúng như máy chủ cũ đã ghi, vì push nay từ chối. */
    async function store(body: string): Promise<string> {
      const hash = hashObject('blob', body);
      const repo = '(SELECT id FROM repos)';
      await pool.query(`INSERT INTO objects (repo_id, hash, kind, body, size) VALUES (${repo}, $1, 'blob', $2, $3)`, [hash, body, body.length]);
      await pool.query(
        `INSERT INTO blob_geom (repo_id, hash, geom, bbox)
         VALUES (${repo}, $1, ST_GeomFromGeoJSON('{"type":"LineString","coordinates":[[0,0]]}'), ST_MakeEnvelope(0, 0, 0, 0, 0))`,
        [hash],
      );
      return hash;
    }

    async function commit(ref: string, parent: string | null, blob: string): Promise<string> {
      const { buildTree } = await import('./readFixtures.js');
      const tree = buildTree([{ name: 'A', objects: [[id(1), blob]] }]);
      const body = canonicalize({
        author: { id: account.authorId, name: 'Chu' },
        message: ref,
        parents: parent === null ? [] : [parent],
        time: '2026-12-28T09:00:00Z',
        tree: tree.rootHash,
        v: 1,
      });
      const hash = hashObject('commit', body);
      expect((await post('git/objects', { objects: [...tree.objects, { kind: 'commit', body, hash }] })).status).toBe(200);
      expect(await updateRefHttp(app, account.cookie, ref, ref === 'main' ? parent : null, hash)).toBe(200);
      return hash;
    }

    it('mọi route đọc vẫn trả lời; pull request báo xung đột thay vì lỗi', async () => {
      const root = await commit('main', null, await store(legacy('bylayer', 'bylayer')));
      const main = await commit('main', root, await store(legacy('aci:1', 'bylayer')));
      await commit('nhanh', root, await store(legacy('bylayer', 'lw:50')));

      for (const path of ['features', 'map-info', 'layers', 'commits', 'tiles/10/0/0?small=point', 'raster/10/0/0', 'raster/10/0/0/objects', `commits/${main}/diff`, 'identify?x=0&y=0&tolerance=1', `objects/${id(1)}/history`]) {
        expect([path, (await get(path)).status]).toEqual([path, expect.toBeOneOf([200, 204])]);
      }
      const fetched = await post('git/fetch', { want: [main], have: [] });
      expect(fetched.body.objects.some((object: { body: string }) => object.body === legacy('aci:1', 'bylayer'))).toBe(true);

      const opened = await post('pulls', { title: 'PR', head: 'nhanh', base: 'main' });
      expect(opened.status).toBe(201);
      const detail = await get('pulls/1');
      expect(detail.status).toBe(200);
      expect(detail.body.mergeable).toBe(false);
      expect(detail.body.conflicts).toHaveLength(1);
      expect((await post('pulls/1/merge', {})).status).toBe(409);
    });
  });
});
