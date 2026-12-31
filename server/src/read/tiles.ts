/**
 * Vector tile (MVT) của hình học hiển thị một ref — `GET …/tiles/{z}/{x}/{y}`
 * (ý tưởng tile do máy chủ dựng lấy từ GeoVCS, không dùng Mapnik).
 *
 * Hình lấy từ `blob_geom` như `/features` (không dựng lại từ blob). PostGIS
 * dựng tile bằng `ST_AsMVTGeom` + `ST_AsMVT`; mỗi tile một lớp `objects`,
 * thuộc tính `oid`, `layer` (KEY), `kind` (kiểu entity), và `color`, `linetype`,
 * `lineweight` chỉ khi object không dùng bylayer (NULL thì ST_AsMVT bỏ thuộc
 * tính). Text và MText có thêm `text`, `height`, `rotation`, `anchor`.
 * Chỉ để vẽ, và để dò object trên ô ảnh (`small=point`).
 */

import { createHash } from 'node:crypto';

import type { Pool } from 'pg';
import { z } from 'zod';

import type { TextDisplay } from '@cadgit/core';

import { ApiError } from '../http/errors.js';
import { parseOrThrow } from '../http/validate.js';

import { bodyTailJsonbSql, bodyTypeSql } from './blobTail.js';
import { georefCacheKey, type Georef } from './georef.js';
import type { ResolvedRef } from './resolveRef.js';
import { queryWithoutParallel } from './serialQuery.js';
import { snapshotOf, type RepoSnapshot } from './snapshotCache.js';
import { textsOf } from './textDisplay.js';

/** Hệ của lưới ô. */
export type TileCrs = 'model' | 'EPSG:3857';

/** Extent MVT (spec). */
export const TILE_EXTENT = 4096;
/** Vùng đệm quanh ô (đơn vị extent), để nét qua mép ô không bị đứt. */
export const TILE_BUFFER = 64;
/** Mũ của lưới không gian mô hình: cạnh ô ở mức z là 2^(20-z) đơn vị bản vẽ (spec). */
export const MODEL_TILE_EXP = 20;
export const MAX_ZOOM = 24;
/**
 * Tăng khi nội dung ô vector đổi mà commit không đổi (thêm thuộc tính, đổi cách
 * đơn giản hóa): vào ETag và `cacheKey`, vì trình duyệt giữ ô rất lâu.
 */
export const TILE_VERSION = 2;
/** Số ký tự tối đa của `text` trong ô (spec). */
export const TILE_TEXT_LIMIT = 200;
/**
 * Dung sai đơn giản hóa = cạnh ô / 2048 (hai ô lưới extent; một phần tư điểm ảnh khi vẽ ô 512 px).
 * Thử cạnh ô / 1024 thì vùng kín cỡ một điểm ảnh (nhà 18 m ở toàn cảnh) bị bóp thành hình suy biến và mất.
 */
export const SIMPLIFY_DIVISOR = 2048;
/** Một điểm ảnh = cạnh ô / 512 (OpenLayers vẽ ô vector 512 px). Hình nhỏ hơn thì bỏ. */
export const PIXEL_DIVISOR = 512;
/** Nửa chu vi xích đạo của EPSG:3857. */
export const MERCATOR_HALF = 20037508.342789244;
/** Dưới mức này, ô 3857 quá rộng để đổi khung về hệ tọa độ phẳng của kho. */
const MIN_PROJECTED_ENVELOPE_ZOOM = 5;
/** Giới hạn |x|, |y| của lưới mô hình để tọa độ ô vẫn là số thực chính xác. */
const MODEL_INDEX_LIMIT = 2 ** 31;

const INTEGER = /^-?\d+$/;

const tileParamsSchema = z.object({
  z: z
    .string()
    .regex(/^\d+$/, 'z phải là số nguyên không âm.')
    .transform(Number)
    .pipe(z.number().int().min(0, 'z phải trong [0; 24].').max(MAX_ZOOM, 'z phải trong [0; 24].')),
  x: z.string().regex(INTEGER, 'x phải là số nguyên.').transform(Number).pipe(z.number().int()),
  y: z.string().regex(INTEGER, 'y phải là số nguyên.').transform(Number).pipe(z.number().int()),
});

