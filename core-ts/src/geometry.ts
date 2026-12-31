/**
 * Hình học hiển thị — suy ra hình 2D từ blob để **nhìn** (web, PostGIS).
 *
 * Kết quả ở đây **không bao giờ** tham gia tính mã băm hay so sánh.
 * Hai blob khác nhau có thể cho cùng một hình; điều đó
 * không sao.
 *
 * Quy tắc cố định:
 *  - toạ độ ra = số nguyên của blob chia cho 1e6, làm tròn 6 chữ số thập phân,
 *    chỉ lấy X và Y;
 *  - góc = số nguyên chia cho 1e9;
 *  - entity có `normal` khác mặc định thì hiển thị theo XY và đánh dấu
 *    `properties.approx = true`;
 *  - `BlockReference` là GeometryCollection: mỗi phần lấy mẫu trong hệ của định nghĩa khối,
 *    qua phép đặt, rồi mới làm tròn (`spec/format.md` §6.1).
 */

import { parseCanonical } from './canonical.js';
import { partToBlobEntity, storedBlobEntitySchema, type BlobEntity, type SimpleBlobEntity } from './entities.js';
import { hashObject } from './hash.js';
import { startsAtPosition, textDisplayOf } from './textDisplay.js';

/** Toạ độ hiển thị: [x, y] theo đơn vị bản vẽ. */
export type Position = readonly [number, number];

/** Hình học GeoJSON của một kiểu đơn. */
export type SimpleGeometry =
  | { readonly type: 'Point'; readonly coordinates: Position }
  | { readonly type: 'LineString'; readonly coordinates: readonly Position[] }
  | { readonly type: 'Polygon'; readonly coordinates: readonly (readonly Position[])[] };

/** Hình học GeoJSON; khối chèn là một GeometryCollection. */
export type Geometry =
  | SimpleGeometry
  | { readonly type: 'GeometryCollection'; readonly geometries: readonly SimpleGeometry[] };

/** Thuộc tính của một Feature (xem `spec/openapi.yaml`, schema `Feature`). */
export interface FeatureProperties {
  readonly oid: string;
  readonly layer: string;
  readonly type: string;
  readonly blob?: string;
  readonly closed?: boolean;
  readonly text?: string;
  readonly height?: number;
  readonly rotation?: number;
  readonly anchor?: string;
  readonly approx?: boolean;
}

/** GeoJSON Feature. */
export interface Feature {
  readonly type: 'Feature';
  readonly geometry: Geometry;
  readonly properties: FeatureProperties;
}

/** Số đoạn của một vòng tròn / ellipse kín. */
const CIRCLE_SEGMENTS = 72;

/** Một đoạn ứng với góc 5° (π/36 radian). */
const SEGMENT_ANGLE = Math.PI / 36;

/** Chia cho 1e6 và làm tròn 6 chữ số thập phân; không bao giờ trả về -0. */
function display(value: number): number {
  const rounded = Math.round(value * 1e6) / 1e6;
  return rounded === 0 ? 0 : rounded;
}

/** Số in trong WKT: tối đa 6 chữ số thập phân, bỏ số 0 thừa, không in -0. */
export function formatNumber(value: number): string {
  if (!Number.isFinite(value)) return '0';
  const rounded = Math.round(value * 1e6) / 1e6;
  if (rounded === 0) return '0';
  let text = rounded.toFixed(6);
  if (text.includes('.')) {
    text = text.replace(/0+$/, '').replace(/\.$/, '');
  }
  return text;
}

function position(x: number, y: number): Position {
  return [display(x), display(y)];
}

/** Chuỗi 2π trong binary64 (khác `2 * Math.PI` ở chữ số cuối). */
const TWO_PI_EXACT = 6.283185307179586;

function normalizeSweep(start: number, end: number): number {
  let sweep = (end - start) % TWO_PI_EXACT;
  if (sweep < 0) sweep += TWO_PI_EXACT;
  if (sweep === 0) sweep = TWO_PI_EXACT;
  return sweep;
}

/** Số đoạn dùng để vẽ một cung theo sweep cho trước. */
export function segmentCount(sweep: number): number {
  return Math.max(2, Math.ceil(Math.abs(sweep) / SEGMENT_ANGLE));
}

/**
 * Lấy mẫu một cung tròn.
 *
 * @param center tâm cung
 * @param radius bán kính
 * @param startAngle góc bắt đầu (radian)
 * @param sweep góc quét (radian, có dấu)
 * @param segments số đoạn
 */
export function sampleArc(
  center: Position,
  radius: number,
  startAngle: number,
  sweep: number,
  segments: number,
): Position[] {
  return arcPoints(center, radius, startAngle, sweep, segments).map(([x, y]) => position(x, y));
}

