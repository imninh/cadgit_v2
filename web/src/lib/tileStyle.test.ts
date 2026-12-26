import type {Circle} from 'ol/style';
import {describe, expect, it} from 'vitest';

import {POLYGON_FILL_ALPHA} from '../../../core-ts/src/displayStyle';
import {POINT_RADIUS} from './featureStyle';
import {EMPTY_DISPLAY, type DisplaySettings} from './displaySettings';
import {
  DEFAULT_STROKE_WIDTH,
  lineweightToWidth,
  tileFeatureStyle,
  tileObjectColor,
  tileStyleKey,
  type TileStyleInput,
} from './tileStyle';

const LIGHT = {dark: false, getVar: () => null};

function input(overrides: Partial<TileStyleInput> & {props?: TileStyleInput['props']}): TileStyleInput {
  return {
    props: {layer: 'A'},
    polygon: false,
    layerColor: '#1f6feb',
    layerColorCustomized: false,
    layerLinetype: 'continuous',
    display: EMPTY_DISPLAY,
    color: LIGHT,
    zIndex: 0,
    ...overrides,
  };
}

describe('lineweightToWidth', () => {
  it('chỉ lw:N đổi nét, giới hạn 1 đến 5 px', () => {
    expect(lineweightToWidth(undefined)).toBe(DEFAULT_STROKE_WIDTH);
    expect(lineweightToWidth('default')).toBe(DEFAULT_STROKE_WIDTH);
    expect(lineweightToWidth('byblock')).toBe(DEFAULT_STROKE_WIDTH);
    expect(lineweightToWidth('lw:abc')).toBe(DEFAULT_STROKE_WIDTH);
    expect(lineweightToWidth('lw:0')).toBe(1);
    expect(lineweightToWidth('lw:50')).toBe(2);
    expect(lineweightToWidth('lw:100')).toBe(3);
    expect(lineweightToWidth('lw:211')).toBe(5);
  });
});

describe('tileObjectColor', () => {
  it('object bylayer (không có thuộc tính màu) dùng màu layer', () => {
    expect(tileObjectColor(input({}))).toBe('#1f6feb');
  });

  it('màu riêng rgb và aci được dùng thay màu layer', () => {
    expect(tileObjectColor(input({props: {layer: 'A', color: 'rgb:255,128,0'}})).toLowerCase()).not.toBe('#1f6feb');
    expect(tileObjectColor(input({props: {layer: 'A', color: 'rgb:200,0,0'}})).toLowerCase()).toBe('#c80000');
    expect(tileObjectColor(input({props: {layer: 'A', color: 'aci:1'}})).toLowerCase()).toMatch(/^#/);
    expect(tileObjectColor(input({props: {layer: 'A', color: 'aci:1'}}))).not.toBe('#1f6feb');
  });

  it('byblock hoặc giá trị lạ rơi về màu layer', () => {
    expect(tileObjectColor(input({props: {layer: 'A', color: 'byblock'}}))).toBe('#1f6feb');
    expect(tileObjectColor(input({props: {layer: 'A', color: 'xyz'}}))).toBe('#1f6feb');
  });

  it('người xem đã chọn màu cho layer thì thắng màu riêng của object', () => {
    const custom: DisplaySettings = {layers: {A: {color: '#d1242f'}}, hiddenTypes: []} as DisplaySettings;
    expect(
      tileObjectColor(
        input({props: {layer: 'A', color: 'rgb:200,0,0'}, layerColor: '#d1242f', layerColorCustomized: true, display: custom}),
      ),
    ).toBe('#d1242f');
  });
});

describe('tileFeatureStyle', () => {
  it('dùng kiểu nét và độ dày riêng của object', () => {
    const [style] = tileFeatureStyle(input({props: {layer: 'A', linetype: 'dashed', lineweight: 'lw:100'}}));
    const stroke = style?.getStroke();
    expect(stroke?.getLineDash()).toEqual([8, 5]);
    expect(stroke?.getWidth()).toBe(3);
  });

  it('không có thuộc tính: kiểu nét của layer và nét mặc định', () => {
    const [plain] = tileFeatureStyle(input({layerLinetype: 'dashed'}));
    expect(plain?.getStroke()?.getLineDash()).toEqual([8, 5]);
    expect(plain?.getStroke()?.getWidth()).toBe(DEFAULT_STROKE_WIDTH);
    const [solid] = tileFeatureStyle(input({props: {layer: 'A', linetype: 'continuous'}, layerLinetype: 'dashed'}));
    expect(solid?.getStroke()?.getLineDash()).toBeFalsy();
  });

  it('màu riêng vào nét; vùng kín tô nhạt cùng màu; độ đục layer áp dụng', () => {
    const display = {layers: {A: {opacity: 50}}, hiddenTypes: []} as unknown as DisplaySettings;
    const [fill, stroke] = tileFeatureStyle(input({props: {layer: 'A', color: 'rgb:200,0,0'}, polygon: true, display}));
    expect(stroke?.getStroke()?.getColor()).toEqual([200, 0, 0, 0.5]);
    expect(fill?.getFill()?.getColor()).toEqual([200, 0, 0, POLYGON_FILL_ALPHA * 0.5]);
  });

  it('nền nằm dưới nét của mọi label; điểm và chữ có dấu chấm', () => {
    const [fill, stroke] = tileFeatureStyle(input({polygon: true, zIndex: 0}));
    expect(fill?.getStroke()).toBeNull();
    expect(stroke?.getFill()).toBeNull();
    expect(fill?.getZIndex()).toBeLessThan(stroke?.getZIndex() ?? 0);
    const dot = tileFeatureStyle(input({}));
    expect(dot).toHaveLength(1);
    expect((dot[0]?.getImage() as Circle).getRadius()).toBe(POINT_RADIUS);
  });
});

describe('tileStyleKey', () => {
  it('khác nhau khi màu, nét hoặc dày khác nhau', () => {
    const keys = new Set([
      tileStyleKey({layer: 'A'}, false),
      tileStyleKey({layer: 'A', color: 'aci:1'}, false),
      tileStyleKey({layer: 'A', linetype: 'dashed'}, false),
      tileStyleKey({layer: 'A', lineweight: 'lw:25'}, false),
      tileStyleKey({layer: 'A'}, true),
      tileStyleKey({layer: 'B'}, false),
    ]);
    expect(keys.size).toBe(6);
  });
});
