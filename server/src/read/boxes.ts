/** Hộp bao hình hiển thị của nhiều blob, đọc trong một truy vấn. */

import type { Pool } from 'pg';

import { queryWithoutParallel } from './serialQuery.js';

/** minX, minY, maxX, maxY. */
export type Extent = readonly [number, number, number, number];

const ROWS_PER_CHUNK = 50_000;

/**
 * Hộp bao của từng blob có hình, bốn số một hộp, thứ tự không xác định. Blob lặp
 * lại trong `hashes` cho ra từng ấy hộp.
 *
 * @param geometry biểu thức SQL của hình, trên bảng `blob_geom` bí danh `g`
 */
export async function boxesOf(
  pool: Pool,
  repoId: number,
  hashes: readonly string[],
  geometry = 'g.geom',
): Promise<Float64Array> {
  const result = await queryWithoutParallel<{ boxes: Buffer }>(
    pool,
    `WITH src AS MATERIALIZED (
       SELECT t.ord, ${geometry} AS geom
         FROM unnest($2::text[]) WITH ORDINALITY AS t(hash, ord)
         JOIN blob_geom g ON g.repo_id = $1 AND g.hash = t.hash
        WHERE g.geom IS NOT NULL AND NOT ST_IsEmpty(g.geom)
     )
     SELECT string_agg(float8send(ST_XMin(geom)) || float8send(ST_YMin(geom)) ||
                       float8send(ST_XMax(geom)) || float8send(ST_YMax(geom)), ''::bytea) AS boxes
       FROM src GROUP BY ord / ${ROWS_PER_CHUNK}`,
    [repoId, hashes],
  );
  const chunks = result.rows.map((row) => row.boxes);
  const out = new Float64Array(chunks.reduce((sum, chunk) => sum + chunk.length / 8, 0));
  let next = 0;
  for (const chunk of chunks) {
    // `float8send` ghi big-endian.
    for (let offset = 0; offset < chunk.length; offset += 8) out[next++] = chunk.readDoubleBE(offset);
  }
  return out;
}

export function extentOf(boxes: Float64Array): Extent | null {
  if (boxes.length === 0) return null;
  let minX = Infinity;
  let minY = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  for (let i = 0; i < boxes.length; i += 4) {
    minX = Math.min(minX, boxes[i] as number);
    minY = Math.min(minY, boxes[i + 1] as number);
    maxX = Math.max(maxX, boxes[i + 2] as number);
    maxY = Math.max(maxY, boxes[i + 3] as number);
  }
  return [minX, minY, maxX, maxY];
}