/** Như `sampleArc`, chưa làm tròn. */
function arcPoints(
  center: Position,
  radius: number,
  startAngle: number,
  sweep: number,
  segments: number,
): Position[] {
  const points: Position[] = [];
  for (let i = 0; i <= segments; i += 1) {
    const angle = startAngle + (sweep * i) / segments;
    points.push([center[0] + radius * Math.cos(angle), center[1] + radius * Math.sin(angle)]);
  }
  return points;
}

/** Cung của một đoạn polyline có `bulge`, bỏ điểm đầu, chưa làm tròn. Rỗng khi không thành cung. */
function bulgeArc(
  from: Position,
  to: Position,
  bulge: number,
): Position[] {
  const dx = to[0] - from[0];
  const dy = to[1] - from[1];
  const chord = Math.hypot(dx, dy);

  // Goc qua duoc: theta = 4 * atan(bulge).
  const theta = 4 * Math.atan(bulge);
  if (chord === 0 || theta === 0) return [];

  // Tam cung: cong = (c/2) * cot(theta/2), lech theo phap tuyen trai.
  const half = theta / 2;
  const offset = (chord / 2) * (Math.cos(half) / Math.sin(half));
  const midX = (from[0] + to[0]) / 2;
  const midY = (from[1] + to[1]) / 2;
  const leftX = -dy / chord;
  const leftY = dx / chord;
  const centerX = midX + offset * leftX;
  const centerY = midY + offset * leftY;

  const radius = Math.hypot(from[0] - centerX, from[1] - centerY);
  const startAngle = Math.atan2(from[1] - centerY, from[0] - centerX);

  return arcPoints([centerX, centerY], radius, startAngle, theta, segmentCount(theta)).slice(1);
}

/**
 * Polygon's co it hon 3 dinh phan biet thi tra LineString.
 *
 * Vong duoc khep kin neu diem cuoi trung diem dau; neu chua thi them diem dau
 * vao cuoi (quy uoc GeoJSON).
 */
function asRingOrLine(points: readonly Position[]): SimpleGeometry {
  const distinct = new Set(points.map((point) => `${point[0]},${point[1]}`));
  if (distinct.size < 3) {
    return { type: 'LineString', coordinates: points };
  }
  const first = points[0];
  const last = points[points.length - 1];
  const isClosed =
    first !== undefined && last !== undefined && first[0] === last[0] && first[1] === last[1];
  const ring = isClosed ? [...points] : [...points, first as Position];
  return { type: 'Polygon', coordinates: [ring] };
}

/** Ghép cac dinh cua polyline, thay doan co bulge bang cung. Diem ra chua lam tron. */
function polylinePoints(
  vertices: readonly Position[],
  bulges: ReadonlyArray<number>,
  closed: boolean,
): Position[] {
  const points: Position[] = [vertices[0] ?? [0, 0]];
  if (vertices.length === 0) return points;

  const count = closed ? vertices.length : vertices.length - 1;
  for (let i = 0; i < count; i += 1) {
    const from = vertices[i % vertices.length];
    const to = vertices[(i + 1) % vertices.length];
    if (from === undefined || to === undefined) continue;
    const bulge = bulges[i % bulges.length] ?? 0;
    const arc = bulge === 0 ? [] : bulgeArc(position(from[0], from[1]), position(to[0], to[1]), bulge);
    points.push(...(arc.length === 0 ? [to] : arc));
  }
  return points;
}

function isDefaultNormal(normal: readonly number[] | undefined): boolean {
  if (normal === undefined) return true;
  return normal[0] === 0 && normal[1] === 0 && normal[2] === 1000000000;
}

/** Đường của một kiểu đơn: toạ độ chưa làm tròn, và cao độ cho phép đặt có `normal` nghiêng. */
interface Shape {
  readonly points: readonly Position[];
  /** Cao độ từng điểm, hoặc một giá trị chung. */
  readonly z: number | readonly number[];
  /** `point`: một điểm; `line`: đường hở; `ring`: đường khép kín. */
  readonly kind: 'point' | 'line' | 'ring';
}

/** Điểm nguyên của blob ra số thực. */
function xy(point: readonly [number, number, ...number[]]): Position {
  return [point[0] / 1e6, point[1] / 1e6];
}