const tileQuerySchema = z.object({
  ref: z.string().optional(),
  layers: z.string().optional(),
  crs: z.enum(['model', 'EPSG:3857'], { message: '`crs` chỉ nhận `model` hoặc `EPSG:3857`.' }).optional(),
});

/** Danh sách KEY từ query, viết hoa, bỏ trùng, xếp thứ tự; rỗng là mọi layer. */
export function parseLayerKeys(value: string | undefined): readonly string[] | undefined {
  if (value === undefined || value.trim() === '') return undefined;
  const keys = value
    .split(',')
    .map((key) => key.trim().toUpperCase())
    .filter((key) => key !== '');
  return [...new Set(keys)].sort();
}

/** Yêu cầu tile đã kiểm hợp lệ. */
export interface TileRequest {
  readonly z: number;
  readonly x: number;
  readonly y: number;
  readonly crs: TileCrs;
  readonly ref: string | undefined;
  /** KEY viết hoa; `undefined` là mọi layer. */
  readonly layers: readonly string[] | undefined;
}

/** Kiểm tham số đường dẫn và query (422 khi sai). */
export function parseTileRequest(params: unknown, query: unknown): TileRequest {
  const path = parseOrThrow(tileParamsSchema, params);
  const options = parseOrThrow(tileQuerySchema, query);
  const crs: TileCrs = options.crs ?? 'model';
  const limit = crs === 'EPSG:3857' ? 2 ** path.z : MODEL_INDEX_LIMIT;
  const low = crs === 'EPSG:3857' ? 0 : -MODEL_INDEX_LIMIT;
  const fields: Array<{ path: string; message: string }> = [];
  if (path.x < low || path.x >= limit) {
    fields.push({ path: 'x', message: `x phải trong [${low}; ${limit - 1}].` });
  }
  if (path.y < low || path.y >= limit) {
    fields.push({ path: 'y', message: `y phải trong [${low}; ${limit - 1}].` });
  }
  if (fields.length > 0) {
    throw new ApiError(422, 'validation_failed', 'Ô nằm ngoài lưới.', { fields });
  }
  const layers = parseLayerKeys(options.layers);
  return { z: path.z, x: path.x, y: path.y, crs, ref: options.ref, layers };
}

/** Cạnh ô ở mức z, theo đơn vị của hệ ô (đơn vị bản vẽ hoặc mét Mercator). */
export function tileSpan(z: number, crs: TileCrs): number {
  return crs === 'model' ? 2 ** (MODEL_TILE_EXP - z) : (2 * MERCATOR_HALF) / 2 ** z;
}

/** Khung ô trong không gian mô hình: [x*S, (x+1)*S) × [y*S, (y+1)*S), y hướng lên. */
export function modelTileBounds(z: number, x: number, y: number): [number, number, number, number] {
  const span = tileSpan(z, 'model');
  return [x * span, y * span, (x + 1) * span, (y + 1) * span];
}

function sqlNumber(value: number): string {
  if (!Number.isFinite(value)) throw new Error('so khong huu han trong SQL tile');
  return String(value);
}

/** Biểu thức hình trong hệ ô: giữ nguyên (model) hoặc đặt vị trí rồi chuyển sang 3857. */
export function geometryInTileCrs(column: string, georef: Georef | null, crs: TileCrs): string {
  if (crs === 'model' || georef === null) return column;
  return placedGeometrySql(column, georef, 3857);
}

/** Đặt hình của bản vẽ vào vị trí địa lý rồi chuyển sang hệ `srid`. */
export function placedGeometrySql(column: string, georef: Georef, srid: number): string {
  const radians = (georef.rotationDeg * Math.PI) / 180;
  const scale = sqlNumber(georef.scale);
  // Cùng phép đặt vị trí như geometryGeoJsonSql (georef.ts): xoay → tỉ lệ → dịch gốc.
  return (
    `ST_Transform(ST_SetSRID(ST_Translate(` +
    `ST_Scale(ST_Rotate(${column}, ${sqlNumber(radians)}), ${scale}, ${scale}), ` +
    `${sqlNumber(georef.originX)}, ${sqlNumber(georef.originY)}), ${georef.epsg}), ${srid})`
  );
}

