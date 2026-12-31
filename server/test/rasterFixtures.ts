/**
 * Tiện ích cho test ô ảnh: tài khoản, kho, đẩy commit qua API thật, và đọc PNG.
 */

import type { Express } from 'express';
import type { Pool } from 'pg';
import request from 'supertest';

import { createCanvas, loadImage } from '@napi-rs/canvas';

import { resetRateLimit } from '../src/auth/rateLimit.js';
import { createRepo } from '../src/repos/repository.js';

import { REPO_URL, commitOf, oidAt, setRef, upload } from './bigDrawing.js';
import { blobOf, pointEntity, type FactoryObject } from './factories.js';
import { createTestUser, resetDb } from './helpers.js';

const PASSWORD = 'mat-khau-123456';

export async function loginCookie(app: Express, login: string): Promise<string> {
  const response = await request(app).post('/api/v1/auth/login').send({ username: login, password: PASSWORD });
  return String(response.headers['set-cookie']);
}

/** DB trống, tài khoản `chu` có kho private `repo`, và `ngoai` không có quyền gì. */
export async function prepareRepo(pool: Pool, app: Express): Promise<{ authorId: number; cookie: string }> {
  await resetDb(pool);
  resetRateLimit();
  const owner = await createTestUser(pool, { login: 'chu', password: PASSWORD });
  await createTestUser(pool, { login: 'ngoai', password: PASSWORD });
  await createRepo(pool, {
    ownerId: owner.id,
    ownerKind: 'user',
    name: 'repo',
    visibility: 'private',
    units: 'm',
    orgId: null,
  });
  return { authorId: owner.id, cookie: await loginCookie(app, 'chu') };
}

export interface LayerFixture {
  readonly name: string;
  readonly props?: Record<string, string>;
  readonly objects: ReadonlyArray<readonly [oid: string, entity: unknown]>;
}

/** Đẩy một commit lên `main` qua API, trả mã băm commit. */
export async function pushLayers(
  app: Express,
  account: { readonly authorId: number; readonly cookie: string },
  layers: readonly LayerFixture[],
  options: { readonly parent?: string; readonly message?: string } = {},
): Promise<string> {
  const blobs: FactoryObject[] = [];
  const specs = layers.map((layer) => ({
    name: layer.name,
    ...(layer.props === undefined ? {} : { props: layer.props }),
    objects: layer.objects.map(([oid, entity]) => {
      const blob = blobOf(entity);
      blobs.push(blob);
      return [oid, blob.hash] as const;
    }),
  }));
  const { objects, commit } = commitOf({
    authorId: account.authorId,
    layers: specs,
    parents: options.parent === undefined ? [] : [options.parent],
    message: options.message ?? 'c',
  });
  const unique = new Map([...blobs, ...objects].map((object) => [object.hash, object]));
  await upload(app, account.cookie, [...unique.values()]);
  await setRef(app, account.cookie, 'refs/heads/main', options.parent ?? null, commit);
  return commit;
}

/** Entity với thuộc tính riêng (mặc định mọi thứ theo layer). */
export function withProps(entity: unknown, props: Record<string, string>): unknown {
  const base = entity as { props: Record<string, string> };
  return { ...base, props: { ...base.props, ...props } };
}

/** GET nhị phân (ô ảnh hoặc MVT). */
export async function getBinary(
  app: Express,
  path: string,
  query: Record<string, string>,
  cookie: string | null,
): Promise<{ status: number; headers: Record<string, string>; body: Buffer }> {
  const call = request(app)
    .get(`${REPO_URL}/${path}`)
    .query(query)
    .buffer(true)
    .parse((res, callback) => {
      const chunks: Buffer[] = [];
      res.on('data', (chunk: Buffer) => chunks.push(chunk));
      res.on('end', () => callback(null, Buffer.concat(chunks)));
    });
  const response = await (cookie === null ? call : call.set('Cookie', cookie));
  return {
    status: response.status,
    headers: response.headers as Record<string, string>,
    body: Buffer.isBuffer(response.body) ? response.body : Buffer.alloc(0),
  };
}

export type Pixel = readonly [r: number, g: number, b: number, a: number];

/** Giải mã PNG, trả hàm đọc điểm ảnh (gốc trên bên trái). */
export async function decodePng(png: Buffer): Promise<{ width: number; height: number; at: (x: number, y: number) => Pixel }> {
  const image = await loadImage(png);
  const canvas = createCanvas(image.width, image.height);
  const context = canvas.getContext('2d');
  context.drawImage(image, 0, 0);
  const { data } = context.getImageData(0, 0, image.width, image.height);
  return {
    width: image.width,
    height: image.height,
    at: (x, y) => {
      const i = (y * image.width + x) * 4;
      return [data[i] as number, data[i + 1] as number, data[i + 2] as number, data[i + 3] as number];
    },
  };
}

function polyline(points: ReadonlyArray<readonly [number, number]>, closed: boolean): unknown {
  return {
    type: 'LWPolyline',
    geom: { vertices: points.map(([x, y]) => [x, y, 0, 0, 0]), closed },
    props: { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' },
  };
}

/**
 * Bản vẽ tự dựng nhiều object: nhà khép kín, đường gấp khúc, điểm, trên năm
 * layer; 224 object một hàng, cách nhau 45 đơn vị (50.000 object rộng 10 km).
 */
export function cityLayers(count: number): LayerFixture[] {
  const side = 224;
  const step = 45;
  const layers: Record<string, Array<readonly [string, unknown]>> = { NHA: [], DUONG: [], RANH: [], CAY: [], NUOC: [] };
  for (let i = 0; i < count; i += 1) {
    const x = (i % side) * step;
    const y = Math.floor(i / side) * step;
    const oid = oidAt(i);
    const kind = (i * 7919) % 100;
    if (kind < 55) {
      const w = 12 + (i % 17);
      const h = 10 + (i % 13);
      const house = polyline([[x, y], [x + w, y], [x + w, y + h], [x + w / 2, y + h + 4], [x, y + h]], true);
      layers.NHA?.push([oid, i % 40 === 0 ? withProps(house, { color: 'aci:1' }) : house]);
    } else if (kind < 80) {
      const wave = Array.from({ length: 16 }, (_, k) => [x + k * 6, y + 8 * Math.sin(k + i)] as const);
      layers.DUONG?.push([oid, polyline(wave, false)]);
    } else if (kind < 88) {
      layers.RANH?.push([oid, polyline([[x, y], [x + 200, y + 15], [x + 420, y - 10]], false)]);
    } else if (kind < 98) {
      layers.CAY?.push([oid, pointEntity(x, y)]);
    } else {
      layers.NUOC?.push([oid, withProps(polyline([[x, y], [x + 300, y + 260], [x + 700, y + 300]], false), { lineweight: 'lw:100' })]);
    }
  }
  const color: Record<string, string> = { NHA: 'aci:7', DUONG: 'aci:30', RANH: 'aci:6', CAY: 'aci:94', NUOC: 'aci:150' };
  return Object.entries(layers).map(([name, objects]) => ({
    name,
    props: { color: color[name] as string, linetype: name === 'RANH' ? 'dashdot' : 'continuous', lineweight: 'default' },
    objects,
  }));
}
