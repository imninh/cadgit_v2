/** chọn thay đổi khi bật bản đồ nền, dọn lớp bản đồ, trang lỗi, lịch sử theo commit, đăng xuất, lỗi cài đặt kho. */
import {QueryClientProvider} from '@tanstack/react-query';
import {render, screen, waitFor} from '@testing-library/react';
import type Feature from 'ol/Feature';
import type OlMap from 'ol/Map';
import TileLayer from 'ol/layer/Tile';
import VectorLayer from 'ol/layer/Vector';
import {useState} from 'react';
import {Link, MemoryRouter, Route, Routes, useLocation} from 'react-router-dom';
import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';

// jsdom không nâng cấp custom element <live-region> của Primer (xem basemap.test.tsx).
vi.mock('@primer/live-region-element', () => ({
  announce: vi.fn(() => ({cancel: () => {}})),
  announceFromElement: vi.fn(() => ({cancel: () => {}})),
  getLiveRegionContainer: vi.fn(() => document.body),
}));

import type {DiffGeoJSON, DisplayFeature, Repo} from './api/client';
import type {ImpactFlag} from './api/impactQueries';
import {AuthProvider, useAuth} from './auth/AuthContext';
import {writeBasemapPref} from './components/BasemapToggle';
import type {ChangeSelection} from './components/ChangeList';
import {ChangesPanel} from './components/ChangesPanel';
import {DiffMap} from './components/DiffMap';
import {DrawingTab} from './components/DrawingTab';
import {ErrorBoundary} from './components/ErrorBoundary';
import {ImpactFlagsPanel} from './components/ImpactFlagsPanel';
import {ObjectMiniMap} from './components/ObjectMiniMap';
import {AccountEmailsPage} from './pages/account/AccountEmailsPage';
import {ObjectHistoryPage} from './pages/ObjectHistoryPage';
import {PullPage} from './pages/pulls/PullPage';
import {RepoSettingsPage} from './pages/repoSettings/RepoSettingsPage';
import {mockFetch, renderWithProviders, testQueryClient, user, type MockRoute} from './testing';

const HASH = 'c'.repeat(64);
const ME = {id: 1, login: 'o', kind: 'user', isSiteAdmin: false};
const REPO = {
  id: 1, owner: {id: 1, login: 'o', kind: 'user'}, name: 'r', fullName: 'o/r', visibility: 'private', defaultBranch: 'main',
  units: 'm', description: '', myPermission: 'admin',
  georef: {epsg: 32648, originX: 580000, originY: 2320000, rotationDeg: 0, scale: 1},
};
const base: MockRoute[] = [
  {match: url => url.endsWith('/api/v1/me'), status: 200, body: ME},
  {match: url => url.endsWith('/repos/o/r'), status: 200, body: REPO},
  {match: url => url.endsWith('/repos/o/r/permission'), status: 200, body: {permission: 'admin', sources: ['owner']}},
];

const line = (oid: string, x: number, y: number): DisplayFeature =>
  ({
    type: 'Feature',
    geometry: {type: 'LineString', coordinates: [[x, y], [x + 0.001, y + 0.001]]},
    properties: {oid, layer: 'L', type: 'Line', blob: oid},
  }) as unknown as DisplayFeature;
const set = (...features: DisplayFeature[]) => ({type: 'FeatureCollection', features});
const diffOf = (tag: string) =>
  ({
    added: set(line(`them${tag}`, 105.8, 21)),
    removed: set(line(`xoa${tag}`, 105.81, 21)),
    modifiedOld: set(line(`sua${tag}`, 105.82, 21)),
    modifiedNew: set(line(`sua${tag}`, 105.83, 21)),
    moved: set(),
  }) as unknown as DiffGeoJSON;

