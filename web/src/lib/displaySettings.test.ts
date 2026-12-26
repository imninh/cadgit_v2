import {beforeEach, describe, expect, it} from 'vitest';

import {
  DISPLAY_PALETTE,
  EMPTY_DISPLAY,
  countByType,
  displayStorageKey,
  effectiveLayerColor,
  hasCustomization,
  isFeatureShown,
  isLayerCustomized,
  layerOpacity,
  loadDisplaySettings,
  parseDisplaySettings,
  resetAllDisplay,
  resetLayerDisplay,
  saveDisplaySettings,
  setLayerDisplay,
  setTypeHidden,
} from './displaySettings';
import {layerDisplayColor} from './layerColor';

const COLOR = DISPLAY_PALETTE[3] as string;
const light = {dark: false, background: '#ffffff'};

beforeEach(() => {
  window.localStorage.clear();
});

describe('lưu, đọc, đặt lại', () => {
  it('khóa lưu theo từng kho', () => {
    expect(displayStorageKey('mo-than-a', 'hien-trang')).toBe('cadgit.display.mo-than-a/hien-trang');
  });

  it('lưu rồi đọc lại đúng, kho khác không thấy', () => {
    let settings = setLayerDisplay(EMPTY_DISPLAY, 'NHA', {color: COLOR, opacity: 40, hideText: true});
    settings = setTypeHidden(settings, 'Line', true);
    saveDisplaySettings('a', 'r', settings);
    expect(loadDisplaySettings('a', 'r')).toEqual(settings);
    expect(loadDisplaySettings('a', 'khac')).toEqual(EMPTY_DISPLAY);
  });

  it('về mặc định hết thì xóa khóa, không lưu bản rỗng', () => {
    saveDisplaySettings('a', 'r', setLayerDisplay(EMPTY_DISPLAY, 'NHA', {opacity: 10}));
    expect(window.localStorage.getItem(displayStorageKey('a', 'r'))).not.toBeNull();
    saveDisplaySettings('a', 'r', resetAllDisplay());
    expect(window.localStorage.getItem(displayStorageKey('a', 'r'))).toBeNull();
  });

  it('giá trị bằng mặc định không làm layer bị coi là tùy chỉnh', () => {
    const settings = setLayerDisplay(EMPTY_DISPLAY, 'NHA', {opacity: 100, hideText: false});
    expect(isLayerCustomized(settings, 'NHA')).toBe(false);
    expect(hasCustomization(settings)).toBe(false);
  });

  it('đổi một trường rồi trả lại mặc định thì layer rời danh sách', () => {
    let settings = setLayerDisplay(EMPTY_DISPLAY, 'NHA', {color: COLOR});
    expect(isLayerCustomized(settings, 'NHA')).toBe(true);
    settings = setLayerDisplay(settings, 'NHA', {color: null});
    expect(isLayerCustomized(settings, 'NHA')).toBe(false);
  });

  it('đặt lại một layer không đụng layer khác hay kiểu hình', () => {
    let settings = setLayerDisplay(EMPTY_DISPLAY, 'NHA', {opacity: 30});
    settings = setLayerDisplay(settings, 'DUONG', {hideText: true});
    settings = setTypeHidden(settings, 'Circle', true);
    const after = resetLayerDisplay(settings, 'NHA');
    expect(isLayerCustomized(after, 'NHA')).toBe(false);
    expect(isLayerCustomized(after, 'DUONG')).toBe(true);
    expect(after.hiddenTypes).toEqual(['Circle']);
  });

  it('đặt lại cả kho xóa mọi thứ', () => {
    expect(hasCustomization(resetAllDisplay())).toBe(false);
  });

  it('dữ liệu hỏng hay lạ bị bỏ, không ném lỗi', () => {
    expect(parseDisplaySettings('{khong phai json')).toEqual(EMPTY_DISPLAY);
    expect(parseDisplaySettings('[1,2]')).toEqual(EMPTY_DISPLAY);
    const parsed = parseDisplaySettings(
      JSON.stringify({
        layers: {A: {color: '#123456', opacity: 500}, B: {color: COLOR, opacity: 50}, C: 7},
        hiddenTypes: ['Line', 5, '', 'Line'],
      }),
    );
    // màu ngoài bảng màu bị bỏ; độ đục kẹp trong 0..100
    expect(parsed.layers.A).toBeUndefined();
    expect(parsed.layers.B).toEqual({color: COLOR, opacity: 50});
    expect(parsed.layers.C).toBeUndefined();
    expect(parsed.hiddenTypes).toEqual(['Line']);
  });
});

describe('áp dụng', () => {
  it('màu tùy chỉnh thay màu AutoCAD, bỏ đi thì trả lại đúng màu AutoCAD', () => {
    const layer = {key: 'NHA', props: {color: 'aci:1'}};
    const base = layerDisplayColor(layer, light);
    const custom = setLayerDisplay(EMPTY_DISPLAY, 'NHA', {color: COLOR});
    expect(effectiveLayerColor(layer, custom, light)).not.toBe(base);
    expect(effectiveLayerColor(layer, resetLayerDisplay(custom, 'NHA'), light)).toBe(base);
  });

  it('độ đục mặc định là 1, đổi thì theo phần trăm', () => {
    expect(layerOpacity(EMPTY_DISPLAY, 'NHA')).toBe(1);
    expect(layerOpacity(setLayerDisplay(EMPTY_DISPLAY, 'NHA', {opacity: 25}), 'NHA')).toBe(0.25);
    expect(layerOpacity(setLayerDisplay(EMPTY_DISPLAY, 'NHA', {opacity: 0}), 'NHA')).toBe(0);
  });

  it('chữ chỉ tắt cho Text và MText của đúng layer đó', () => {
    const settings = setLayerDisplay(EMPTY_DISPLAY, 'NHA', {hideText: true});
    expect(isFeatureShown(settings, 'NHA', 'Text')).toBe(false);
    expect(isFeatureShown(settings, 'NHA', 'MText')).toBe(false);
    expect(isFeatureShown(settings, 'NHA', 'Line')).toBe(true);
    expect(isFeatureShown(settings, 'DUONG', 'Text')).toBe(true);
  });
});

describe('lọc theo kiểu hình', () => {
  const rows = [
    {entityType: 'Line'},
    {entityType: 'Line'},
    {entityType: 'Circle'},
    {entityType: 'Text'},
    {entityType: 'Line'},
    {entityType: 'Arc'},
  ];

  it('đếm đúng, nhiều trước, hòa thì theo tên', () => {
    expect(countByType(rows)).toEqual([
      {type: 'Line', count: 3},
      {type: 'Arc', count: 1},
      {type: 'Circle', count: 1},
      {type: 'Text', count: 1},
    ]);
  });

  it('ẩn kiểu ở mọi layer, bật lại thì hiện', () => {
    let settings = setTypeHidden(EMPTY_DISPLAY, 'Circle', true);
    expect(isFeatureShown(settings, 'NHA', 'Circle')).toBe(false);
    expect(isFeatureShown(settings, 'DUONG', 'Circle')).toBe(false);
    expect(isFeatureShown(settings, 'NHA', 'Line')).toBe(true);
    settings = setTypeHidden(settings, 'Circle', false);
    expect(isFeatureShown(settings, 'NHA', 'Circle')).toBe(true);
  });

  it('ẩn hai lần không nhân đôi', () => {
    const once = setTypeHidden(EMPTY_DISPLAY, 'Arc', true);
    expect(setTypeHidden(once, 'Arc', true).hiddenTypes).toEqual(['Arc']);
  });
});
