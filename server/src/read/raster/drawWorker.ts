/**
 * Luồng vẽ ô ảnh: nhận hình dạng WKB đã đơn giản hóa, vẽ một khối ô rồi
 * cắt thành từng PNG. Chạy trong `worker_threads` để không chặn vòng lặp sự kiện.
 *
 * Khi chạy từ mã nguồn (test, `npm run dev`) Node nạp thẳng tệp `.ts` này bằng
 * cách bỏ kiểu, nên tệp chỉ được dùng cú pháp xóa được và không nhập tệp `.ts`
 * nào khác của server lúc chạy.
 */

import { parentPort } from 'node:worker_threads';

import { createCanvas, type Canvas, type SKRSContext2D } from '@napi-rs/canvas';

/** Các hình vẽ cùng một kiểu. */
export interface DrawGroup {
  /** `#RRGGBB`. */
  readonly color: string;
  readonly fillAlpha: number;
  readonly width: number;
  readonly dash: readonly number[];
  /** WKB little-endian nối liền nhau: Point, LineString, Polygon và bản Multi. */
  readonly data: readonly Uint8Array[];
  /**
   * Diện tích thật của từng hình trong `data`, float8 big-endian, cùng thứ tự.
   * Không tính lại từ hình được: hình lớn đã bị cắt theo khối.
   */
  readonly areas: readonly Uint8Array[];
}

/** Một khối ô vuông `blockTiles` × `blockTiles`. */
export interface DrawJob {
  readonly tilePixels: number;
  readonly blockTiles: number;
  /** Góc trên bên trái của khối trong hệ ô (y hướng lên). */
  readonly left: number;
  readonly top: number;
  readonly pixelsPerUnit: number;
  readonly groups: readonly DrawGroup[];
  /** Ô nào cần ảnh, cùng thứ tự với kết quả; không có thì mọi ô. Ô không cần cho `null`. */
  readonly wanted?: readonly boolean[];
}

/** PNG theo hàng rồi cột, từ góc trên bên trái; `null` là ô không có nét nào hoặc không cần. */
export type DrawResult = ReadonlyArray<Uint8Array | null>;

export type WorkerReply =
  | { readonly ok: true; readonly tiles: DrawResult }
  | { readonly ok: false; readonly message: string };

/** Số hình gộp vào một lượt `stroke()`: gộp hết thì Skia tính nét rất chậm, tách từng hình cũng chậm. */
const SHAPES_PER_STROKE = 64;

/**
 * Tắt bộ lọc hàng của PNG (0x08 = none): nét mảnh trên nền trống nén nhỏ hơn khoảng 20%
 * và nhanh hơn so với mặc định thử mọi bộ lọc.
 */
const PNG_OPTIONS = { filters: 0x08 } as const;

interface Shapes {
  readonly points: number[];
  /** Mỗi đường là dãy x, y (px của khối). */
  readonly lines: Float64Array[];
  readonly polygons: Polygon[];
}

interface Polygon {
  readonly rings: Float64Array[];
  readonly area: number;
}

/** Bề rộng (px) mà canvas còn vẽ ra nét. */
const MIN_STROKE_EXTENT = 0.01;

/**
 * Mọi đỉnh trùng nhau, canvas không vẽ ra gì. Chỉ gặp ở một phần của khối chèn lớn:
 * object đứng riêng nhỏ hơn một điểm ảnh đã thành điểm từ câu truy vấn.
 */
function isDot(coordinates: Float64Array): boolean {
  if (coordinates.length < 2) return false;
  for (let i = 2; i < coordinates.length; i += 1) {
    if (Math.abs((coordinates[i] as number) - (coordinates[i % 2] as number)) >= MIN_STROKE_EXTENT) return false;
  }
  return true;
}

function readShapes(job: DrawJob, bytes: Uint8Array, areas: Uint8Array, out: Shapes): void {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const areaView = new DataView(areas.buffer, areas.byteOffset, areas.byteLength);
  const { left, top, pixelsPerUnit } = job;
  let offset = 0;
  let area = 0;

  const uint = (): number => {
    const value = view.getUint32(offset, true);
    offset += 4;
    return value;
  };
  const ring = (count: number): Float64Array => {
    const coordinates = new Float64Array(count * 2);
    for (let i = 0; i < count; i += 1) {
      coordinates[i * 2] = (view.getFloat64(offset, true) - left) * pixelsPerUnit;
      coordinates[i * 2 + 1] = (top - view.getFloat64(offset + 8, true)) * pixelsPerUnit;
      offset += 16;
    }
    return coordinates;
  };
  const geometry = (): void => {
    if (view.getUint8(offset) !== 1) throw new Error('WKB phai la little-endian');
    offset += 1;
    const type = uint();
    if (type === 1) {
      const [x, y] = ring(1) as unknown as [number, number];
      if (!Number.isNaN(x) && !Number.isNaN(y)) out.points.push(x, y);
    } else if (type === 2) {
      const line = ring(uint());
      if (isDot(line)) out.points.push(line[0] as number, line[1] as number);
      else out.lines.push(line);
    } else if (type === 3) {
      const rings: Float64Array[] = [];
      for (let count = uint(); count > 0; count -= 1) rings.push(ring(uint()));
      const [outer] = rings;
      if (outer === undefined) return;
      if (isDot(outer)) out.points.push(outer[0] as number, outer[1] as number);
      else out.polygons.push({ rings, area });
    } else if (type >= 4 && type <= 7) {
      for (let parts = uint(); parts > 0; parts -= 1) geometry();
    } else {
      throw new Error(`WKB kieu ${type} khong ve duoc`);
    }
  };
  for (let index = 0; offset < view.byteLength; index += 1) {
    area = areaView.getFloat64(index * 8, false);
    geometry();
  }
}