/** OpenLayers Map trong ref của thành phần chứa `element` (qua cây React Fiber, chỉ dùng trong test). */
function olMapOf(element: Element): OlMap {
  const key = Object.keys(element).find(k => k.startsWith('__reactFiber'));
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  let fiber = key === undefined ? null : (element as unknown as Record<string, any>)[key];
  for (; fiber; fiber = fiber.return) {
    for (let hook = fiber.memoizedState; hook; hook = hook.next) {
      const value = hook.memoizedState?.current;
      if (typeof value?.getView === 'function') return value as OlMap;
    }
  }
  throw new Error('khong tim thay OpenLayers map');
}

/** Thành phần chứa bản đồ là cha trực tiếp của phần tử có viewport của OpenLayers. */
function currentMap(container: HTMLElement): OlMap {
  const viewport = container.querySelector('.ol-viewport');
  if (viewport?.parentElement == null) throw new Error('chua co ban do');
  return olMapOf(viewport.parentElement);
}

describe('bản đồ thay đổi khi bật bản đồ nền', () => {
  beforeEach(() => writeBasemapPref('o', 'r', true));
  afterEach(() => window.localStorage.clear());

  function Harness() {
    const [selection, setSelection] = useState<ChangeSelection>(null);
    const [diff, setDiff] = useState(diffOf('1'));
    return (
      <>
        <button type="button" onClick={() => setSelection({kind: 'change', oid: 'them1'})}>chọn</button>
        <button type="button" onClick={() => setDiff(diffOf('2'))}>đổi</button>
        <DiffMap diff={diff} source={{kind: 'commit', hash: HASH}} layers={[]} selection={selection} onSelectChange={setSelection} />
      </>
    );
  }
  const renderMap = () =>
    renderWithProviders(<Routes><Route path="/:owner/:repo" element={<Harness />} /></Routes>, '/o/r');

  it('chọn một dòng thì phóng tới object, không ném lỗi', async () => {
    mockFetch([...base, {match: url => url.includes('/diff'), status: 200, body: diffOf('1')}]);
    const {container} = renderMap();
    await waitFor(() => {
      expect(currentMap(container).getLayers().getArray().some(layer => layer instanceof TileLayer)).toBe(true);
    });
    const fit = vi.spyOn(currentMap(container).getView(), 'fit');
    await user.click(screen.getByRole('button', {name: 'chọn'}));
    expect(fit).toHaveBeenCalledTimes(1);
  });

  it('đổi dữ liệu thì không còn lớp cũ', async () => {
    mockFetch([...base, {match: url => url.includes('/diff'), status: 200, body: diffOf('1')}]);
    const {container} = renderMap();
    await waitFor(() => expect(currentMap(container).getLayers().getLength()).toBe(5));
    await user.click(screen.getByRole('button', {name: 'đổi'}));
    await waitFor(() => expect(currentMap(container).getLayers().getLength()).toBe(5));
    const tiles = currentMap(container).getLayers().getArray().filter(layer => !(layer instanceof VectorLayer));
    expect(tiles).toHaveLength(1);
  });
});

it('bản đồ nhỏ của object: đổi phiên bản thì chỉ còn hai lớp mới', () => {
  mockFetch(base);
  const {container, rerender} = render(<ObjectMiniMap oldFeatures={[line('a', 0, 0)]} newFeatures={[line('b', 1, 1)]} />);
  rerender(<ObjectMiniMap oldFeatures={[line('c', 2, 2)]} newFeatures={[line('d', 3, 3)]} />);
  const oids = currentMap(container)
    .getLayers()
    .getArray()
    .flatMap(layer => (layer as VectorLayer<Feature>).getSource()?.getFeatures() ?? [])
    .map(feature => feature.get('oid') as unknown);
  expect(oids).toEqual(['c', 'd']);
});

