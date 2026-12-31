import { describe, expect, it } from 'vitest';

import {
  CoreError,
  ENTITY_TYPES,
  MAX_BLOCK_PARTS,
  MAX_CONTENTS_LENGTH,
  MAX_VERTICES,
  SIMPLE_ENTITY_TYPES,
  blobEntitySchema,
  blobTextDisplay,
  blobToEntity,
  blobToFeature,
  entityToBlob,
  featureToWkt,
  isBlockName,
  stripBlockSuffix,
  type Feature,
  type Position,
  type SimpleGeometry,
} from '../src/index.js';

const PROPS = { color: 'bylayer', linetype: 'bylayer', lineweight: 'bylayer' } as const;

const part = (type: string, geom: unknown, layer = '0', props: unknown = PROPS): unknown[] => [type, layer, geom, props];
const point = (x: number, y: number, z = 0): unknown[] => part('Point', { position: [x, y, z] });
const line = (from: number[], to: number[]): unknown[] => part('Line', { start: from, end: to });
const circle = (radius: number, center = [0, 0, 0], normal?: number[]): unknown[] =>
  part('Circle', { center, radius, ...(normal === undefined ? {} : { normal }) });

function bodyOf(geom: Record<string, unknown>): string {
  const entity = { type: 'BlockReference', geom: { name: 'cay', position: [0, 0, 0], rotation: 0, ...geom }, props: PROPS };
  return entityToBlob(entity as never).body;
}

function featureOf(geom: Record<string, unknown>): Feature {
  const feature = blobToFeature('oid', 'CAY', bodyOf(geom));
  if (feature === null) throw new Error('khong ra Feature');
  return feature;
}

function membersOf(geom: Record<string, unknown>): readonly SimpleGeometry[] {
  const { geometry } = featureOf(geom);
  if (geometry.type !== 'GeometryCollection') throw new Error('khong phai GeometryCollection');
  return geometry.geometries;
}

function ringOf(geometry: SimpleGeometry | undefined): readonly Position[] {
  if (geometry?.type !== 'Polygon') throw new Error('khong phai Polygon');
  return geometry.coordinates[0] ?? [];
}

function codeOf(run: () => unknown): string | undefined {
  try {
    run();
  } catch (error) {
    return error instanceof CoreError ? error.code : String(error);
  }
  return undefined;
}

describe('kieu', () => {
  it('ENTITY_TYPES la muoi kieu don va BlockReference', () => {
    expect(SIMPLE_ENTITY_TYPES).toHaveLength(10);
    expect(ENTITY_TYPES).toEqual([...SIMPLE_ENTITY_TYPES, 'BlockReference']);
  });

  it('khoi khong co chu de hien thi', () => {
    expect(blobTextDisplay(bodyOf({ parts: [point(0, 0)] }))).toBeNull();
  });
});

describe('ten khoi (spec/format.md §6.1)', () => {
  it('bo dung mot duoi $cg cong 8 hex thuong o cuoi', () => {
    expect(stripBlockSuffix('Cay$cg0123abcd')).toBe('Cay');
    expect(stripBlockSuffix('cay$cg0123abcd$cg89abcdef')).toBe('cay$cg0123abcd');
    for (const name of ['cay', 'cay$cg0123abc', 'cay$cg0123ABCD', 'cay$CG0123abcd', 'cay$cg0123abcd ', 'cay$cg0123abcd\n']) {
      expect(stripBlockSuffix(name)).toBe(name);
    }
  });

  it('isBlockName: da gap chu, NFC, 1 den 244 ky tu, khong ky tu cam, khong duoi danh rieng', () => {
    for (const name of ['c', 'cây xanh', 'Đ', 'n'.repeat(244), 'cay$cg0123abc', 'a$b']) expect(isBlockName(name), name).toBe(true);
    for (const name of ['', 'Cay', 'cây'.normalize('NFD'), 'n'.repeat(245), 'cay$cg0123abcd', '*u1', 'a|b', 'a`b', 'a\u0000']) {
      expect(isBlockName(name), name).toBe(false);
    }
  });
});

