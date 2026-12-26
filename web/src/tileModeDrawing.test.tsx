import {screen, waitFor, within} from '@testing-library/react';
import {beforeEach, describe, expect, it, vi} from 'vitest';

vi.mock('@primer/live-region-element', () => ({
  announce: vi.fn(() => ({cancel: () => {}})),
  announceFromElement: vi.fn(() => ({cancel: () => {}})),
  getLiveRegionContainer: vi.fn(() => document.body),
}));

import type {Repo} from './api/client';
import {DrawingTab} from './components/DrawingTab';
import {mockFetch, renderWithProviders, user} from './testing';

/**
 * Tab Bản vẽ ở chế độ tile: danh sách theo layer, tìm oid, liên kết
 * `?oid=`; và `/features` chỉ được gọi sau khi `/layers` cho biết số object.
 * Fixture tự dựng; ô tile giả trả 204 (không có hình) để chỉ kiểm phần tra object.
 */

const OWNER = {id: 1, login: 'mo-than-a', kind: 'user', isSiteAdmin: false};
const REPO = {
  id: 1,
  owner: OWNER,
  name: 'hien-trang',
  fullName: 'mo-than-a/hien-trang',
  visibility: 'public',
  defaultBranch: 'refs/heads/main',
  units: 'm',
  description: '',
  myPermission: 'read',
} as unknown as Repo;

const OID_A = '0a1b2c3d-0000-4000-8000-000000000001';
const OID_B = '1b2c3d4e-0000-4000-8000-000000000002';
const OID_C = '2c3d4e5f-0000-4000-8000-000000000003';

const feature = (oid: string, layer: string, x: number) => ({
  type: 'Feature',
  geometry: {type: 'LineString', coordinates: [[x, 0], [x + 10, 10]]},
  properties: {oid, layer, type: 'Line', color: 'aci:5'},
});
const NHA = [feature(OID_A, 'NHA', 0), feature(OID_B, 'NHA', 5000)];
const DUONG = [feature(OID_C, 'DUONG', 9000)];

const branchEntry = {
  name: 'refs/heads/main',
  isDefault: true,
  commit: {hash: 'a'.repeat(64), message: 'init', author: {id: 1, name: 'a', login: 'a'}, time: '2026-11-01T00:00:00Z'},
};

function historyOf(layer: string) {
  return [
    {
      commit: {hash: 'a'.repeat(64), message: 'init', author: {id: 1, name: 'a', login: 'a'}, time: '2026-11-01T00:00:00Z'},
      change: 'add',
      layer,
      blob: 'b'.repeat(64),
      type: 'Line',
    },
  ];
}

function routes(layerCounts: {NHA: number; DUONG: number}) {
  return [
    {match: (url: string) => url.endsWith('/api/v1/me'), status: 200, body: {id: 1, login: 'a', kind: 'user', isSiteAdmin: false}},
    {match: (url: string) => url.endsWith('/repos/mo-than-a/hien-trang/branches'), status: 200, body: [branchEntry]},
    {
      match: (url: string) => url.includes('/layers'),
      status: 200,
      body: [
        {key: 'NHA', name: 'Nhà', props: {color: 'aci:1'}, objectCount: layerCounts.NHA},
        {key: 'DUONG', name: 'Đường', props: {color: 'aci:3'}, objectCount: layerCounts.DUONG},
      ],
    },
    {match: (url: string) => url.includes('/stats'), status: 200, body: {objectCount: 3, layerCount: 2, commitCount: 1, objectTypes: [], contributors: []}},
    {match: (url: string) => url.includes(`/objects/${OID_A}/history`), status: 200, body: historyOf('NHA')},
    {match: (url: string) => url.includes(`/objects/${OID_C}/history`), status: 200, body: historyOf('DUONG')},
    {match: (url: string) => url.includes('/history'), status: 200, body: []},
    {match: (url: string) => url.includes('/features') && url.includes('layers=NHA') && !url.includes('DUONG'), status: 200, body: {type: 'FeatureCollection', features: NHA}},
    {match: (url: string) => url.includes('/features') && url.includes('layers=DUONG') && !url.includes('NHA'), status: 200, body: {type: 'FeatureCollection', features: DUONG}},
    {match: (url: string) => url.includes('/features'), status: 200, body: {type: 'FeatureCollection', features: [...NHA, ...DUONG]}},
    {
      match: (url: string) => url.includes('/map-info'),
      status: 200,
      body: {commit: 'a'.repeat(64), objectCount: 3, bbox: [0, 0, 9010, 10], vectorMinZoom: null, cacheKey: 'khoa1'},
    },
    {match: (url: string) => url.includes('/tiles/'), status: 204, body: null},
    {match: (url: string) => url.includes('/impact-flags'), status: 200, body: {flags: []}},
    {match: (url: string) => url.includes('/subscriptions'), status: 200, body: {items: []}},
  ];
}

