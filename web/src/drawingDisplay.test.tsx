import {screen, waitFor, fireEvent, within} from '@testing-library/react';
import {beforeAll, beforeEach, describe, expect, it, vi} from 'vitest';

vi.mock('@primer/live-region-element', () => ({
  announce: vi.fn(() => ({cancel: () => {}})),
  announceFromElement: vi.fn(() => ({cancel: () => {}})),
  getLiveRegionContainer: vi.fn(() => document.body),
}));

import type {Repo} from './api/client';
import {DrawingTab} from './components/DrawingTab';
import {DISPLAY_PALETTE, displayStorageKey} from './lib/displaySettings';
import {mockFetch, renderWithProviders, user} from './testing';

const OWNER = {id: 1, login: 'mo-than-a', kind: 'user', isSiteAdmin: false};
const REPO = {
  id: 1,
  owner: OWNER,
  name: 'hien-trang',
  fullName: 'mo-than-a/hien-trang',
  visibility: 'public',
  defaultBranch: 'refs/heads/main',
  units: 'mm',
  description: '',
  myPermission: 'maintain',
} as unknown as Repo;
const KEY = displayStorageKey('mo-than-a', 'hien-trang');
const COLOR = DISPLAY_PALETTE[4] as string;

// Fixture tự dựng: layer NHA có Line, Circle, Text; layer DUONG có Line.
const feature = (oid: string, layer: string, type: string, x: number) => ({
  type: 'Feature',
  geometry:
    type === 'Text'
      ? {type: 'Point', coordinates: [x, 5]}
      : {type: 'LineString', coordinates: [[x, 0], [x + 10, 10]]},
  properties: {oid, layer, type},
});
const FEATURES = [
  feature('o1', 'NHA', 'Line', 0),
  feature('o2', 'NHA', 'Circle', 20),
  feature('o3', 'NHA', 'Text', 40),
  feature('o4', 'DUONG', 'Line', 60),
];
const branchEntry = {
  name: 'refs/heads/main',
  isDefault: true,
  commit: {hash: 'a'.repeat(64), message: 'init', author: {id: 1, name: 'a', login: 'a'}, time: '2026-11-01T00:00:00Z'},
};

function setup(features: unknown[] = FEATURES) {
  mockFetch([
    {match: url => url.endsWith('/api/v1/me'), status: 200, body: {id: 1, login: 'a', kind: 'user', isSiteAdmin: false}},
    {match: url => url.endsWith('/repos/mo-than-a/hien-trang/branches'), status: 200, body: [branchEntry]},
    {
      match: url => url.includes('/layers'),
      status: 200,
      body: [
        {key: 'NHA', name: 'Nhà', props: {color: 'aci:1'}, objectCount: 3},
        {key: 'DUONG', name: 'Đường', props: {color: 'aci:3'}, objectCount: 1},
      ],
    },
    {match: url => url.includes('/stats'), status: 200, body: {objectCount: 4, layerCount: 2, commitCount: 0, objectTypes: [], contributors: []}},
    {match: url => url.includes('/features'), status: 200, body: {type: 'FeatureCollection', features}},
    {match: url => url.includes('/subscriptions'), status: 200, body: {items: []}},
  ]);
  return renderWithProviders(
    <DrawingTab owner="mo-than-a" repo={REPO} branchParam={null} defaultBranch="refs/heads/main" myPermission="maintain" />,
    '/mo-than-a/hien-trang',
  );
}

function olMapOf(element: Element): any {
  const key = Object.keys(element).find(k => k.startsWith('__reactFiber'));
  if (key === undefined) throw new Error('khong co fiber');
  let fiber = (element as unknown as Record<string, any>)[key];
  for (let depth = 0; fiber && depth < 80; depth++, fiber = fiber.return) {
    let hook = fiber.memoizedState;
    for (let guard = 0; hook && guard < 50; guard++, hook = hook.next) {
      const value = hook.memoizedState;
      if (value && typeof value === 'object' && value.current && typeof value.current.getView === 'function') {
        return value.current;
      }
    }
  }
  throw new Error('khong tim thay OpenLayers map');
}

async function mapReady(layerCount = 2): Promise<any> {
  let map: any = null;
  await waitFor(() => {
    const el = document.querySelector('.cadgit-map');
    if (el === null) throw new Error('chua co map');
    map = olMapOf(el);
    expect(map.getLayers().getArray().length).toBe(layerCount);
  });
  return map;
}

