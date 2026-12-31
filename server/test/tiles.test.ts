/**
 * Vector tile (MVT) của hình học hiển thị.
 *
 * Fixture tự dựng (không phải dữ liệu thật): một đường thẳng, một polyline
 * lượn sóng 2.001 đỉnh, một điểm, một đoạn rất ngắn, trên ba layer. Tile được
 * giải mã bằng bộ đọc protobuf/MVT tối thiểu viết ngay trong file này (không
 * thêm thư viện).
 */

import { afterAll, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import request from 'supertest';
import type { Pool } from 'pg';

import { createHash } from 'node:crypto';

import { canonicalize, hashObject } from '@cadgit/core';

import { resetRateLimit } from '../src/auth/rateLimit.js';
import { TILE_VERSION, parseTileRequest, tileEtag } from '../src/read/tiles.js';
import { createRepo } from '../src/repos/repository.js';
import { findUserByLogin } from '../src/accounts/repository.js';

import { createTestApp, createTestUser, resetDb, testPool } from './helpers.js';
import { blobOf, blockEntity, circleEntity, lineEntity, pointEntity, textEntity } from './factories.js';
import { buildTree, type WireObject } from './readFixtures.js';

// ------------------------------------------------------------ bộ giải mã MVT

interface MvtFeature {
  readonly type: number;
  readonly properties: Record<string, string | number | boolean>;
  /** Các đường (tọa độ ô, 0..extent, y hướng xuống). */
  readonly parts: Array<Array<[number, number]>>;
}

interface MvtLayer {
  readonly name: string;
  readonly extent: number;
  readonly features: MvtFeature[];
}

class Reader {
  pos = 0;
  constructor(private readonly buf: Uint8Array) {}
  get done(): boolean {
    return this.pos >= this.buf.length;
  }
  varint(): number {
    let result = 0;
    let shift = 0;
    for (;;) {
      const byte = this.buf[this.pos++];
      if (byte === undefined) throw new Error('varint cut');
      result += (byte & 0x7f) * 2 ** shift;
      if ((byte & 0x80) === 0) return result;
      shift += 7;
    }
  }
  bytes(): Uint8Array {
    const length = this.varint();
    const out = this.buf.subarray(this.pos, this.pos + length);
    this.pos += length;
    return out;
  }
  skip(wire: number): void {
    if (wire === 0) this.varint();
    else if (wire === 1) this.pos += 8;
    else if (wire === 2) this.bytes();
    else if (wire === 5) this.pos += 4;
    else throw new Error(`wire type ${wire}`);
  }
}

function packed(bytes: Uint8Array): number[] {
  const reader = new Reader(bytes);
  const out: number[] = [];
  while (!reader.done) out.push(reader.varint());
  return out;
}

const zigzag = (n: number): number => (n % 2 === 0 ? n / 2 : -(n + 1) / 2);

function decodeValue(bytes: Uint8Array): string | number | boolean {
  const reader = new Reader(bytes);
  let value: string | number | boolean = '';
  while (!reader.done) {
    const tag = reader.varint();
    const field = Math.floor(tag / 8);
    const wire = tag % 8;
    if (field === 1 && wire === 2) value = new TextDecoder().decode(reader.bytes());
    else if (field === 2 && wire === 5) {
      value = new DataView(bytes.buffer, bytes.byteOffset + reader.pos, 4).getFloat32(0, true);
      reader.pos += 4;
    } else if (field === 3 && wire === 1) {
      value = new DataView(bytes.buffer, bytes.byteOffset + reader.pos, 8).getFloat64(0, true);
      reader.pos += 8;
    } else if ((field === 4 || field === 5) && wire === 0) value = reader.varint();
    else if (field === 6 && wire === 0) value = zigzag(reader.varint());
    else if (field === 7 && wire === 0) value = reader.varint() !== 0;
    else reader.skip(wire);
  }
  return value;
}

function decodeGeometry(commands: number[]): Array<Array<[number, number]>> {
  const parts: Array<Array<[number, number]>> = [];
  let current: Array<[number, number]> = [];
  let x = 0;
  let y = 0;
  let index = 0;
  while (index < commands.length) {
    const header = commands[index++] as number;
    const id = header & 0x7;
    const count = header >> 3;
    if (id === 7) {
      const first = current[0];
      if (first !== undefined) current.push([first[0], first[1]]);
      continue;
    }
    for (let i = 0; i < count; i += 1) {
      x += zigzag(commands[index++] as number);
      y += zigzag(commands[index++] as number);
      if (id === 1) {
        if (current.length > 0) parts.push(current);
        current = [];
      }
      current.push([x, y]);
    }
  }
  if (current.length > 0) parts.push(current);
  return parts;
}

function decodeTile(buffer: Buffer): MvtLayer[] {
  const tile = new Reader(new Uint8Array(buffer));
  const layers: MvtLayer[] = [];
  while (!tile.done) {
    const tag = tile.varint();
    if (tag !== ((3 << 3) | 2)) {
      tile.skip(tag % 8);
      continue;
    }
    const layer = new Reader(tile.bytes());
    let name = '';
    let extent = 4096;
    const keys: string[] = [];
    const values: Array<string | number | boolean> = [];
    const raw: Array<{ tags: number[]; type: number; geometry: number[] }> = [];
    while (!layer.done) {
      const layerTag = layer.varint();
      const field = Math.floor(layerTag / 8);
      const wire = layerTag % 8;
      if (field === 1) name = new TextDecoder().decode(layer.bytes());
      else if (field === 3) keys.push(new TextDecoder().decode(layer.bytes()));
      else if (field === 4) values.push(decodeValue(layer.bytes()));
      else if (field === 5) extent = layer.varint();
      else if (field === 2) {
        const feature = new Reader(layer.bytes());
        const item = { tags: [] as number[], type: 0, geometry: [] as number[] };
        while (!feature.done) {
          const featureTag = feature.varint();
          const featureField = Math.floor(featureTag / 8);
          if (featureField === 2) item.tags = packed(feature.bytes());
          else if (featureField === 3) item.type = feature.varint();
          else if (featureField === 4) item.geometry = packed(feature.bytes());
          else feature.skip(featureTag % 8);
        }
        raw.push(item);
      } else layer.skip(wire);
    }
    layers.push({
      name,
      extent,
      features: raw.map((item) => {
        const properties: Record<string, string | number | boolean> = {};
        for (let i = 0; i + 1 < item.tags.length; i += 2) {
          const key = keys[item.tags[i] as number];
          const value = values[item.tags[i + 1] as number];
          if (key !== undefined && value !== undefined) properties[key] = value;
        }
        return { type: item.type, properties, parts: decodeGeometry(item.geometry) };
      }),
    });
  }
  return layers;
}

// ------------------------------------------------------------ fixture

const OID = {
  line: '11111111-7b1e-4d2a-9c55-0a1b2c3d4e5f',
  wave: '22222222-7b1e-4d2a-9c55-0a1b2c3d4e5f',
  point: '33333333-7b1e-4d2a-9c55-0a1b2c3d4e5f',
  tiny: '44444444-7b1e-4d2a-9c55-0a1b2c3d4e5f',
} as const;

const GEOREF = { epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 0, scale: 1 };

function waveEntity(): unknown {
  const vertices: number[][] = [];
  for (let i = 0; i <= 2000; i += 1) {
    const x = i * 0.5;
    vertices.push([x, 500 + 50 * Math.sin(x / 5), 0, 0, 0]);
  }
  return {
    type: 'LWPolyline',
    geom: { vertices, closed: false },
    props: { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' },
  };
}

/** Kích thước ô của lưới mô hình (spec): 2^(20-z). */
const span = (z: number): number => 2 ** (20 - z);

/** Tọa độ ô MVT → tọa độ bản vẽ (y của MVT hướng xuống, y bản vẽ hướng lên). */
function toModel(z: number, x: number, y: number, extent: number, point: [number, number]): [number, number] {
  const size = span(z);
  return [x * size + (point[0] / extent) * size, (y + 1) * size - (point[1] / extent) * size];
}

/** WGS 84 → EPSG:3857. */
function toMercator(lon: number, lat: number): [number, number] {
  const half = 20037508.342789244;
  const x = (lon / 180) * half;
  const y = (Math.log(Math.tan(((90 + lat) * Math.PI) / 360)) / Math.PI) * half;
  return [x, y];
}

describe('vector tile', () => {
  let pool: Pool;
  let app: ReturnType<typeof createTestApp>;
  let cookie: string;
  let authorId: number;
  let headCommit: string;
  let firstCommit: string;

  beforeAll(() => {
    pool = testPool();
    app = createTestApp(pool);
  });

  afterAll(async () => {
    await pool.end();
  });

  async function pushCommit(
    layers: Array<{ name: string; objects: Array<[string, unknown]> }>,
    parents: string[],
    message: string,
  ): Promise<string> {
    const objects: WireObject[] = [];
    const specs = layers.map((layer) => ({
      name: layer.name,
      objects: layer.objects.map(([oid, entity]) => {
        const blob = blobOf(entity);
        objects.push({ kind: 'blob', body: blob.body, hash: blob.hash });
        return [oid, blob.hash] as const;
      }),
    }));
    const tree = buildTree(specs);
    objects.push(...tree.objects);
    const commitBody = canonicalize({
      author: { id: authorId, name: 'Chu' },
      message,
      parents,
      time: '2026-12-11T09:00:00Z',
      tree: tree.rootHash,
      v: 1,
    });
    const commit = hashObject('commit', commitBody);
    objects.push({ kind: 'commit', body: commitBody, hash: commit });
    const upload = await request(app)
      .post('/api/v1/repos/chu/repo/git/objects')
      .set('Cookie', cookie)
      .send({ objects });
    expect(upload.status).toBe(200);
    const update = await request(app)
      .post('/api/v1/repos/chu/repo/git/refs/update')
      .set('Cookie', cookie)
      .send({ ref: 'refs/heads/main', old: parents[0] ?? null, new: commit });
    expect(update.status).toBe(200);
    return commit;
  }

  beforeEach(async () => {
    await resetDb(pool);
    resetRateLimit();
    await createTestUser(pool, { login: 'chu', password: 'mat-khau-123456' });
    await createTestUser(pool, { login: 'ngoai', password: 'mat-khau-123456' });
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
    firstCommit = await pushCommit(
      [{ name: 'DUONG', objects: [[OID.line, lineEntity(100, 100, 900, 700)]] }],
      [],
      'c1',
    );
    headCommit = await pushCommit(
      [
        {
          name: 'DUONG',
          objects: [
            [OID.line, lineEntity(100, 100, 900, 700)],
            [OID.wave, waveEntity()],
          ],
        },
        { name: 'DIEM', objects: [[OID.point, pointEntity(300, 300)]] },
        { name: 'NHO', objects: [[OID.tiny, lineEntity(500, 200, 503, 200)]] },
      ],
      [firstCommit],
      'c2',
    );
  });

  async function tile(path: string, query: Record<string, string> = {}, asCookie: string | null = cookie) {
    const call = request(app)
      .get(`/api/v1/repos/chu/repo/tiles/${path}`)
      .query(query)
      .buffer(true)
      .parse((res, callback) => {
        const chunks: Buffer[] = [];
        res.on('data', (chunk: Buffer) => chunks.push(chunk));
        res.on('end', () => callback(null, Buffer.concat(chunks)));
      });
    return asCookie === null ? call : call.set('Cookie', asCookie);
  }

  function featuresOf(body: Buffer): MvtFeature[] {
    const layers = decodeTile(body);
    expect(layers.map((layer) => layer.name)).toEqual(['objects']);
    expect(layers[0]?.extent).toBe(4096);
    return layers[0]?.features ?? [];
  }

  const vertexCount = (feature: MvtFeature | undefined): number =>
    (feature?.parts ?? []).reduce((sum, part) => sum + part.length, 0);

  it('200: đúng content-type, giải mã được, đủ thuộc tính oid/layer/kind', async () => {
    const response = await tile('10/0/0');
    expect(response.status).toBe(200);
    expect(response.headers['content-type']).toMatch(/^application\/vnd\.mapbox-vector-tile/);
    const features = featuresOf(response.body as Buffer);
    const byOid = new Map(features.map((feature) => [feature.properties.oid, feature]));
    expect([...byOid.keys()].sort()).toEqual([OID.line, OID.point, OID.tiny, OID.wave].sort());
    expect(byOid.get(OID.line)?.properties).toEqual({ oid: OID.line, layer: 'DUONG', kind: 'Line' });
    expect(byOid.get(OID.wave)?.properties.kind).toBe('LWPolyline');
    expect(byOid.get(OID.point)?.properties).toEqual({ oid: OID.point, layer: 'DIEM', kind: 'Point' });
    expect(byOid.get(OID.point)?.type).toBe(1);
    expect(byOid.get(OID.line)?.type).toBe(2);
  });

  it('màu, kiểu nét, độ dày riêng: có thuộc tính khi không bylayer, vắng khi bylayer', async () => {
    const custom = '55555555-7b1e-4d2a-9c55-0a1b2c3d4e5f';
    const partial = '66666666-7b1e-4d2a-9c55-0a1b2c3d4e5f';
    const own = lineEntity(200, 150, 800, 150) as { props: Record<string, string> };
    own.props = { color: 'rgb:255,128,0', linetype: 'dashed', lineweight: 'lw:50' };
    const half = lineEntity(200, 160, 800, 160) as { props: Record<string, string> };
    half.props = { color: 'aci:1', linetype: 'bylayer', lineweight: 'bylayer' };
    await pushCommit(
      [
        {
          name: 'DUONG',
          objects: [
            [OID.line, lineEntity(100, 100, 900, 700)],
            [OID.wave, waveEntity()],
            [custom, own],
            [partial, half],
          ],
        },
        { name: 'DIEM', objects: [[OID.point, pointEntity(300, 300)]] },
        { name: 'NHO', objects: [[OID.tiny, lineEntity(500, 200, 503, 200)]] },
      ],
      [headCommit],
      'c-props',
    );
    const response = await tile('10/0/0');
    expect(response.status).toBe(200);
    const byOid = new Map(featuresOf(response.body as Buffer).map((feature) => [feature.properties.oid, feature]));
    expect(byOid.get(custom)?.properties).toEqual({
      oid: custom,
      layer: 'DUONG',
      kind: 'Line',
      color: 'rgb:255,128,0',
      linetype: 'dashed',
      lineweight: 'lw:50',
    });
    expect(byOid.get(partial)?.properties).toEqual({ oid: partial, layer: 'DUONG', kind: 'Line', color: 'aci:1' });
    // Object bylayer hoàn toàn: không có ba thuộc tính này.
    expect(byOid.get(OID.line)?.properties).toEqual({ oid: OID.line, layer: 'DUONG', kind: 'Line' });
    expect(byOid.get(OID.point)?.properties).toEqual({ oid: OID.point, layer: 'DIEM', kind: 'Point' });
  });

  it('vị trí khớp /features (sai số trong một ô lưới của tile)', async () => {
    const collection = await request(app).get('/api/v1/repos/chu/repo/features').set('Cookie', cookie);
    expect(collection.status).toBe(200);
    const line = (collection.body.features as Array<{ properties: { oid: string }; geometry: { coordinates: number[][] } }>).find(
      (feature) => feature.properties.oid === OID.line,
    );
    if (line === undefined) throw new Error('thieu line');
    for (const z of [10, 12]) {
      const size = span(z);
      const [sx, sy] = line.geometry.coordinates[0] as [number, number];
      const x = Math.floor(sx / size);
      const y = Math.floor(sy / size);
      const response = await tile(`${z}/${x}/${y}`);
      expect(response.status).toBe(200);
      const feature = featuresOf(response.body as Buffer).find((item) => item.properties.oid === OID.line);
      const first = feature?.parts[0]?.[0];
      if (first === undefined) throw new Error('thieu dinh');
      const [mx, my] = toModel(z, x, y, 4096, first);
      const cell = size / 4096;
      expect(Math.abs(mx - sx)).toBeLessThanOrEqual(cell);
      expect(Math.abs(my - sy)).toBeLessThanOrEqual(cell);
    }
  });

  it('ô rỗng trả 204', async () => {
    const response = await tile('12/100/100');
    expect(response.status).toBe(204);
    const negative = await tile('10/-1/-1');
    expect(negative.status).toBe(204);
  });

  it('kho private: người ngoài và khách đều 404', async () => {
    const outsider = await request(app)
      .post('/api/v1/auth/login')
      .send({ username: 'ngoai', password: 'mat-khau-123456' });
    const outsiderCookie = String(outsider.headers['set-cookie']);
    const hidden = await tile('10/0/0', {}, outsiderCookie);
    expect(hidden.status).toBe(404);
    const anonymous = await tile('10/0/0', {}, null);
    expect(anonymous.status).toBe(404);
  });

  it('z, x, y, crs sai trả 422', async () => {
    for (const path of ['25/0/0', 'abc/0/0', '10/1.5/0', '10/0/x', '-1/0/0']) {
      const response = await tile(path);
      expect(response.status, path).toBe(422);
      expect(JSON.parse(String(response.body)).error.code).toBe('validation_failed');
    }
    const badCrs = await tile('10/0/0', { crs: 'EPSG:4326' });
    expect(badCrs.status).toBe(422);
    await request(app).patch('/api/v1/repos/chu/repo').set('Cookie', cookie).send({ georef: GEOREF });
    const outside = await tile('2/4/0', { crs: 'EPSG:3857' });
    expect(outside.status).toBe(422);
  });

  it('lọc layers (KEY, không phân biệt hoa thường)', async () => {
    const onlyPoints = await tile('10/0/0', { layers: 'diem' });
    expect(onlyPoints.status).toBe(200);
    expect(featuresOf(onlyPoints.body as Buffer).map((item) => item.properties.oid)).toEqual([OID.point]);
    const two = await tile('10/0/0', { layers: 'DUONG,NHO' });
    expect(featuresOf(two.body as Buffer).map((item) => item.properties.oid).sort()).toEqual(
      [OID.line, OID.tiny, OID.wave].sort(),
    );
    const none = await tile('10/0/0', { layers: 'KHONG-CO' });
    expect(none.status).toBe(204);
  });

  it('ref là hash commit cũ: chỉ có object của commit đó, Cache-Control bất biến', async () => {
    const old = await tile('10/0/0', { ref: firstCommit });
    expect(old.status).toBe(200);
    expect(featuresOf(old.body as Buffer).map((item) => item.properties.oid)).toEqual([OID.line]);
    expect(old.headers['cache-control']).toContain('immutable');
    expect(old.headers.etag).toContain(firstCommit);
  });

  it('ETag theo commit; If-None-Match trùng trả 304; nhánh đi tiếp thì ETag đổi', async () => {
    const first = await tile('10/0/0');
    expect(first.headers['cache-control']).toBe('private, no-cache');
    const etag = String(first.headers.etag);
    expect(etag).toContain(headCommit);
    const again = await request(app)
      .get('/api/v1/repos/chu/repo/tiles/10/0/0')
      .set('Cookie', cookie)
      .set('If-None-Match', etag);
    expect(again.status).toBe(304);
    const otherLayers = await tile('10/0/0', { layers: 'DIEM' });
    expect(otherLayers.headers.etag).not.toBe(etag);
    const moved = await pushCommit(
      [{ name: 'DIEM', objects: [[OID.point, pointEntity(310, 300)]] }],
      [headCommit],
      'c3',
    );
    const after = await tile('10/0/0');
    expect(String(after.headers.etag)).toContain(moved);
    expect(after.headers.etag).not.toBe(etag);
  });

  it('small=point: hình dưới một điểm ảnh thành một điểm ở tâm hộp bao; mặc định giữ nguyên', async () => {
    const plain = await tile('4/0/0');
    expect(plain.headers.etag).toBe(tileEtag(headCommit, parseTileRequest({ z: '4', x: '0', y: '0' }, {}), null, ['mvt', TILE_VERSION]));
    expect(featuresOf(plain.body as Buffer).map((item) => item.properties.oid)).not.toContain(OID.tiny);
    const drop = await tile('4/0/0', { small: 'drop' });
    expect(drop.headers.etag).toBe(plain.headers.etag);
    expect((drop.body as Buffer).equals(plain.body as Buffer)).toBe(true);

    const point = await tile('4/0/0', { small: 'point' });
    expect(point.status).toBe(200);
    expect(point.headers.etag).not.toBe(plain.headers.etag);
    const features = featuresOf(point.body as Buffer);
    const tiny = features.find((item) => item.properties.oid === OID.tiny);
    expect(tiny?.type).toBe(1);
    expect(tiny?.properties).toEqual({ oid: OID.tiny, layer: 'NHO', kind: 'Line' });
    const [x, y] = toModel(4, 0, 0, 4096, tiny?.parts[0]?.[0] as [number, number]);
    // Đoạn (500, 200)–(503, 200); một đơn vị lưới của ô là 16.
    expect(Math.abs(x - 501.5)).toBeLessThanOrEqual(16);
    expect(Math.abs(y - 200)).toBeLessThanOrEqual(16);
    // Các hình khác không đổi.
    const others = features.filter((item) => item.properties.oid !== OID.tiny);
    expect(others).toEqual(featuresOf(plain.body as Buffer));
    // Đủ lớn thì vẫn là đường.
    const near = featuresOf((await tile('10/0/0', { small: 'point' })).body as Buffer);
    expect(near.find((item) => item.properties.oid === OID.tiny)?.type).toBe(2);
    expect((await tile('4/0/0', { small: 'x' })).status).toBe(422);
  });

  it('zoom thấp ít đỉnh hơn zoom cao trên cùng vùng; object nhỏ hơn một điểm ảnh bị bỏ', async () => {
    // z=4: một ô (cạnh 65.536) phủ cả fixture. z=12: cạnh 256, 4×4 ô phủ [0; 1024).
    const low = await tile('4/0/0');
    expect(low.status).toBe(200);
    const lowFeatures = featuresOf(low.body as Buffer);
    const lowWave = vertexCount(lowFeatures.find((item) => item.properties.oid === OID.wave));
    let highWave = 0;
    let tinySeenHigh = false;
    for (let x = 0; x < 4; x += 1) {
      for (let y = 0; y < 4; y += 1) {
        const response = await tile(`12/${x}/${y}`);
        if (response.status === 204) continue;
        const features = featuresOf(response.body as Buffer);
        highWave += vertexCount(features.find((item) => item.properties.oid === OID.wave));
        if (features.some((item) => item.properties.oid === OID.tiny)) tinySeenHigh = true;
      }
    }
    console.log(`polyline 2.001 dinh: z=4 con ${lowWave} dinh, z=12 (16 o) ${highWave} dinh`);
    expect(lowWave).toBeGreaterThan(1);
    expect(lowWave).toBeLessThan(highWave);
    expect(highWave).toBeGreaterThan(500);
    // Đoạn 3 đơn vị: ở z=4 một điểm ảnh là 128 đơn vị → bỏ; điểm (kích thước 0) vẫn giữ.
    expect(lowFeatures.some((item) => item.properties.oid === OID.tiny)).toBe(false);
    expect(lowFeatures.some((item) => item.properties.oid === OID.point)).toBe(true);
    expect(tinySeenHigh).toBe(true);
  });

  it('vùng lớn đứng trước vùng nhỏ, không theo thứ tự layer; diện tích không thành thuộc tính', async () => {
    const oid = (n: number) => `00000000-0000-4000-8000-0000000000a${n}`;
    const ref = await pushCommit(
      [
        { name: 'A', objects: [[oid(1), circleEntity(500, 500, 100)], [oid(2), lineEntity(0, 500, 1000, 500)]] },
        // Vùng này lớn hơn ô nhiều lần: thứ tự phải theo diện tích thật, không theo phần đã cắt.
        { name: 'B', objects: [[oid(3), circleEntity(500, 500, 9000)], [oid(4), circleEntity(500, 500, 400)]] },
        { name: 'C', objects: [[oid(5), circleEntity(500, 500, 20000)]] },
      ],
      [headCommit],
      'vung',
    );
    const features = featuresOf((await tile('10/0/0', { ref })).body as Buffer);
    expect(features.map((item) => item.properties.oid)).toEqual([oid(5), oid(3), oid(4), oid(1), oid(2)]);
    expect(Object.keys(features[0]?.properties ?? {}).sort()).toEqual(['kind', 'layer', 'oid']);
  });

  describe('chữ của Text và MText', () => {
    const oid = (n: number) => `00000000-0000-4000-8000-0000000000b${n}`;
    const props = { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' };
    const label = { height: 2.5, style: 'standard' };
    // 201 ký tự, mỗi ký tự là một cặp thay thế UTF-16: cắt sai chỗ thì hỏng ký tự cuối.
    const LONG = '😀'.repeat(201);
    const objects: Array<[string, unknown]> = [
      [oid(1), textEntity(300, 300, 'Nhà A')],
      [
        oid(2),
        {
          type: 'Text',
          geom: {
            ...label, position: [1, 2, 0], rotation: Math.PI / 2, contents: '%%c20', hAlign: 1, vAlign: 2, alignPoint: [400, 410, 0],
          },
          props: { ...props, color: 'aci:1' },
        },
      ],
      [
        oid(3),
        { type: 'MText', geom: { ...label, location: [500, 500, 0], rotation: 0, contents: '{\\fArial|b0;Dòng 1}\\PDòng 2' }, props },
      ],
      [
        oid(4),
        { type: 'Text', geom: { ...label, position: [600, 600, 0], rotation: 0, contents: 'Fit', hAlign: 5, alignPoint: [650, 600, 0] }, props },
      ],
      [oid(5), textEntity(700, 700, LONG)],
      // Nội dung giả phần đuôi của thân không làm đường này thành chữ, và ngược lại.
      [oid(6), textEntity(710, 710, '"type":"Line","v":1}')],
      [oid(7), circleEntity(500, 500, 100)],
      [oid(8), pointEntity(300, 310)],
    ];
    const EXPECTED: Record<string, Record<string, unknown>> = {
      [oid(1)]: { text: 'Nhà A', height: 2.5, rotation: 0 },
      [oid(2)]: { text: 'Ø20', height: 2.5, rotation: 90, anchor: 'center-middle' },
      [oid(3)]: { text: 'Dòng 1\nDòng 2', height: 2.5, rotation: 0, anchor: 'left-top' },
      [oid(4)]: { text: 'Fit', height: 2.5, rotation: 0 },
      [oid(5)]: { text: LONG, height: 2.5, rotation: 0 },
      [oid(6)]: { text: '"type":"Line","v":1}', height: 2.5, rotation: 0 },
      [oid(7)]: {},
      [oid(8)]: {},
    };
    const without = (value: Record<string, unknown>, keys: readonly string[]) =>
      Object.fromEntries(Object.entries(value).filter(([key]) => !keys.includes(key)));

    it('ô vector có text, height, rotation, anchor; text cắt còn 200 ký tự; điểm neo khớp vị trí', async () => {
      const ref = await pushCommit([{ name: 'CHU', objects }], [headCommit], 'chu');
      const features = featuresOf((await tile('10/0/0', { ref })).body as Buffer);
      const byOid = new Map(features.map((item) => [String(item.properties.oid), item]));
      for (const [key, expected] of Object.entries(EXPECTED)) {
        const actual = without(byOid.get(key)?.properties ?? { thieu: key }, ['oid', 'layer', 'kind', 'color']);
        expect(actual, key).toEqual(key === oid(5) ? { ...expected, text: '😀'.repeat(200) } : expected);
      }
      expect(byOid.get(oid(2))?.properties.color).toBe('aci:1');
      const at = (key: string) => toModel(10, 0, 0, 4096, byOid.get(key)?.parts[0]?.[0] as [number, number]);
      // Căn giữa thì ở alignPoint; Fit thì ở position.
      expect(Math.hypot(at(oid(2))[0] - 400, at(oid(2))[1] - 410)).toBeLessThan(0.5);
      expect(Math.hypot(at(oid(4))[0] - 600, at(oid(4))[1] - 600)).toBeLessThan(0.5);
    });

    it('/features: cùng thuộc tính, text không bị cắt, với mọi crs; điểm không có closed', async () => {
      await pushCommit(
        [{ name: 'CHU', objects: [...objects, [oid(9), lineEntity(0, 0, 5, 5)]] }],
        [headCommit],
        'chu',
      );
      await request(app).patch('/api/v1/repos/chu/repo').set('Cookie', cookie).send({ georef: { ...GEOREF, rotationDeg: 30, scale: 2 } });
      for (const crs of ['model', 'EPSG:4326']) {
        const response = await request(app).get('/api/v1/repos/chu/repo/features').query({ crs }).set('Cookie', cookie);
        expect(response.status).toBe(200);
        const found = new Map(
          (response.body.features as Array<{ properties: Record<string, unknown> }>).map((item) => [
            String(item.properties.oid),
            without(item.properties, ['oid', 'layer', 'type', 'blob']),
          ]),
        );
        for (const [key, expected] of Object.entries(EXPECTED)) {
          expect(found.get(key), `${crs} ${key}`).toEqual(key === oid(7) ? { closed: true } : expected);
        }
        expect(found.get(oid(9))).toEqual({});
      }
    });
  });

  describe('khối chèn', () => {
    const block = '77777777-7b1e-4d2a-9c55-0a1b2c3d4e5f';
    const other = '88888888-7b1e-4d2a-9c55-0a1b2c3d4e5f';

    async function featuresWith(path: string, small: 'drop' | 'point', ...objects: Array<[string, unknown]>) {
      await pushCommit([{ name: 'KHOI', objects }], [headCommit], 'khoi');
      const response = await tile(path, { small });
      if (response.status === 204) return [];
      expect(response.status).toBe(200);
      return featuresOf(response.body as Buffer);
    }

    /** Ô 10/0/0: một điểm ảnh rộng 2 đơn vị. */
    const parts = [
      circleEntity(0, 0, 50),
      lineEntity(100, 0, 300, 0),
      pointEntity(200, 100),
      textEntity(200, 200, 'chữ'),
      circleEntity(150, 50, 0.5),
      // Ngoài ô.
      lineEntity(5000, 0, 6000, 0),
    ];

    it.each(['drop', 'point'] as const)('mỗi phần một feature cùng oid, bỏ phần dưới một điểm ảnh (small=%s)', async (small) => {
      const features = await featuresWith('10/0/0', small, [block, blockEntity(200, 200, parts, { color: 'aci:1', linetype: 'bylayer', lineweight: 'bylayer' })]);
      expect(features.map((feature) => feature.type).sort()).toEqual([1, 1, 2, 3]);
      for (const feature of features) {
        expect(feature.properties).toEqual({ oid: block, layer: 'KHOI', kind: 'BlockReference', color: 'aci:1' });
      }
      const line = features.find((feature) => feature.type === 2);
      expect(line?.parts[0]?.map((point) => toModel(10, 0, 0, 4096, point))).toEqual([[300, 200], [500, 200]]);
    });

    it('khối chỉ có một điểm vẫn có mặt', async () => {
      const features = await featuresWith('10/0/0', 'drop', [block, blockEntity(200, 200, [pointEntity(1, 1)])]);
      expect(features).toHaveLength(1);
      expect(features[0]?.type).toBe(1);
    });

    it('khối dưới một điểm ảnh: mặc định thì bỏ, small=point thì thành đúng một điểm ở tâm hộp bao', async () => {
      const tiny = blockEntity(400, 400, [lineEntity(0, 0, 1, 0), pointEntity(0, 0.5), pointEntity(1, 1)]);
      const dots = blockEntity(600, 600, [pointEntity(0, 0), pointEntity(1, 0)]);
      const dropped = await featuresWith('10/0/0', 'drop', [block, tiny], [other, dots]);
      expect(dropped.map((feature) => feature.properties.oid)).toEqual([other, other]);
      const response = await tile('10/0/0', { small: 'point' });
      const features = featuresOf(response.body as Buffer);
      const at = features.map((feature) => [feature.properties.oid, feature.type, toModel(10, 0, 0, 4096, feature.parts[0]?.[0] as [number, number])]);
      expect(at).toEqual([[block, 1, [400.5, 400.5]], [other, 1, [600.5, 600]]]);
    });

    it('các phần đứng liền nhau, xếp với object khác theo diện tích của cả khối', async () => {
      const features = await featuresWith(
        '10/0/0',
        'drop',
        [block, blockEntity(300, 300, [circleEntity(0, 0, 40), circleEntity(300, 0, 100)])],
        [other, circleEntity(500, 700, 60)],
      );
      expect(features.map((feature) => feature.properties.oid)).toEqual([block, block, other]);
    });

    it('crs=EPSG:3857: mọi phần nằm đúng chỗ của /features', async () => {
      const patch = await request(app).patch('/api/v1/repos/chu/repo').set('Cookie', cookie).send({ georef: GEOREF });
      expect(patch.status).toBe(200);
      await pushCommit([{ name: 'KHOI', objects: [[block, blockEntity(300, 300, [pointEntity(0, 0), pointEntity(20, 10)])]] }], [headCommit], 'khoi');
      const wgs = await request(app).get('/api/v1/repos/chu/repo/features').query({ crs: 'EPSG:4326' }).set('Cookie', cookie);
      const { geometry } = wgs.body.features[0] as { geometry: { geometries: Array<{ coordinates: [number, number] }> } };
      const expected = geometry.geometries.map((part) => toMercator(...part.coordinates));
      const half = 20037508.342789244;
      const size = (2 * half) / 2 ** 14;
      const [mx, my] = expected[0] as [number, number];
      const [x, y] = [Math.floor((mx + half) / size), Math.floor((half - my) / size)];
      const response = await tile(`14/${x}/${y}`, { crs: 'EPSG:3857' });
      const found = featuresOf(response.body as Buffer).map(({ parts: [part] }) => {
        const [px, py] = part?.[0] as [number, number];
        return [-half + (x + px / 4096) * size, half - (y + py / 4096) * size];
      });
      expect(found).toHaveLength(2);
      for (const [index, [ex, ey]] of expected.entries()) {
        expect(Math.abs((found[index]?.[0] as number) - ex)).toBeLessThanOrEqual(size / 4096 + 0.05);
        expect(Math.abs((found[index]?.[1] as number) - ey)).toBeLessThanOrEqual(size / 4096 + 0.05);
      }
    });

    it('ô không có khối giữ nguyên từng byte so với bản cũ', async () => {
      // Mã băm lấy từ mã của commit 99922fe với PostGIS 3.4.3.
      const patch = await request(app).patch('/api/v1/repos/chu/repo').set('Cookie', cookie).send({ georef: GEOREF });
      expect(patch.status).toBe(200);
      const digest = async (path: string, query: Record<string, string>) =>
        createHash('sha256').update((await tile(path, query)).body as Buffer).digest('hex').slice(0, 16);
      expect({
        near: await digest('10/0/0', {}),
        far: await digest('4/0/0', { small: 'point' }),
        mercator: await digest('3/6/3', { crs: 'EPSG:3857', small: 'point' }),
      }).toEqual({ near: '6b79fb13086cc9f3', far: '3fbd65db17cd7473', mercator: '577260ecad0c8355' });
    });
  });

  it('ETag của ô vector có phiên bản nội dung: khác ETag bản cũ của cùng commit', async () => {
    const response = await tile('10/0/0', { ref: headCommit });
    const parsed = parseTileRequest({ z: '10', x: '0', y: '0' }, { ref: headCommit });
    expect(response.headers.etag).toBe(tileEtag(headCommit, parsed, null, ['mvt', TILE_VERSION]));
    expect(response.headers.etag).not.toBe(tileEtag(headCommit, parsed, null, []));
    expect(response.headers.etag).not.toBe(tileEtag(headCommit, parsed, null, ['mvt', TILE_VERSION + 1]));
  });

  it('crs=EPSG:3857: chưa có georef trả 409; có georef thì khớp /features WGS 84', async () => {
    const missing = await tile('15/0/0', { crs: 'EPSG:3857' });
    expect(missing.status).toBe(409);
    expect(JSON.parse(String(missing.body)).error.code).toBe('georef_missing');

    const patch = await request(app).patch('/api/v1/repos/chu/repo').set('Cookie', cookie).send({ georef: GEOREF });
    expect(patch.status).toBe(200);
    const wgs = await request(app)
      .get('/api/v1/repos/chu/repo/features')
      .query({ crs: 'EPSG:4326' })
      .set('Cookie', cookie);
    const point = (wgs.body.features as Array<{ properties: { oid: string }; geometry: { coordinates: number[] } }>).find(
      (feature) => feature.properties.oid === OID.point,
    );
    if (point === undefined) throw new Error('thieu diem');
    const [mx, my] = toMercator(point.geometry.coordinates[0] as number, point.geometry.coordinates[1] as number);
    const half = 20037508.342789244;
    for (const z of [12, 16]) {
      const size = (2 * half) / 2 ** z;
      const x = Math.floor((mx + half) / size);
      const y = Math.floor((half - my) / size);
      const response = await tile(`${z}/${x}/${y}`, { crs: 'EPSG:3857' });
      expect(response.status).toBe(200);
      const feature = featuresOf(response.body as Buffer).find((item) => item.properties.oid === OID.point);
      const first = feature?.parts[0]?.[0];
      if (first === undefined) throw new Error('thieu diem trong tile');
      const tx = -half + x * size + (first[0] / 4096) * size;
      const ty = half - y * size - (first[1] / 4096) * size;
      const cell = size / 4096;
      // 7 chữ số thập phân của GeoJSON ≈ 1 cm: cộng vào sai số một ô lưới.
      expect(Math.abs(tx - mx)).toBeLessThanOrEqual(cell + 0.05);
      expect(Math.abs(ty - my)).toBeLessThanOrEqual(cell + 0.05);
    }
  });
});
