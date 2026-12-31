/** Bảng hộp bao và chia object vào ô. Hộp ngẫu nhiên và fixture tự dựng, không phải dữ liệu thật. */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import type { Pool } from 'pg';

import { boxesOf, presentBoxes } from '../src/read/boxes.js';
import { mapCacheKey } from '../src/read/mapInfo.js';
import { blockArea, blockCells, cellDigest, cellMembers, type ObjectBoxes } from '../src/read/tileIndex.js';
import { tileBounds, type TileCrs } from '../src/read/tiles.js';

import { blobOf, lineEntity, pointEntity } from './factories.js';
import { createTestApp, testPool } from './helpers.js';
import { prepareRepo, pushLayers } from './rasterFixtures.js';

type Box = readonly [minX: number, minY: number, maxX: number, maxY: number];

const indexOf = (boxes: readonly Box[], layerOf: (member: number) => string = () => 'A') => ({
  entries: boxes.map((_, member) => ({ layer: layerOf(member), blob: `b${member}` })),
  boxes: Float64Array.from(boxes.flat()),
});

/** Bộ sinh số giả ngẫu nhiên có hạt giống (mulberry32), để lần chạy nào cũng cùng dữ liệu. */
function random(seed: number): () => number {
  let state = seed;
  return () => {
    state = (state + 0x6d2b79f5) | 0;
    let t = Math.imul(state ^ (state >>> 15), 1 | state);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/** Xét từng ô với từng hộp, theo đúng câu chữ của spec. */
function bruteForce(boxes: readonly Box[], tile: { z: number; x: number; y: number; crs: TileCrs }): number[][] {
  return blockCells(tile).map((cell) => {
    const [left, bottom, right, top] = tileBounds({ ...tile, ...cell });
    const pad = (right - left) / 64;
    return boxes.flatMap(([minX, minY, maxX, maxY], member) =>
      maxX + pad >= left && minX - pad <= right && maxY + pad >= bottom && minY - pad <= top ? [member] : [],
    );
  });
}

describe('cellMembers', () => {
  const cases: Array<{ z: number; x: number; y: number; crs: TileCrs }> = [
    { z: 10, x: 1, y: 2, crs: 'model' },
    { z: 10, x: -3, y: -7, crs: 'model' },
    { z: 0, x: 0, y: -1, crs: 'model' },
    { z: 15, x: 25000, y: 14000, crs: 'EPSG:3857' },
    { z: 0, x: 0, y: 0, crs: 'EPSG:3857' },
    { z: 1, x: 1, y: 0, crs: 'EPSG:3857' },
    { z: 2, x: 3, y: 1, crs: 'EPSG:3857' },
  ];

  it.each(cases)('khớp cách xét từng ô: $crs $z/$x/$y', (tile) => {
    const next = random(tile.z * 31 + tile.x);
    const { left, top, span, tiles } = blockArea(tile);
    const size = span * tiles;
    const boxes = Array.from({ length: 2000 }, (): Box => {
      const x = left + (next() * 1.4 - 0.2) * size;
      const y = top - (next() * 1.4 - 0.2) * size;
      const wide = next() < 0.2 ? size : span / 20;
      return [x, y, x + next() * wide, y + next() * wide];
    });
    const found = cellMembers(indexOf(boxes), blockArea(tile), undefined);
    expect(found).toEqual(bruteForce(boxes, tile));
    expect(found.flat().length).toBeGreaterThan(1000);
  });

  it('hộp chạm đúng mép ô hay mép vùng đệm thuộc cả hai ô', () => {
    const tile = { z: 10, x: 0, y: 0, crs: 'model' as const };
    // Ô rộng 1.024, vùng đệm 16: mọi tọa độ là bội của 16 nên rơi đúng mép.
    const next = random(7);
    const boxes = Array.from({ length: 3000 }, (): Box => {
      const x = Math.floor(next() * 290 - 17) * 16;
      const y = Math.floor(next() * 290 - 17) * 16;
      return [x, y, x + Math.floor(next() * 4) * 16, y + Math.floor(next() * 4) * 16];
    });
    boxes.push([1040, 500, 1040, 500], [1008, 500, 1008, 500], [1056, 500, 1056, 500]);
    const found = cellMembers(indexOf(boxes), blockArea(tile), undefined);
    expect(found).toEqual(bruteForce(boxes, tile));
    const cellsOf = (member: number) => found.flatMap((members, cell) => (members.includes(member) ? [cell] : []));
    // Hàng cuối của khối là y = 0; ô (0, 0) ở vị trí 12.
    expect(cellsOf(3000)).toEqual([12, 13]);
    expect(cellsOf(3001)).toEqual([12, 13]);
    expect(cellsOf(3002)).toEqual([13]);
  });

  it('hộp NaN không thuộc ô nào; hộp có vô cực vẫn đúng', () => {
    const tile = { z: 10, x: 0, y: 0, crs: 'model' as const };
    const boxes: Box[] = [
      [NaN, NaN, NaN, NaN],
      [-Infinity, 100, Infinity, 200],
      [Infinity, 100, Infinity, 200],
      [100, 100, 200, 200],
    ];
    const found = cellMembers(indexOf(boxes), blockArea(tile), undefined);
    expect(found).toEqual(bruteForce(boxes, tile));
    expect(found.slice(12)).toEqual([[1, 3], [1], [1], [1]]);
    expect(found.slice(0, 12).flat()).toEqual([]);
  });

  it('lọc layer không phân biệt hoa thường', () => {
    const boxes: Box[] = [[1, 1, 2, 2], [1, 1, 2, 2], [1, 1, 2, 2]];
    const index = indexOf(boxes, (member) => ['Đường', 'NHÀ', 'CÂY'][member] as string);
    const area = blockArea({ z: 10, x: 0, y: 0, crs: 'model' });
    expect(cellMembers(index, area, ['CÂY', 'ĐƯỜNG'])[12]).toEqual([0, 2]);
    expect(cellMembers(index, area, ['KHÁC']).flat()).toEqual([]);
  });
});

describe('cellDigest', () => {
  const layers = {
    A: { name: 'A', props: { color: 'aci:1' } },
    B: { name: 'B', props: { color: 'aci:2' } },
    C: { name: 'C', props: { color: 'aci:3' } },
  } as never;
  const index: Pick<ObjectBoxes, 'entries'> = {
    entries: [
      { layer: 'A', blob: 'x' },
      { layer: 'A', blob: 'y' },
      { layer: 'B', blob: 'x' },
      { layer: 'B', blob: 'z' },
    ],
  };
  const digest = cellDigest(index, [0, 1, 3], layers);
  const withLayers = (change: Record<string, unknown>) =>
    cellDigest(index, [0, 1, 3], { ...(layers as Record<string, unknown>), ...change } as never);

  it('cùng nội dung thì cùng mã băm, không phụ thuộc vị trí trong bảng', () => {
    const shifted = { entries: [{ layer: 'C', blob: 'q' }, ...index.entries] };
    expect(cellDigest(shifted, [1, 2, 4], layers)).toBe(digest);
  });

  it('đổi khi blob, layer của object, hay thuộc tính của layer có trong ô đổi', () => {
    const change = (member: number, entry: { layer: string; blob: string }) => ({ entries: index.entries.with(member, entry) });
    expect(cellDigest(change(1, { layer: 'A', blob: 'w' }), [0, 1, 3], layers)).not.toBe(digest);
    expect(cellDigest(change(1, { layer: 'B', blob: 'y' }), [0, 1, 3], layers)).not.toBe(digest);
    expect(cellDigest(index, [0, 3], layers)).not.toBe(digest);
    expect(withLayers({ B: { name: 'B', props: { color: 'aci:5' } } })).not.toBe(digest);
  });

  it('không đổi khi chỉ layer không có trong ô đổi', () => {
    expect(withLayers({ C: { name: 'C', props: { color: 'aci:5' } } })).toBe(digest);
  });

  it('nhiều object hơn một khúc băm: đổi object cuối vẫn đổi mã', () => {
    const many = Array.from({ length: 10_000 }, (_, i) => ({ layer: 'A', blob: `b${i}` }));
    const members = many.map((_, i) => i);
    const before = cellDigest({ entries: many }, members, layers);
    expect(cellDigest({ entries: many.with(9_999, { layer: 'A', blob: 'khac' }) }, members, layers)).not.toBe(before);
    expect(cellDigest({ entries: many.with(5_000, { layer: 'A', blob: 'khac' }) }, members, layers)).not.toBe(before);
  });
});

it('mapCacheKey giữ đúng giá trị trước khi tách layerLooks', () => {
  const layers = {
    B: { name: 'b', props: { lineweight: 'default', color: 'aci:2', linetype: 'dashed' } },
    '0': { name: '0', props: { color: 'aci:7', linetype: 'continuous', lineweight: 'default', description: 'mô tả' } },
    A: { name: 'A' },
  } as never;
  const georef = { epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 30, scale: 2 } as never;
  // Hai giá trị tính bằng mã của main (74f058f).
  expect(mapCacheKey(layers, null, 1, 1)).toBe('edfa3f787ddca3a2');
  expect(mapCacheKey(layers, georef, 5, 7)).toBe('71dd1d5830ae2af5');
});

describe('boxesOf', () => {
  let pool: Pool;

  beforeAll(() => {
    pool = testPool();
  });

  afterAll(async () => {
    await pool.end();
  });

  it('đúng thứ tự đầu vào, kể cả blob lặp lại và blob không có hình', async () => {
    const app = createTestApp(pool);
    const account = await prepareRepo(pool, app);
    const line = lineEntity(10, 40, 30, 20);
    const point = pointEntity(-5, 7);
    await pushLayers(app, account, [
      { name: 'A', objects: [['00000001-7b1e-4d2a-9c55-0a1b2c3d4e5f', line], ['00000002-7b1e-4d2a-9c55-0a1b2c3d4e5f', point]] },
    ]);
    const repo = await pool.query<{ id: number }>('SELECT id FROM repos');
    const repoId = repo.rows[0]?.id as number;
    const [a, b, missing] = [blobOf(line).hash, blobOf(point).hash, 'f'.repeat(64)];
    const boxes = await boxesOf(pool, repoId, [b, missing, a, b, a]);
    const none = [NaN, NaN, NaN, NaN];
    expect([...boxes]).toEqual([-5, 7, -5, 7, ...none, 10, 20, 30, 40, -5, 7, -5, 7, 10, 20, 30, 40]);
    expect([...presentBoxes(boxes)]).toEqual([-5, 7, -5, 7, 10, 20, 30, 40, -5, 7, -5, 7, 10, 20, 30, 40]);
    expect(await boxesOf(pool, repoId, [])).toHaveLength(0);
  });
});
