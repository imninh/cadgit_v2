import {DARK_BACKGROUND, LIGHT_BACKGROUND, displayColor} from '../../../core-ts/src/displayStyle';

// Quy tắc màu dùng chung với bộ vẽ ô ảnh của server.
export {
  LAYER_FALLBACK_PALETTE,
  MIN_CONTRAST,
  contrastRatio,
  ensureContrast,
  paletteIndex,
  relativeLuminance,
  stableHash,
} from '../../../core-ts/src/displayStyle';

/**
 * Màu hiển thị của layer trên bản đồ, bảng layer và chú giải.
 *
 * - Layer có màu thật (`aci:N`, `rgb:R,G,B`) dùng đúng màu đó, chỉ tăng/giảm
 *   độ sáng vừa đủ để đạt tương phản 3:1 với nền sáng/tối hiện tại. Đây là
 *   ngoại lệ có lý do của quy tắc "không mã màu thô": màu là dữ liệu bản vẽ
 *   (AutoCAD), không phải màu trang trí của giao diện.
 * - `aci:7` là màu mặc định của AutoCAD: đen trên nền sáng, trắng trên nền tối.
 * - Layer không đặt màu (`bylayer`, `byblock`, thiếu trường) lấy từ bảng 16
 *   màu phân loại, gán theo khóa layer bằng băm ổn định (cùng layer luôn cùng
 *   màu giữa các lần tải và giữa các trang).
 *
 * `LAYER_COLOR_TOKENS` vẫn là token Primer cho các chip không phải layer
 * (ví dụ "Kiểu object"), không dùng cho dữ liệu bản vẽ nữa.
 */

export const LAYER_COLOR_TOKENS = [
  'accent.fg',
  'success.fg',
  'attention.fg',
  'danger.fg',
  'done.fg',
  'sponsors.fg',
] as const;

/** `accent.fg` -> `--fgColor-accent` (quy ước đặt tên của Primer). */
export function tokenToCssVar(token: string): string | null {
  const dot = token.indexOf('.');
  if (dot === -1) return null;
  const head = token.slice(0, dot);
  const tail = token.slice(dot + 1);
  if (head === '' || tail !== 'fg') return null;
  return `--fgColor-${head}`;
}

export type CssVarReader = (name: string) => string | null;

/** Đọc CSS var thật của trang (chỉ chạy trong trình duyệt). */
export function browserCssVar(name: string): string | null {
  if (typeof document === 'undefined') return null;
  const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  return value === '' ? null : value;
}

export interface LayerColorInput {
  readonly key: string;
  readonly props?: {readonly color?: unknown} | null;
}

export interface LayerColorOptions {
  readonly dark?: boolean;
  readonly getVar?: CssVarReader;
  /** Nền để tính tương phản; mặc định đọc `--bgColor-default` của theme. */
  readonly background?: string;
}

/** Nền hiện tại: ưu tiên biến theme, không đọc được thì theo chế độ sáng/tối. */
export function layerBackground(options: LayerColorOptions = {}): string {
  if (options.background !== undefined) return options.background;
  const getVar = options.getVar ?? browserCssVar;
  return getVar('--bgColor-default') ?? (options.dark === true ? DARK_BACKGROUND : LIGHT_BACKGROUND);
}

/**
 * Màu CSS của một layer. Luôn trả màu hex cụ thể (không trả tên token) để
 * bảng layer, chú giải và bản đồ dùng đúng một giá trị.
 */
export function layerDisplayColor(layer: LayerColorInput, options: LayerColorOptions = {}): string {
  return displayColor(layer.props?.color, layer.key, {
    dark: options.dark === true,
    background: layerBackground(options),
  });
}
