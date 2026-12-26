/**
 * Quy tắc màu, kiểu nét, độ dày khi **hiển thị** object — một nguồn cho web
 * (vẽ trên canvas) và server (vẽ ô ảnh PNG), để hai nơi không lệch nhau.
 *
 * Tệp này và `aciPalette.ts` được web nhập thẳng từ mã nguồn, nên chỉ được dùng
 * JavaScript thuần: không `node:*`, không thư viện. Không tham gia tính mã băm.
 */

import { ACI7_ON_DARK, ACI7_ON_LIGHT, aciToCss } from './aciPalette.js';

/** Trên ngưỡng này (số object) web không tải cả GeoJSON mà vẽ bằng ô. */
export const TILE_OBJECT_THRESHOLD = 20_000;

/** Nền mặc định của hai theme (`--bgColor-default` của Primer), để tính tương phản. */
export const LIGHT_BACKGROUND = '#ffffff';
export const DARK_BACKGROUND = '#0d1117';

/** Bảng 16 màu cho layer không đặt màu (đủ để 70 layer không dồn một màu). */
export const LAYER_FALLBACK_PALETTE = [
  '#0969da',
  '#1a7f37',
  '#9a6700',
  '#cf222e',
  '#8250df',
  '#bf3989',
  '#0550ae',
  '#116329',
  '#7d4e00',
  '#a40e26',
  '#6639ba',
  '#a6336f',
  '#218bff',
  '#2da44e',
  '#bf8700',
  '#e5534b',
] as const;

/** Tương phản tối thiểu của nét vẽ với nền (WCAG cho đồ hoạ không phải chữ). */
export const MIN_CONTRAST = 3;

type Rgb = readonly [number, number, number];

function parseHex(color: string): Rgb | null {
  const match = /^#([0-9a-fA-F]{6})$/.exec(color.trim());
  if (match === null || match[1] === undefined) return null;
  const value = match[1];
  return [
    Number.parseInt(value.slice(0, 2), 16),
    Number.parseInt(value.slice(2, 4), 16),
    Number.parseInt(value.slice(4, 6), 16),
  ];
}

function toHex(rgb: Rgb): string {
  return `#${rgb
    .map((channel) => Math.max(0, Math.min(255, Math.round(channel))).toString(16).padStart(2, '0'))
    .join('')
    .toUpperCase()}`;
}

function linear(channel: number): number {
  const value = channel / 255;
  return value <= 0.03928 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
}

/** Độ sáng tương đối WCAG (0 = đen, 1 = trắng). Sai định dạng thì null. */
export function relativeLuminance(color: string): number | null {
  const rgb = parseHex(color);
  if (rgb === null) return null;
  return 0.2126 * linear(rgb[0]) + 0.7152 * linear(rgb[1]) + 0.0722 * linear(rgb[2]);
}

/** Tỉ lệ tương phản WCAG giữa hai màu hex; sai định dạng thì trả 0. */
export function contrastRatio(a: string, b: string): number {
  const la = relativeLuminance(a);
  const lb = relativeLuminance(b);
  if (la === null || lb === null) return 0;
  const lighter = Math.max(la, lb);
  const darker = Math.min(la, lb);
  return (lighter + 0.05) / (darker + 0.05);
}

function mix(color: Rgb, target: Rgb, amount: number): Rgb {
  return [
    color[0] + (target[0] - color[0]) * amount,
    color[1] + (target[1] - color[1]) * amount,
    color[2] + (target[2] - color[2]) * amount,
  ];
}

const WHITE: Rgb = [255, 255, 255];
const BLACK: Rgb = [0, 0, 0];

/**
 * Giữ nguyên màu nếu đủ tương phản; nếu không thì kéo dần về trắng (nền tối)
 * hoặc về đen (nền sáng) từng bước 4% cho tới khi đạt `MIN_CONTRAST`.
 * Không đổi hue nhiều hơn mức cần thiết.
 */
export function ensureContrast(color: string, background: string): string {
  const rgb = parseHex(color);
  if (rgb === null) return color;
  const normal = toHex(rgb);
  if (contrastRatio(normal, background) >= MIN_CONTRAST) return normal;
  const backgroundLuminance = relativeLuminance(background);
  if (backgroundLuminance === null) return normal;
  const target = backgroundLuminance < 0.5 ? WHITE : BLACK;
  for (let step = 1; step <= 25; step += 1) {
    const candidate = toHex(mix(rgb, target, step * 0.04));
    if (contrastRatio(candidate, background) >= MIN_CONTRAST) return candidate;
  }
  return toHex(target);
}

