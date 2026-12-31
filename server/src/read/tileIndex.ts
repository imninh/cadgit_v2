/**
 * Object nào nằm trong ô nào.
 *
 * Bảng hộp bao của mọi object giữ trong bộ nhớ, đi kèm snapshot; object của một ô
 * tìm bằng một lượt duyệt bảng. Mọi thứ ở đây là dữ liệu suy ra, dựng lại được từ
 * cây và `blob_geom`, không tham gia mã băm của cadgit; đường push không gọi tới.
 */

import { createHash } from 'node:crypto';

import type { Pool } from 'pg';

import type { LayerInfo } from '@cadgit/core';

import { bodyTypeSql } from './blobTail.js';
import { boxesOf } from './boxes.js';
import { georefCacheKey, type Georef } from './georef.js';
import type { ResolvedRef } from './resolveRef.js';
import { snapshotOf, type RepoSnapshot } from './snapshotCache.js';
import {
  TILE_BUFFER,
  TILE_EXTENT,
  geometryInTileCrs,
  requireTileGeoref,
  tileBounds,
  tileSpan,
  type TileCrs,
  type TileRequest,
} from './tiles.js';

/** Tăng khi đổi cách chia object vào ô hay cách tính `cellDigest`. */
export const TILE_LIST_VERSION = 1;

/** Khối 4 × 4 ô, tức là đúng một ô của mức z - 2. */
const BLOCK_LEVELS = 2;
/** Số bảng hộp bao giữ cho mỗi snapshot: lưới mô hình và lưới 3857. */
const TABLES_PER_SNAPSHOT = 2;
/** Số object gộp vào một lần `update()` của mã băm. */
const DIGEST_CHUNK = 4096;

/** Hộp bao của mọi object; ba mảng cùng vị trí, xếp theo KEY của layer rồi `oid` (thứ tự của `flatten`). */
export interface ObjectBoxes {
  readonly oids: readonly string[];
  readonly entries: ReadonlyArray<{ readonly layer: string; readonly blob: string }>;
  /** Bốn số một object, theo hệ của lưới ô; object không có hình là bốn NaN. */
  readonly boxes: Float64Array;
}

const tables = new WeakMap<RepoSnapshot, Map<string, Promise<ObjectBoxes>>>();

/** Bảng hộp bao của snapshot, tính một lần; mất cùng snapshot khi snapshot rời cache. */
export function objectBoxesOf(
  pool: Pool,
  repoId: number,
  snapshot: RepoSnapshot,
  crs: TileCrs,
  georef: Georef | null,
): Promise<ObjectBoxes> {
  let known = tables.get(snapshot);
  if (known === undefined) {
    known = new Map();
    tables.set(snapshot, known);
  }
  const kept = known;
  // Hai kho có thể chung một snapshot (cùng mã băm cây).
  const key = crs === 'model' ? `${repoId}:none` : `${repoId}:3857:${georefCacheKey(georef)}`;
  const cached = kept.get(key);
  if (cached !== undefined) return cached;

  const entries = Object.values(snapshot.objects);
  const table = boxesOf(
    pool,
    repoId,
    entries.map((entry) => entry.blob),
    geometryInTileCrs('g.geom', georef, crs),
  ).then((boxes): ObjectBoxes => ({ oids: Object.keys(snapshot.objects), entries, boxes }));
  kept.set(key, table);
  table.catch(() => {
    if (kept.get(key) === table) kept.delete(key);
  });
  if (kept.size > TABLES_PER_SNAPSHOT) {
    const oldest = kept.keys().next();
    if (oldest.done !== true) kept.delete(oldest.value);
  }
  return table;
}

type Tile = Pick<TileRequest, 'z' | 'x' | 'y' | 'crs'>;

/** Ô chứa cả khối: mức z - 2 (lưới 3857 không có mức âm). */
export function blockOf(tile: Tile): { readonly z: number; readonly x: number; readonly y: number; readonly tiles: number } {
  const levels = tile.crs === 'model' ? BLOCK_LEVELS : Math.min(BLOCK_LEVELS, tile.z);
  const tiles = 2 ** levels;
  return { z: tile.z - levels, x: Math.floor(tile.x / tiles), y: Math.floor(tile.y / tiles), tiles };
}

/** Các ô của khối, theo hàng từ bắc xuống rồi cột từ tây sang. */
export function blockCells(tile: Tile): Array<{ readonly x: number; readonly y: number }> {
  const block = blockOf(tile);
  return Array.from({ length: block.tiles ** 2 }, (_, position) => {
    const row = Math.floor(position / block.tiles);
    // Phía bắc là y lớn nhất ở lưới mô hình, y nhỏ nhất ở lưới 3857.
    const down = tile.crs === 'model' ? block.tiles - 1 - row : row;
    return { x: block.x * block.tiles + (position % block.tiles), y: block.y * block.tiles + down };
  });
}

/** Vùng `tiles` × `tiles` ô, theo đơn vị của hệ ô (y hướng lên). */
export interface TileArea {
  readonly left: number;
  readonly top: number;
  /** Cạnh một ô. */
  readonly span: number;
  readonly tiles: number;
}

export function blockArea(tile: Tile): TileArea {
  const block = blockOf(tile);
  const [left, , , top] = tileBounds({ ...block, crs: tile.crs });
  return { left, top, span: tileSpan(tile.z, tile.crs), tiles: block.tiles };
}

/**
 * Vị trí object của từng ô trong vùng, cùng thứ tự ô với `blockCells`. Object
 * thuộc ô khi hộp bao chạm ô đã nới thêm vùng đệm 8 điểm ảnh, kể cả chạm đúng mép.
 */
