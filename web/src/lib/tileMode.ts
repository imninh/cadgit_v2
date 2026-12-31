import {asArray} from 'ol/color';
import TileGrid from 'ol/tilegrid/TileGrid';

import {TILE_OBJECT_THRESHOLD} from '../../../core-ts/src/displayStyle';

/**
 * Chế độ vector tile cho bản vẽ lớn.
 *
 * Trên ngưỡng, tab "Bản vẽ" không tải toàn bộ GeoJSON mà vẽ bằng ô MVT do
 * máy chủ dựng (`GET …/tiles/{z}/{x}/{y}`). Ngưỡng là 20.000
 * object.
 */
export {TILE_OBJECT_THRESHOLD};

/** Cạnh ô vẽ trên màn hình (px). Máy chủ bỏ hình nhỏ hơn cạnh ô / 512. */
export const TILE_PIXELS = 512;
/** Lưới mô hình của spec: cạnh ô ở mức z là 2^(20-z) đơn vị bản vẽ. */
export const MODEL_TILE_EXP = 20;
export const MAX_TILE_ZOOM = 24;

/**
 * `?tiles=1` ép chế độ tile, `?tiles=0` ép cách cũ (để kiểm và chụp ảnh trên
 * kho nhỏ). Giá trị khác thì theo ngưỡng.
 */
export function forcedTileMode(search: string): boolean | null {
  const value = new URLSearchParams(search).get('tiles');
  if (value === '1') return true;
  if (value === '0') return false;
  return null;
}

/** Có dùng tile không: ép bằng query trước, rồi tới số object so với ngưỡng. */
export function shouldUseTiles(
  objectCount: number,
  forced: boolean | null,
  threshold = TILE_OBJECT_THRESHOLD,
): boolean {
  if (forced !== null) return forced;
  return objectCount > threshold;
}

/** Độ phân giải (đơn vị bản vẽ / px) của mức z trên lưới mô hình. */
export function modelResolution(z: number): number {
  return 2 ** (MODEL_TILE_EXP - z) / TILE_PIXELS;
}

/**
 * Lưới ô của không gian mô hình cho OpenLayers. Gốc (0, 0), ô OpenLayers
 * đánh y tăng xuống dưới nên ô OpenLayers (x, yOl) là ô (x, -yOl - 1) của
 * spec (y tăng lên trên); xem `modelTileY`.
 */
export function modelTileGrid(maxZoom = MAX_TILE_ZOOM): TileGrid {
  const resolutions: number[] = [];
  for (let z = 0; z <= maxZoom; z += 1) resolutions.push(modelResolution(z));
  return new TileGrid({origin: [0, 0], resolutions, tileSize: TILE_PIXELS});
}

/** Đổi y của ô OpenLayers (gốc trên-trái, y xuống) sang y của spec (y lên). */
export function modelTileY(olY: number): number {
  return -olY - 1;
}

export interface TileUrlOptions {
  ref: string;
  crs: 'model' | 'EPSG:3857';
  layers?: string;
  /** `cacheKey` của `/map-info`: URL đổi khi cách vẽ đổi, vì ô được cache lâu dài. */
  k?: string;
}

/** Đường dẫn API của một ô vector (đi qua `/api/v1` cùng origin như `api()`). */
export function tileUrl(
  owner: string,
  repo: string,
  coord: {z: number; x: number; y: number},
  options: TileUrlOptions,
): string {
  return `${repoTilePath(owner, repo, 'tiles', coord)}?${tileParams(options).toString()}`;
}

/** Đường dẫn API của một ô ảnh PNG, cùng lưới với ô vector. */
export function rasterUrl(
  owner: string,
  repo: string,
  coord: {z: number; x: number; y: number},
  options: TileUrlOptions & {theme: 'light' | 'dark'},
): string {
  const params = tileParams(options);
  params.set('theme', options.theme);
  return `${repoTilePath(owner, repo, 'raster', coord)}?${params.toString()}`;
}

/**
 * URL ô vector cùng chỗ với một ô ảnh: cùng commit, label và hệ tọa độ,
 * kèm cả hình nhỏ hơn một điểm ảnh. Chỉ khớp ba số ở cuối đường dẫn, vì chủ kho
 * hay kho cũng có thể tên là `raster`.
 */
export function pickTileUrl(imageUrl: string): string {
  const [path = '', query = ''] = imageUrl.split('?');
  const params = new URLSearchParams(query);
  params.delete('theme');
  params.set('small', 'point');
  return `${path.replace(/\/raster(\/\d+\/-?\d+\/-?\d+)$/, '/tiles$1')}?${params.toString()}`;
}

function repoTilePath(owner: string, repo: string, kind: string, coord: {z: number; x: number; y: number}): string {
  return (
    `/api/v1/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo)}` +
    `/${kind}/${coord.z}/${coord.x}/${coord.y}`
  );
}

function tileParams(options: TileUrlOptions): URLSearchParams {
  const params = new URLSearchParams({ref: options.ref});
  if (options.crs !== 'model') params.set('crs', options.crs);
  if (options.layers !== undefined && options.layers !== '') params.set('layers', options.layers);
  if (options.k !== undefined) params.set('k', options.k);
  return params;
}

/** Tổng object theo bảng layer (đã có trước khi tải hình). */
export function totalObjects(layers: readonly {objectCount: number}[]): number {
  return layers.reduce((sum, layer) => sum + layer.objectCount, 0);
}

/** Màu CSS (hex, rgb, rgba) kèm độ đục → mảng RGBA cho OpenLayers; màu không đọc được thì giữ nguyên chuỗi. */
export function withAlpha(color: string, alpha: number): string | [number, number, number, number] {
  let parsed: number[];
  try {
    parsed = asArray(color.trim());
  } catch {
    return color;
  }
  const [r, g, b, a] = parsed;
  if (r === undefined || g === undefined || b === undefined) return color;
  return [r, g, b, Math.min(1, Math.max(0, (a ?? 1) * alpha))];
}