/** Hình của một kiểu đơn trong hệ của chính nó, bỏ qua `normal`. */
function simpleGeometry(entity: SimpleBlobEntity): Shape {
  switch (entity.type) {
    case 'Line': {
      const g = entity.geom;
      return { points: [xy(g.start), xy(g.end)], z: [g.start[2] / 1e6, g.end[2] / 1e6], kind: 'line' };
    }

    case 'Point': {
      const g = entity.geom;
      return { points: [xy(g.position)], z: g.position[2] / 1e6, kind: 'point' };
    }

    case 'Circle': {
      const g = entity.geom;
      const center = position(...xy(g.center));
      return {
        points: arcPoints(center, g.radius / 1e6, 0, TWO_PI_EXACT, CIRCLE_SEGMENTS),
        z: g.center[2] / 1e6,
        kind: 'ring',
      };
    }

    case 'Arc': {
      const g = entity.geom;
      const center = position(...xy(g.center));
      const start = g.startAngle / 1e9;
      const sweep = normalizeSweep(start, g.endAngle / 1e9);
      return {
        points: arcPoints(center, g.radius / 1e6, start, sweep, segmentCount(sweep)),
        z: g.center[2] / 1e6,
        kind: 'line',
      };
    }

    case 'Ellipse': {
      const g = entity.geom;
      const center = position(...xy(g.center));
      const majorX = g.majorAxis[0] / 1e6;
      const majorY = g.majorAxis[1] / 1e6;
      const ratio = g.radiusRatio / 1e9;
      // N = ratio * rot90(M), xoay +90 do trong XY.
      const minorX = -ratio * majorY;
      const minorY = ratio * majorX;
      const closed = g.closed === true;
      const start = closed ? 0 : (g.startParam ?? 0) / 1e9;
      const sweep = closed ? TWO_PI_EXACT : normalizeSweep(start, (g.endParam ?? 0) / 1e9);
      const segments = closed ? CIRCLE_SEGMENTS : segmentCount(sweep);
      const points: Position[] = [];
      for (let i = 0; i <= segments; i += 1) {
        const t = start + (sweep * i) / segments;
        points.push([
          center[0] + majorX * Math.cos(t) + minorX * Math.sin(t),
          center[1] + majorY * Math.cos(t) + minorY * Math.sin(t),
        ]);
      }
      return { points, z: g.center[2] / 1e6, kind: closed ? 'ring' : 'line' };
    }

    case 'LWPolyline':
    case 'Polyline2d': {
      const g = entity.geom;
      const closed = g.closed === true;
      const bulges = g.vertices.map((v) => v[2] / 1e9);
      return {
        points: polylinePoints(g.vertices.map(xy), bulges, closed),
        z: (g.elevation ?? 0) / 1e6,
        kind: closed ? 'ring' : 'line',
      };
    }

    case 'Polyline3d': {
      const g = entity.geom;
      const closed = g.closed === true;
      const z = g.vertices.map((v) => v[2] / 1e6);
      return {
        points: polylinePoints(g.vertices.map(xy), [], closed),
        // Đường khép kín lặp lại đỉnh đầu ở cuối.
        z: closed ? [...z, z[0] ?? 0] : z,
        kind: closed ? 'ring' : 'line',
      };
    }

    case 'Text': {
      const g = entity.geom;
      // Chu can le ma AutoCAD suy Position tu diem can thi neo theo
      // alignPoint (ca blob cu, noi position la gia tri suy ra). Aligned (3) va
      // Fit (5): position la diem dau do nguoi ve dat, giu nguyen.
      const anchor = g.alignPoint === undefined || startsAtPosition(g.hAlign) ? g.position : g.alignPoint;
      return { points: [xy(anchor)], z: anchor[2] / 1e6, kind: 'point' };
    }

    case 'MText': {
      const g = entity.geom;
      return { points: [xy(g.location)], z: g.location[2] / 1e6, kind: 'point' };
    }
  }
}

/** Phép đặt của khối: điểm của định nghĩa ra XY của bản vẽ. */
type Placement = (x: number, y: number, z: number) => Position;

const IDENTITY: Placement = (x, y) => [x, y];

type Vector = readonly [number, number, number];

function cross(a: Vector, b: Vector): Vector {
  return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}

function unit(v: Vector): Vector {
  const length = Math.hypot(...v);
  return [v[0] / length, v[1] / length, v[2] / length];
}

/**
 * Trục X và Y của OCS theo thuật toán "trục bất kỳ" của AutoCAD. `normal` mặc định cho
 * đúng trục X, Y của WCS; vectơ không thì coi như mặc định.
 */
function ocsAxes(normal: readonly [number, number, number] | undefined): readonly [Vector, Vector] {
  if (normal === undefined || normal.every((item) => item === 0)) return [[1, 0, 0], [0, 1, 0]];
  const n = unit(normal);
  const nearWorldZ = Math.abs(n[0]) < 1 / 64 && Math.abs(n[1]) < 1 / 64;
  const x = unit(cross(nearWorldZ ? [0, 1, 0] : [0, 0, 1], n));
  return [x, unit(cross(n, x))];
}

