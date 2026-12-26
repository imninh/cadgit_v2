/**
 * Pool PostgreSQL.
 */

import { Pool, types, type PoolClient, type QueryResultRow } from 'pg';

import type { Config } from './config.js';

/**
 * `bigint` (int8) trong Postgres mặc định `pg` trả về dạng **chuỗi**. Đổi sang
 * `number` để các trường `id` khớp với schema JSON (`id` là số nguyên, ví dụ
 * `author.id` của commit trong `spec/format.md` §8).
 */
types.setTypeParser(types.builtins.INT8, (value) => Number(value));

/** Tạo pool theo cấu hình. */
export function createPool(config: Config, database?: string): Pool {
  const pool = new Pool({
    host: config.db.host,
    port: config.db.port,
    user: config.db.user,
    password: config.db.password,
    database: database ?? config.db.name,
    max: 10,
    idleTimeoutMillis: 30000,
    connectionTimeoutMillis: 10000,
  });
  // PostgreSQL ngắt kết nối đang rảnh (khởi động lại, pg_terminate_backend) thì
  // `pg` phát `error` trên Pool; không có trình xử lý, Node ném lỗi chưa bắt và
  // tiến trình thoát. Pool tự bỏ kết nối hỏng và mở lại ở yêu cầu sau.
  pool.on('error', (error) => {
    console.error(`pool: ket noi DB roi bi ngat (${error.message}); se ket noi lai o yeu cau sau`);
  });
  // Kết nối đang được mượn mà bị ngắt giữa hai câu lệnh (ví dụ trong transaction)
  // cũng phát `error` trên chính client; câu lệnh kế tiếp sẽ báo lỗi cho yêu cầu đó.
  pool.on('connect', (client) => {
    client.on('error', (error) => {
      console.error(`pool: client DB bi loi (${error.message})`);
    });
  });
  return pool;
}

/** Chạy một câu lệnh SQL và trả về các dòng. */
export async function query<T extends QueryResultRow>(
  pool: Pool,
  text: string,
  values: readonly unknown[] = [],
): Promise<T[]> {
  const result = await pool.query<T>(text, values as unknown[]);
  return result.rows;
}

/** Chạy một câu lệnh trong transaction. */
export async function withTransaction<T>(
  pool: Pool,
  fn: (client: PoolClient) => Promise<T>,
): Promise<T> {
  const client = await pool.connect();
  try {
    await client.query('BEGIN');
    const result = await fn(client);
    await client.query('COMMIT');
    return result;
  } catch (error) {
    await client.query('ROLLBACK');
    throw error;
  } finally {
    client.release();
  }
}
