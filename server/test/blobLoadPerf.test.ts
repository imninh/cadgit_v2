/**
 * Số đo P3-16: thời gian và bộ nhớ của các việc trước đây nạp thân blob.
 *
 * Dữ liệu: `data/osm/hust-2025.json` (OpenStreetMap, ODbL), mỗi way một
 * LWPolyline. Đặt `CADGIT_PERF_OBJECTS=<n>` để đo thêm fixture tự dựng n đoạn
 * thẳng. Chỉ in số, không đặt ngưỡng: máy chạy song song nhiều việc.
 */

import { readFileSync } from 'node:fs';
import v8 from 'node:v8';
import vm from 'node:vm';

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import type { Express } from 'express';
import request from 'supertest';
import type { Pool } from 'pg';

import { findUserByLogin } from '../src/accounts/repository.js';
import { resetRateLimit } from '../src/auth/rateLimit.js';
import { snapshotCache } from '../src/read/snapshotCache.js';
import { createRepo } from '../src/repos/repository.js';

import { commitOf, lineBlobs, oidAt, REPO_URL, setRef, upload, watchRows } from './bigDrawing.js';
import { blobOf, circleEntity, type FactoryObject } from './factories.js';
import { createTestApp, createTestUser, resetDb, testPool } from './helpers.js';

const EXTRA_COMMITS = 10;

function osmBlobs(): FactoryObject[] {
  const raw = JSON.parse(readFileSync(new URL('../../data/osm/hust-2025.json', import.meta.url), 'utf8')) as {
    elements: Array<{ geometry?: Array<{ lat: number; lon: number }> }>;
  };
  // Met quanh goc cua khung du lieu; du dung de co hinh that, khong phai phep chieu chinh xac.
  const metersPerDegree = 111320;
  const cos = Math.cos((21 * Math.PI) / 180);
  return raw.elements
    .filter((way) => (way.geometry?.length ?? 0) >= 2)
    .map((way) =>
      blobOf({
        type: 'LWPolyline',
        geom: {
          vertices: (way.geometry ?? []).map((point) => [
            (point.lon - 105.84) * metersPerDegree * cos,
            (point.lat - 21) * metersPerDegree,
            0,
            0,
            0,
          ]),
          closed: false,
        },
        props: { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' },
      }),
    );
}

const extra = Number(process.env.CADGIT_PERF_OBJECTS ?? '0');
const datasets: Array<[string, () => FactoryObject[]]> = [['OSM hust-2025', osmBlobs]];
if (extra > 0) datasets.push([`fixture ${extra} Line`, () => lineBlobs(extra)]);

describe('so do nap blob', () => {
  let pool: Pool;
  let app: Express;
  let collect: () => void;

  beforeAll(() => {
    pool = testPool();
    app = createTestApp(pool);
    v8.setFlagsFromString('--expose_gc');
    collect = vm.runInNewContext('gc') as () => void;
  });

  afterAll(async () => {
    await pool.end();
  });

  /** Thời gian và mức `heapUsed` cao nhất thấy được (lấy mẫu sau mỗi truy vấn) so với lúc đầu. */
  async function measure<T>(label: string, work: () => Promise<T>): Promise<T> {
    collect();
    const base = process.memoryUsage().heapUsed;
    let peak = base;
    const sample = (): void => {
      peak = Math.max(peak, process.memoryUsage().heapUsed);
    };
    const started = performance.now();
    const result = await watchRows(sample, work);
    const elapsed = performance.now() - started;
    sample();
    console.log(`[P3-16] ${label}: ${elapsed.toFixed(0)} ms, heapUsed +${((peak - base) / 1048576).toFixed(1)} MB`);
    return result;
  }

  it.each(datasets)('%s', async (name, build) => {
    await resetDb(pool);
    resetRateLimit();
    snapshotCache.clear();
    await createTestUser(pool, { login: 'chu', password: 'mat-khau-123456' });
    const owner = await findUserByLogin(pool, 'chu');
    if (owner === undefined) throw new Error('thieu user');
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
    const cookie = String(login.headers['set-cookie']);

    const blobs = build();
    const entries = blobs.map((blob, i): [string, string] => [oidAt(i), blob.hash]);
    const first = commitOf({ authorId: owner.id, layers: [{ name: 'A', objects: entries }], parents: [], message: 'c0' });
    await upload(app, cookie, blobs);
    console.log(`[P3-16] == ${name}: ${blobs.length} object, 1 commit goc + ${EXTRA_COMMITS} commit sua 1 object`);
    await measure('nhan cay va commit goc', () => upload(app, cookie, first.objects));

    const commits = [first.commit];
    for (let i = 1; i <= EXTRA_COMMITS; i += 1) {
      const changed = blobOf(circleEntity(i, i, i));
      entries[i] = [oidAt(i), changed.hash];
      const next = commitOf({
        authorId: owner.id,
        layers: [{ name: 'A', objects: entries }],
        parents: commits.slice(-1),
        message: `c${i}`,
      });
      const send = () => upload(app, cookie, [changed, ...next.objects]);
      if (i === EXTRA_COMMITS) await measure('nhan commit sua 1 object', send);
      else await send();
      commits.push(next.commit);
    }
    const head = commits[EXTRA_COMMITS] as string;
    await setRef(app, cookie, 'refs/heads/main', null, head);

    const get = async (path: string): Promise<void> => {
      const response = await request(app).get(`${REPO_URL}${path}`).set('Cookie', cookie);
      expect(response.status).toBe(200);
    };
    snapshotCache.clear();
    await measure('GET /layers, cache trong', () => get('/layers'));
    snapshotCache.clear();
    await measure('GET /stats, cache trong', () => get('/stats'));
    snapshotCache.clear();
    await measure('8 x GET /layers dong thoi, cache trong', () =>
      Promise.all(Array.from({ length: 8 }, () => get('/layers'))),
    );

    const fetchFrom = async (have: readonly string[]) => {
      const response = await request(app)
        .post(`${REPO_URL}/git/fetch`)
        .set('Cookie', cookie)
        .send({ want: [head], have });
      expect(response.status).toBe(200);
      return response.body as { objects: unknown[]; commits: string[]; complete: boolean };
    };
    const pulled = await measure('fetch 1 commit moi, have = cha', () =>
      fetchFrom([commits[EXTRA_COMMITS - 1] as string]),
    );
    expect(pulled.commits).toEqual([head]);

    const rounds = await measure('clone toi khi complete', async () => {
      const have: string[] = [];
      for (let round = 1; ; round += 1) {
        const part = await fetchFrom(have);
        have.push(...part.commits);
        if (part.complete) return round;
      }
    });
    console.log(`[P3-16] clone: ${rounds} vong`);
  }, 600000);
});
