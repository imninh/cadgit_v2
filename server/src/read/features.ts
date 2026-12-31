/**
 * Hình học hiển thị được của một ref — `GET …/features`.
 *
 * Hình lấy từ bảng `blob_geom` (**không** đọc từng blob để dựng hình).
 * Toạ độ trả về là **đơn vị bản vẽ** (không phải độ) — PostGIS trả đúng vì
 * dữ liệu đã lưu ở đơn vị bản vẽ (SRID 0, không có hệ quy chiếu).
 */

import type { Pool } from 'pg';

import { blobTextDisplay } from '@cadgit/core';

import { ApiError } from '../http/errors.js';

import { bodyTypeSql } from './blobTail.js';

import {
  bboxEnvelopeSql,
  geometryGeoJsonSql,
  requireGeoref,
  validateWgs84BBox,
  type Crs,
  type Georef,
} from './georef.js';
import { resolveRef } from './resolveRef.js';
import { queryWithoutParallel } from './serialQuery.js';
import { snapshotOf, type RepoSnapshot } from './snapshotCache.js';
import { isTextBodySql } from './textDisplay.js';

/** Trên số object này `/features` không dựng hình; bản vẽ lớn hơn dùng ô. */
export const MAX_FEATURES = 50_000;

/** Một Feature GeoJSON. */
export interface FeatureOut {
  readonly type: 'Feature';
  readonly geometry: unknown;
  readonly properties: {
    readonly oid: string;
    readonly layer: string;
    readonly type: string;
    readonly blob: string;
    readonly closed?: boolean;
    readonly text?: string;
    readonly height?: number;
    readonly rotation?: number;
    readonly anchor?: string;
  };
}

/** Một FeatureCollection GeoJSON. */
export interface FeatureCollectionOut {
  readonly type: 'FeatureCollection';
  readonly features: FeatureOut[];
}

/** Tham số lọc. */
export interface FeaturesOptions {
  readonly ref?: string | undefined;
  /** Danh sách KEY của layer (không phân biệt hoa thường). */
  readonly layers?: readonly string[] | undefined;
  /** `minX,minY,maxX,maxY` theo đơn vị bản vẽ, hoặc kinh/vĩ độ khi crs=4326. */
  readonly bbox?: readonly number[] | undefined;
  /** `model` (mặc định) hoặc `EPSG:4326`. */
  readonly crs?: Crs | undefined;
  /** Georeference của repo; bắt buộc khi crs=4326. */
  readonly georef?: Georef | null | undefined;
}

/** Parse chuỗi `bbox` (`minX,minY,maxX,maxY`). */
export function parseBBox(value: string | undefined): number[] | undefined {
  if (value === undefined || value.trim() === '') return undefined;
  const parts = value.split(',').map((part) => part.trim());
  if (parts.length !== 4) {
    throw new ApiError(422, 'validation_failed', '`bbox` phải có dạng minX,minY,maxX,maxY.', {
      fields: [{ path: 'bbox', message: 'Phải có dạng minX,minY,maxX,maxY.' }],
    });
  }
  const numbers = parts.map((part) => Number(part));
  if (numbers.some((number) => !Number.isFinite(number))) {
    throw new ApiError(422, 'validation_failed', '`bbox` phải gồm 4 số.', {
      fields: [{ path: 'bbox', message: 'Phải gồm 4 số.' }],
    });
  }
  const [minX, minY, maxX, maxY] = numbers as [number, number, number, number];
  if (minX > maxX || minY > maxY) {
    throw new ApiError(422, 'validation_failed', '`bbox` sai thứ tự.', {
      fields: [{ path: 'bbox', message: 'minX phải <= maxX và minY phải <= maxY.' }],
    });
  }
  return [minX, minY, maxX, maxY];
}

/** Hình GeoJSON do PostGIS trả. */
interface GeoJsonGeometry {
  readonly type: string;
  readonly coordinates?: unknown;
  /** Chỉ có ở `GeometryCollection` (khối chèn). */
  readonly geometries?: readonly GeoJsonGeometry[];
}

/** Đường khép kín: vùng, hoặc đường có điểm cuối trùng điểm đầu. Điểm thì không. Khối: có một phần như vậy. */
function isClosed(geometry: GeoJsonGeometry): boolean {
  if (geometry.geometries !== undefined) return geometry.geometries.some(isClosed);
  if (geometry.type === 'Polygon') return true;
  if (geometry.type !== 'LineString') return false;
  const line = geometry.coordinates as number[][];
  const first = line[0];
  const last = line[line.length - 1];
  return first !== undefined && last !== undefined && first[0] === last[0] && first[1] === last[1];
}

function assertFeatureCount(objectCount: number): void {
  if (objectCount <= MAX_FEATURES) return;
  throw new ApiError(409, 'too_many_objects', 'Quá nhiều object cho một lần tải, hãy lọc theo label hoặc khung nhìn.', {
    objectCount,
    max: MAX_FEATURES,
  });
}

