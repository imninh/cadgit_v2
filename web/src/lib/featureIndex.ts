import type Feature from 'ol/Feature';
import type {Geometry} from 'ol/geom';
import GeometryCollection from 'ol/geom/GeometryCollection';
import SimpleGeometry from 'ol/geom/SimpleGeometry';

import {comparePicks, flatArea, isPicked, measurePick, type FlatShape, type PickHit, type PickMeasure} from '../../../core-ts/src/pick';

/** Một feature kèm giá trị phân loại (layer, kind diff…). */
export interface IndexItem<T> {
  feature: Feature<Geometry>;
  value: T;
  /** Polyline khép kín: coi như đa giác khi hit-test (fill trong bản vẽ). */
  closed?: boolean;
}

export interface ClosestHit<T> {
  item: IndexItem<T>;
  /** Khoảng cách tới object; 0 khi con trỏ nằm trong vùng kín. */
  distance: number;
  /** Con trỏ sát nét của hình, không phải chỉ trúng phần nền. */
  onStroke: boolean;
}

/**
 * Các hình phẳng để đo: khối chèn (`GeometryCollection`) có một hình cho mỗi phần, loại khác có một.
 * `closed` là của cả object: trong khối thì chỉ phần là đa giác mới có nền.
 */
function flatShapesOf(geometry: Geometry, closed: boolean): FlatShape[] {
  if (geometry instanceof GeometryCollection) {
    return geometry.getGeometriesArray().flatMap(part => flatShapesOf(part, false));
  }
  if (!(geometry instanceof SimpleGeometry)) return [];
  const coordinates = geometry.getFlatCoordinates();
  const ends = (geometry as SimpleGeometry & {getEnds?: () => number[]}).getEnds?.() ?? [coordinates.length];
  return [{coordinates, ends, stride: geometry.getStride(), filled: closed || geometry.getType() === 'Polygon'}];
}

const totalArea = (shapes: readonly FlatShape[]): number => shapes.reduce((sum, shape) => sum + flatArea(shape), 0);

/** Đo tới phần gần nhất; trong bất kỳ phần kín nào cũng là ở trong. */
function measureShapes(shapes: readonly FlatShape[], x: number, y: number): PickMeasure {
  let stroke = Number.POSITIVE_INFINITY;
  let inside = false;
  for (const shape of shapes) {
    const measured = measurePick(shape, x, y);
    stroke = Math.min(stroke, measured.stroke);
    inside ||= measured.inside;
  }
  return {stroke, inside};
}

/** Diện tích của vùng kín (0 với hình hở), để vẽ vùng lớn trước. */
export function geometryArea(geometry: Geometry | undefined, closed: boolean): number {
  return geometry === undefined ? 0 : totalArea(flatShapesOf(geometry, closed));
}

const DEFAULT_CELLS = 48;

/**
 * Lưới không gian nhỏ để tìm feature gần con trỏ mà không quét cả 24.000
 * object mỗi lần `pointermove` (`forEachFeatureAtPixel` rất nặng).
 *
 * Mỗi feature được đăng ký vào mọi ô lưới mà khung bao của nó phủ. Truy vấn
 * lấy các ô quanh con trỏ rồi mới tính khoảng cách tới hình học; với bản vẽ
 * rải đều, mỗi lần rê chuột chỉ xét vài chục feature.
 */
export class FeatureIndex<T> {
  private readonly items: IndexItem<T>[];
  private readonly cells: number;
  private readonly minX: number;
  private readonly minY: number;
  private readonly cellWidth: number;
  private readonly cellHeight: number;
  private readonly buckets: Map<number, number[]>;

