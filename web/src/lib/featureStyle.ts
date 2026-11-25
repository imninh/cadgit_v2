import {Fill, Stroke, Style} from 'ol/style';

import {ACI7_ON_DARK, ACI7_ON_LIGHT, FALLBACK_STROKE, aciToCss} from './aciPalette';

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
  if (spec.startsWith('aci:')) {
    const index = Number(spec.slice(4));
    return aciToCss(index);
  }
  if (spec.startsWith('rgb:')) {
    const parts = spec.slice(4).split(',');
    if (parts.length !== 3) return null;
    const nums = parts.map(part => Number(part));
    if (nums.some(n => !Number.isInteger(n) || n < 0 || n > 255)) return null;
    const [r, g, b] = nums as [number, number, number];
    return `#${toHex(r)}${toHex(g)}${toHex(b)}`;
  }
  return null;
}

function toHex(n: number): string {
  return n.toString(16).padStart(2, '0').toUpperCase();
}

/** Phân giải linetype entity (gặp `bylayer` thì lấy của layer). */
export function resolveLinetype(entity: string, layer: string): string {
  if (entity === 'bylayer' || entity === 'byblock') return layer.toLowerCase();
  return entity.toLowerCase();
}

/**
 * Quy đổi linetype sang nét đứt ở mức đơn giản. Tên lạ thì liền nét
 * (không bịa kiểu nét mới).
 */
export function linetypeToDash(linetype: string): number[] | undefined {
  switch (linetype.toLowerCase()) {
    case 'continuous':
    case 'solid':
    case 'bylayer':
    case 'byblock':
      return undefined;
    case 'dashed':
    case 'dash':
    case 'hidden':
      return [8, 5];
    case 'dotted':
    case 'dot':
      return [2, 4];
    case 'dashdot':
      return [12, 4, 3, 4];
    case 'center':
      return [16, 4, 4, 4];
    default:
      return undefined;
  }
}

export interface FeatureStyleOptions {
  stroke: string;
  dash?: number[];
  closed: boolean;
  width?: number;
  selected?: boolean;
}

const styleCache = new Map<string, Style>();

/**
 * Dựng `ol/style/Style` có cache (không tạo Style mới cho mỗi feature —
 * bẫy hiệu năng của task). Vùng khép kín tô nhạt cùng màu viền.
 * Object đang chọn thì nét dày hơn; hover dùng canvas phủ riêng (P6-15).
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
  ].join('|');
  const cached = styleCache.get(key);
  if (cached !== undefined) return cached;
  const style = new Style({
    stroke: new Stroke({color: options.stroke, width, lineDash: options.dash}),
    fill: options.closed ? new Fill({color: `${options.stroke}33`}) : undefined,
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
