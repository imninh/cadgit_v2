/** Hộp bao hình hiển thị của nhiều blob, đọc trong một truy vấn. */

import type { Pool } from 'pg';

import { queryWithoutParallel } from './serialQuery.js';

/** minX, minY, maxX, maxY. */
export type Extent = readonly [number, number, number, number];

const ROWS_PER_CHUNK = 50_000;

/** Một bản ghi của truy vấn: vị trí (int4) rồi bốn số (float8), big-endian. */
const RECORD_BYTES = 4 + 4 * 8;

/**
 * Hộp bao theo đúng thứ tự của `hashes`, bốn số một hộp; blob không có hình (hay
 * có tọa độ không tính được) là bốn NaN.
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
     SELECT string_agg(int4send(ord::int) ||
                       float8send(ST_XMin(geom)) || float8send(ST_YMin(geom)) ||
                       float8send(ST_XMax(geom)) || float8send(ST_YMax(geom)), ''::bytea) AS boxes
       FROM src GROUP BY ord / ${ROWS_PER_CHUNK}`,
    [repoId, hashes],
  );
  const out = new Float64Array(hashes.length * 4).fill(NaN);
  for (const { boxes } of result.rows) {
    for (let offset = 0; offset < boxes.length; offset += RECORD_BYTES) {
      const box = [4, 12, 20, 28].map((at) => boxes.readDoubleBE(offset + at));
      if (!box.some(Number.isNaN)) out.set(box, (boxes.readInt32BE(offset) - 1) * 4);
    }
  }
  return out;
}

/** Bỏ các hộp NaN, cho nơi chỉ cần các hộp có thật. */
export function presentBoxes(boxes: Float64Array): Float64Array {
  return boxes.filter((value) => !Number.isNaN(value));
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