/**
 * Khung lọc ứng viên trong không gian mô hình (dùng chỉ mục GIST của
 * `blob_geom.geom`). Với 3857: khung ô (kèm vùng đệm) được chia cạnh, đổi về
 * EPSG của kho, affine ngược về bản vẽ, nới thêm 1% vì cạnh cong sau phép chiếu.
 */
function candidateEnvelopeSql(request: TileRequest, georef: Georef | null): string {
  const margin = TILE_BUFFER / TILE_EXTENT;
  if (request.crs === 'model' || georef === null) {
    const [minX, minY, maxX, maxY] = modelTileBounds(request.z, request.x, request.y);
    const pad = tileSpan(request.z, 'model') * margin;
    return `ST_MakeEnvelope(${sqlNumber(minX - pad)}, ${sqlNumber(minY - pad)}, ${sqlNumber(maxX + pad)}, ${sqlNumber(maxY + pad)}, 0)`;
  }
  const radians = (georef.rotationDeg * Math.PI) / 180;
  const cos = Math.cos(radians);
  const sin = Math.sin(radians);
  const scale = georef.scale;
  const a = cos / scale;
  const b = sin / scale;
  const d = -sin / scale;
  const e = cos / scale;
  const xoff = -((cos * georef.originX + sin * georef.originY) / scale);
  const yoff = (sin * georef.originX - cos * georef.originY) / scale;
  const span = tileSpan(request.z, 'EPSG:3857');
  const envelope =
    `ST_Segmentize(ST_TileEnvelope(${request.z}, ${request.x}, ${request.y}, ` +
    `ST_MakeEnvelope(${-MERCATOR_HALF}, ${-MERCATOR_HALF}, ${MERCATOR_HALF}, ${MERCATOR_HALF}, 3857), ${sqlNumber(margin)}), ${sqlNumber(span / 8)})`;
  const local =
    `ST_Envelope(ST_Affine(ST_Transform(${envelope}, ${georef.epsg}), ` +
    `${sqlNumber(a)}, ${sqlNumber(b)}, ${sqlNumber(d)}, ${sqlNumber(e)}, ${sqlNumber(xoff)}, ${sqlNumber(yoff)}))`;
  return `ST_SetSRID(ST_Expand(${local}, GREATEST(ST_XMax(${local}) - ST_XMin(${local}), ST_YMax(${local}) - ST_YMin(${local})) * 0.01), 0)`;
}

/** Khung ô trong hệ ô, cho `ST_AsMVTGeom`. */
function tileBoundsSql(request: TileRequest): string {
  if (request.crs === 'model') {
    const [minX, minY, maxX, maxY] = modelTileBounds(request.z, request.x, request.y);
    return `ST_MakeEnvelope(${sqlNumber(minX)}, ${sqlNumber(minY)}, ${sqlNumber(maxX)}, ${sqlNumber(maxY)}, 0)::box2d`;
  }
  return `ST_TileEnvelope(${request.z}, ${request.x}, ${request.y})::box2d`;
}

/** Kho chưa khai vị trí địa lý mà xin tile 3857 → 409 `georef_missing`. */
export function requireTileGeoref(georef: Georef | null, crs: TileCrs): void {
  if (crs === 'EPSG:3857' && georef === null) {
    throw new ApiError(
      409,
      'georef_missing',
      'Kho bản vẽ chưa khai báo georeference; không thể trả tile EPSG:3857.',
    );
  }
}

