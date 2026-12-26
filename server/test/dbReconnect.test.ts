/**
 * PostgreSQL ngắt kết nối đang rảnh của pool (DB khởi động lại, hoặc
 * `pg_terminate_backend`) thì server từng thoát hẳn vì sự kiện `error` của
 * `Pool` không có trình xử lý. Server phải sống tiếp và kết nối lại ở yêu cầu sau.
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import request from 'supertest';
import type { Pool } from 'pg';

import { createTestApp, testPool } from './helpers.js';

/** Ngắt mọi kết nối khác tới DB test (kể cả kết nối rảnh của pool đang thử). */
async function terminateOthers(admin: Pool): Promise<number> {
  const result = await admin.query<{ ok: boolean }>(
    `SELECT pg_terminate_backend(pid) AS ok
       FROM pg_stat_activity
      WHERE datname = current_database() AND pid <> pg_backend_pid()`,
  );
  return result.rows.length;
}

describe('pool sống sót khi PostgreSQL ngắt kết nối', () => {
  let pool: Pool;
  let admin: Pool;
  let app: ReturnType<typeof createTestApp>;
  const uncaught: unknown[] = [];
  const onUncaught = (error: unknown) => {
    uncaught.push(error);
  };

  beforeAll(() => {
    // Vitest tự bắt uncaughtException làm test fail; ở đây ta chủ động ghi lại
    // để kết luận bằng assertion rõ ràng thay vì làm chết cả lượt chạy.
    process.on('uncaughtException', onUncaught);
    pool = testPool();
    admin = testPool();
    app = createTestApp(pool);
  });

  afterAll(async () => {
    process.off('uncaughtException', onUncaught);
    await admin.end();
    await pool.end();
  });

  it('kết nối rảnh bị ngắt: tiến trình không chết, yêu cầu sau trả 200', async () => {
    const warm = await Promise.all([1, 2, 3].map(() => request(app).get('/api/v1/health')));
    for (const response of warm) expect(response.status).toBe(200);
    expect(pool.idleCount).toBeGreaterThan(0);

    expect(await terminateOthers(admin)).toBeGreaterThan(0);
    // Cho sự kiện `error` của kết nối rảnh kịp tới.
    await new Promise((resolve) => setTimeout(resolve, 500));

    expect(uncaught).toEqual([]);
    const after = await request(app).get('/api/v1/health');
    expect(after.status).toBe(200);
    expect(after.body).toEqual({ status: 'ok' });
  });

  it('yêu cầu đang chạy lúc bị ngắt: trả lỗi đúng định dạng hoặc 200, không treo; yêu cầu sau vẫn 200', async () => {
    const running = request(app).get('/api/v1/health');
    const settled = running.then((response) => response.status);
    await terminateOthers(admin);
    const status = await Promise.race([
      settled,
      new Promise<number>((resolve) => setTimeout(() => resolve(-1), 10000)),
    ]);
    expect(status).not.toBe(-1);
    expect([200, 500, 503]).toContain(status);
    await new Promise((resolve) => setTimeout(resolve, 300));
    expect(uncaught).toEqual([]);
    const after = await request(app).get('/api/v1/health');
    expect(after.status).toBe(200);
  });
});
