/**
 * Khung hình của ảnh thu nhỏ: ôm phần đông object, bỏ vài object nằm xa
 * hẳn (điểm chèn nhầm, khối lạc ở gốc tọa độ) vì chúng làm bản vẽ co thành một chấm.
 */

import { extentOf, type Extent } from '../boxes.js';

/** Khung vuông trong tọa độ bản vẽ. */
export interface Frame {
  readonly left: number;
  readonly top: number;
  /** Cạnh khung, luôn lớn hơn 0. */
  readonly span: number;
}

/** Object cách phần giữa hơn chừng này lần bề rộng của phần giữa là nằm xa hẳn. */
const FAR = 3;
/** Lề mỗi bên, theo cạnh khung chưa có lề. */
const MARGIN = 0.04;
/**
 * Bản vẽ từ chừng này object trở xuống phải thấy đủ mọi object: thẻ trên web cắt
 * ảnh còn 16:10 quanh tâm, nên chừa lề theo phần còn lại sau khi cắt.
 */
const FEW = 20;
const FEW_WIDTH = 0.7;
const FEW_HEIGHT = 0.45;

/**
 * Số object ngoài cùng mỗi phía không được tính vào phần giữa: 10%, còn bản vẽ
 * nhỏ thì tới 3 object nhưng không quá một phần tư.
 */
function trimmed(count: number): number {
  const last = count - 1;
  return Math.max(Math.floor(last / 10), Math.min(Math.floor(last / 4), 3));
}

/** Vùng còn được coi là gần phần đông object. */
function fenceOf(boxes: Float64Array): Extent {
  const xs: number[] = [];
  const ys: number[] = [];
  const sizes: number[] = [];
  const points = new Set<string>();
  for (let i = 0; i < boxes.length; i += 4) {
    const [minX, minY, maxX, maxY] = boxes.subarray(i, i + 4) as unknown as [number, number, number, number];
    const size = Math.max(maxX - minX, maxY - minY);
    if (size === 0) {
      // Nhiều điểm chồng lên nhau tính là một, để không lấn át các object khác.
      const key = `${minX} ${minY}`;
      if (points.has(key)) continue;
      points.add(key);
    }
    xs.push((minX + maxX) / 2);
    ys.push((minY + maxY) / 2);
    sizes.push(size);
  }
  const sorted = [xs, ys, sizes].map((values) => Float64Array.from(values).sort()) as [Float64Array, Float64Array, Float64Array];
  const low = trimmed(xs.length);
  const high = xs.length - 1 - low;
  const [x1, x2] = [sorted[0][low], sorted[0][high]] as [number, number];
  const [y1, y2] = [sorted[1][low], sorted[1][high]] as [number, number];
  // Hình đồng tâm có tâm trùng nhau mà vẫn rộng, nên cỡ hình cũng tính vào bề rộng.
  const width = Math.max(x2 - x1, y2 - y1, sorted[2][(xs.length - 1) >> 1] as number);
  if (width === 0) return [-Infinity, -Infinity, Infinity, Infinity];
  return [x1 - FAR * width, y1 - FAR * width, x2 + FAR * width, y2 + FAR * width];
}

/** `null` khi không có hộp nào. `boxes`: bốn số một hộp (minX, minY, maxX, maxY). */
export function thumbnailFrame(boxes: Float64Array): Frame | null {
  if (boxes.length === 0) return null;
  const [lowX, lowY, highX, highY] = fenceOf(boxes);
  // Hình lớn vươn ra ngoài vùng gần (đường ranh, sông) chỉ tính phần nằm trong vùng.
  const kept: number[] = [];
  for (let i = 0; i < boxes.length; i += 4) {
    const minX = Math.max(boxes[i] as number, lowX);
    const minY = Math.max(boxes[i + 1] as number, lowY);
    const maxX = Math.min(boxes[i + 2] as number, highX);
    const maxY = Math.min(boxes[i + 3] as number, highY);
    if (minX <= maxX && minY <= maxY) kept.push(minX, minY, maxX, maxY);
  }
  const [minX, minY, maxX, maxY] = extentOf(Float64Array.from(kept)) as Extent;
  const x = (minX + maxX) / 2;
  const y = (minY + maxY) / 2;
  const size =
    boxes.length / 4 <= FEW
      ? Math.max((maxX - minX) / FEW_WIDTH, (maxY - minY) / FEW_HEIGHT)
      : Math.max(maxX - minX, maxY - minY) * (1 + 2 * MARGIN);
  // Một điểm không có bề rộng; ở tọa độ lớn thì khung quá nhỏ sẽ mất vì làm tròn số thực.
  const span = size > 0 ? size : Math.max(1, Math.abs(x) * 1e-6, Math.abs(y) * 1e-6);
  return { left: x - span / 2, top: y + span / 2, span };
}