describe('ErrorBoundary', () => {
  const Broken = () => {
    throw new Error('hong');
  };
  function Page() {
    const {pathname} = useLocation();
    return (
      <>
        <Link to="/khac">đầu trang</Link>
        <ErrorBoundary resetKey={pathname}>{pathname === '/' ? <Broken /> : <p>trang khác</p>}</ErrorBoundary>
      </>
    );
  }

  it.each([
    ['vi', 'Trang này gặp lỗi khi hiển thị', 'Tải lại trang'],
    ['en', 'This page could not be displayed', 'Reload page'],
  ] as const)('%s: báo lỗi, đầu trang còn dùng được, sang trang khác thì hết lỗi', async (locale, title, reload) => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => {});
    mockFetch(base);
    renderWithProviders(<Page />, '/', locale);
    expect(screen.getByRole('alert')).toHaveTextContent(title);
    expect(screen.getByRole('button', {name: reload})).toBeInTheDocument();
    await user.click(screen.getByRole('link', {name: 'đầu trang'}));
    expect(screen.getByText('trang khác')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).toBeNull();
    log.mockRestore();
  });
});

describe('lịch sử object chỉ có ở nhánh nguồn', () => {
  it('danh sách thay đổi dẫn tới lịch sử tính từ commit đang xem', async () => {
    mockFetch(base);
    renderWithProviders(
      <ChangesPanel
        owner="o" repo="r" source={{kind: 'commit', hash: HASH}} layers={[]} selection={null} onSelect={vi.fn()} selectedChange={null}
        first={{changes: [{oid: 'aaa', change: 'add', oldLayer: null, newLayer: 'L', type: 'Line'}], totalChanges: 1}}
        historyRef={HASH}
      />,
    );
    expect(await screen.findByRole('link', {name: 'Lịch sử'})).toHaveAttribute('href', `/o/r/object/aaa?ref=${HASH}`);
  });

  it('trang lịch sử gửi ref cho máy chủ và nói rõ đang tính tới đâu', async () => {
    const calls = mockFetch([...base, {match: url => url.includes('/history'), status: 200, body: []}]);
    renderWithProviders(
      <Routes><Route path="/:owner/:repo/object/:oid" element={<ObjectHistoryPage />} /></Routes>,
      `/o/r/object/abc?ref=${HASH}`,
    );
    await waitFor(() => expect(calls.some(call => call.endsWith(`/objects/abc/history?ref=${HASH}`))).toBe(true));
    expect(await screen.findByText('cccccccc')).toBeInTheDocument();
  });

  // P8-12, lượt hai: mọi liên kết khác tới trang lịch sử.
  const historyLink = (oid: string) => document.querySelector(`a[href^="/o/r/object/${oid}"]`)?.getAttribute('href');

  it.each([
    ['nhánh', 'phuong-an/b', 'phuong-an%2Fb'],
    ['nhánh mặc định', null, 'main'],
    ['commit', HASH, HASH],
  ])('bảng object trên bản vẽ: theo %s đang xem', async (_, viewed, ref) => {
    // jsdom không có scrollIntoView.
    Element.prototype.scrollIntoView = vi.fn();
    const summary = {hash: HASH, message: 'm', author: {id: 1, name: 'o', login: 'o'}, time: '2026-12-01T00:00:00Z', parents: []};
    mockFetch([
      ...base,
      {match: url => url.endsWith('/branches'), status: 200, body: [{name: 'refs/heads/main', isDefault: true, commit: summary}]},
      {match: url => url.includes('/layers'), status: 200, body: [{key: 'L', name: 'L', props: {}, objectCount: 1}]},
      {match: url => url.includes('/stats'), status: 200, body: {objectCount: 1, layerCount: 1, commitCount: 1, objectTypes: [], contributors: []}},
      {match: url => url.includes('/features'), status: 200, body: set(line('aaa', 1, 1))},
      {match: url => url.includes('/impact-flags'), status: 200, body: {total: 0, flags: []}},
      {match: url => url.includes('/subscriptions'), status: 200, body: {items: []}},
      {match: url => url.includes('/commits/'), status: 200, body: {...summary, changes: [], totalChanges: 0}},
    ]);
    renderWithProviders(
      <DrawingTab owner="o" repo={REPO as unknown as Repo} branchParam={viewed} defaultBranch="refs/heads/main" myPermission="read" />,
      '/o/r?oid=aaa',
    );
    expect(await screen.findByRole('link', {name: 'Lịch sử object'})).toHaveAttribute('href', `/o/r/object/aaa?ref=${ref}`);
  });

  it('cờ "Cần xem lại": theo commit gây ra cờ, cả dòng lẻ và dòng nhóm', () => {
    const flag = (id: number, sourceOid: string, sourceCommit: string) =>
      ({id, ruleId: 1, targetOid: `dich-${id}`, targetLayer: 'L', sourceOid, sourceLayer: 'L', sourceCommit, distance: 1, state: 'open',
        createdAt: '2026-12-01T00:00:00Z', resolvedCommit: null, resolvedAt: null, resolvedBy: null}) as ImpactFlag;
    mockFetch(base);
    renderWithProviders(
      <ImpactFlagsPanel
        owner="o" repo="r" units="m" flags={[flag(1, 'le', HASH), flag(2, 'nhom', 'd'.repeat(64)), flag(3, 'nhom', 'd'.repeat(64))]}
        layerNames={new Map()} layerFilter="" onLayerFilter={vi.fn()} canWrite={false} onShowOnMap={vi.fn()}
      />,
    );
    expect(historyLink('le')).toBe(`/o/r/object/le?ref=${HASH}`);
    expect(historyLink('nhom')).toBe(`/o/r/object/nhom?ref=${'d'.repeat(64)}`);
  });

  function openPull(extra: object, compareStatus = 200) {
    mockFetch([
      ...base,
      {match: url => url.includes('/pulls/7/impact'), status: 200, body: {
        applicable: true, count: 1, truncated: false,
        items: [{ruleId: 1, sourceOid: 'nguon', sourceLayer: 'L', targetOid: 'dich', targetLayer: 'L', distance: 1}],
      }},
      {match: url => url.includes('/pulls/7/comments'), status: 200, body: [
        {id: 1, body: 'xem', oid: 'nhac-toi', author: {id: 1, name: 'O', login: 'o'}, createdAt: '2026-12-01T00:00:00Z', updatedAt: null, pullNumber: 7},
      ]},
      {match: url => url.endsWith('/pulls/7'), status: 200, body: {
        number: 7, title: 'PR', body: '', state: 'open', head: 'phuong-an/b', base: 'main', author: {id: 1, name: 'O', login: 'o'},
        createdAt: '2026-12-01T00:00:00Z', mergeable: true, mergeCommit: null, ...extra,
      }},
      {match: url => url.includes('/compare/'), status: compareStatus, body: compareStatus === 200
        ? {base: 'b'.repeat(64), head: HASH, mergeBase: 'b'.repeat(64), ahead: 1, behind: 0, commits: [], layerChanges: [], changes: [], totalChanges: 0}
        : {error: {code: 'not_found', message: 'x'}}},
      {match: url => url.includes('/branch-protections'), status: 200, body: []},
    ]);
    renderWithProviders(<Routes><Route path="/:owner/:repo/pull/:number" element={<PullPage />} /></Routes>, '/o/r/pull/7');
  }

  it('pull request đang mở: xung đột và nguồn ảnh hưởng theo nhánh nguồn, object bị ảnh hưởng theo nhánh đích', async () => {
    openPull({mergeable: false, conflicts: [{oid: 'dung-nhau', layer: null, kind: 'edit-edit'}]});
    await waitFor(() => expect(historyLink('dung-nhau')).toBe('/o/r/object/dung-nhau?ref=phuong-an%2Fb'));
    await waitFor(() => expect(historyLink('nguon')).toBe('/o/r/object/nguon?ref=phuong-an%2Fb'));
    expect(historyLink('dich')).toBe('/o/r/object/dich?ref=main');
  });

  it.each([
    ['đang mở: commit đầu nhánh nguồn', {}, 200, `?ref=${HASH}`],
    ['đã merge: commit merge', {state: 'merged', mergeCommit: 'e'.repeat(64)}, 404, `?ref=${'e'.repeat(64)}`],
    ['đã đóng, nhánh nguồn đã xóa: nhánh mặc định', {state: 'closed'}, 404, ''],
  ])('object nhắc tới trong bình luận, PR %s', async (_, extra, compareStatus, query) => {
    openPull(extra, compareStatus);
    await waitFor(() => expect(historyLink('nhac-toi')).toBe(`/o/r/object/nhac-toi${query}`));
  });
});

