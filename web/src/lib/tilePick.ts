import type RenderFeature from 'ol/render/Feature';

import {comparePicks, isPicked, measurePick, type FlatShape, type PickHit} from '../../../core-ts/src/pick';

/** Dung sai dò hình ở ô vector (điểm ảnh). */
export const TILE_PICK_PIXELS = 4;

function pickShape(feature: RenderFeature): FlatShape {
  const coordinates = feature.getFlatCoordinates();
  return {
    coordinates,
    // Điểm và đường đơn không có `ends`.
    ends: (feature.getEnds() as number[] | null) ?? [coordinates.length],
    stride: feature.getStride(),
    filled: feature.getType() === 'Polygon',
  };
}

/** Con trỏ nằm sát nét của hình (không phải chỉ trúng phần nền). */
export function isOnStroke(feature: RenderFeature, [x = 0, y = 0]: readonly number[], tolerance: number): boolean {
  return measurePick(pickShape(feature), x, y).stroke <= tolerance;
}

/**
 * Mọi object trúng tại `coordinate` trong một ô MVT, object được chọn trước đứng trước, theo quy tắc
 * chung ở `core-ts/src/pick.ts`.
 *
 * - `features` giữ thứ tự của máy chủ: vùng lớn trước, nhỏ sau. Vị trí trong
 *   danh sách thay cho diện tích, vì vùng lớn đã bị cắt theo ô.
 * - Chỉ cần xét ô chứa con trỏ: máy chủ cắt hình ở 8 điểm ảnh ngoài mép ô, xa
 *   hơn dung sai, nên cạnh do cắt không bị nhầm là viền.
 */
export function pickAllInTile(
  features: readonly RenderFeature[],
  coordinate: readonly number[],
  tolerance: number,
  accept: (feature: RenderFeature) => boolean,
): RenderFeature[] {
  const [x = 0, y = 0] = coordinate;
  const found: Array<{readonly feature: RenderFeature; readonly hit: PickHit; readonly index: number}> = [];
  for (const [index, feature] of features.entries()) {
    const [minX = 0, minY = 0, maxX = 0, maxY = 0] = feature.getExtent();
    if (x < minX - tolerance || x > maxX + tolerance || y < minY - tolerance || y > maxY + tolerance) continue;
    if (!accept(feature)) continue;
    const hit: PickHit = {...measurePick(pickShape(feature), x, y), area: features.length - index};
    if (isPicked(hit, tolerance)) found.push({feature, hit, index});
  }
  // Ngang nhau thì hình đứng sau (vẽ sau) thắng.
  found.sort((a, b) => comparePicks(a.hit, b.hit, tolerance) || b.index - a.index);
  return found.map(({feature}) => feature);
}

/** Object được chọn tại `coordinate` trong một ô MVT. */
export function pickInTile(
  features: readonly RenderFeature[],
  coordinate: readonly number[],
  tolerance: number,
  accept: (feature: RenderFeature) => boolean,
): RenderFeature | null {
  return pickAllInTile(features, coordinate, tolerance, accept)[0] ?? null;
}
