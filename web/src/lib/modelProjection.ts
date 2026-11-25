import {Projection} from 'ol/proj';

export interface DrawingExtent {
  minX: number;
  minY: number;
  maxX: number;
  maxY: number;
}

/**
 * Phép chiếu riêng của không gian mẫu (P6-02): tọa độ bản vẽ thô, đơn vị
 * mét, KHÔNG chiếu sang hệ địa lý. Trục Y hướng lên như toán học (đúng như
 * DXF); tuyệt đối không dùng EPSG:3857/4326 ở đây.
 *
 * `extent` rộng để OpenLayers tính toán zoom chuẩn (không có extent thì
 * `fit` + `maxZoom` co bản vẽ thành một chấm).
 */
export const MODEL_PROJECTION = new Projection({
  code: 'cadgit:model',
  units: 'm',
  extent: [-1000000, -1000000, 1000000, 1000000],
});

/** Tên nhánh rút gọn để hiển thị (`refs/heads/main` → `main`). */
export function shortBranchName(name: string): string {
  const prefix = 'refs/heads/';
  if (name.startsWith(prefix)) return name.slice(prefix.length);
  return name;
}

/** Khung bao của một danh sách điểm [x, y]; `null` khi rỗng. */
export function extentOfCoords(coords: ReadonlyArray<readonly [number, number]>): DrawingExtent | null {
  let minX = Infinity;
  let minY = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  for (const [x, y] of coords) {
    if (!Number.isFinite(x) || !Number.isFinite(y)) continue;
    if (x < minX) minX = x;
    if (y < minY) minY = y;
    if (x > maxX) maxX = x;
    if (y > maxY) maxY = y;
  }
  if (!Number.isFinite(minX)) return null;
  return {minX, minY, maxX, maxY};
}

/** Gộp hai khung bao (một trong hai được `null`). */
export function mergeExtents(
  a: DrawingExtent | null,
  b: DrawingExtent | null,
): DrawingExtent | null {
  if (a === null) return b;
  if (b === null) return a;
  return {
    minX: Math.min(a.minX, b.minX),
    minY: Math.min(a.minY, b.minY),
    maxX: Math.max(a.maxX, b.maxX),
    maxY: Math.max(a.maxY, b.maxY),
  };
}

/** Khung bao dạng mảng cho OpenLayers (`[minX, minY, maxX, maxY]`). */
export function toOlExtent(extent: DrawingExtent): [number, number, number, number] {
  return [extent.minX, extent.minY, extent.maxX, extent.maxY];
}
