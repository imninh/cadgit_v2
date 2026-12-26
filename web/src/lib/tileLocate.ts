import {createEmpty, extend as extendExtent, isEmpty, type Extent} from 'ol/extent';
import type TileGrid from 'ol/tilegrid/TileGrid';

import {api, type ObjectHistoryEntry} from '../api/client';

/**
 * Tìm vị trí một object ở chế độ tile chỉ bằng route có sẵn: ô MVT
 * (`…/tiles/{z}/{x}/{y}`, mỗi feature mang `oid`, `layer`, `kind`), `/features`
 * theo layer hoặc `bbox`, và lịch sử object. Spec chưa có route trả khung bao của
 * một oid; khung của cả bản vẽ lấy từ `/map-info`.
 */

/** Tọa độ ô theo OpenLayers `[z, x, y]` (y tăng xuống dưới). */
export type OlTileCoord = [number, number, number];

/** Nội dung một ô đã giải mã: khung các hình, và khung từng object (một object có thể nằm ở nhiều ô). */
export interface TileContent {
  extent: Extent;
  objects: ReadonlyMap<string, Extent>;
}

/** Tải một ô (lọc theo `layer` nếu có); `null` khi ô rỗng (204). */
export type FetchTile = (coord: OlTileCoord, layer?: string) => Promise<TileContent | null>;

/** Số ô tối đa khi dò vị trí một object trong layer lớn. */
export const LOCATE_MAX_TILES = 160;
/** Layer có tới chừng này object thì tải `/features` của riêng layer đó (danh sách, vị trí chính xác). */
export const LAYER_LOAD_BUDGET = 5000;
/** Số ô tải cùng lúc. */
const CONCURRENCY = 8;

/** oid đủ dạng UUID v4 viết thường (`spec/format.md`). */
const OID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

export function isFullOid(value: string): boolean {
  return OID_PATTERN.test(value.trim().toLowerCase());
}

/**
 * Trạng thái của object ở ref đang xem, từ lịch sử (mới nhất trước):
 * `null` khi chưa từng có hoặc lần cuối là xóa.
 */
export function latestObjectState(
  entries: readonly ObjectHistoryEntry[],
): {layer: string; type: string} | null {
  const latest = entries[0];
  if (latest === undefined || latest.change === 'delete') return null;
  if (latest.layer === null || latest.layer === undefined || latest.layer === '') return null;
  return {layer: latest.layer, type: latest.type ?? '?'};
}

/** Layer và kiểu của `oid` ở `ref`, hỏi qua lịch sử object; `null` khi không có ở ref đó. */
export async function fetchObjectState(
  owner: string,
  repo: string,
  ref: string,
  oid: string,
): Promise<{layer: string; type: string} | null> {
  const entries = await api<ObjectHistoryEntry[]>(
    `/repos/${encodeURIComponent(owner)}/${encodeURIComponent(repo)}/objects/${encodeURIComponent(oid)}/history`,
    {query: {ref}},
  );
  return latestObjectState(entries);
}

/** Mức z mịn nhất mà `extent` nằm gọn trong `across` × `across` ô. */
export function probeZoom(grid: TileGrid, extent: Extent, across = 2): number {
  for (let z = grid.getMaxZoom(); z > grid.getMinZoom(); z -= 1) {
    const range = grid.getTileRangeForExtentAndZ(extent, z);
    if (range.getWidth() <= across && range.getHeight() <= across) return z;
  }
  return grid.getMinZoom();
}

function coordsIn(grid: TileGrid, extent: Extent, z: number): OlTileCoord[] {
  const range = grid.getTileRangeForExtentAndZ(extent, z);
  const coords: OlTileCoord[] = [];
  for (let x = range.minX; x <= range.maxX; x += 1) {
    for (let y = range.minY; y <= range.maxY; y += 1) coords.push([z, x, y]);
  }
  return coords;
}

function insideGrid(grid: TileGrid, coord: OlTileCoord): boolean {
  // Lưới XYZ (3857) có biên; lưới mô hình không có biên (x, y âm được).
  const full = grid.getFullTileRange(coord[0]);
  return full === null || full === undefined || full.containsXY(coord[1], coord[2]);
}

async function fetchAll(
  coords: readonly OlTileCoord[],
  fetchTile: FetchTile,
  layer: string | undefined,
): Promise<Array<TileContent | null>> {
  const results: Array<TileContent | null> = new Array(coords.length).fill(null);
  let next = 0;
  const worker = async () => {
    while (next < coords.length) {
      const index = next;
      next += 1;
      const coord = coords[index];
      if (coord !== undefined) results[index] = await fetchTile(coord, layer);
    }
  };
  await Promise.all(Array.from({length: Math.min(CONCURRENCY, coords.length)}, worker));
  return results;
}

/**
 * Vị trí (khung, theo ô tile) của `oid` trong `layer`: xin các ô phủ khung bản
 * vẽ, chỉ lấy layer đó; chưa thấy (object nhỏ bị bỏ ở mức thô) thì xuống mức
 * mịn hơn, chỉ ở các ô con của ô có hình. `null` khi hết giới hạn số ô.
 */
export async function locateInTiles(
  grid: TileGrid,
  drawingExtent: Extent,
  oid: string,
  layer: string,
  fetchTile: FetchTile,
  maxTiles = LOCATE_MAX_TILES,
): Promise<Extent | null> {
  let z = probeZoom(grid, drawingExtent);
  let frontier = coordsIn(grid, drawingExtent, z).filter(coord => insideGrid(grid, coord));
  let fetched = 0;
  while (frontier.length > 0 && z <= grid.getMaxZoom()) {
    const batch = frontier.slice(0, Math.max(0, maxTiles - fetched));
    if (batch.length === 0) return null;
    fetched += batch.length;
    const results = await fetchAll(batch, fetchTile, layer);
    const found = createEmpty();
    const children: OlTileCoord[] = [];
    batch.forEach((coord, index) => {
      const content = results[index];
      if (content === null || content === undefined) return;
      const part = content.objects.get(oid);
      if (part !== undefined) extendExtent(found, part);
      const [cz, cx, cy] = coord;
      for (const [dx, dy] of [[0, 0], [1, 0], [0, 1], [1, 1]] as const) {
        children.push([cz + 1, cx * 2 + dx, cy * 2 + dy]);
      }
    });
    if (!isEmpty(found)) return found;
    frontier = children;
    z += 1;
  }
  return null;
}
