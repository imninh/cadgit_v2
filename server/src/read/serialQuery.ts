/**
 * Chạy một truy vấn đọc nặng mà không cho PostgreSQL dùng truy vấn song song.
 *
 * Với hàng chục nghìn blob, planner chọn `Gather` + `Parallel Hash Join`: bảng
 * băm dùng chung giữa các worker nằm trong bộ nhớ chia sẻ động (`/dev/shm`).
 * Container Postgres mặc định chỉ có 64 MB `/dev/shm`, nên vài yêu cầu cùng lúc
 * là hết chỗ và truy vấn lỗi 53100 "could not resize shared memory segment".
 * Hash join không song song dùng `work_mem` của tiến trình,
 * không đụng `/dev/shm`.
 *
 * `SET LOCAL` chỉ có hiệu lực trong transaction, nên kết nối trả về pool
 * không mang theo thiết lập này.
 */

import type { Pool, QueryResultRow } from 'pg';

/**
 * @param options.jit đặt `false` cho truy vấn dùng `ST_Dump`: Postgres đoán mỗi lần gọi trả
 *   1.000 dòng nên bật JIT, mất khoảng 0,3 giây biên dịch cho một ô chỉ cần 0,15 giây.
 */
export async function queryWithoutParallel<Row extends QueryResultRow>(
  pool: Pool,
  text: string,
  values: readonly unknown[],
  { jit = true }: { readonly jit?: boolean } = {},
): Promise<{ rows: Row[] }> {
  const client = await pool.connect();
  try {
    await client.query('BEGIN READ ONLY');
    await client.query('SET LOCAL max_parallel_workers_per_gather = 0');
    if (!jit) await client.query('SET LOCAL jit = off');
    const result = await client.query<Row>(text, values as unknown[]);
    await client.query('COMMIT');
    return { rows: result.rows };
  } catch (error) {
    // Ném lỗi gốc; lỗi của ROLLBACK (kết nối đã hỏng) không thêm thông tin.
    await client.query('ROLLBACK').catch(() => undefined);
    throw error;
  } finally {
    client.release();
  }
}