function layerOf(map: any, key: string): any {
  return map.getLayers().getArray().find((layer: any) => layer.get('cadgitLayer') === key);
}

/** Oid các chữ đang được vẽ (Text, MText do `TextLayer` vẽ, không qua style của label). */
function textsOf(map: any): string[] {
  return [...map.get('cadgitTexts').provider([-Infinity, -Infinity, Infinity, Infinity], 1)].map((item: any) => item.oid);
}

function styleOf(map: any, layerKey: string, oid: string): unknown {
  const layer = layerOf(map, layerKey);
  const feat = layer.getSource().getFeatures().find((item: any) => item.get('oid') === oid);
  return layer.getStyleFunction()(feat, 1);
}

describe('tùy chỉnh hiển thị trên bản đồ', () => {
  beforeAll(() => {
    Element.prototype.scrollIntoView = () => {};
  });
  beforeEach(() => {
    window.localStorage.clear();
  });

  it('số lượng theo kiểu hình đúng với dữ liệu', async () => {
    setup();
    await mapReady();
    const filter = screen.getByRole('region', {name: 'Lọc theo kiểu hình'});
    expect(within(filter).getByRole('checkbox', {name: 'Hiện kiểu Line'}).closest('label')).toHaveTextContent('2 object');
    expect(within(filter).getByRole('checkbox', {name: 'Hiện kiểu Circle'}).closest('label')).toHaveTextContent('1 object');
    expect(within(filter).getByRole('checkbox', {name: 'Hiện kiểu Text'}).closest('label')).toHaveTextContent('1 object');
  });

  it('ẩn một kiểu hình làm object kiểu đó biến mất khỏi mọi label, bật lại thì hiện', async () => {
    setup();
    const map = await mapReady();
    expect(styleOf(map, 'NHA', 'o1')).toBeTruthy();
    await user.click(screen.getByRole('checkbox', {name: 'Hiện kiểu Line'}));
    expect(styleOf(map, 'NHA', 'o1')).toBeUndefined();
    expect(styleOf(map, 'DUONG', 'o4')).toBeUndefined();
    expect(styleOf(map, 'NHA', 'o2')).toBeTruthy();
    expect(JSON.parse(window.localStorage.getItem(KEY) ?? '{}').hiddenTypes).toEqual(['Line']);
    await user.click(screen.getByRole('checkbox', {name: 'Hiện kiểu Line'}));
    expect(styleOf(map, 'NHA', 'o1')).toBeTruthy();
    expect(window.localStorage.getItem(KEY)).toBeNull();
  });

  it('nền của vùng kín nằm một lớp dưới mọi nét, vùng lớn vẽ trước, theo độ đục và bật/tắt của label', async () => {
    const box = (oid: string, layer: string, size: number) => ({
      type: 'Feature',
      geometry: {type: 'Polygon', coordinates: [[[0, 0], [size, 0], [size, size], [0, size], [0, 0]]]},
      properties: {oid, layer, type: 'LWPolyline', closed: true},
    });
    setup([box('nho', 'NHA', 10), box('lon', 'DUONG', 1000), box('vua', 'NHA', 100), feature('o4', 'DUONG', 'Line', 60)]);
    const map = await mapReady(3);
    const [fills] = map.getLayers().getArray();
    expect(fills.get('cadgitFills')).toBe(true);
    const order = [...fills.getSource().getFeatures()].sort(fills.getRenderOrder()).map((item: any) => item.get('oid'));
    expect(order).toEqual(['lon', 'vua', 'nho']);
    const fillOf = (oid: string) =>
      fills.getStyleFunction()(fills.getSource().getFeatures().find((item: any) => item.get('oid') === oid), 1);
    expect(fillOf('lon').getStroke()).toBeNull();
    expect(fillOf('lon').getFill().getColor()[3]).toBeCloseTo(0.08);
    expect((styleOf(map, 'DUONG', 'lon') as any).getFill()).toBeNull();
    await user.click(screen.getByRole('checkbox', {name: 'Hiện label Đường'}));
    expect(fillOf('lon')).toBeUndefined();
    expect(fillOf('nho')).toBeTruthy();
  });

  it('kiểu hình và bật/tắt label áp cùng lúc', async () => {
    setup();
    const map = await mapReady();
    await user.click(screen.getByRole('checkbox', {name: 'Hiện kiểu Circle'}));
    await user.click(screen.getByRole('checkbox', {name: 'Hiện label Đường'}));
    expect(layerOf(map, 'DUONG').getVisible()).toBe(false);
    expect(layerOf(map, 'NHA').getVisible()).toBe(true);
    expect(styleOf(map, 'NHA', 'o2')).toBeUndefined();
    expect(styleOf(map, 'NHA', 'o1')).toBeTruthy();
  });

  it('đổi màu, độ đục, chữ của label thấy ngay, lưu lại, đặt lại trả mặc định', async () => {
    setup();
    const map = await mapReady();
    const before = (styleOf(map, 'NHA', 'o1') as any).getStroke().getColor();
    expect(textsOf(map)).toEqual(['o3']);
    // Label chỉ vẽ nét; dấu chấm của chữ cũng thuộc lớp chữ, nên không bị vẽ hai lần.
    expect(styleOf(map, 'NHA', 'o3')).toBeUndefined();
    await user.click(screen.getByRole('button', {name: 'Tùy chỉnh hiển thị label Nhà'}));
    const panel = screen.getByRole('group', {name: 'Tùy chỉnh hiển thị của label Nhà'});
    await user.click(within(panel).getByRole('button', {name: `Màu ${COLOR}`}));
    fireEvent.change(within(panel).getByRole('slider'), {target: {value: '30'}});
    await user.click(within(panel).getByRole('checkbox', {name: /Hiện chữ/}));
    await waitFor(() => expect(layerOf(map, 'NHA').getOpacity()).toBeCloseTo(0.3));
    expect((styleOf(map, 'NHA', 'o1') as any).getStroke().getColor()).not.toBe(before);
    expect(textsOf(map)).toEqual([]);
    expect(styleOf(map, 'NHA', 'o1')).toBeTruthy();
    expect(layerOf(map, 'DUONG').getOpacity()).toBe(1);
    expect(screen.getByText('Đã tùy chỉnh')).toBeInTheDocument();
    expect(JSON.parse(window.localStorage.getItem(KEY) ?? '{}').layers.NHA).toEqual({
      color: COLOR,
      opacity: 30,
      hideText: true,
    });

    await user.click(within(panel).getByRole('button', {name: 'Đặt lại mặc định'}));
    await waitFor(() => expect(layerOf(map, 'NHA').getOpacity()).toBe(1));
    expect((styleOf(map, 'NHA', 'o1') as any).getStroke().getColor()).toBe(before);
    expect(textsOf(map)).toEqual(['o3']);
    expect(screen.queryByText('Đã tùy chỉnh')).toBeNull();
    expect(window.localStorage.getItem(KEY)).toBeNull();
  });

  it('tải lại trang vẫn giữ tùy chỉnh đã lưu; đặt lại cả kho xóa hết', async () => {
    window.localStorage.setItem(
      KEY,
      JSON.stringify({layers: {NHA: {opacity: 45}}, hiddenTypes: ['Circle']}),
    );
    setup();
    const map = await mapReady();
    expect(layerOf(map, 'NHA').getOpacity()).toBeCloseTo(0.45);
    expect(styleOf(map, 'NHA', 'o2')).toBeUndefined();
    expect(screen.getByRole('checkbox', {name: 'Hiện kiểu Circle'})).not.toBeChecked();
    expect(screen.getByText('Đã tùy chỉnh')).toBeInTheDocument();
    await user.click(screen.getByRole('button', {name: /Đặt lại mặc định cho cả kho/}));
    await waitFor(() => expect(layerOf(map, 'NHA').getOpacity()).toBe(1));
    expect(styleOf(map, 'NHA', 'o2')).toBeTruthy();
    expect(window.localStorage.getItem(KEY)).toBeNull();
  });

  it('không gọi API nào để lưu tùy chỉnh', async () => {
    setup();
    const spy = vi.spyOn(global, 'fetch');
    await mapReady();
    spy.mockClear();
    await user.click(screen.getByRole('checkbox', {name: 'Hiện kiểu Line'}));
    expect(spy).not.toHaveBeenCalled();
  });
});
