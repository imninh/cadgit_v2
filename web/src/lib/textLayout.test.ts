import {fromLonLat} from 'ol/proj';
import RenderFeature from 'ol/render/Feature';
import {describe, expect, it} from 'vitest';

import {textContentOf, textsInTiles} from './textLayer';
import {MIN_TEXT_PIXELS, layoutTexts, mapUnitsPerDrawingUnit, textAt, type TextItem, type TextView} from './textLayout';
import {modelTileGrid} from './tileMode';
import {isOnStroke} from './tilePick';

/** Mỗi ký tự rộng bằng nửa chiều cao chữ hoa. */
const measure = (line: string) => line.length / 2;

function view(resolution: number, rotation = 0): TextView {
  return {width: 800, height: 600, resolution, rotation, toPixel: (x, y) => [x / resolution, 600 - y / resolution]};
}

function item(oid: string, x: number, y: number, overrides: Partial<TextItem> = {}): TextItem {
  return {oid, x, y, text: 'abcd', height: 10, rotation: 0, anchor: 'left-baseline', color: '#000000', opacity: 1, ...overrides};
}

const oids = (list: ReadonlyArray<{readonly item: TextItem}>) => list.map(entry => entry.item.oid).sort();

describe('xếp chữ', () => {
  it('chiều cao theo mức phóng; dưới ngưỡng, rỗng hoặc thiếu chiều cao thì là chấm', () => {
    const items = [item('a', 100, 100), item('rong', 300, 300, {text: ' \n '}), item('thieu', 400, 400, {height: 0})];
    const near = layoutTexts(items, view(0.5), null, measure);
    expect(near.labels.map(label => [label.item.oid, label.size])).toEqual([['a', 20]]);
    expect(oids(near.dots)).toEqual(['rong', 'thieu']);
    expect(layoutTexts(items, view(10 / MIN_TEXT_PIXELS), null, measure).labels).toHaveLength(1);
    const far = layoutTexts(items, view(10 / MIN_TEXT_PIXELS + 0.01), null, measure);
    expect(far.labels).toHaveLength(0);
    expect(oids(far.dots)).toEqual(['a', 'rong', 'thieu']);
  });

  it('điểm neo: hộp chữ nằm đúng phía của điểm', () => {
    const box = (anchor: string, text = 'abcd') => {
      const [label] = layoutTexts([item('a', 100, 100, {anchor, text})], view(1), null, measure).labels;
      return [label?.left, label?.right, label?.top, label?.bottom].map(value => Math.round((value ?? NaN) * 10) / 10);
    };
    // Chữ rộng 20, cao 10; trục y hướng xuống.
    expect(box('left-baseline')).toEqual([0, 20, -10, 0]);
    expect(box('center-middle')).toEqual([-10, 10, -5, 5]);
    expect(box('right-top')).toEqual([-20, 0, 0, 10]);
    expect(box('left-bottom')).toEqual([0, 20, -13, -3]);
    // Hai dòng cách nhau 5/3 chiều cao; neo dưới thì dòng cuối nằm ở dưới.
    expect(box('left-top', 'abcd\nab')).toEqual([0, 20, 0, 26.7]);
    expect(box('center-middle', 'abcd\nab')).toEqual([-10, 10, -13.3, 13.3]);
    expect(box('left-bottom', 'abcd\nab')).toEqual([0, 20, -29.7, -3]);
  });

  it('góc: ngược chiều kim đồng hồ trong bản vẽ, cộng góc của vị trí địa lý và của khung nhìn', () => {
    const angle = (viewRotation: number, placement: Parameters<typeof layoutTexts>[2]) =>
      layoutTexts([item('a', 0, 0, {rotation: 30})], view(1, viewRotation), placement, measure).labels[0]?.angle;
    expect(angle(0, null)).toBeCloseTo(-Math.PI / 6);
    expect(angle(0, {scale: 1, rotationDeg: 60})).toBeCloseTo(-Math.PI / 2);
    expect(angle(Math.PI / 6, null)).toBeCloseTo(0);
  });

  it('bản đồ nền: chiều cao nhân tỉ lệ của kho và độ giãn của EPSG:3857', () => {
    expect(mapUnitsPerDrawingUnit(null, 1e6)).toBe(1);
    for (const latitude of [0, 21, 60]) {
      const y = fromLonLat([105.8, latitude])[1] ?? NaN;
      expect(mapUnitsPerDrawingUnit({scale: 0.001, rotationDeg: 0}, y)).toBeCloseTo(0.001 / Math.cos((latitude * Math.PI) / 180), 9);
    }
  });

  it('chữ chồng nhau: chữ to thắng, bằng nhau thì theo oid; chữ bị bỏ thành chấm; không phụ thuộc thứ tự', () => {
    const items = [item('b', 100, 100), item('a', 105, 102), item('to', 300, 100, {height: 30}), item('nho', 310, 105), item('xa', 100, 300)];
    for (const order of [items, [...items].reverse()]) {
      const layout = layoutTexts(order, view(1), null, measure);
      expect(oids(layout.labels)).toEqual(['a', 'to', 'xa']);
      expect(oids(layout.dots)).toEqual(['b', 'nho']);
    }
  });

  it('chữ xoay chỉ tính phần thật sự chồng nhau, không tính hộp bao', () => {
    const long = 'x'.repeat(40);
    const slanted = item('cheo', 100, 100, {text: long, rotation: 45});
    // Nằm trong hộp bao của chữ chéo nhưng không chạm nó.
    expect(layoutTexts([slanted, item('goc', 200, 110)], view(1), null, measure).dots).toHaveLength(0);
    expect(oids(layoutTexts([slanted, item('tren', 160, 165)], view(1), null, measure).dots)).toEqual(['tren']);
  });

  it('tìm chữ dưới con trỏ theo hộp đã xoay', () => {
    const {labels} = layoutTexts([item('dung', 100, 100, {rotation: 90})], view(1), null, measure);
    // Xoay 90 độ: chữ chạy lên trên, bên trái điểm neo (100, 500) trên màn hình.
    expect(textAt(labels, [95, 490])?.oid).toBe('dung');
    expect(textAt(labels, [110, 495])).toBeNull();
  });
});