/** ETag: hash commit đã phân giải + mọi thứ làm đổi nội dung ô (`variant`: loại ô và phiên bản của loại đó). */
export function tileEtag(
  commit: string,
  request: TileRequest,
  georef: Georef | null,
  variant: readonly unknown[],
): string {
  const digest = createHash('sha256')
    .update(
      [
        request.z,
        request.x,
        request.y,
        request.crs,
        (request.layers ?? []).join(','),
        request.crs === 'model' ? 'none' : georefCacheKey(georef),
        ...variant,
      ].join('|'),
    )
    .digest('hex')
    .slice(0, 16);
  return `"${commit}-${digest}"`;
}

/** Oid theo blob, dựng một lần cho mỗi snapshot (snapshot bất biến theo root). */
const oidsByBlobCache = new WeakMap<RepoSnapshot, Map<string, Array<[string, string]>>>();

function oidsByBlob(snapshot: RepoSnapshot): Map<string, Array<[string, string]>> {
  const cached = oidsByBlobCache.get(snapshot);
  if (cached !== undefined) return cached;
  const map = new Map<string, Array<[string, string]>>();
  for (const [oid, object] of Object.entries(snapshot.objects)) {
    const list = map.get(object.blob);
    if (list === undefined) map.set(object.blob, [[oid, object.layer]]);
    else list.push([oid, object.layer]);
  }
  oidsByBlobCache.set(snapshot, map);
  return map;
}

/** Khung ô trong hệ ô, y hướng lên ở cả hai lưới: [minX, minY, maxX, maxY]. */
export function tileBounds(tile: Pick<TileRequest, 'z' | 'x' | 'y' | 'crs'>): [number, number, number, number] {
  if (tile.crs === 'model') return modelTileBounds(tile.z, tile.x, tile.y);
  const span = tileSpan(tile.z, tile.crs);
  const minX = -MERCATOR_HALF + tile.x * span;
  const maxY = MERCATOR_HALF - tile.y * span;
  return [minX, maxY - span, minX + span, maxY];
}

/** Một object của ref có hộp bao chạm ô. */
export interface TileCandidate {
  readonly oid: string;
  /** KEY của layer. */
  readonly layer: string;
  readonly hash: string;
}

/**
 * Object chạm ô (kể cả vùng đệm). Bảng `blob_geom` chứa blob của mọi commit nên
 * kết quả tra chỉ mục phải lọc tiếp theo snapshot của ref.
 */
export async function candidatesInTile(
  pool: Pool,
  repoId: number,
  snapshot: RepoSnapshot,
  request: TileRequest,
  georef: Georef | null,
): Promise<TileCandidate[]> {
  // Ô rộng hàng nghìn km: phép chiếu phẳng của kho cho ra vô cực ở mép ô nên không
  // đổi ngược khung ô được. Lấy hết, bước vẽ tự bỏ phần ngoài ô.
  if (request.crs === 'EPSG:3857' && request.z < MIN_PROJECTED_ENVELOPE_ZOOM) {
    const hashes = [...oidsByBlob(snapshot).keys()].map((hash) => ({ hash }));
    return ownersOf(snapshot, hashes, request.layers);
  }
  return candidatesInEnvelope(pool, repoId, snapshot, candidateEnvelopeSql(request, georef), request.layers);
}

/** Object có hộp bao chạm một khung trong không gian mô hình (biểu thức SQL). */
async function candidatesInEnvelope(
  pool: Pool,
  repoId: number,
  snapshot: RepoSnapshot,
  envelopeSql: string,
  layers: readonly string[] | undefined,
): Promise<TileCandidate[]> {
  const found = await pool.query<{ hash: string }>(
    `SELECT hash FROM blob_geom
      WHERE repo_id = $1 AND geom IS NOT NULL AND geom && ${envelopeSql}`,
    [repoId],
  );
  return ownersOf(snapshot, found.rows, layers);
}

/** Như `candidatesInTile` nhưng cho một khung bất kỳ của bản vẽ, mọi layer. */
export function candidatesInBounds(
  pool: Pool,
  repoId: number,
  snapshot: RepoSnapshot,
  bounds: readonly [minX: number, minY: number, maxX: number, maxY: number],
): Promise<TileCandidate[]> {
  return candidatesInEnvelope(pool, repoId, snapshot, `ST_MakeEnvelope(${bounds.map(sqlNumber).join(', ')}, 0)`, undefined);
}