describe('gioi han va loi', () => {
  const many = (count: number): unknown[] => Array.from({ length: count }, (_, i) => point(i, 0));

  it('dung 2.000 phan thi nhan, vong kin giu nguyen than', () => {
    const body = bodyOf({ parts: many(MAX_BLOCK_PARTS) });
    expect(entityToBlob(blobToEntity(body)).body).toBe(body);
  });

  it('2.001 phan: entity_too_large o working tree', () => {
    expect(codeOf(() => bodyOf({ parts: many(MAX_BLOCK_PARTS + 1) }))).toBe('entity_too_large');
  });

  it('moi phan theo gioi han cua kieu do, ca than theo 1 MiB', () => {
    const text = (length: number): unknown[] =>
      part('Text', { position: [0, 0, 0], height: 1, rotation: 0, contents: 'x'.repeat(length), style: 'standard' });
    expect(codeOf(() => bodyOf({ parts: [text(MAX_CONTENTS_LENGTH)] }))).toBeUndefined();
    expect(codeOf(() => bodyOf({ parts: [text(MAX_CONTENTS_LENGTH + 1)] }))).toBe('entity_too_large');
    const vertices = Array.from({ length: MAX_VERTICES + 1 }, () => [0, 0, 0]);
    expect(codeOf(() => bodyOf({ parts: [part('Polyline3d', { vertices })] }))).toBe('entity_too_large');
    expect(codeOf(() => bodyOf({ parts: Array.from({ length: 11 }, () => text(MAX_CONTENTS_LENGTH)) }))).toBe('entity_too_large');
  });

  it('loi cua mot phan chi ro cho sai', () => {
    const value = JSON.parse(bodyOf({ parts: [point(0, 0)] })) as { geom: { parts: unknown[] } };
    value.geom.parts = [part('Circle', { center: [0, 0, 0], radius: 0 })];
    const parsed = blobEntitySchema.safeParse(value);
    expect(parsed.error?.issues.map((issue) => issue.path.join('.'))).toEqual(['geom.parts.0.2.radius']);
  });

  it('phan sai kieu du lieu khong lam safeParse nem loi', () => {
    const value = JSON.parse(bodyOf({ parts: [point(0, 0)] })) as { geom: { parts: unknown } };
    for (const parts of [null, 'x', [null], [[]], [['Point']], [[1, 2, 3, 4]]]) {
      value.geom.parts = parts;
      expect(blobEntitySchema.safeParse(value).success).toBe(false);
    }
  });
});

describe('phep dat, doi chieu voi diem tinh tay', () => {
  it('mac dinh: cong diem chen', () => {
    expect(membersOf({ position: [100, 200, 5], parts: [point(1, 2)] })).toEqual([{ type: 'Point', coordinates: [101, 202] }]);
  });

  it('tru diem goc, nhan ti le, xoay, roi cong diem chen', () => {
    // (3,2) - (1,1) = (2,1); x (2,-3) = (4,-3); xoay 90 do = (3,4); + (10,20) = (13,24).
    expect(
      membersOf({ position: [10, 20, 0], rotation: Math.PI / 2, scale: [2, -3, 1], base: [1, 1, 0], parts: [point(3, 2)] }),
    ).toEqual([{ type: 'Point', coordinates: [13, 24] }]);
  });

  it('z cua phan khong anh huong khi normal mac dinh', () => {
    expect(membersOf({ scale: [1, 1, 5], base: [0, 0, 7], parts: [point(1, 2, 9)] })).toEqual([
      { type: 'Point', coordinates: [1, 2] },
    ]);
  });

  it('normal [0,0,-1]: truc X cua OCS la -X, truc Y la Y (hinh lat)', () => {
    // |nx|, |ny| < 1/64 nen Ax = Y x N = (0,1,0) x (0,0,-1) = (-1,0,0); Ay = N x Ax = (0,1,0).
    expect(membersOf({ position: [10, 0, 0], normal: [0, 0, -1], parts: [point(1, 2)] })).toEqual([
      { type: 'Point', coordinates: [9, 2] },
    ]);
  });

  it('normal [1,0,0]: X cua khoi thanh Y, Y thanh Z, Z thanh X', () => {
    // Ax = Z x N = (0,1,0); Ay = N x Ax = (0,0,1); N = (1,0,0): (1,2,3) -> (3,1,2).
    expect(membersOf({ normal: [1, 0, 0], parts: [point(1, 2, 3)] })).toEqual([{ type: 'Point', coordinates: [3, 1] }]);
  });

  it('normal nghieng dung cao do cua moi kieu phan', () => {
    // N = (1,0,0): x cua ban ve chinh la z cua phan (nhan sz), y la x cua phan.
    const vertices = { vertices: [[1, 0, 0], [2, 0, 0]], elevation: 4 };
    const members = membersOf({
      normal: [1, 0, 0],
      scale: [1, 1, 2],
      parts: [
        line([1, 0, 1], [2, 0, 2]),
        part('Polyline3d', { vertices: [[1, 0, 1], [2, 0, 2], [3, 5, 3]], closed: true }),
        part('Polyline2d', vertices),
        part('LWPolyline', { ...vertices, vertices: [[1, 0, 0, 0, 0], [2, 0, 0, 0, 0]] }),
        part('MText', { location: [1, 0, 6], height: 1, rotation: 0, contents: 'x', style: 'standard' }),
        part('Text', { position: [0, 0, 0], height: 1, rotation: 0, contents: 'x', style: 'standard', hAlign: 1, alignPoint: [1, 0, 7] }),
      ],
    });
    // Thu tu theo JSON chuan hoa: LWPolyline, Line, MText, Polyline2d, Polyline3d, Text.
    expect(members).toEqual([
      { type: 'LineString', coordinates: [[8, 1], [8, 2]] },
      { type: 'LineString', coordinates: [[2, 1], [4, 2]] },
      { type: 'Point', coordinates: [12, 1] },
      { type: 'LineString', coordinates: [[8, 1], [8, 2]] },
      { type: 'Polygon', coordinates: [[[2, 1], [4, 2], [6, 3], [2, 1]]] },
      { type: 'Point', coordinates: [14, 1] },
    ]);
  });

  it('vectơ normal khong van cho toa do huu han', () => {
    expect(membersOf({ normal: [0, 0, 0], parts: [point(1, 2)] })).toEqual([{ type: 'Point', coordinates: [1, 2] }]);
  });

  it('chi lam tron mot lan, sau phep dat', () => {
    // 0,000001 x 0,4 = 4e-7 lam tron ve 0; cong diem chen truoc roi moi lam tron.
    expect(membersOf({ position: [0.000001, 0, 0], scale: [0.4, 1, 1], parts: [point(0.000002, 0)] })).toEqual([
      { type: 'Point', coordinates: [0.000002, 0] },
    ]);
  });
});

