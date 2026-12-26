/**
 * Xếp chữ của Text và MText lên màn hình: chữ nào đủ lớn và còn chỗ thì
 * vẽ mặt chữ, còn lại là một dấu chấm. Chỉ tính toán; phần vẽ ở `textLayer.ts`.
 */

/** Chữ cao dưới chừng này điểm ảnh thì không đọc được, chỉ vẽ chấm. */
export const MIN_TEXT_PIXELS = 6;

/** Khoảng cách hai đường cơ sở của MText, tính theo chiều cao chữ (giãn dòng 1 của AutoCAD). */
const LINE_SPACING = 5 / 3;
/** Phần dưới đường cơ sở của chữ g, p, y, tính theo chiều cao chữ hoa. */
const DESCENT = 0.3;
/** Khe tối thiểu giữa hai chữ (điểm ảnh). */
const GAP = 1;
/** Cạnh ô lưới tìm chữ chồng nhau (điểm ảnh). */
const CELL = 48;
/** Bán kính Trái Đất của EPSG:3857. */
const MERCATOR_RADIUS = 6378137;

export interface TextItem {
  readonly oid: string;
  /** Điểm neo, theo hệ của bản đồ. */
  readonly x: number;
  readonly y: number;
  readonly text: string;
  /** Chiều cao chữ hoa, đơn vị bản vẽ. */
  readonly height: number;
  /** Góc trong bản vẽ: độ, ngược chiều kim đồng hồ. */
  readonly rotation: number;
  /** `<ngang>-<dọc>` như `Feature.properties.anchor`. */
  readonly anchor: string;
  readonly color: string;
  /** 0..1 */
  readonly opacity: number;
}

/** Phép đặt bản vẽ lên hệ của bản đồ: `null` khi bản đồ chính là không gian mô hình. */
export type TextPlacement = {readonly scale: number; readonly rotationDeg: number} | null;

export interface TextView {
  readonly width: number;
  readonly height: number;
  /** Đơn vị bản đồ trên một điểm ảnh. */
  readonly resolution: number;
  /** Góc xoay của khung nhìn (radian, thuận chiều kim đồng hồ). */
  readonly rotation: number;
  readonly toPixel: (x: number, y: number) => readonly [number, number];
}

/** Hộp chữ nhật xoay quanh điểm neo; `left`…`bottom` tính từ điểm neo, trục y hướng xuống. */
interface Box {
  readonly x: number;
  readonly y: number;
  readonly cos: number;
  readonly sin: number;
  readonly left: number;
  readonly top: number;
  readonly right: number;
  readonly bottom: number;
}

export interface PlacedText extends Box {
  readonly item: TextItem;
  readonly lines: readonly string[];
  /** Chiều cao chữ hoa trên màn hình (điểm ảnh). */
  readonly size: number;
  /** Radian, thuận chiều kim đồng hồ như canvas. */
  readonly angle: number;
  readonly align: 'left' | 'center' | 'right';
  /** Đường cơ sở của dòng đầu so với điểm neo, và khoảng cách dòng (điểm ảnh). */
  readonly firstBaseline: number;
  readonly lineStep: number;
}

export interface PlacedDot {
  readonly item: TextItem;
  readonly x: number;
  readonly y: number;
}

export interface TextLayout {
  readonly labels: readonly PlacedText[];
  readonly dots: readonly PlacedDot[];
}

/** Số đơn vị bản đồ ứng với một đơn vị bản vẽ tại tung độ `y`. EPSG:3857 giãn theo 1/cos(vĩ độ). */
export function mapUnitsPerDrawingUnit(placement: TextPlacement, y: number): number {
  return placement === null ? 1 : placement.scale * Math.cosh(y / MERCATOR_RADIUS);
}

/** Bề rộng của một dòng khi chữ hoa cao 1. */
export type MeasureLine = (line: string) => number;

function place(
  item: TextItem,
  size: number,
  [x, y]: readonly [number, number],
  view: TextView,
  placement: TextPlacement,
  measure: MeasureLine,
): PlacedText {
  const [column, row] = item.anchor.split('-');
  const lines = item.text.split('\n');
  const width = Math.max(...lines.map(measure)) * size;
  const lineStep = LINE_SPACING * size;
  const below = (lines.length - 1) * lineStep;
  const firstBaseline =
    row === 'top' ? size : row === 'middle' ? (size - below) / 2 : row === 'bottom' ? -below - DESCENT * size : 0;
  const align = column === 'center' || column === 'right' ? column : 'left';
  const left = align === 'left' ? 0 : align === 'center' ? -width / 2 : -width;
  const angle = view.rotation - ((item.rotation + (placement?.rotationDeg ?? 0)) * Math.PI) / 180;
  return {
    item,
    lines,
    size,
    angle,
    align,
    firstBaseline,
    lineStep,
    x,
    y,
    cos: Math.cos(angle),
    sin: Math.sin(angle),
    left,
    right: left + width,
    top: firstBaseline - size,
    bottom: firstBaseline + below,
  };
}

