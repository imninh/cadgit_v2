import RenderFeature from 'ol/render/Feature';
import {describe, expect, it} from 'vitest';

import {pickInTile} from './lib/tilePick';

const box = (oid: string, x: number, y: number, size: number) =>
  new RenderFeature('Polygon', [x, y, x + size, y, x + size, y + size, x, y + size, x, y], [10], 2, {oid}, undefined);
const line = (oid: string, ...flat: number[]) => new RenderFeature('LineString', flat, [flat.length], 2, {oid}, undefined);
const point = (oid: string, x: number, y: number) => new RenderFeature('Point', [x, y], [2], 2, {oid}, undefined);

// Thứ tự của máy chủ: vùng lớn trước, nhỏ sau, rồi hình hở. `lon` đã bị cắt theo ô nên trông nhỏ hơn `vua`.
const TILE = [box('lon', -1, -1, 60), box('vua', 0, 0, 100), box('nho', 20, 20, 20), line('duong', 0, 30, 100, 30), point('chu', 70, 70)];
const pick = (x: number, y: number, accept: (feature: RenderFeature) => boolean = () => true) =>
  pickInTile(TILE, [x, y], 4, accept)?.get('oid') ?? null;

describe('chọn object trong ô vector', () => {
  it('đường gần con trỏ thắng nền của mọi vùng', () => {
    expect(pick(50, 32)).toBe('duong');
    expect(pick(30, 32)).toBe('duong');
  });

  it('chỉ trúng nền: vùng nhỏ nhất, theo thứ tự của máy chủ chứ không theo phần đã cắt', () => {
    expect(pick(30, 25)).toBe('nho');
    expect(pick(10, 10)).toBe('vua');
  });

  it('điểm (Point, Text) chọn được trong dung sai', () => {
    expect(pick(72, 71)).toBe('chu');
    expect(pick(80, 80)).toBe('vua');
  });

  it('bỏ object đang ẩn; ngoài mọi hình thì null', () => {
    expect(pick(30, 25, feature => feature.get('oid') !== 'nho')).toBe('vua');
    expect(pick(500, 500)).toBeNull();
  });
});