function trace(context: SKRSContext2D, coordinates: Float64Array, closed: boolean): void {
  if (coordinates.length < 2) return;
  context.moveTo(coordinates[0] as number, coordinates[1] as number);
  const end = closed ? coordinates.length - 2 : coordinates.length;
  for (let i = 2; i < end; i += 2) {
    context.lineTo(coordinates[i] as number, coordinates[i + 1] as number);
  }
  if (closed) context.closePath();
}

/** Nền của mọi vùng kín, dưới mọi nét: vùng lớn trước, nhỏ sau, không phụ thuộc layer. */
function drawFills(context: SKRSContext2D, drawn: ReadonlyArray<{ readonly group: DrawGroup; readonly shapes: Shapes }>): void {
  const fills = drawn.flatMap(({ group, shapes }) => shapes.polygons.map((polygon) => ({ group, polygon })));
  fills.sort((a, b) => b.polygon.area - a.polygon.area);
  for (const { group, polygon } of fills) {
    context.fillStyle = group.color;
    context.globalAlpha = group.fillAlpha;
    context.beginPath();
    for (const ring of polygon.rings) trace(context, ring, true);
    context.fill('evenodd');
  }
  context.globalAlpha = 1;
}

function drawStrokes(context: SKRSContext2D, group: DrawGroup, shapes: Shapes): void {
  context.strokeStyle = group.color;
  context.lineWidth = group.width;
  // Như nét mặc định của OpenLayers, để ảnh khớp với ô vector.
  context.lineCap = 'round';
  context.lineJoin = 'round';
  context.setLineDash([...group.dash]);
  let pending = 0;
  const add = (coordinates: Float64Array, closed: boolean): void => {
    if (pending === 0) context.beginPath();
    trace(context, coordinates, closed);
    pending += 1;
    if (pending >= SHAPES_PER_STROKE) {
      context.stroke();
      pending = 0;
    }
  };
  for (const line of shapes.lines) add(line, false);
  for (const { rings } of shapes.polygons) for (const ring of rings) add(ring, true);
  if (pending > 0) context.stroke();

  context.fillStyle = group.color;
  // Chấm rộng bằng nét, để object dưới một điểm ảnh không nhạt hẳn so với đường bên cạnh.
  const side = group.width;
  for (let i = 0; i < shapes.points.length; i += 2) {
    context.fillRect((shapes.points[i] as number) - side / 2, (shapes.points[i + 1] as number) - side / 2, side, side);
  }
}

/** Mặt vẽ dùng lại giữa các khối (khoảng 16 MB), không chờ bộ dọn rác trả bộ nhớ native. */
const surfaces = new Map<number, Canvas>();

function cleanSurface(size: number): Canvas {
  const canvas = surfaces.get(size) ?? createCanvas(size, size);
  surfaces.set(size, canvas);
  canvas.getContext('2d').clearRect(0, 0, size, size);
  return canvas;
}

function draw(job: DrawJob): DrawResult {
  const { tilePixels, blockTiles } = job;
  const context = cleanSurface(tilePixels * blockTiles).getContext('2d');
  const drawn = job.groups.map((group) => {
    const shapes: Shapes = { points: [], lines: [], polygons: [] };
    group.data.forEach((bytes, index) => readShapes(job, bytes, group.areas[index] as Uint8Array, shapes));
    return { group, shapes };
  });
  drawFills(context, drawn);
  for (const { group, shapes } of drawn) drawStrokes(context, group, shapes);

  const tile = createCanvas(tilePixels, tilePixels);
  const tileContext = tile.getContext('2d');
  const tiles: Array<Uint8Array | null> = [];
  for (let row = 0; row < blockTiles; row += 1) {
    for (let column = 0; column < blockTiles; column += 1) {
      if (job.wanted !== undefined && job.wanted[row * blockTiles + column] !== true) {
        tiles.push(null);
        continue;
      }
      const image = context.getImageData(column * tilePixels, row * tilePixels, tilePixels, tilePixels);
      const pixels = new Uint32Array(image.data.buffer, image.data.byteOffset, image.data.byteLength / 4);
      if (pixels.every((pixel) => pixel === 0)) {
        tiles.push(null);
        continue;
      }
      tileContext.putImageData(image, 0, 0);
      tiles.push(tile.encodeSync('png', PNG_OPTIONS));
    }
  }
  return tiles;
}

parentPort?.on('message', (job: DrawJob) => {
  let reply: WorkerReply;
  try {
    reply = { ok: true, tiles: draw(job) };
  } catch (error) {
    reply = { ok: false, message: error instanceof Error ? (error.stack ?? error.message) : String(error) };
  }
  parentPort?.postMessage(reply);
});
