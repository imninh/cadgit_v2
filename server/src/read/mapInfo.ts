/**
 * Thông tin để web chọn cách vẽ một ref — `GET …/map-info`.
 */

import { createHash } from 'node:crypto';

import type { Pool } from 'pg';

import { TILE_OBJECT_THRESHOLD, type LayerInfo } from '@cadgit/core';

import { boxesOf, extentOf, type Extent } from './boxes.js';
import { georefCacheKey, requireGeoref, type Crs, type Georef } from './georef.js';
import { RENDERER_VERSION } from './raster/service.js';
import type { ResolvedRef } from './resolveRef.js';
import { snapshotOf } from './snapshotCache.js';
import { MAX_ZOOM, MERCATOR_HALF, MODEL_TILE_EXP, TILE_VERSION, placedGeometrySql } from './tiles.js';

/** Ô vector có nhiều object hơn chừng này thì web dùng ảnh (spec). */
export const DENSE_TILE_OBJECTS = 3000;
/** Trần số phép so hộp với ô; vượt thì dừng và trả mức sâu nhất đã thấy. */
const DENSITY_BUDGET = 50_000_000;
const CACHE_ENTRIES = 200;

export interface MapInfo {
  readonly commit: string;
  readonly objectCount: number;
  readonly bbox: readonly [number, number, number, number] | null;
  readonly vectorMinZoom: number | null;
  /** Web gắn vào URL ô (tham số `k`); đổi khi cách vẽ đổi mà mã băm commit không đổi. */
  readonly cacheKey: string;
}

type Summary = Omit<MapInfo, 'commit' | 'cacheKey'>;

/** Kết quả theo cây và vị trí địa lý; cây bất biến nên không cần làm mới. */
const summaries = new Map<string, Promise<Summary>>();

export async function mapInfo(
  pool: Pool,
  repoId: number,
  resolved: ResolvedRef,
  crs: Crs,
  georef: Georef | null,
): Promise<MapInfo> {
  requireGeoref(georef, crs);
  const place = crs === 'model' ? 'none' : georefCacheKey(georef);
  const key = `${repoId}:${resolved.tree}:${crs}:${place}`;
  let summary = summaries.get(key);
  if (summary === undefined) {
    summary = summarize(pool, repoId, resolved.tree, crs, georef).catch((error: unknown) => {
      summaries.delete(key);
      throw error;
    });
    summaries.set(key, summary);
    if (summaries.size > CACHE_ENTRIES) {
      const oldest = summaries.keys().next();
      if (oldest.done !== true) summaries.delete(oldest.value);
    }
  }
  const snapshot = await snapshotOf(pool, repoId, resolved.tree);
  return { commit: resolved.commit, ...(await summary), cacheKey: mapCacheKey(snapshot.layers, georef) };
}

/** Khóa ngắn của mọi thứ quyết định cách vẽ ngoài hình học của commit (spec). */
export function mapCacheKey(
  layers: Readonly<Record<string, LayerInfo>>,
  georef: Georef | null,
  rendererVersion: number = RENDERER_VERSION,
  tileVersion: number = TILE_VERSION,
): string {
  const looks = Object.keys(layers)
    .sort()
    .map((key) => [key, Object.entries(layers[key]?.props ?? {}).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))]);
  return createHash('sha256')
    .update(JSON.stringify([rendererVersion, tileVersion, georefCacheKey(georef), looks]))
    .digest('hex')
    .slice(0, 16);
}

async function summarize(
  pool: Pool,
  repoId: number,
  tree: string,
  crs: Crs,
  georef: Georef | null,
): Promise<Summary> {
  const snapshot = await snapshotOf(pool, repoId, tree);
  const hashes = Object.values(snapshot.objects).map((object) => object.blob);
  const geographic = crs === 'EPSG:4326' && georef !== null;
  // Hệ địa lý tính trong EPSG:3857, là lưới ô mà web dùng khi có bản đồ nền.
  const geometry = geographic ? placedGeometrySql('g.geom', georef, 3857) : 'g.geom';
  const boxes = await boxesOf(pool, repoId, hashes, geometry);
  const extent = extentOf(boxes);
  return {
    objectCount: hashes.length,
    bbox: extent === null ? null : geographic ? toLonLat(extent) : extent,
    vectorMinZoom:
      hashes.length <= TILE_OBJECT_THRESHOLD || extent === null
        ? null
        : vectorMinZoom(boxes, extent, geographic ? 2 * MERCATOR_HALF : 2 ** MODEL_TILE_EXP, geographic ? MERCATOR_HALF : 0),
  };
}