/** Đổi blob thành các object của snapshot đang dùng blob đó, lọc theo layer. */
export function ownersOf(
  snapshot: RepoSnapshot,
  blobs: ReadonlyArray<{ readonly hash: string }>,
  layers: readonly string[] | undefined,
): TileCandidate[] {
  if (blobs.length === 0) return [];
  const wanted = layers === undefined ? undefined : new Set(layers);
  const byBlob = oidsByBlob(snapshot);
  const out: TileCandidate[] = [];
  for (const { hash } of blobs) {
    for (const [oid, layer] of byBlob.get(hash) ?? []) {
      if (wanted !== undefined && !wanted.has(layer.toUpperCase())) continue;
      out.push({ oid, layer, hash });
    }
  }
  return out;
}

/** Kết quả dựng tile. */
export interface TileResult {
  readonly commit: string;
  readonly refName: string | null;
  /** `null` khi ô không có object (trả 204). */
  readonly body: Buffer | null;
}

/** Cắt theo ký tự Unicode, không cắt đôi cặp thay thế. */
function clipped(text: string): string {
  return text.length <= TILE_TEXT_LIMIT ? text : [...text].slice(0, TILE_TEXT_LIMIT).join('');
}

/** Một cột chữ, xếp theo `candidates`; ô không có chữ thì để mảng rỗng (`unnest` tự điền NULL). */
function textColumn<T>(
  candidates: readonly TileCandidate[],
  texts: ReadonlyMap<string, TextDisplay>,
  pick: (text: TextDisplay) => T | undefined,
): Array<T | null> {
  if (texts.size === 0) return [];
  return candidates.map(({ hash }) => {
    const text = texts.get(hash);
    return (text === undefined ? undefined : pick(text)) ?? null;
  });
}

/** Hình nhỏ hơn một điểm ảnh (`$5` trong truy vấn của `buildTile`). */
function isSubpixel(geometry: string): string {
  return `(GREATEST(ST_XMax(${geometry}) - ST_XMin(${geometry}), ST_YMax(${geometry}) - ST_YMin(${geometry})) < $5::float8)`;
}

/**
 * Dựng MVT cho một ô (ref đã phân giải bằng `resolveRef`).
 *
 * @param smallAsPoint hình nhỏ hơn một điểm ảnh thành một điểm ở tâm hộp bao, thay vì bị bỏ
 */