export function cellMembers(
  index: Pick<ObjectBoxes, 'entries' | 'boxes'>,
  area: TileArea,
  layers: readonly string[] | undefined,
): number[][] {
  const { left, top, span, tiles } = area;
  const right = left + span * tiles;
  const bottom = top - span * tiles;
  const pad = (span * TILE_BUFFER) / TILE_EXTENT;
  const cells: number[][] = Array.from({ length: tiles * tiles }, () => []);
  const filter = layers === undefined ? undefined : new Set(layers);
  const wantedLayers = new Map<string, boolean>();
  const isWanted = (layer: string): boolean => {
    if (filter === undefined) return true;
    let wanted = wantedLayers.get(layer);
    if (wanted === undefined) {
      wanted = filter.has(layer.toUpperCase());
      wantedLayers.set(layer, wanted);
    }
    return wanted;
  };
  // Mép dùng chung thuộc cả hai ô: đầu gần lùi về ô trước khi rơi đúng mép.
  const first = (distance: number): number => Math.max(0, Math.ceil(distance / span) - 1);
  const last = (distance: number): number => Math.min(tiles - 1, Math.floor(distance / span));

  const { boxes, entries } = index;
  for (let member = 0; member < entries.length; member += 1) {
    const minX = (boxes[member * 4] as number) - pad;
    const minY = (boxes[member * 4 + 1] as number) - pad;
    const maxX = (boxes[member * 4 + 2] as number) + pad;
    const maxY = (boxes[member * 4 + 3] as number) + pad;
    // Điều kiện viết ở dạng khẳng định để hộp NaN bị loại.
    if (!(maxX >= left && minX <= right && maxY >= bottom && minY <= top)) continue;
    if (!isWanted((entries[member] as { readonly layer: string }).layer)) continue;
    const lastColumn = last(maxX - left);
    const lastRow = last(top - minY);
    for (let row = first(top - maxY); row <= lastRow; row += 1) {
      for (let column = first(minX - left); column <= lastColumn; column += 1) {
        (cells[row * tiles + column] as number[]).push(member);
      }
    }
  }
  return cells;
}

/** Thuộc tính của các layer, thứ tự cố định, để băm: mọi thứ của layer quyết định cách vẽ. */
export function layerLooks(
  layers: Readonly<Record<string, LayerInfo>>,
  keys: Iterable<string> = Object.keys(layers),
): Array<[key: string, props: Array<[string, unknown]>]> {
  return [...keys]
    .sort()
    .map((key) => [key, Object.entries(layers[key]?.props ?? {}).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))]);
}

/**
 * Mã băm nội dung một ô: blob và layer của từng object, cùng thuộc tính của các
 * layer có trong ô. Chỉ làm khóa cache, không phải mã băm của cadgit.
 */
export function cellDigest(
  index: Pick<ObjectBoxes, 'entries'>,
  members: readonly number[],
  layers: RepoSnapshot['layers'],
): string {
  const entryOf = (member: number) => index.entries[member] as { readonly layer: string; readonly blob: string };
  const present = new Set<string>();
  for (const member of members) present.add(entryOf(member).layer);
  const looks = layerLooks(layers, present);
  const places = new Map(looks.map(([key], place) => [key, place]));
  const hash = createHash('sha256').update(JSON.stringify(looks));
  for (let start = 0; start < members.length; start += DIGEST_CHUNK) {
    let text = '';
    for (const member of members.slice(start, start + DIGEST_CHUNK)) {
      const { layer, blob } = entryOf(member);
      text += `${blob}${places.get(layer)};`;
    }
    hash.update(text);
  }
  return hash.digest('hex');
}

export interface TileObjects {
  /** Tổng số object của ô, không phụ thuộc trang. */
  readonly objectCount: number;
  readonly objects: ReadonlyArray<{ readonly oid: string; readonly layer: string; readonly kind: string }>;
}

/** Một trang object của ô ảnh, xếp theo KEY của layer rồi `oid`. */
export async function tileObjects(
  pool: Pool,
  repoId: number,
  resolved: ResolvedRef,
  request: TileRequest,
  page: { readonly offset: number; readonly limit: number },
  georef: Georef | null,
): Promise<TileObjects> {
  requireTileGeoref(georef, request.crs);
  const snapshot = await snapshotOf(pool, repoId, resolved.tree);
  const index = await objectBoxesOf(pool, repoId, snapshot, request.crs, georef);
  // Chia theo khối như ô ảnh, để số object luôn bằng header của ảnh kể cả khi làm tròn ở mép.
  const position = blockCells(request).findIndex((cell) => cell.x === request.x && cell.y === request.y);
  const members = cellMembers(index, blockArea(request), request.layers)[position] as number[];
  const shown = members.slice(page.offset, page.offset + page.limit);
  if (shown.length === 0) return { objectCount: members.length, objects: [] };

  const items = shown.map((member) => ({
    oid: index.oids[member] as string,
    ...(index.entries[member] as { readonly layer: string; readonly blob: string }),
  }));
  const kinds = await pool.query<{ ord: number; kind: string }>(
    `SELECT t.ord::int AS ord, COALESCE(${bodyTypeSql('o.body')}, 'Unknown') AS kind
       FROM unnest($2::text[]) WITH ORDINALITY AS t(hash, ord)
       JOIN objects o ON o.repo_id = $1 AND o.hash = t.hash`,
    [repoId, items.map((item) => item.blob)],
  );
  const kindOf = new Map(kinds.rows.map((row) => [row.ord, row.kind]));
  return {
    objectCount: members.length,
    objects: items.map(({ oid, layer }, place) => ({ oid, layer, kind: kindOf.get(place + 1) ?? 'Unknown' })),
  };
}
