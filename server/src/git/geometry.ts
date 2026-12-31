/**
 * Hình học hiển thị của blob (`blob_geom`).
 *
 * Dùng lại `core-ts` (`blobToFeature`) rồi chuyển sang GeoJSON của PostGIS.
 * Kiểu không hiển thị được (ví dụ `Hatch`) thì **không** có dòng.
 */

import { blobToFeature, type Geometry } from '@cadgit/core';
import type { Pool, PoolClient } from 'pg';

import type { WireObject } from './validate.js';

/** Hình học và bbox của một blob. */
export interface BlobGeometry {
  /** GeoJSON để `ST_GeomFromGeoJSON` đọc. */
  readonly geojson: string;
  readonly bbox: readonly [number, number, number, number];
}

function collectPositions(
  value: unknown,
  out: number[][],
): void {
  if (Array.isArray(value)) {
    if (value.length >= 2 && typeof value[0] === 'number' && typeof value[1] === 'number') {
      out.push([value[0], value[1]]);
      return;
    }
    for (const item of value) collectPositions(item, out);
  }
}

/** Tọa độ của hình; khối chèn thì của mọi phần. */
function positionsOf(geometry: Geometry): number[][] {
  const out: number[][] = [];
  const members = geometry.type === 'GeometryCollection' ? geometry.geometries : [geometry];
  for (const member of members) collectPositions(member.coordinates, out);
  return out;
}

/**
 * Tính hình hiển thị của một blob.
 *
 * Trả `undefined` nếu blob không hiển thị được.
 */
export function geometryForBlob(
  oid: string,
  layer: string,
  body: string,
): BlobGeometry | undefined {
  let feature: ReturnType<typeof blobToFeature>;
  try {
    feature = blobToFeature(oid, layer, body);
  } catch {
    return undefined;
  }
  if (feature === null) return undefined;

  const positions = positionsOf(feature.geometry);
  if (positions.length === 0) return undefined;

  let minX = Number.POSITIVE_INFINITY;
  let minY = Number.POSITIVE_INFINITY;
  let maxX = Number.NEGATIVE_INFINITY;
  let maxY = Number.NEGATIVE_INFINITY;
  for (const [x, y] of positions) {
    if (x === undefined || y === undefined) continue;
    if (x < minX) minX = x;
    if (y < minY) minY = y;
    if (x > maxX) maxX = x;
    if (y > maxY) maxY = y;
  }
  if (!Number.isFinite(minX) || !Number.isFinite(minY)) return undefined;

  return {
    geojson: JSON.stringify(feature.geometry),
    bbox: [minX, minY, maxX, maxY],
  };
}

/**
 * Ghi hình hiển thị của nhiều blob trong ít lệnh SQL. Chỉ blob hiển
 * thị được mới có dòng; lô 500 dòng để số tham số còn xa giới hạn của PostgreSQL.
 */
export async function writeGeometries(
  client: Pool | PoolClient,
  repoId: number,
  objects: readonly WireObject[],
): Promise<void> {
  const hashes: string[] = [];
  const geojsons: string[] = [];
  const x1: number[] = [];
  const y1: number[] = [];
  const x2: number[] = [];
  const y2: number[] = [];
  for (const object of objects) {
    const geometry = geometryForBlob(object.hash, '', object.body);
    if (geometry === undefined) continue;
    hashes.push(object.hash);
    geojsons.push(geometry.geojson);
    x1.push(geometry.bbox[0]);
    y1.push(geometry.bbox[1]);
    x2.push(geometry.bbox[2]);
    y2.push(geometry.bbox[3]);
  }
  const chunk = 500;
  for (let start = 0; start < hashes.length; start += chunk) {
    await client.query(
      `INSERT INTO blob_geom (repo_id, hash, geom, bbox)
       SELECT $1, t.hash, ST_GeomFromGeoJSON(t.geojson),
              ST_MakeEnvelope(t.x1, t.y1, t.x2, t.y2, 0)
         FROM unnest($2::text[], $3::text[], $4::float8[], $5::float8[], $6::float8[], $7::float8[])
              AS t(hash, geojson, x1, y1, x2, y2)
       ON CONFLICT (repo_id, hash) DO NOTHING`,
      [
        repoId,
        hashes.slice(start, start + chunk),
        geojsons.slice(start, start + chunk),
        x1.slice(start, start + chunk),
        y1.slice(start, start + chunk),
        x2.slice(start, start + chunk),
        y2.slice(start, start + chunk),
      ],
    );
  }
}
