import { describe, expect, it } from 'vitest';

import { comparePicks, flatArea, isPicked, measurePick, type FlatShape } from '../src/index.js';

const box = (x: number, y: number, size: number): FlatShape => ({
  coordinates: [x, y, x + size, y, x + size, y + size, x, y + size, x, y],
  ends: [10],
  stride: 2,
  filled: true,
});
const line = (...coordinates: number[]): FlatShape => ({ coordinates, ends: [coordinates.length], stride: 2, filled: false });
const hit = (shape: FlatShape, x: number, y: number) => ({ ...measurePick(shape, x, y), area: flatArea(shape) });

describe('đo từ con trỏ tới hình', () => {
  it('đường, điểm, viền và phần trong của vùng kín', () => {
    expect(measurePick(line(0, 0, 10, 0), 5, 3)).toEqual({ stroke: 3, inside: false });
    expect(measurePick(line(0, 0, 10, 0), 13, 4)).toEqual({ stroke: 5, inside: false });
    expect(measurePick(line(3, 4), 0, 0)).toEqual({ stroke: 5, inside: false });
    expect(measurePick(box(0, 0, 10), 4, 5)).toEqual({ stroke: 4, inside: true });
    expect(measurePick(box(0, 0, 10), 12, 5)).toEqual({ stroke: 2, inside: false });
  });

  it('trong lỗ là ngoài; diện tích trừ lỗ', () => {
    const ring: FlatShape = {
      coordinates: [...(box(0, 0, 10).coordinates as number[]), ...(box(2, 2, 4).coordinates as number[])],
      ends: [10, 20],
      stride: 2,
      filled: true,
    };
    expect(measurePick(ring, 4, 4).inside).toBe(false);
    expect(measurePick(ring, 8, 8).inside).toBe(true);
    expect(flatArea(ring)).toBe(84);
    expect(flatArea({ ...ring, filled: false })).toBe(0);
  });

  it('diện tích đúng ở tọa độ lớn và khi có tọa độ z', () => {
    expect(flatArea(box(11_780_000, 2_390_000, 0.5))).toBeCloseTo(0.25, 6);
    expect(flatArea({ coordinates: [0, 0, 9, 4, 0, 9, 4, 4, 9, 0, 0, 9], ends: [12], stride: 3, filled: true })).toBe(8);
  });
});

describe('thứ tự chọn', () => {
  it('nét trước nền, nét gần trước nét xa, nền nhỏ trước nền lớn', () => {
    const shapes = {
      vungLon: box(-1000, -1000, 3000),
      vungNho: box(-20, -20, 100),
      duongXa: line(0, 3, 100, 3),
      duongGan: line(0, 1, 100, 1),
      ngoai: line(0, 50, 100, 50),
    };
    const order = Object.entries(shapes)
      .map(([name, shape]) => ({ name, ...hit(shape, 10, 0) }))
      .filter((item) => isPicked(item, 4))
      .sort((a, b) => comparePicks(a, b, 4))
      .map((item) => item.name);
    expect(order).toEqual(['duongGan', 'duongXa', 'vungNho', 'vungLon']);
  });

  it('viền của vùng lớn thắng nền của vùng nhỏ', () => {
    const big = hit(box(0, 0, 1000), 1, 500);
    const small = hit(box(-50, 450, 100), 1, 500);
    expect(comparePicks(big, small, 4)).toBeLessThan(0);
  });
});