/** EPSG:3857 → kinh độ, vĩ độ. Hai trục độc lập và đơn điệu nên góc hộp vẫn là góc hộp. */
function toLonLat([minX, minY, maxX, maxY]: Extent): Extent {
  const longitude = (x: number): number => (x / MERCATOR_HALF) * 180;
  const latitude = (y: number): number => (Math.atan(Math.sinh((y / MERCATOR_HALF) * Math.PI)) * 180) / Math.PI;
  return [longitude(minX), latitude(minY), longitude(maxX), latitude(maxY)];
}

interface Cell {
  readonly z: number;
  readonly x: number;
  readonly y: number;
  readonly size: number;
  readonly members: Int32Array;
}

/**
 * Mức z nhỏ nhất mà mọi ô có không quá `DENSE_TILE_OBJECTS` hộp bao. Chia tư dần
 * các ô còn dày, ô dày nhất trước, nên chỉ tốn công ở vùng dày của bản vẽ.
 *
 * @param rootSize cạnh ô ở mức 0
 * @param offset cộng vào tọa độ để mép ô của lưới rơi vào bội số của cạnh ô
 */
export function vectorMinZoom(boxes: Float64Array, extent: Extent, rootSize: number, offset: number): number {
  const reach = Math.max(...extent.map((value) => Math.abs(value + offset)));
  let z = 0;
  let size = rootSize;
  while (size <= reach) {
    size *= 2;
    z -= 1;
  }
  let budget = DENSITY_BUDGET;
  const membersOf = (candidates: Int32Array, x: number, y: number, cellSize: number): Int32Array => {
    const minX = x * cellSize - offset;
    const minY = y * cellSize - offset;
    const maxX = minX + cellSize;
    const maxY = minY + cellSize;
    budget -= candidates.length;
    return candidates.filter(
      (index) =>
        (boxes[index * 4] as number) < maxX &&
        (boxes[index * 4 + 1] as number) < maxY &&
        (boxes[index * 4 + 2] as number) >= minX &&
        (boxes[index * 4 + 3] as number) >= minY,
    );
  };

  const all = Int32Array.from({ length: boxes.length / 4 }, (_, index) => index);
  let deepest = -1;
  const stack: Cell[] = [];
  /** Đưa các ô dày lên ngăn xếp, ô dày nhất nằm trên cùng. */
  const pushDense = (cells: Cell[]): void => {
    const dense = cells.filter((cell) => cell.members.length > DENSE_TILE_OBJECTS);
    dense.sort((a, b) => a.members.length - b.members.length);
    stack.push(...dense);
  };
  const quarter = (parent: Int32Array, x0: number, y0: number, level: number, cellSize: number): Cell[] =>
    [0, 1, 2, 3].map((corner) => {
      const x = x0 + (corner & 1);
      const y = y0 + (corner >> 1);
      return { z: level, x, y, size: cellSize, members: membersOf(parent, x, y, cellSize) };
    });

  // Bốn ô quanh gốc tọa độ phủ hết bản vẽ ở mức `z`.
  pushDense(quarter(all, -1, -1, z, size));
  while (budget > 0) {
    const cell = stack.pop();
    if (cell === undefined) break;
    deepest = Math.max(deepest, cell.z);
    if (deepest >= MAX_ZOOM) break;
    pushDense(quarter(cell.members, cell.x * 2, cell.y * 2, cell.z + 1, cell.size / 2));
  }
  return Math.min(MAX_ZOOM, deepest + 1);
}