function renderTab(path: string) {
  return renderWithProviders(
    <DrawingTab owner="mo-than-a" repo={REPO} branchParam={null} defaultBranch="refs/heads/main" myPermission="read" />,
    path,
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
      if (
        value &&
        typeof value === 'object' &&
        value.current &&
        typeof value.current.getView === 'function' &&
        typeof value.current.getView()?.getCenter === 'function'
      ) {
        return value.current;
      }
    }
  }
  throw new Error('khong tim thay OpenLayers map');
}

/** Tâm bản đồ tile đang nằm trong khoảng x của object (đã phóng tới object). */
async function expectMapCenteredNear(x: number, selector = '[data-map-mode="tiles"]'): Promise<void> {
  await waitFor(() => {
    const element = document.querySelector(selector);
    if (element === null) throw new Error('chua co ban do');
    const center = olMapOf(element).getView().getCenter() as number[];
    expect(center[0]).toBeGreaterThanOrEqual(x);
    expect(center[0]).toBeLessThanOrEqual(x + 10);
  });
}

beforeEach(() => {
  // jsdom không có scrollIntoView (panel thông tin cuộn tới chính nó).
  Element.prototype.scrollIntoView = vi.fn();
  // Không có hiệu ứng chuyển động: phóng tới object xong ngay.
  window.matchMedia = vi.fn().mockImplementation((query: string) => ({
    matches: query.includes('reduce'),
    media: query,
    onchange: null,
    addListener: vi.fn(),
    removeListener: vi.fn(),
    addEventListener: vi.fn(),
    removeEventListener: vi.fn(),
    dispatchEvent: vi.fn(),
  })) as unknown as typeof window.matchMedia;
});

describe('chỉ gọi /features khi đã biết số object', () => {
  it('đợi /layers rồi mới gọi /features, cả bản WGS 84; trên ngưỡng thì không gọi lần nào', async () => {
    for (const [count, expected] of [[1, true], [20_000, false]] as const) {
      const calls = mockFetch(routes({NHA: 2, DUONG: count}));
      const mocked = global.fetch;
      let release: () => void = () => {};
      const layersGate = new Promise<void>(resolve => {
        release = resolve;
      });
      let layersAsked = false;
      global.fetch = (async (input: unknown, init?: RequestInit) => {
        if (String(input).includes('/layers')) {
          layersAsked = true;
          await layersGate;
        }
        return mocked(input as RequestInfo, init);
      }) as typeof fetch;
      const view = renderWithProviders(
        <DrawingTab
          owner="mo-than-a"
          repo={{...REPO, georef: {epsg: 32648, originX: 0, originY: 0, rotationDeg: 0, scale: 1}} as typeof REPO}
          branchParam={null}
          defaultBranch="refs/heads/main"
          myPermission="read"
        />,
        '/mo-than-a/hien-trang',
      );
      await waitFor(() => {
        expect(layersAsked).toBe(true);
      });
      const whole = () => calls.filter(call => call.includes('/features') && !call.includes('layers='));
      expect(whole()).toEqual([]);
      release();
      if (expected) {
        expect(await screen.findByRole('tree', {name: 'Danh sách object theo label'})).toBeInTheDocument();
        await waitFor(() => {
          expect(whole().filter(call => call.includes('crs='))).toHaveLength(1);
        });
        expect(whole()).toHaveLength(2);
      } else {
        await waitFor(() => {
          expect(document.querySelector('[data-map-mode="tiles"]')).not.toBeNull();
        });
        expect(whole()).toEqual([]);
      }
      view.unmount();
    }
  });

  it('liên kết ?oid= ở chế độ thường cũng chọn và phóng tới object', async () => {
    mockFetch(routes({NHA: 2, DUONG: 1}));
    renderTab(`/mo-than-a/hien-trang?oid=${OID_B}`);
    expect(await screen.findByLabelText(`Thông tin object ${OID_B.slice(0, 8)}`, {exact: false})).toBeInTheDocument();
    await expectMapCenteredNear(5000, '.cadgit-map');
  });

  it('?tiles=1 thì không tải toàn bộ /features', async () => {
    const calls = mockFetch(routes({NHA: 2, DUONG: 1}));
    renderTab('/mo-than-a/hien-trang?tiles=1');
    await waitFor(() => {
      expect(document.querySelector('[data-map-mode="tiles"]')).not.toBeNull();
    });
    expect(calls.some(call => call.includes('/features') && !call.includes('layers='))).toBe(false);
  });
});