describe('bộ nhớ đệm theo phiên', () => {
  function Session() {
    const {me, login, logout} = useAuth();
    return (
      <>
        <p>{me === null ? 'khách' : `chào ${me.login}`}</p>
        <button type="button" onClick={() => void logout().catch(() => {})}>thoát</button>
        <button type="button" onClick={() => void login('b', 'x')}>vào</button>
      </>
    );
  }
  function setup(logoutStatus: number) {
    mockFetch([
      ...base,
      {method: 'POST', match: url => url.endsWith('/auth/logout'), status: logoutStatus, body: {}},
      {method: 'POST', match: url => url.endsWith('/auth/login'), status: 200, body: {...ME, id: 2, login: 'b'}},
    ]);
    const client = testQueryClient();
    client.setQueryData(['repo', 'bi-mat'], {name: 'kho riêng của o'});
    render(
      <QueryClientProvider client={client}>
        <AuthProvider><MemoryRouter><Session /></MemoryRouter></AuthProvider>
      </QueryClientProvider>,
    );
    return client;
  }

  it.each([204, 500])('đăng xuất (máy chủ trả %i) xóa hết dữ liệu người trước', async status => {
    const client = setup(status);
    await screen.findByText('chào o');
    await user.click(screen.getByRole('button', {name: 'thoát'}));
    await screen.findByText('khách');
    expect(client.getQueryData(['repo', 'bi-mat'])).toBeUndefined();
  });

  it('người khác đăng nhập khi phiên cũ hết hạn: không thấy dữ liệu người trước', async () => {
    const client = setup(204);
    await screen.findByText('chào o');
    await user.click(screen.getByRole('button', {name: 'vào'}));
    await screen.findByText('chào b');
    expect(client.getQueryData(['repo', 'bi-mat'])).toBeUndefined();
  });
});

