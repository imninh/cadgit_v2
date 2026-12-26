/**
 * Dựng kho `chu/repo` có một bản vẽ lớn **tự dựng** (không phải dữ liệu thật)
 * để xem bằng mắt chế độ ảnh/vector của web. Chạy tay, không phải test:
 *
 *   DB_NAME=cadgit_p625 npx tsx test/seedBigFixture.ts
 *
 * Chỉ nhận DB có tên riêng và còn trống, để không ghi nhầm vào DB demo.
 */

import request from 'supertest';

import { createApp } from '../src/app.js';
import { loadConfig, loadEnvFiles } from '../src/config.js';
import { createPool } from '../src/db.js';
import { migrate } from '../src/migrate.js';
import { createRepo } from '../src/repos/repository.js';

import { REPO_URL, oidAt } from './bigDrawing.js';
import { circleEntity } from './factories.js';
import { createTestUser } from './helpers.js';
import { cityLayers, loginCookie, pushLayers, type LayerFixture } from './rasterFixtures.js';

const COUNT = 50_000;
/** Chỗ dày đặc để thấy lời nhắc `tooMany`: hơn 2.000 cọc quanh điểm này. */
const PILES = { x: 5000, y: 5000, side: 49, step: 2 };

const piles: LayerFixture = {
  name: 'COC',
  props: { color: 'aci:1', linetype: 'continuous', lineweight: 'default' },
  objects: Array.from({ length: PILES.side ** 2 }, (_, i) => {
    const offset = (n: number): number => (n - (PILES.side - 1) / 2) * PILES.step;
    return [
      oidAt(COUNT + i),
      circleEntity(PILES.x + offset(i % PILES.side), PILES.y + offset(Math.floor(i / PILES.side)), 0.5),
    ] as const;
  }),
};

async function main(): Promise<void> {
  loadEnvFiles();
  const config = loadConfig();
  if (!/^cadgit_p\d+$/.test(config.db.name)) throw new Error('DB_NAME phai la DB rieng dang cadgit_p<so>');
  const pool = createPool(config, config.db.name);
  try {
    await migrate(pool);
    const accounts = await pool.query('SELECT 1 FROM accounts LIMIT 1');
    if (accounts.rowCount !== 0) throw new Error('DB da co tai khoan');
    const app = createApp(config, pool);
    const owner = await createTestUser(pool, { login: 'chu', password: 'mat-khau-123456' });
    await createRepo(pool, { ownerId: owner.id, ownerKind: 'user', name: 'repo', visibility: 'private', units: 'm', orgId: null });
    const account = { authorId: owner.id, cookie: await loginCookie(app, 'chu') };
    await pushLayers(app, account, [...cityLayers(COUNT), piles], { message: 'Ban ve tu dung de thu (fixture)' });
    const placed = await request(app)
      .patch(REPO_URL)
      .set('Cookie', account.cookie)
      .send({ georef: { epsg: 32648, originX: 580_000, originY: 2_320_000, rotationDeg: 0, scale: 1 } });
    if (placed.status !== 200) throw new Error(`khai vi tri that bai: ${placed.status}`);
    const info = await request(app).get(`${REPO_URL}/map-info`).set('Cookie', account.cookie);
    console.log('map-info', info.status, JSON.stringify(info.body));
  } finally {
    await pool.end();
  }
}

main().then(
  () => process.exit(0),
  (error: unknown) => {
    console.error(error);
    process.exit(1);
  },
);