describe('chế độ tile: danh sách, tìm oid, ?oid=', () => {
  it('liên kết ?oid= hỏi lịch sử object, lấy hình của riêng label đó và phóng tới object', async () => {
    const calls = mockFetch(routes({NHA: 2, DUONG: 1}));
    renderTab(`/mo-than-a/hien-trang?tiles=1&oid=${OID_A}`);
    await waitFor(() => {
      expect(calls.some(call => call.includes(`/objects/${OID_A}/history?ref=refs%2Fheads%2Fmain`))).toBe(true);
    });
    await waitFor(() => {
      expect(calls.some(call => call.includes('/features') && call.includes('layers=NHA') && !call.includes('DUONG'))).toBe(true);
    });
    expect(await screen.findByLabelText(`Thông tin object ${OID_A.slice(0, 8)}`, {exact: false})).toBeInTheDocument();
    await expectMapCenteredNear(0);
  });

  it('?oid= không có ở nhánh: báo rõ', async () => {
    mockFetch(routes({NHA: 2, DUONG: 1}));
    renderTab('/mo-than-a/hien-trang?tiles=1&oid=ffffffff-0000-4000-8000-000000000000');
    expect(
      await screen.findByText('Không có object ffffffff-0000-4000-8000-000000000000 ở nhánh này.'),
    ).toBeInTheDocument();
  });

  it('mở label trong cây thì tải danh sách của riêng label đó; bấm dòng thì phóng tới object', async () => {
    const calls = mockFetch(routes({NHA: 2, DUONG: 1}));
    renderTab('/mo-than-a/hien-trang?tiles=1');
    const tree = await screen.findByRole('tree', {name: 'Danh sách object theo label'});
    // Chưa mở layer nào thì chưa tải danh sách.
    expect(calls.some(call => call.includes('/features') && call.includes('layers=NHA') && !call.includes('DUONG'))).toBe(false);
    await user.click(within(tree).getByText('Nhà'));
    await waitFor(() => {
      expect(within(tree).getByText(OID_B.slice(0, 8))).toBeInTheDocument();
    });
    await user.click(within(tree).getByText(OID_B.slice(0, 8)));
    await expectMapCenteredNear(5000);
  });

  it('label quá lớn thì không tải danh sách, chỉ hướng dẫn', async () => {
    const calls = mockFetch(routes({NHA: 2, DUONG: 6000}));
    renderTab('/mo-than-a/hien-trang?tiles=1');
    const tree = await screen.findByRole('tree', {name: 'Danh sách object theo label'});
    await user.click(within(tree).getByText('Đường'));
    expect(
      await within(tree).findByText('Label có 6000 object, quá nhiều để liệt kê. Tìm theo oid hoặc bấm object trên bản đồ.'),
    ).toBeInTheDocument();
    expect(calls.some(call => call.includes('/features') && call.includes('layers=DUONG') && !call.includes('NHA'))).toBe(false);
  });

  it('gõ đủ oid của label chưa mở: hỏi máy chủ rồi chọn và phóng tới object', async () => {
    const calls = mockFetch(routes({NHA: 2, DUONG: 1}));
    renderTab('/mo-than-a/hien-trang?tiles=1');
    const input = await screen.findByLabelText('Tìm object theo oid');
    await user.type(input, '2c3d');
    expect(
      screen.getByText('Với bản vẽ lớn, nhập đủ oid (36 ký tự) để tìm trong các label chưa mở.'),
    ).toBeInTheDocument();
    await user.clear(input);
    await user.type(input, OID_C);
    await waitFor(() => {
      expect(calls.some(call => call.includes(`/objects/${OID_C}/history`))).toBe(true);
    });
    await expectMapCenteredNear(9000);
  });
});
