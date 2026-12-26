/**
 * Thứ tự chọn khi nhiều object nằm dưới con trỏ: nét (đường, viền,
 * điểm) gần con trỏ nhất trước; chỉ trúng phần nền thì vùng có diện tích nhỏ
 * nhất trước. `/identify` (`server/src/read/identify.ts`) sắp theo cùng quy tắc
 * bằng SQL; đổi ở đây thì đổi cả ở đó.
 *
 * Web nhập thẳng tệp này từ mã nguồn: chỉ dùng JavaScript thuần.
 */

/** Hình là các dãy tọa độ nối liền nhau, như `flatCoordinates` và `ends` của OpenLayers. */
export interface FlatShape {
  readonly coordinates: ArrayLike<number>;
  /** Vị trí kết thúc của từng đường hoặc vòng trong `coordinates`. */
  readonly ends: readonly number[];
  readonly stride: number;
  /** Vùng kín: có phần nền. */
  readonly filled: boolean;
}

export interface PickMeasure {
  /** Khoảng cách tới nét gần nhất (0 khi con trỏ nằm đúng trên nét). */
  readonly stroke: number;
  /** Con trỏ nằm trong vùng kín. */
  readonly inside: boolean;
}

export interface PickHit extends PickMeasure {
  /** Diện tích, hoặc số bất kỳ tăng theo diện tích. */
  readonly area: number;
}

/** Đo từ con trỏ tới hình. */
export function measurePick(shape: FlatShape, x: number, y: number): PickMeasure {
  const { coordinates, ends, stride, filled } = shape;
  let squared = Number.POSITIVE_INFINITY;
  let inside = false;
  let start = 0;
  for (const end of ends) {
    if (end > start) {
      let ax = coordinates[start] as number;
      let ay = coordinates[start + 1] as number;
      squared = Math.min(squared, (x - ax) ** 2 + (y - ay) ** 2);
      for (let i = start + stride; i < end; i += stride) {
        const bx = coordinates[i] as number;
        const by = coordinates[i + 1] as number;
        const dx = bx - ax;
        const dy = by - ay;
        const length = dx * dx + dy * dy;
        const along = length === 0 ? 0 : Math.max(0, Math.min(1, ((x - ax) * dx + (y - ay) * dy) / length));
        squared = Math.min(squared, (x - ax - along * dx) ** 2 + (y - ay - along * dy) ** 2);
        if (filled && ay > y !== by > y && x < (dx * (y - ay)) / dy + ax) inside = !inside;
        ax = bx;
        ay = by;
      }
    }
    start = end;
  }
  return { stroke: Math.sqrt(squared), inside };
}

/** Diện tích của vùng kín: vòng đầu trừ các lỗ; hình hở là 0. */
export function flatArea({ coordinates, ends, stride, filled }: FlatShape): number {
  if (!filled) return 0;
  let total = 0;
  let start = 0;
  for (const end of ends) {
    let twice = 0;
    // Trừ gốc của vòng: tọa độ địa lý hàng triệu mét làm mất chữ số khi nhân.
    const x0 = coordinates[start] as number;
    const y0 = coordinates[start + 1] as number;
    for (let i = start; i + stride < end; i += stride) {
      twice +=
        ((coordinates[i] as number) - x0) * ((coordinates[i + stride + 1] as number) - y0) -
        ((coordinates[i + stride] as number) - x0) * ((coordinates[i + 1] as number) - y0);
    }
    total += (start === 0 ? 1 : -1) * Math.abs(twice / 2);
    start = end;
  }
  return Math.max(0, total);
}

export function isPicked(hit: PickMeasure, tolerance: number): boolean {
  return hit.inside || hit.stroke <= tolerance;
}

/** So sánh hai object đều đã trúng; âm khi `a` được chọn trước. */
export function comparePicks(a: PickHit, b: PickHit, tolerance: number): number {
  const onStrokeA = a.stroke <= tolerance;
  const onStrokeB = b.stroke <= tolerance;
  if (onStrokeA !== onStrokeB) return onStrokeA ? -1 : 1;
  return onStrokeA ? a.stroke - b.stroke : a.area - b.area;
}