export async function buildTile(
  pool: Pool,
  repoId: number,
  resolved: ResolvedRef,
  request: TileRequest,
  georef: Georef | null,
  smallAsPoint = false,
): Promise<TileResult> {
  requireTileGeoref(georef, request.crs);
  const snapshot = await snapshotOf(pool, repoId, resolved.tree);
  const empty: TileResult = { commit: resolved.commit, refName: resolved.refName, body: null };

  const candidates = await candidatesInTile(pool, repoId, snapshot, request, georef);
  if (candidates.length === 0) return empty;

  const texts = await textsOf(pool, repoId, candidates.map((item) => item.hash));
  const span = tileSpan(request.z, request.crs);
  const tolerance = span / SIMPLIFY_DIVISOR;
  const pixel = span / PIXEL_DIVISOR;
  const geometry = geometryInTileCrs('g.geom', georef, request.crs);
  const bounds = tileBoundsSql(request);
  // Không cho truy vấn song song: nhiều ô được xin cùng lúc, mỗi worker song song
  // xin bộ nhớ chia sẻ; /dev/shm 64 MB mặc định của container Postgres hết chỗ
  // (lỗi 53100 "could not resize shared memory segment", gặp khi thử với 36.400 object).
  const result = await queryWithoutParallel<{ tile: Buffer | null }>(
    pool,
    `WITH t AS (
       SELECT * FROM unnest($2::text[], $3::text[], $4::text[], $7::text[], $8::float8[], $9::float8[], $10::text[])
                       AS t(oid, layer, hash, text, height, rotation, anchor)
     ),
     src AS (
       SELECT t.oid, t.layer, ${bodyTypeSql('o.body')} AS kind, ${geometry} AS geom,
              NULLIF(b.tail -> 'props' ->> 'color', 'bylayer') AS color,
              NULLIF(b.tail -> 'props' ->> 'linetype', 'bylayer') AS linetype,
              NULLIF(b.tail -> 'props' ->> 'lineweight', 'bylayer') AS lineweight,
              t.text, t.height, t.rotation, t.anchor
         FROM t
         JOIN blob_geom g ON g.repo_id = $1 AND g.hash = t.hash
         JOIN objects o ON o.repo_id = $1 AND o.hash = t.hash
        CROSS JOIN LATERAL (SELECT ${bodyTailJsonbSql('o.body')} AS tail OFFSET 0) b
     ),
     -- MATERIALIZED: không có thì diện tích và phép chiếu của cả khối bị tính lại cho từng phần.
     kept AS MATERIALIZED (
       SELECT src.*, ST_Area(geom) AS area, GeometryType(geom) = 'GEOMETRYCOLLECTION' AS is_block,
              $11::boolean AND ${isSubpixel('geom')} AS as_point
         FROM src
        WHERE $11::boolean OR ST_Dimension(geom) = 0 OR NOT ${isSubpixel('geom')}
     ),
     -- Khối chèn: mỗi phần một dòng, bỏ phần dưới một điểm ảnh. Hình khác và khối thu thành một điểm: một dòng.
     parts AS (
       SELECT kept.*, p.path, p.part
         FROM kept
        CROSS JOIN LATERAL (
          SELECT NULL::int[] AS path,
                 CASE WHEN as_point
                      THEN ST_MakePoint((ST_XMin(geom) + ST_XMax(geom)) / 2, (ST_YMin(geom) + ST_YMax(geom)) / 2)
                      ELSE geom END AS part
           WHERE as_point OR NOT is_block
           UNION ALL
          SELECT d.path, d.geom
            FROM ST_Dump(kept.geom) d
           WHERE is_block AND NOT as_point AND (ST_Dimension(d.geom) = 0 OR NOT ${isSubpixel('d.geom')})
        ) p
     ),
     shaped AS (
       SELECT area, oid, path, layer, COALESCE(kind, 'Unknown') AS kind, color, linetype, lineweight,
              text, height, rotation, anchor,
              ST_AsMVTGeom(
                CASE WHEN ST_Dimension(part) = 0 THEN part ELSE ST_Simplify(part, $6::float8, true) END,
                ${bounds}, ${TILE_EXTENT}, ${TILE_BUFFER}, true) AS geom
         FROM parts
     ),
     -- Vùng lớn trước, nhỏ sau: web vẽ nền theo thứ tự này và coi vùng đứng sau là vùng nhỏ hơn khi bấm chọn.
     -- Diện tích là của cả khối, để các phần của một khối đứng liền nhau.
     mvt AS (
       SELECT oid, layer, kind, color, linetype, lineweight, text, height, rotation, anchor, geom
         FROM shaped WHERE geom IS NOT NULL
        ORDER BY area DESC, oid, path
     )
     SELECT ST_AsMVT(mvt.*, 'objects', ${TILE_EXTENT}, 'geom') AS tile FROM mvt`,
    [
      repoId,
      candidates.map((item) => item.oid),
      candidates.map((item) => item.layer),
      candidates.map((item) => item.hash),
      pixel,
      tolerance,
      textColumn(candidates, texts, (item) => clipped(item.text)),
      textColumn(candidates, texts, (item) => item.height),
      textColumn(candidates, texts, (item) => item.rotation),
      textColumn(candidates, texts, (item) => item.anchor),
      smallAsPoint,
    ],
    { jit: false },
  );
  const tile = result.rows[0]?.tile ?? null;
  if (tile === null || tile.length === 0) return empty;
  return { commit: resolved.commit, refName: resolved.refName, body: tile };
}