describe('trang cài đặt kho: lỗi tên và nhánh mặc định', () => {
  const invalid = (path: string, message: string) => ({
    error: {code: 'validation_failed', message: 'x', details: {fields: [{path, message}]}},
  });
  it.each([
    ['409', 409, {error: {code: 'conflict', message: 'Tên kho bản vẽ đã tồn tại.'}}, 'Tên kho bản vẽ đã tồn tại với chủ sở hữu này.', 'Tên kho bản vẽ'],
    ['nhánh', 422, invalid('defaultBranch', 'Nhánh không có trong kho bản vẽ.'), 'Nhánh không có trong kho bản vẽ.', 'Nhánh mặc định'],
  ])('%s hiện ngay tại ô', async (_name, status, body, text, label) => {
    mockFetch([...base, {method: 'PATCH', match: url => url.endsWith('/repos/o/r'), status, body}]);
    renderWithProviders(<Routes><Route path="/:owner/:repo/settings" element={<RepoSettingsPage />} /></Routes>, '/o/r/settings');
    await user.click(await screen.findByRole('button', {name: 'Lưu cài đặt'}));
    expect(await screen.findByText(text)).toBeInTheDocument();
    const input = screen.getByRole('textbox', {name: new RegExp(`^${label}`)});
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(input).toHaveFocus();
  });
});

it('đổi email mà không gửi được thư: nói rõ email chưa đổi', async () => {
  mockFetch([
    ...base,
    {method: 'PATCH', match: url => url.endsWith('/me/email'), status: 503, body: {error: {code: 'internal', message: 'x'}}},
  ]);
  renderWithProviders(<AccountEmailsPage />);
  await user.type(await screen.findByLabelText(/Email mới/), 'moi@example.com');
  await user.type(screen.getByLabelText(/Mật khẩu/), 'mat-khau-123456');
  await user.click(screen.getByRole('button', {name: /Đổi email/}));
  expect(await screen.findByText(/nên email chưa đổi/)).toBeInTheDocument();
});