/** Băm FNV-1a 32 bit: ổn định giữa các lần chạy, không phụ thuộc thứ tự mảng. */
export function stableHash(key: string): number {
  let hash = 0x811c9dc5;
  for (let i = 0; i < key.length; i += 1) {
    hash ^= key.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193) >>> 0;
  }
  return hash;
}

/** Chỉ số trong bảng màu phân loại, suy từ khóa layer. */
export function paletteIndex(key: string, size: number): number {
  if (size <= 0) return 0;
  return stableHash(key) % size;
}

/** Đổi `aci:N`, `rgb:R,G,B` sang hex; giá trị khác hoặc sai thì null. */
export function specColor(raw: unknown): string | null {
  if (typeof raw !== 'string') return null;
  if (raw.startsWith('aci:')) {
    const index = Number(raw.slice(4));
    if (!Number.isInteger(index)) return null;
    return aciToCss(index);
  }
  if (raw.startsWith('rgb:')) {
    const parts = raw.slice(4).split(',');
    if (parts.length !== 3) return null;
    const nums = parts.map((part) => Number(part));
    if (nums.some((value) => !Number.isInteger(value) || value < 0 || value > 255)) return null;
    return toHex([nums[0] as number, nums[1] as number, nums[2] as number]);
  }
  return null;
}

/** Nền đang vẽ lên. */
export interface DisplaySurface {
  readonly dark: boolean;
  /** Màu nền (hex) để tính tương phản. */
  readonly background: string;
}

/**
 * Màu hex của một spec màu trên một nền. `aci:7` là đen trên nền sáng, trắng
 * trên nền tối; spec không có màu thì lấy từ bảng 16 màu theo `key` của layer.
 */
export function displayColor(raw: unknown, key: string, surface: DisplaySurface): string {
  if (raw === 'aci:7') return surface.dark ? ACI7_ON_DARK : ACI7_ON_LIGHT;
  const direct = specColor(raw);
  if (direct !== null) return ensureContrast(direct, surface.background);
  const base =
    LAYER_FALLBACK_PALETTE[paletteIndex(key, LAYER_FALLBACK_PALETTE.length)] ?? LAYER_FALLBACK_PALETTE[0];
  return ensureContrast(base, surface.background);
}

/** Object có màu riêng (`aci:N`, `rgb:R,G,B`), không lấy theo layer. */
export function hasOwnColor(raw: unknown): raw is string {
  return typeof raw === 'string' && (raw.startsWith('aci:') || raw.startsWith('rgb:'));
}

/** Phân giải linetype entity (gặp `bylayer` thì lấy của layer). */
export function resolveLinetype(entity: string, layer: string): string {
  if (entity === 'bylayer' || entity === 'byblock') return layer.toLowerCase();
  return entity.toLowerCase();
}

/**
 * Quy đổi linetype sang nét đứt (px) ở mức đơn giản. Tên lạ thì liền nét
 * (không bịa kiểu nét mới).
 */
export function linetypeToDash(linetype: string): number[] | undefined {
  switch (linetype.toLowerCase()) {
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

/** Nét mặc định (px) khi object không khai độ dày riêng. */
export const DEFAULT_STROKE_WIDTH = 2;

/**
 * Độ đục của phần tô vùng kín (viền thì đục hoàn toàn). Phải thấp vì nhiều vùng
 * thường chồng nhau: năm cấp ranh giới hành chính ở 0,2 phủ 67% nền, ở 0,08 còn 34%.
 */
export const POLYGON_FILL_ALPHA = 0.08;

/**
 * Độ dày nét (px) từ `lineweight` của object. Chỉ `lw:N` (N là 1/100 mm) mới
 * đổi nét: `default`, `bylayer`, `byblock` hay giá trị lạ giữ nét mặc định.
 * Giới hạn 1 đến 5 px để nét dày không che bản vẽ.
 */
export function lineweightToWidth(lineweight: string | undefined): number {
  if (lineweight === undefined || !lineweight.startsWith('lw:')) return DEFAULT_STROKE_WIDTH;
  const hundredths = Number(lineweight.slice(3));
  if (!Number.isFinite(hundredths) || hundredths < 0) return DEFAULT_STROKE_WIDTH;
  return Math.min(5, Math.max(1, 1 + hundredths / 50));
}
