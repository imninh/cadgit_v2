import {Circle, Fill, Stroke, Style} from 'ol/style';

import {POLYGON_FILL_ALPHA, specColor} from '../../../core-ts/src/displayStyle';
import {ACI7_ON_DARK, ACI7_ON_LIGHT, FALLBACK_STROKE} from './aciPalette';
import {withAlpha} from './tileMode';

export {linetypeToDash, resolveLinetype} from '../../../core-ts/src/displayStyle';

/**
 * Phân giải màu hiển thị từ spec (`bylayer`, `aci:N`, `rgb:R,G,B`).
 *
 * - `bylayer`/`byblock` lấy màu layer (v1 không có block nên `byblock`
 *   cũng lấy màu layer, ghi rõ ở đây).
 * - `aci:7` (trắng) hiển thị trắng trên nền tối, đen trên nền sáng, đúng
 *   cách AutoCAD làm.
 * - Không giải được thì trả màu dự phòng (không im lặng bỏ qua).
 */
export function resolveColor(
  spec: string,
  layerSpec: string,
  options?: {dark?: boolean},
): string {
  const dark = options?.dark ?? false;
  const direct = resolveSingle(spec, dark);
  if (direct !== null) return direct;
  if (spec === 'bylayer' || spec === 'byblock') {
    const fromLayer = resolveSingle(layerSpec, dark);
    if (fromLayer !== null) return fromLayer;
  }
  return FALLBACK_STROKE;
}

function resolveSingle(spec: string, dark: boolean): string | null {
  if (spec === 'bylayer' || spec === 'byblock') return null;
  if (spec === 'aci:7') return dark ? ACI7_ON_DARK : ACI7_ON_LIGHT;
  return specColor(spec);
}

export interface FeatureStyleOptions {
  stroke: string;
  dash?: number[];
  closed: boolean;
  width?: number;
  selected?: boolean;
  /** Chỉ phần nền hoặc chỉ phần nét, khi hai phần nằm ở hai lớp; mặc định là cả hai. */
  part?: 'fill' | 'stroke';
  /** Độ đục 0..1 nhân vào phần nền (khi lớp chứa nền không mang độ đục của label). */
  fillOpacity?: number;
}

/** Bán kính (px) của dấu chấm cho Point, Text, MText. */
export const POINT_RADIUS = 2.5;

/** Dấu chấm: OpenLayers chỉ dùng cho hình kiểu điểm, bỏ qua ở đường và vùng. */
export function pointDot(color: string | number[]): Circle {
  return new Circle({radius: POINT_RADIUS, fill: new Fill({color})});
}

const styleCache = new Map<string, Style>();

/**
 * Dựng `ol/style/Style` có cache (không tạo Style mới cho mỗi feature —
 * bẫy hiệu năng của task). Vùng khép kín tô nhạt cùng màu viền.
 * Object đang chọn thì nét dày hơn; hover dùng canvas phủ riêng.
 */
export function makeFeatureStyle(options: FeatureStyleOptions): Style {
  const base = options.width ?? 2;
  const width = options.selected === true ? Math.max(base, 4) : base;
  const key = [
    options.stroke,
    options.dash === undefined ? '' : options.dash.join(','),
    options.closed ? 'c' : 'o',
    String(width),
    options.selected === true ? 's' : '',
    options.part ?? '',
    String(options.fillOpacity ?? 1),
  ].join('|');
  const cached = styleCache.get(key);
  if (cached !== undefined) return cached;
  const style = new Style({
    stroke: options.part === 'fill' ? undefined : new Stroke({color: options.stroke, width, lineDash: options.dash}),
    fill:
      options.closed && options.part !== 'stroke'
        ? new Fill({color: withAlpha(options.stroke, POLYGON_FILL_ALPHA * (options.fillOpacity ?? 1))})
        : undefined,
    image: options.part === 'fill' ? undefined : pointDot(options.stroke),
  });
  styleCache.set(key, style);
  return style;
}

/** Số Style đang cache (để test). */
export function styleCacheSize(): number {
  return styleCache.size;
}

/** Xóa cache (để test). */
export function clearStyleCache(): void {
  styleCache.clear();
}
