import type TileGrid from 'ol/tilegrid/TileGrid';

import type {LayerSummary} from '../api/client';
import {DEFAULT_OPACITY, type DisplaySettings} from './displaySettings';

/**
 * Bản vẽ lớn: ô ảnh khi nhìn xa, ô vector khi nhìn gần. Máy chủ
 * cho biết mức chuyển (`vectorMinZoom` của `/map-info`).
 */

/** Dung sai bấm chọn trên ảnh (điểm ảnh), bằng dung sai dò hình ở ô vector. */
export const IDENTIFY_PIXELS = 4;

/** Độ dài một độ kinh tuyến ở xích đạo theo đơn vị của EPSG:3857. */
const MERCATOR_UNITS_PER_DEGREE = 20037508.342789244 / 180;

export type MapCrs = 'model' | 'EPSG:3857';

/**
 * Độ phân giải chuyển lớp: từ giá trị này trở lên hiện ảnh, nhỏ hơn thì hiện
 * vector; `null` khi bản vẽ không cần ảnh.
 *
 * Tính theo độ phân giải của lưới ô chứ không theo số zoom của view: hai thang
 * đó lệch nhau ở cả hai hệ (ô 512 px so với 256 px). OpenLayers coi giới hạn
 * trên là mở, nên nới một chút để đúng mức `vectorMinZoom` đã là vector.
 */
export function switchResolution(grid: TileGrid, vectorMinZoom: number | null): number | null {
  if (vectorMinZoom === null) return null;
  return grid.getResolution(Math.min(vectorMinZoom, grid.getMaxZoom())) * (1 + 1e-6);
}

export interface RasterPresentation {
  /** Ảnh vẽ đúng được những gì người xem đã chọn. */
  readonly usable: boolean;
  /** Độ đục 0..1 áp cho cả lớp ảnh ở trình duyệt. */
  readonly opacity: number;
}

/**
 * Tùy chỉnh hiển thị có áp được lên ảnh không. Màu riêng, ẩn kiểu hình,
 * ẩn chữ (ảnh vẽ chữ bằng dấu chấm) và độ đục khác nhau giữa các label thì không: phải vẽ vector ở mọi mức.
 * Độ đục giống nhau ở mọi label đang hiện là độ mờ chung, áp cho cả lớp ảnh.
 * Label đang tắt thì không tính.
 */
export function rasterPresentation(display: DisplaySettings, visibleKeys: readonly string[]): RasterPresentation {
  if (display.hiddenTypes.length > 0) return {usable: false, opacity: 1};
  const opacities = new Set<number>();
  for (const key of visibleKeys) {
    const layer = display.layers[key];
    if (layer?.color !== undefined || layer?.hideText === true) return {usable: false, opacity: 1};
    opacities.add(layer?.opacity ?? DEFAULT_OPACITY);
  }
  if (opacities.size > 1) return {usable: false, opacity: 1};
  const [opacity = DEFAULT_OPACITY] = opacities;
  return {usable: true, opacity: opacity / 100};
}

/** KEY của các label đang hiện, theo thứ tự ổn định để URL ô giữ nguyên. */
export function visibleLayerKeys(layers: readonly Pick<LayerSummary, 'key'>[], visible: ReadonlySet<string>): string[] {
  return layers
    .map(layer => layer.key)
    .filter(key => visible.has(key))
    .sort();
}

/** Tham số `layers`: bỏ trống khi hiện đủ mọi label (máy chủ dùng chung cache). */
export function layersParam(layers: readonly unknown[], visibleKeys: readonly string[]): string | undefined {
  return visibleKeys.length === layers.length ? undefined : visibleKeys.join(',');
}

export interface IdentifyQuery {
  [name: string]: string | number | undefined;
  x: number;
  y: number;
  tolerance: number;
  crs: 'EPSG:4326' | undefined;
}

/**
 * Điểm bấm (hệ của view) thành tham số của `/identify`. Khi có bản đồ nền thì
 * `/identify` nhận kinh độ, vĩ độ và dung sai theo độ.
 */
export function identifyQuery(coordinate: readonly number[], resolution: number, crs: MapCrs): IdentifyQuery {
  const [x = 0, y = 0] = coordinate;
  const tolerance = resolution * IDENTIFY_PIXELS;
  if (crs === 'model') return {x, y, tolerance, crs: undefined};
  const latitude = (Math.atan(Math.sinh((y / MERCATOR_UNITS_PER_DEGREE) * (Math.PI / 180))) * 180) / Math.PI;
  return {
    x: x / MERCATOR_UNITS_PER_DEGREE,
    y: latitude,
    tolerance: tolerance / MERCATOR_UNITS_PER_DEGREE,
    crs: 'EPSG:4326',
  };
}