type BlockGeom = Extract<BlobEntity, { type: 'BlockReference' }>['geom'];

/** `position + A · Rz(rotation) · diag(scale) · (p − base)`, chỉ lấy X và Y. */
function placementOf(g: BlockGeom): Placement {
  const [ax, ay] = ocsAxes(g.normal);
  const normal = cross(ax, ay);
  const [sx, sy, sz] = (g.scale ?? [1e9, 1e9, 1e9]).map((item) => item / 1e9) as [number, number, number];
  const cos = Math.cos(g.rotation / 1e9);
  const sin = Math.sin(g.rotation / 1e9);
  const [bx, by, bz] = (g.base ?? [0, 0, 0]).map((item) => item / 1e6) as [number, number, number];
  const [px, py] = xy(g.position);
  return (x, y, z) => {
    const dx = sx * (x - bx);
    const dy = sy * (y - by);
    const u = dx * cos - dy * sin;
    const v = dx * sin + dy * cos;
    const w = sz * (z - bz);
    return [px + ax[0] * u + ay[0] * v + normal[0] * w, py + ax[1] * u + ay[1] * v + normal[1] * w];
  };
}

/** Áp phép đặt, làm tròn, rồi khép vòng theo toạ độ đã làm tròn. */
function toGeometry(shape: Shape, place: Placement): SimpleGeometry {
  const { z } = shape;
  const points = shape.points.map((point, i) =>
    position(...place(point[0], point[1], typeof z === 'number' ? z : (z[i] ?? 0))),
  );
  if (shape.kind === 'point') return { type: 'Point', coordinates: points[0] as Position };
  return shape.kind === 'ring' ? asRingOrLine(points) : { type: 'LineString', coordinates: points };
}

/** Phần có `normal` khác mặc định, vẽ gần đúng trên XY. */
function isTilted(entity: BlobEntity): boolean {
  return !isDefaultNormal('normal' in entity.geom ? entity.geom.normal : undefined);
}

/**
 * Suy ra Feature hiển thị từ một blob.
 *
 * Trả `null` khi kiểu entity không được hỗ trợ (ví dụ `Hatch`). Không đọc
 * `props`: màu và linetype là việc của web.
 */
export function blobToFeature(oid: string, layer: string, blobBody: string): Feature | null {
  const value = parseCanonical(blobBody);
  const parsed = storedBlobEntitySchema.safeParse(value);
  if (!parsed.success) return null;

  const entity = parsed.data;
  let geometry: Geometry;
  let closed: boolean;
  let approx = isTilted(entity);

  if (entity.type === 'BlockReference') {
    const parts = entity.geom.parts.map(partToBlobEntity);
    const shapes = parts.map(simpleGeometry);
    const place = placementOf(entity.geom);
    geometry = { type: 'GeometryCollection', geometries: shapes.map((shape) => toGeometry(shape, place)) };
    closed = shapes.some((shape) => shape.kind === 'ring');
    approx ||= parts.some(isTilted);
  } else {
    const shape = simpleGeometry(entity);
    geometry = toGeometry(shape, IDENTITY);
    closed = shape.kind === 'ring';
  }

  const properties: FeatureProperties = {
    oid,
    layer,
    type: entity.type,
    blob: hashObject('blob', blobBody),
    ...(approx ? { approx: true } : {}),
    ...(closed ? { closed: true } : {}),
    ...textDisplayOf(entity),
  };

  return { type: 'Feature', geometry, properties };
}

/**
 * Chuyển Feature sang WKT (`POINT`, `LINESTRING`, `POLYGON`, `GEOMETRYCOLLECTION`).
 */
export function featureToWkt(feature: Feature): string {
  return geometryToWkt(feature.geometry);
}

function geometryToWkt(geometry: Geometry): string {
  switch (geometry.type) {
    case 'Point': {
      return `POINT(${formatNumber(geometry.coordinates[0])} ${formatNumber(geometry.coordinates[1])})`;
    }
    case 'LineString': {
      const parts = geometry.coordinates.map(
        (point) => `${formatNumber(point[0])} ${formatNumber(point[1])}`,
      );
      return `LINESTRING(${parts.join(', ')})`;
    }
    case 'Polygon': {
      const rings = geometry.coordinates.map((ring) => {
        const parts = ring.map((point) => `${formatNumber(point[0])} ${formatNumber(point[1])}`);
        return `(${parts.join(', ')})`;
      });
      return `POLYGON(${rings.join(', ')})`;
    }
    case 'GeometryCollection': {
      return `GEOMETRYCOLLECTION(${geometry.geometries.map(geometryToWkt).join(', ')})`;
    }
  }
}