  constructor(items: readonly IndexItem<T>[], cells = DEFAULT_CELLS) {
    this.items = [...items];
    this.cells = Math.max(1, Math.floor(cells));
    let minX = Number.POSITIVE_INFINITY;
    let minY = Number.POSITIVE_INFINITY;
    let maxX = Number.NEGATIVE_INFINITY;
    let maxY = Number.NEGATIVE_INFINITY;
    for (const item of this.items) {
      const geometry = item.feature.getGeometry();
      if (geometry === undefined) continue;
      const extent = geometry.getExtent();
      if (!extent.every(Number.isFinite)) continue;
      minX = Math.min(minX, extent[0] ?? 0);
      minY = Math.min(minY, extent[1] ?? 0);
      maxX = Math.max(maxX, extent[2] ?? 0);
      maxY = Math.max(maxY, extent[3] ?? 0);
    }
    if (!Number.isFinite(minX)) {
      minX = 0;
      minY = 0;
      maxX = 1;
      maxY = 1;
    }
    this.minX = minX;
    this.minY = minY;
    this.cellWidth = Math.max((maxX - minX) / this.cells, 1e-9);
    this.cellHeight = Math.max((maxY - minY) / this.cells, 1e-9);
    this.buckets = new Map();
    for (let index = 0; index < this.items.length; index++) {
      const item = this.items[index];
      if (item === undefined) continue;
      const geometry = item.feature.getGeometry();
      if (geometry === undefined) continue;
      const extent = geometry.getExtent();
      if (!extent.every(Number.isFinite)) continue;
      const x0 = this.clampCell((extent[0]! - this.minX) / this.cellWidth);
      const y0 = this.clampCell((extent[1]! - this.minY) / this.cellHeight);
      const x1 = this.clampCell((extent[2]! - this.minX) / this.cellWidth);
      const y1 = this.clampCell((extent[3]! - this.minY) / this.cellHeight);
      for (let y = y0; y <= y1; y++) {
        for (let x = x0; x <= x1; x++) {
          const key = y * this.cells + x;
          const bucket = this.buckets.get(key);
          if (bucket === undefined) this.buckets.set(key, [index]);
          else bucket.push(index);
        }
      }
    }
  }

  private clampCell(value: number): number {
    if (!Number.isFinite(value)) return 0;
    return Math.max(0, Math.min(this.cells - 1, Math.floor(value)));
  }

  /** Các feature trong ô chứa điểm và các ô lân cận (mặc định 1 ô). */
  candidates(coordinate: number[], paddingCells = 1): IndexItem<T>[] {
    const centerX = this.clampCell((coordinate[0]! - this.minX) / this.cellWidth);
    const centerY = this.clampCell((coordinate[1]! - this.minY) / this.cellHeight);
    const padding = Math.max(0, Math.floor(paddingCells));
    const seen = new Set<number>();
    const result: IndexItem<T>[] = [];
    for (let y = Math.max(0, centerY - padding); y <= Math.min(this.cells - 1, centerY + padding); y++) {
      for (let x = Math.max(0, centerX - padding); x <= Math.min(this.cells - 1, centerX + padding); x++) {
        const bucket = this.buckets.get(y * this.cells + x);
        if (bucket === undefined) continue;
        for (const index of bucket) {
          if (seen.has(index)) continue;
          seen.add(index);
          const item = this.items[index];
          if (item !== undefined) result.push(item);
        }
      }
    }
    return result;
  }

  /**
   * Feature được chọn tại con trỏ với dung sai `maxDistance` (đơn vị bản vẽ):
   * nét gần nhất trước, rồi nền của vùng nhỏ nhất (`core-ts/src/pick.ts`).
   * `accept` cho phép bỏ feature của layer đang ẩn trước khi so khoảng cách.
   */
  closest(
    coordinate: number[],
    maxDistance: number,
    accept?: (item: IndexItem<T>) => boolean,
  ): ClosestHit<T> | null {
    const x = coordinate[0] ?? 0;
    const y = coordinate[1] ?? 0;
    let best: {readonly item: IndexItem<T>; readonly hit: PickHit} | null = null;
    for (const item of this.candidates(coordinate)) {
      if (accept !== undefined && !accept(item)) continue;
      const geometry = item.feature.getGeometry();
      if (geometry === undefined) continue;
      const shapes = flatShapesOf(geometry, item.closed === true);
      const measured = measureShapes(shapes, x, y);
      if (!isPicked(measured, maxDistance)) continue;
      const hit: PickHit = {...measured, area: measured.stroke <= maxDistance ? 0 : totalArea(shapes)};
      // Ngang nhau: feature thêm sau (layer trên) thắng, khớp thứ tự vẽ.
      if (best === null || comparePicks(hit, best.hit, maxDistance) <= 0) best = {item, hit};
    }
    if (best === null) return null;
    const {inside, stroke} = best.hit;
    return {item: best.item, distance: inside ? 0 : stroke, onStroke: stroke <= maxDistance};
  }
}