describe('hinh kin qua phep dat', () => {
  it('duong tron ti le khong deu thanh ellipse dung', () => {
    const [ellipse] = membersOf({ position: [5, 6, 0], scale: [3, 0.5, 1], parts: [circle(2)] });
    const ring = ringOf(ellipse);
    expect(ring).toHaveLength(73);
    for (const [x, y] of ring) expect(((x - 5) / 6) ** 2 + ((y - 6) / 1) ** 2).toBeCloseTo(1, 5);
    expect(ring[0]).toEqual([11, 6]);
    expect(ring[18]).toEqual([5, 7]);
  });

  it('vong van khep kin sau khi xoay va lam tron', () => {
    for (const rotation of [0.1, 1, 2.5, 4]) {
      const ring = ringOf(
        membersOf({ position: [586000.123456, 2320000.654321, 0], rotation, scale: [-1.7, 0.3, 1], parts: [circle(1.234567)] })[0],
      );
      expect(ring[ring.length - 1]).toEqual(ring[0]);
    }
  });

  it('hinh kin bi thu nho toi mat dien tich thi con LineString', () => {
    const members = membersOf({ scale: [1e-9, 1e-9, 1], parts: [circle(1)] });
    expect(members[0]?.type).toBe('LineString');
  });
});

describe('Feature cua khoi', () => {
  it('mot GeometryCollection theo thu tu parts, closed khi co phan khep kin', () => {
    const feature = featureOf({ parts: [point(0, 0), line([0, 0, 0], [1, 0, 0]), circle(1)] });
    expect(feature.geometry.type).toBe('GeometryCollection');
    expect(membersOf({ parts: [point(0, 0), line([0, 0, 0], [1, 0, 0]), circle(1)] }).map((item) => item.type)).toEqual([
      'Polygon',
      'LineString',
      'Point',
    ]);
    expect(feature.properties).toMatchObject({ oid: 'oid', layer: 'CAY', type: 'BlockReference', closed: true });
    expect(feature.properties.text).toBeUndefined();
    expect(featureOf({ parts: [point(0, 0)] }).properties.closed).toBeUndefined();
  });

  it('approx khi khoi hoac mot phan co normal khac mac dinh', () => {
    expect(featureOf({ parts: [circle(1)] }).properties.approx).toBeUndefined();
    expect(featureOf({ normal: [0, 0.6, 0.8], parts: [circle(1)] }).properties.approx).toBe(true);
    expect(featureOf({ parts: [point(0, 0), circle(1, [0, 0, 0], [0, 0.6, 0.8])] }).properties.approx).toBe(true);
  });

  it('WKT', () => {
    const feature = featureOf({
      position: [1, 0, 0],
      parts: [point(0.5, 0), line([0, 0, 0], [1, 2, 0]), part('Polyline3d', { vertices: [[0, 0, 0], [2, 0, 0], [2, 2, 0]], closed: true })],
    });
    expect(featureToWkt(feature)).toBe(
      'GEOMETRYCOLLECTION(LINESTRING(1 0, 2 2), POINT(1.5 0), POLYGON((1 0, 3 0, 3 2, 1 0)))',
    );
  });
});