describe('chữ từ các ô vector', () => {
  const grid = modelTileGrid();
  // Mức 12: ô cạnh 256 đơn vị; ô OpenLayers (0, -1) phủ x và y từ 0 tới 256.
  const extent = [10, 10, 500, 250];
  const point = (oid: string, x: number, y: number) => ({oid, x, y});
  const read = (tiles: Record<string, ReturnType<typeof point>[]>) =>
    textsInTiles(new Map(Object.entries(tiles)), grid, 12, extent).map(text => text.oid).sort();

  it('mỗi object một lần dù nằm ở vùng đệm của ô bên cạnh', () => {
    expect(read({'12/0/-1': [point('a', 255, 50), point('b', 258, 50)], '12/1/-1': [point('a', 255, 50), point('b', 258, 50)]})).toEqual(['a', 'b']);
  });

  it('ô chưa tải thì lấy từ ô thô hơn, rồi ô mịn hơn; ô trống đã tải thì không lấy', () => {
    const coarse = {'11/0/-1': [point('a', 100, 50), point('b', 300, 50)]};
    expect(read(coarse)).toEqual(['a', 'b']);
    expect(read({...coarse, '12/0/-1': []})).toEqual(['b']);
    expect(read({'13/0/-1': [point('c', 20, 20)], '13/2/-1': [point('d', 260, 20)]})).toEqual(['c', 'd']);
  });

  it('thiếu thuộc tính thì có giá trị mặc định, neo trái theo đường cơ sở', () => {
    expect(textContentOf({text: 'A', height: 2, rotation: 5, anchor: 'right-top'})).toEqual({text: 'A', height: 2, rotation: 5, anchor: 'right-top'});
    expect(textContentOf({})).toEqual({text: '', height: 0, rotation: 0, anchor: 'left-baseline'});
  });

  it('phân biệt sát nét với chỉ trúng nền, để mặt chữ được chọn trước nền', () => {
    const square = new RenderFeature('Polygon', [0, 0, 100, 0, 100, 100, 0, 100, 0, 0], [10], 2, {}, undefined);
    expect(isOnStroke(square, [50, 50], 4)).toBe(false);
    expect(isOnStroke(square, [50, 3], 4)).toBe(true);
  });
});