/** Lấy hình học hiển thị được của một ref. */
export async function features(
  pool: Pool,
  repoId: number,
  defaultBranch: string,
  options: FeaturesOptions,
): Promise<FeatureCollectionOut> {
  const crs: Crs = options.crs ?? 'model';
  const georef = requireGeoref(options.georef ?? null, crs);
  const resolved = await resolveRef(pool, repoId, options.ref, defaultBranch);
  const snapshot: RepoSnapshot = await snapshotOf(pool, repoId, resolved.tree);

  // Loc theo layer: KEY viet hoa/thuong deu chap nhan.
  const wantedLayers =
    options.layers === undefined || options.layers.length === 0
      ? undefined
      : new Set(options.layers.map((key) => key.toUpperCase()));

  // Cac blob cua cac object con lai.
  const blobByOid = new Map<string, string>();
  for (const [oid, object] of Object.entries(snapshot.objects)) {
    if (wantedLayers !== undefined && !wantedLayers.has(object.layer.toUpperCase())) continue;
    blobByOid.set(oid, object.blob);
  }
  const blobHashes = [...new Set(blobByOid.values())];
  if (blobHashes.length === 0) {
    return { type: 'FeatureCollection', features: [] };
  }

  // Hinh + kieu entity, loc theo `bbox` (SRID 0 hoặc envelope 4326 đã đổi ngược).
  const bbox = options.bbox;
  if (crs === 'EPSG:4326') validateWgs84BBox(bbox);
  const bboxExpression = bboxEnvelopeSql(georef, crs);
  const bboxValues = [bbox !== undefined, bbox?.[0] ?? 0, bbox?.[1] ?? 0, bbox?.[2] ?? 0, bbox?.[3] ?? 0];
  // Đếm trước khi dựng hình. Chỉ hỏi DB khi `bbox` có thể kéo số object xuống dưới trần.
  if (bbox !== undefined && blobByOid.size > MAX_FEATURES) {
    const counted = await queryWithoutParallel<{ total: number }>(
      pool,
      `SELECT count(*)::int AS total
         FROM unnest($2::text[]) AS item(hash)
         JOIN blob_geom g ON g.repo_id = $1 AND g.hash = item.hash
        WHERE $3::boolean AND g.bbox && ${bboxExpression}`,
      [repoId, [...blobByOid.values()], ...bboxValues],
    );
    assertFeatureCount(counted.rows[0]?.total ?? 0);
  } else {
    assertFeatureCount(blobByOid.size);
  }
  // Không cache GeoJSON: snapshot cache chỉ theo root và không chứa hình.
  // Nếu thêm cache, khóa phải gồm crs + georefCacheKey(georef) để đổi
  // georeference là đổi khóa.
  const geojsonExpression = geometryGeoJsonSql('g.geom', georef, crs);
  // Không song song: hash join song song trên vài chục nghìn blob làm Postgres
  // hết /dev/shm và trả 500 (`test/featuresShm.test.ts`).
  const result = await queryWithoutParallel<{
    hash: string;
    geojson: string | null;
    entity_type: string | null;
    text_body: string | null;
  }>(
    pool,
    `SELECT g.hash,
            ${geojsonExpression} AS geojson,
            ${bodyTypeSql('o.body')} AS entity_type,
            CASE WHEN ${isTextBodySql('o.body')} THEN o.body END AS text_body
       FROM blob_geom g
       JOIN objects o ON o.repo_id = g.repo_id AND o.hash = g.hash
      WHERE g.repo_id = $1
        AND g.hash = ANY($2::text[])
        AND ($3::boolean = false OR g.bbox && ${bboxExpression})`,
    [
      repoId,
      blobHashes,
      ...bboxValues,
    ],
  );

  const geometryByBlob = new Map(
    result.rows.map((row) => [
      row.hash,
      {
        geojson: row.geojson,
        entityType: row.entity_type,
        text: row.text_body === null ? null : blobTextDisplay(row.text_body),
      },
    ]),
  );

  const out: FeatureOut[] = [];
  for (const [oid, blob] of blobByOid) {
    const found = geometryByBlob.get(blob);
    // Khong co `blob_geom` => khong hien thi duoc => khong xuat hien.
    if (found === undefined || found.geojson === null) continue;
    const object = snapshot.objects[oid];
    if (object === undefined) continue;
    const geometry = JSON.parse(found.geojson) as GeoJsonGeometry;
    out.push({
      type: 'Feature',
      geometry,
      properties: {
        oid,
        layer: object.layer,
        type: found.entityType ?? 'Unknown',
        blob,
        ...(isClosed(geometry) ? { closed: true } : {}),
        ...found.text,
      },
    });
  }

  return { type: 'FeatureCollection', features: out };
}
