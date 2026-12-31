/**
 * Các object gần một điểm — `GET …/identify`, để bấm chọn khi bản
 * đồ đang hiện ô ảnh.
 */

import type { Pool } from 'pg';
import { z } from 'zod';

import { parseOrThrow } from '../http/validate.js';

import { bodyTailSql, parseBodyTail } from './blobTail.js';
import { bboxEnvelopeSql, parseCrs, requireGeoref, validateWgs84BBox, type Crs, type Georef } from './georef.js';
import type { ResolvedRef } from './resolveRef.js';
import { queryWithoutParallel } from './serialQuery.js';
import { snapshotOf } from './snapshotCache.js';
import { ownersOf, parseLayerKeys, placedGeometrySql } from './tiles.js';

export const MAX_IDENTIFIED = 10;
export const MAX_CANDIDATES = 2000;

/** Query là chuỗi; `Number('')` bằng 0 nên phải chặn chuỗi rỗng trước. */
const numberParam = z
  .string()
  .regex(/^\s*[-+]?(\d+\.?\d*|\.\d+)(e[-+]?\d+)?\s*$/i)
  .transform(Number)
  .pipe(z.number().min(-1e15).max(1e15));

const querySchema = z.object({
  ref: z.string().optional(),
  x: numberParam,
  y: numberParam,
  tolerance: numberParam.pipe(z.number().positive()),
  layers: z.string().optional(),
  crs: z.string().optional(),
});

export interface IdentifyRequest {
  readonly ref: string | undefined;
  readonly x: number;
  readonly y: number;
  readonly tolerance: number;
  readonly layers: readonly string[] | undefined;
  readonly crs: Crs;
}

export function parseIdentifyRequest(query: unknown): IdentifyRequest {
  const value = parseOrThrow(querySchema, query);
  const crs = parseCrs(value.crs);
  if (crs === 'EPSG:4326') validateWgs84BBox([value.x, value.y, value.x, value.y]);
  return { ...value, ref: value.ref, crs, layers: parseLayerKeys(value.layers) };
}

export interface IdentifiedObject {
  readonly oid: string;
  readonly layer: string;
  readonly kind: string;
  readonly distance: number;
}

export interface IdentifyResult {
  readonly tooMany: boolean;
  readonly objects: readonly IdentifiedObject[];
}

/** Hộp dung sai; ở hệ địa lý thì không vượt ra ngoài quả đất. */
function toleranceBox({ x, y, tolerance, crs }: IdentifyRequest): [number, number, number, number] {
  const box: [number, number, number, number] = [x - tolerance, y - tolerance, x + tolerance, y + tolerance];
  if (crs === 'model') return box;
  return [Math.max(-180, box[0]), Math.max(-90, box[1]), Math.min(180, box[2]), Math.min(90, box[3])];
}

export async function identify(
  pool: Pool,
  repoId: number,
  resolved: ResolvedRef,
  request: IdentifyRequest,
  georef: Georef | null,
): Promise<IdentifyResult> {
  requireGeoref(georef, request.crs);
  const snapshot = await snapshotOf(pool, repoId, resolved.tree);
  const nearby = await pool.query<{ hash: string }>(
    `SELECT hash FROM blob_geom
      WHERE repo_id = $1 AND geom IS NOT NULL AND geom && ${bboxEnvelopeSql(georef, request.crs, 2)}`,
    [repoId, ...toleranceBox(request)],
  );
  // Blob của commit cũ nằm chung bảng: lọc theo snapshot trước khi đếm và lấy 10 object.
  const candidates = ownersOf(snapshot, nearby.rows, request.layers);
  if (candidates.length === 0) return { tooMany: false, objects: [] };
  if (candidates.length > MAX_CANDIDATES) return { tooMany: true, objects: [] };

  const geographic = request.crs === 'EPSG:4326' && georef !== null;
  // Hình nạp từ GeoJSON mang nhãn SRID 4326 dù là tọa độ bản vẽ; `ST_Distance` đòi hai SRID giống nhau.
  const geometry = geographic ? placedGeometrySql('g.geom', georef, 4326) : 'ST_SetSRID(g.geom, 0)';
  const result = await queryWithoutParallel<{ oid: string; layer: string; tail: string; distance: number }>(
    pool,
    `WITH src AS MATERIALIZED (
       SELECT t.oid, t.layer, t.hash, ${geometry} AS geom,
              ST_SetSRID(ST_MakePoint($5::float8, $6::float8), ${geographic ? 4326 : 0}) AS point
         FROM unnest($2::text[], $3::text[], $4::text[]) AS t(oid, layer, hash)
         JOIN blob_geom g ON g.repo_id = $1 AND g.hash = t.hash
     ),
     near AS (
       SELECT oid, layer, hash, geom, ST_Distance(geom, point) AS distance,
              -- Khối chèn là nhiều phần: nét gần nhất là của phần gần nhất.
              (SELECT min(ST_Distance(CASE WHEN ST_Dimension(d.geom) = 2 THEN ST_Boundary(d.geom) ELSE d.geom END, point))
                 FROM ST_Dump(src.geom) d) AS stroke
         FROM src
     )
     SELECT near.oid, near.layer, near.distance, ${bodyTailSql('o.body')} AS tail
       FROM near JOIN objects o ON o.repo_id = $1 AND o.hash = near.hash
      WHERE near.distance <= $7::float8
      -- Cùng quy tắc với comparePicks (core-ts/src/pick.ts): nét gần nhất trước, rồi nền của vùng nhỏ nhất.
      ORDER BY near.stroke > $7::float8,
               CASE WHEN near.stroke <= $7::float8 THEN near.stroke ELSE ST_Area(near.geom) END,
               near.oid
      LIMIT ${MAX_IDENTIFIED}`,
    [
      repoId,
      candidates.map((item) => item.oid),
      candidates.map((item) => item.layer),
      candidates.map((item) => item.hash),
      request.x,
      request.y,
      request.tolerance,
    ],
    { jit: false },
  );
  return {
    tooMany: false,
    objects: result.rows.map((row) => ({
      oid: row.oid,
      layer: row.layer,
      kind: parseBodyTail(row.tail).type,
      distance: row.distance,
    })),
  };
}
