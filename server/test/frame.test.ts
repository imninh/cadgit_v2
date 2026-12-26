/** Khung hình của ảnh thu nhỏ. Dữ liệu fixture tự dựng. */

import { describe, expect, it } from 'vitest';

import { thumbnailFrame, type Frame } from '../src/read/raster/frame.js';

type Box = readonly [minX: number, minY: number, maxX: number, maxY: number];

const frameOf = (boxes: readonly Box[]): Frame => thumbnailFrame(Float64Array.from(boxes.flat())) as Frame;
/** Lưới 10 × 10 nhà, rộng 0…95 mỗi chiều. */
const town: Box[] = Array.from({ length: 100 }, (_, i) => {
  const x = (i % 10) * 10;
  const y = Math.floor(i / 10) * 10;
  return [x, y, x + 5, y + 5];
});

function expectCovers(frame: Frame, [minX, minY, maxX, maxY]: Box): void {
  expect(frame.left).toBeLessThan(minX);
  expect(frame.left + frame.span).toBeGreaterThan(maxX);
  expect(frame.top).toBeGreaterThan(maxY);
  expect(frame.top - frame.span).toBeLessThan(minY);
}

describe('khung ảnh thu nhỏ', () => {
  it('không có hình thì không có khung', () => {
    expect(thumbnailFrame(new Float64Array(0))).toBeNull();
  });

  it('ôm cả bản vẽ, đúng tâm, lề nhỏ', () => {
    const frame = frameOf(town);
    expectCovers(frame, [0, 0, 95, 95]);
    expect(frame.span).toBeCloseTo(95 * 1.08, 6);
    expect(frame.left + frame.span / 2).toBeCloseTo(47.5, 6);
    expect(frame.top - frame.span / 2).toBeCloseTo(47.5, 6);
  });

  it('bỏ vài object nằm rất xa, ở phía nào cũng vậy', () => {
    const plain = frameOf(town);
    expect(frameOf([...town, [1e6, 1e6, 1e6, 1e6], [-5e5, 20, -5e5 + 3, 23], [40, -9e6, 41, -9e6]])).toEqual(plain);
  });

  it('object hơi lệch ra ngoài vẫn được giữ', () => {
    expectCovers(frameOf([...town, [180, 40, 185, 45]]), [0, 0, 185, 95]);
  });

  it('một nét dài vươn ra xa không kéo khung đi theo', () => {
    const frame = frameOf([...town, [-1e6, 50, 1e6, 50]]);
    expectCovers(frame, [0, 0, 95, 95]);
    expect(frame.span).toBeLessThan(1000);
  });

  it('ba object trở xuống thì không bỏ object nào', () => {
    const far: Box[] = [[0, 0, 1, 1], [2, 0, 3, 1], [1000, 0, 1001, 1]];
    expectCovers(frameOf(far), [0, 0, 1001, 1]);
  });

  it('một điểm: khung rộng hơn 0, điểm ở giữa, kể cả ở tọa độ lớn', () => {
    for (const [x, y] of [[0, 0], [587_000.123, 2_325_000.456]] as const) {
      const frame = frameOf([[x, y, x, y]]);
      expect(frame.span).toBeGreaterThanOrEqual(1);
      expect(frame.left + frame.span / 2).toBeCloseTo(x, 6);
      expect(frame.top - frame.span / 2).toBeCloseTo(y, 6);
    }
  });

  it('một đoạn thẳng ngang hay đứng: vừa khung, nằm giữa', () => {
    const horizontal = frameOf([[100, 50, 300, 50]]);
    expect(horizontal.span).toBeCloseTo(200 / 0.7, 6);
    expect(horizontal.top - horizontal.span / 2).toBeCloseTo(50, 6);
    const vertical = frameOf([[100, 0, 100, 400]]);
    expect(vertical.span).toBeCloseTo(400 / 0.45, 6);
    expect(vertical.left + vertical.span / 2).toBeCloseTo(100, 6);
  });

  it('bản vẽ ít object không dính mép, kể cả sau khi cắt còn 16:10 quanh tâm', () => {
    for (const second of [[10, 0], [0, 10], [10, 10]] as const) {
      const frame = frameOf([[0, 0, 0, 0], [second[0], second[1], second[0], second[1]]]);
      const x = Math.abs((0 - frame.left) / frame.span);
      const y = Math.abs((frame.top - second[1]) / frame.span);
      expect(x).toBeGreaterThan(0.12);
      // Phần thấy được sau khi cắt: từ 0,1875 đến 0,8125 chiều cao.
      expect(y).toBeGreaterThan(0.1875 + 0.05);
    }
  });

  it('phần lớn là điểm trùng nhau thì vẫn thấy các object còn lại', () => {
    const stacked: Box[] = Array.from({ length: 90 }, () => [10, 10, 10, 10]);
    expectCovers(frameOf([...stacked, ...town.slice(0, 10)]), [0, 0, 95, 10]);
  });

  it('bản vẽ hình chữ thập gồm object nhỏ không bị cắt hai đầu', () => {
    const cross: Box[] = Array.from({ length: 200 }, (_, i) => {
      const d = i - 99.5;
      return i % 2 === 0 ? [d, 0, d, 0] : [0, d, 0, d];
    });
    expectCovers(frameOf(cross), [-99.5, -98.5, 98.5, 99.5]);
  });

  it('bản vẽ nhỏ có một object lạc ở gốc tọa độ', () => {
    const small = town.slice(0, 8).map(([a, b, c, d]): Box => [a + 5e5, b + 2e6, c + 5e5, d + 2e6]);
    expect(frameOf([...small, [0, 0, 1, 1]])).toEqual(frameOf(small));
  });

  it('hình đồng tâm không bị cắt', () => {
    const rings: Box[] = [1, 2, 3, 4, 5].map((r) => [-r, -r, r, r]);
    expectCovers(frameOf(rings), [-5, -5, 5, 5]);
  });
});
