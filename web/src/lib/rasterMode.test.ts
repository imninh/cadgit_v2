import {createXYZ} from 'ol/tilegrid';
import {fromLonLat} from 'ol/proj';
import {describe, expect, it} from 'vitest';

import {EMPTY_DISPLAY, setLayerDisplay, setTypeHidden, DISPLAY_PALETTE} from './displaySettings';
import {
  identifyQuery,
  layersParam,
  rasterPresentation,
  switchResolution,
  visibleLayerKeys,
} from './rasterMode';
import {modelTileGrid} from './tileMode';

describe('mức chuyển từ ảnh sang vector', () => {
  it.each([
    ['model', modelTileGrid()],
    ['EPSG:3857', createXYZ({maxZoom: 24, tileSize: 512})],
  ])('lưới %s: từ vectorMinZoom là vector, xa hơn là ảnh', (_name, grid) => {
    const at = switchResolution(grid, 9) as number;
    // OpenLayers hiện lớp vector khi độ phân giải < at, lớp ảnh khi >= at.
    expect(grid.getResolution(9)).toBeLessThan(at);
    expect(grid.getResolution(8)).toBeGreaterThan(at);
    // Nguồn ô vector (zDirection = 1) không bao giờ xin ô thô hơn mức 9 khi lớp vector hiện.
    expect(grid.getZForResolution(grid.getResolution(9), 1)).toBe(9);
    expect(grid.getZForResolution(at * 1.01, 1)).toBe(8);
  });

  it('null: không có lớp ảnh; mức quá sâu thì dừng ở mức cuối của lưới', () => {
    expect(switchResolution(modelTileGrid(), null)).toBeNull();
    expect(switchResolution(modelTileGrid(), 24)).toBeCloseTo(modelTileGrid().getResolution(24), 8);
  });
});

describe('tùy chỉnh hiển thị và ảnh', () => {
  const color = DISPLAY_PALETTE[0] as string;
  const keys = ['NHA', 'DUONG'];

  it('mặc định dùng ảnh; màu riêng hay ẩn kiểu hình thì phải dùng vector', () => {
    expect(rasterPresentation(EMPTY_DISPLAY, keys)).toEqual({usable: true, opacity: 1});
    expect(rasterPresentation(setLayerDisplay(EMPTY_DISPLAY, 'NHA', {color}), keys).usable).toBe(false);
    expect(rasterPresentation(setTypeHidden(EMPTY_DISPLAY, 'Line', true), keys).usable).toBe(false);
  });

  it('độ đục khác nhau giữa các label: vector; giống nhau ở mọi label đang hiện: áp cho cả lớp ảnh', () => {
    const one = setLayerDisplay(EMPTY_DISPLAY, 'NHA', {opacity: 40});
    expect(rasterPresentation(one, keys).usable).toBe(false);
    expect(rasterPresentation(one, ['NHA'])).toEqual({usable: true, opacity: 0.4});
    expect(rasterPresentation(setLayerDisplay(one, 'DUONG', {opacity: 40}), keys)).toEqual({usable: true, opacity: 0.4});
  });

  it('label đang tắt không buộc bỏ ảnh; ẩn chữ thì phải dùng vector vì ảnh có chấm của chữ', () => {
    expect(rasterPresentation(setLayerDisplay(EMPTY_DISPLAY, 'NHA', {color}), ['DUONG']).usable).toBe(true);
    expect(rasterPresentation(setLayerDisplay(EMPTY_DISPLAY, 'NHA', {hideText: true}), keys).usable).toBe(false);
    expect(rasterPresentation(setLayerDisplay(EMPTY_DISPLAY, 'NHA', {hideText: true}), ['DUONG']).usable).toBe(true);
    expect(rasterPresentation(setTypeHidden(EMPTY_DISPLAY, 'Text', true), keys).usable).toBe(false);
  });
});

describe('tham số gửi máy chủ', () => {
  it('layers: thứ tự ổn định; đủ mọi label thì bỏ trống', () => {
    const layers = [{key: 'NHA'}, {key: 'DUONG'}, {key: 'CAY'}];
    expect(layersParam(layers, visibleLayerKeys(layers, new Set(['NHA', 'DUONG', 'CAY'])))).toBeUndefined();
    expect(layersParam(layers, visibleLayerKeys(layers, new Set(['NHA', 'CAY', 'LA'])))).toBe('CAY,NHA');
  });

  it('identify: 4 điểm ảnh đổi ra đơn vị bản vẽ, hoặc ra độ khi có bản đồ nền', () => {
    expect(identifyQuery([10, 20], 2.5, 'model')).toEqual({x: 10, y: 20, tolerance: 10, crs: undefined});
    const geographic = identifyQuery(fromLonLat([105.85, 21.03]), 10, 'EPSG:3857');
    expect(geographic.x).toBeCloseTo(105.85, 9);
    expect(geographic.y).toBeCloseTo(21.03, 9);
    expect(geographic.tolerance).toBeCloseTo(40 / 111319.49, 8);
    expect(geographic.crs).toBe('EPSG:4326');
  });
});