type Point = readonly [number, number];

function corners(box: Box): Point[] {
  return (
    [
      [box.left, box.top],
      [box.right, box.top],
      [box.right, box.bottom],
      [box.left, box.bottom],
    ] as const
  ).map(([u, v]) => [box.x + u * box.cos - v * box.sin, box.y + u * box.sin + v * box.cos]);
}

/** Có trục nào của `box` tách được `points` ra không. */
function separates(box: Box, points: readonly Point[]): boolean {
  let minU = Infinity;
  let maxU = -Infinity;
  let minV = Infinity;
  let maxV = -Infinity;
  for (const [x, y] of points) {
    const u = (x - box.x) * box.cos + (y - box.y) * box.sin;
    const v = (y - box.y) * box.cos - (x - box.x) * box.sin;
    minU = Math.min(minU, u);
    maxU = Math.max(maxU, u);
    minV = Math.min(minV, v);
    maxV = Math.max(maxV, v);
  }
  return minU > box.right + GAP || maxU < box.left - GAP || minV > box.bottom + GAP || maxV < box.top - GAP;
}

/**
 * Chữ to được ưu tiên; bằng nhau thì theo oid, để cùng một chỗ luôn giữ cùng
 * những chữ đó khi kéo bản đồ. Chữ chồng lên chữ đã giữ thì thành chấm.
 */
export function layoutTexts(
  items: Iterable<TextItem>,
  view: TextView,
  placement: TextPlacement,
  measure: MeasureLine,
): TextLayout {
  const dots: PlacedDot[] = [];
  const wanted: Array<{readonly item: TextItem; readonly size: number}> = [];
  const addDot = (item: TextItem) => {
    const [x, y] = view.toPixel(item.x, item.y);
    dots.push({item, x, y});
  };
  for (const item of items) {
    const size = (item.height * mapUnitsPerDrawingUnit(placement, item.y)) / view.resolution;
    // `size` không phải số (thiếu thuộc tính) cũng rơi vào nhánh chấm.
    if (size >= MIN_TEXT_PIXELS && item.text.trim() !== '') wanted.push({item, size});
    else addDot(item);
  }
  wanted.sort((a, b) => b.size - a.size || (a.item.oid < b.item.oid ? -1 : 1));

  const labels: PlacedText[] = [];
  const shapes: Point[][] = [];
  const grid = new Map<string, number[]>();
  for (const {item, size} of wanted) {
    const label = place(item, size, view.toPixel(item.x, item.y), view, placement, measure);
    const points = corners(label);
    const xs = points.map(point => point[0]);
    const ys = points.map(point => point[1]);
    // Phần ngoài khung nhìn quá một khung thì không cần tìm chồng nhau.
    const cell = (value: number, limit: number) => Math.floor(Math.min(2 * limit, Math.max(-limit, value)) / CELL);
    const cells: string[] = [];
    for (let i = cell(Math.min(...xs) - GAP, view.width); i <= cell(Math.max(...xs) + GAP, view.width); i += 1) {
      for (let j = cell(Math.min(...ys) - GAP, view.height); j <= cell(Math.max(...ys) + GAP, view.height); j += 1) {
        cells.push(`${i}/${j}`);
      }
    }
    const blocked = cells.some(key =>
      grid.get(key)?.some(index => {
        const other = labels[index];
        const shape = shapes[index];
        return other !== undefined && shape !== undefined && !separates(other, points) && !separates(label, shape);
      }),
    );
    if (blocked) {
      addDot(item);
      continue;
    }
    for (const key of cells) {
      const list = grid.get(key);
      if (list === undefined) grid.set(key, [labels.length]);
      else list.push(labels.length);
    }
    labels.push(label);
    shapes.push(points);
  }
  return {labels, dots};
}

/** Chữ đang vẽ dưới con trỏ (điểm ảnh); `null` khi không có. */
export function textAt(labels: readonly PlacedText[], pixel: readonly number[]): TextItem | null {
  const [x = 0, y = 0] = pixel;
  return labels.find(label => !separates(label, [[x, y]]))?.item ?? null;
}
