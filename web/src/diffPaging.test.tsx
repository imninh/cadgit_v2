/** tổng số thật, "Xem thêm", lọc ở máy chủ, diff quá lớn, chọn object chưa tải, phân trang PR. */
import {screen, waitFor, within} from '@testing-library/react';
import {Route, Routes} from 'react-router-dom';
import {describe, expect, it, vi} from 'vitest';

import type {Change, DiffGeoJSON} from './api/client';
import type {ChangePage} from './api/queries';
import {ChangesPanel} from './components/ChangesPanel';
import {changeInDiff} from './lib/diffStyle';
import {CommitPage} from './pages/CommitPage';
import {ObjectHistoryPage} from './pages/ObjectHistoryPage';
import {PullPage} from './pages/pulls/PullPage';
import {PullsPage} from './pages/pulls/PullsPage';
import {mockFetch, renderWithProviders, user, type MockRoute} from './testing';

const HASH = 'c'.repeat(64);
const PARENTS = ['a'.repeat(64), 'b'.repeat(64)];
const LAYERS = [
  {key: 'NHA', name: 'Nhà', objectCount: 9, props: {}},
  {key: 'DUONG', name: 'Đường', objectCount: 9, props: {}},
];
const add = (oid: string, layer: string): Change => ({oid, change: 'add', oldLayer: null, newLayer: layer, type: 'Line'});
const emptyDiff = {added: {type: 'FeatureCollection', features: []}};

function base(repoPath = '/repos/o/r'): MockRoute[] {
  return [
    {match: url => url.endsWith('/api/v1/me'), status: 200, body: {id: 1, login: 'o', kind: 'user'}},
    {
      match: url => url.endsWith(repoPath),
      status: 200,
      body: {id: 1, owner: {id: 1, login: 'o', kind: 'user'}, name: 'r', visibility: 'private', defaultBranch: 'main', units: 'm', myPermission: 'read'},
    },
    {match: url => url.includes('/layers'), status: 200, body: LAYERS},
  ];
}

function commitBody(page: ChangePage, parents: string[] = []) {
  return {
    hash: HASH, parents, author: {id: 1, name: 'O', login: 'o'}, message: 'sua ban ve', time: '2026-12-20T00:00:00Z',
    tree: 'd'.repeat(64), isMerge: parents.length > 1, layerChanges: [], changeCount: page.totalChanges, ...page,
  };
}

function renderCommit() {
  return renderWithProviders(
    <Routes><Route path="/:owner/:repo/commit/:hash" element={<CommitPage />} /></Routes>,
    `/o/r/commit/${HASH}`,
  );
}

const kinds = (count: number) => ({add: count, delete: 0, modify: 0, move: 0});

describe('trang commit: danh sách phân trang', () => {
  it('tổng số thật, "Xem thêm" nối trang sau bằng offset, hết thì ẩn nút', async () => {
    const calls = mockFetch([
      ...base(),
      {match: url => url.includes(`/commits/${HASH}/diff`), status: 200, body: emptyDiff},
      {match: url => url.includes(`/commits/${HASH}?offset=2`), status: 200, body: commitBody({changes: [add('ccc', 'NHA')], totalChanges: 3, changeKinds: kinds(3)})},
      {match: url => url.includes(`/commits/${HASH}`), status: 200, body: commitBody({changes: [add('aaa', 'DUONG'), add('bbb', 'NHA')], totalChanges: 3, changeKinds: kinds(3)})},
    ]);
    renderCommit();
    expect(await screen.findByRole('heading', {name: 'Thay đổi (3)'})).toBeInTheDocument();
    expect(screen.getByText('Đang hiện 2 trong 3 thay đổi.')).toBeInTheDocument();
    // Nhóm cuối có thể còn dòng chưa tải.
    expect(screen.getByRole('heading', {name: 'Đường (1)'})).toBeInTheDocument();
    expect(screen.getByRole('heading', {name: 'Nhà (1+)'})).toBeInTheDocument();
    await user.click(screen.getByRole('button', {name: 'Xem thêm'}));
    expect(await screen.findByRole('button', {name: /ccc/})).toBeInTheDocument();
    expect(screen.getByRole('button', {name: /aaa/})).toBeInTheDocument();
    expect(screen.getByRole('heading', {name: 'Nhà (2)'})).toBeInTheDocument();
    expect(screen.queryByRole('button', {name: 'Xem thêm'})).toBeNull();
    // Trang đầu dùng lại chi tiết commit, không hỏi hai lần.
    expect(calls.filter(call => call.includes(`/commits/${HASH}`) && !call.includes('/diff'))).toHaveLength(2);
  });

  it('lọc theo label hỏi máy chủ, kể cả khi chưa tải dòng nào của label đó', async () => {
    const calls = mockFetch([
      ...base(),
      {match: url => url.includes('/diff'), status: 200, body: emptyDiff},
      {match: url => url.includes('layer=NHA'), status: 200, body: commitBody({changes: [add('nnn', 'NHA')], totalChanges: 1, changeKinds: kinds(1)})},
      {match: url => url.includes(`/commits/${HASH}`), status: 200, body: commitBody({changes: [add('aaa', 'DUONG')], totalChanges: 700, changeKinds: kinds(700)})},
    ]);
    renderCommit();
    await screen.findByRole('button', {name: /aaa/});
    await screen.findByRole('option', {name: 'Nhà'});
    await user.selectOptions(screen.getByRole('combobox', {name: 'Lọc thay đổi theo label'}), 'NHA');
    expect(await screen.findByRole('button', {name: /nnn/})).toBeInTheDocument();
    expect(screen.queryByRole('button', {name: /aaa/})).toBeNull();
    expect(screen.getByText('Đang hiện 1 trong 1 thay đổi.')).toBeInTheDocument();
    expect(screen.getByRole('heading', {name: 'Thay đổi (700)'})).toBeInTheDocument();
    expect(calls).toContain(`GET /api/v1/repos/o/r/commits/${HASH}?offset=0&layer=NHA`);
  });

  it('quá 20.000 thay đổi: giải thích thay cho bản đồ, không hỏi /diff, danh sách vẫn có', async () => {
    const calls = mockFetch([
      ...base(),
      {match: url => url.includes(`/commits/${HASH}`), status: 200, body: commitBody({changes: [add('aaa', 'NHA')], totalChanges: 476_467, changeKinds: kinds(476_467)})},
    ]);
    renderCommit();
    const note = await screen.findByRole('note');
    expect(note).toHaveTextContent('Có 476.467 thay đổi, bản đồ chỉ vẽ tối đa 20.000');
    expect(note).toHaveTextContent('Thêm: 476.467');
    expect(within(note).getByRole('link')).toHaveAttribute('href', `/o/r/tree/${HASH}`);
    expect(screen.getByRole('button', {name: /aaa/})).toBeInTheDocument();
    expect(calls.some(call => call.includes('/diff'))).toBe(false);
  });

  it('máy chủ trả 409 diff_too_large thì cũng giải thích; bản đồ lỗi khác thì danh sách vẫn dùng được', async () => {
    for (const [status, code] of [[409, 'diff_too_large'], [500, 'internal']] as const) {
      mockFetch([
        ...base(),
        {match: url => url.includes('/diff'), status, body: {error: {code, message: 'x'}}},
        {match: url => url.includes(`/commits/${HASH}`), status: 200, body: commitBody({changes: [add('aaa', 'NHA')], totalChanges: 1, changeKinds: kinds(1)})},
      ]);
      const view = renderCommit();
      if (code === 'diff_too_large') expect(await screen.findByRole('note')).toBeInTheDocument();
      else expect(await screen.findByText('Không tải được bản đồ thay đổi.')).toBeInTheDocument();
      expect(screen.getByRole('button', {name: /aaa/})).toBeInTheDocument();
      view.unmount();
    }
  });

  it('commit merge so với cha thứ hai: danh sách, tổng và bản đồ cùng theo phép so đó', async () => {
    const calls = mockFetch([
      ...base(),
      {match: url => url.includes('format=geojson') || url.includes('/diff'), status: 200, body: emptyDiff},
      {match: url => url.includes('/compare/'), status: 200, body: {base: PARENTS[1], head: HASH, mergeBase: PARENTS[1], ahead: 1, behind: 0, commits: [], layerChanges: [], changes: [add('hai', 'NHA')], totalChanges: 1, changeKinds: kinds(1)}},
      {match: url => url.includes(`/commits/${HASH}`), status: 200, body: commitBody({changes: [add('mot', 'NHA'), add('mot2', 'NHA')], totalChanges: 2, changeKinds: kinds(2)}, PARENTS)},
    ]);
    renderCommit();
    expect(await screen.findByRole('heading', {name: 'Thay đổi (2)'})).toBeInTheDocument();
    await user.selectOptions(screen.getByRole('combobox', {name: 'So sánh với cha'}), '1');
    expect(await screen.findByRole('heading', {name: 'Thay đổi (1)'})).toBeInTheDocument();
    expect(screen.getByRole('button', {name: /hai/})).toBeInTheDocument();
    expect(screen.queryByRole('button', {name: /mot/})).toBeNull();
    await waitFor(() => {
      expect(calls.some(call => call.includes(`/compare/${PARENTS[1]}...${HASH}?format=geojson`))).toBe(true);
    });
  });
});

describe('chọn trên bản đồ một thay đổi chưa tải dòng', () => {
  const DIFF = {
    removed: {type: 'FeatureCollection', features: [{type: 'Feature', geometry: null, properties: {oid: 'xoa', layer: 'DUONG', type: 'Circle', blob: 'x'}}]},
    modifiedOld: {type: 'FeatureCollection', features: [{type: 'Feature', geometry: null, properties: {oid: 'sua', layer: 'DUONG', type: 'Line', blob: 'x'}}]},
    modifiedNew: {type: 'FeatureCollection', features: [{type: 'Feature', geometry: null, properties: {oid: 'sua', layer: 'NHA', type: 'Line', blob: 'y'}}]},
  } as unknown as DiffGeoJSON;

  it('đọc được loại, kiểu, label từ hình của diff', () => {
    expect(changeInDiff(DIFF, 'xoa')).toMatchObject({change: 'delete', oldLayer: 'DUONG', type: 'Circle'});
    expect(changeInDiff(DIFF, 'sua')).toMatchObject({change: 'modify', newLayer: 'NHA', type: 'Line'});
    expect(changeInDiff(DIFF, 'khong-co')).toBeNull();
  });

  it('hiện thông tin object riêng; dòng đã có trong danh sách thì không lặp', async () => {
    mockFetch([]);
    const panel = (oid: string) => (
      <ChangesPanel
        owner="o"
        repo="r"
        source={{kind: 'commit', hash: HASH}}
        first={{changes: [add('aaa', 'NHA')], totalChanges: 9}}
        layers={LAYERS}
        selection={{kind: 'change', oid}}
        onSelect={vi.fn()}
        selectedChange={oid === 'xoa' ? changeInDiff(DIFF, oid) : add('aaa', 'NHA')}
      />
    );
    const view = renderWithProviders(panel('xoa'));
    const row = await screen.findByRole('button', {name: /Xóa Circle xoa/, current: true});
    expect(row).toBeInTheDocument();
    expect(screen.getByText('Object đang chọn (chưa có trong danh sách bên dưới)')).toBeInTheDocument();
    expect(screen.getAllByRole('link', {name: 'Lịch sử'})[0]).toHaveAttribute('href', '/o/r/object/xoa');
    view.unmount();
    renderWithProviders(panel('aaa'));
    expect(await screen.findAllByRole('button', {name: /aaa/})).toHaveLength(1);
    expect(screen.queryByText(/Object đang chọn/)).toBeNull();
  });
});

describe('lịch sử object ở commit quá lớn', () => {
  it('nói rõ và dẫn tới bản vẽ thay vì báo lỗi', async () => {
    mockFetch([
      ...base(),
      {match: url => url.includes('/history'), status: 200, body: [{commit: commitBody({changes: []}), change: 'add', layer: 'NHA', blob: 'x', type: 'Line'}]},
      {match: url => url.includes('/diff'), status: 409, body: {error: {code: 'diff_too_large', message: 'x'}}},
    ]);
    renderWithProviders(
      <Routes><Route path="/:owner/:repo/object/:oid" element={<ObjectHistoryPage />} /></Routes>,
      '/o/r/object/abc',
    );
    expect(await screen.findByRole('link', {name: 'Xem trên bản vẽ'})).toHaveAttribute('href', `/o/r/tree/${HASH}?oid=abc`);
    expect(screen.queryByText('Không tải được hình.')).toBeNull();
  });
});

const pull = (number: number, extra: object = {}) => ({
  number, title: `PR so ${number}`, body: '', state: 'open', head: 'nhanh', base: 'main',
  author: {id: 1, name: 'O', login: 'o'}, createdAt: '2026-12-20T00:00:00Z', mergeable: true, mergeCommit: null, ...extra,
});

describe('pull request', () => {
  it('tab Thay đổi: tổng số thật ở tab và danh sách, trang sau lấy qua /compare theo mã băm', async () => {
    const range = `${PARENTS[0]}...${HASH}`;
    const page = (oid: string) => ({base: PARENTS[0], head: HASH, mergeBase: PARENTS[0], ahead: 1, behind: 0, commits: [], layerChanges: [], changes: [add(oid, 'NHA')], totalChanges: 2, changeKinds: kinds(2)});
    const calls = mockFetch([
      ...base(),
      {match: url => url.includes('/pulls/7/impact'), status: 200, body: {applicable: false, count: 0, truncated: false, items: []}},
      {match: url => url.endsWith('/pulls/7'), status: 200, body: pull(7, {ahead: 1, behind: 0, changes: [add('aaa', 'NHA')], totalChanges: 2})},
      {match: url => url.includes('format=geojson'), status: 200, body: emptyDiff},
      {match: url => url.includes('offset=1'), status: 200, body: page('bbb')},
      {match: url => url.includes('/compare/'), status: 200, body: page('aaa')},
    ]);
    renderWithProviders(
      <Routes><Route path="/:owner/:repo/pull/:number" element={<PullPage />} /></Routes>,
      '/o/r/pull/7?tab=changes',
    );
    expect(await screen.findByRole('heading', {name: 'Thay đổi (2)'})).toBeInTheDocument();
    await user.click(screen.getByRole('button', {name: 'Xem thêm'}));
    expect(await screen.findByRole('button', {name: /bbb/})).toBeInTheDocument();
    expect(calls).toContain(`GET /api/v1/repos/o/r/compare/${range}?offset=1`);
  });

  it('danh sách PR: Trang sau, Trang trước theo `before`; đổi trạng thái thì về trang đầu', async () => {
    const numbers = Array.from({length: 65}, (_, i) => 65 - i);
    const calls = mockFetch(base());
    const mocked = global.fetch;
    global.fetch = (async (input: unknown, init?: RequestInit) => {
      const url = new URL(String(input), 'http://x');
      if (!url.pathname.endsWith('/pulls')) return mocked(input as RequestInfo, init);
      const before = Number(url.searchParams.get('before') ?? Infinity);
      const items = numbers.filter(n => n < before).slice(0, Number(url.searchParams.get('limit')));
      return new Response(JSON.stringify(items.map(n => pull(n))), {status: 200});
    }) as typeof fetch;
    renderWithProviders(<Routes><Route path="/:owner/:repo/pulls" element={<PullsPage />} /></Routes>, '/o/r/pulls');

    const nav = async () => within(await screen.findByRole('navigation', {name: 'Phân trang'}));
    expect(await screen.findByText('PR so 65')).toBeInTheDocument();
    expect(screen.getByText('PR so 36')).toBeInTheDocument();
    expect(screen.queryByText('PR so 35')).toBeNull();
    expect((await nav()).getByRole('button', {name: 'Trang trước'})).toBeDisabled();

    await user.click((await nav()).getByRole('link', {name: 'Trang sau'}));
    expect(await screen.findByText('PR so 35')).toBeInTheDocument();
    await user.click((await nav()).getByRole('link', {name: 'Trang sau'}));
    expect(await screen.findByText('PR so 5')).toBeInTheDocument();
    expect((await nav()).getByRole('button', {name: 'Trang sau'})).toBeDisabled();
    await user.click((await nav()).getByRole('link', {name: 'Trang trước'}));
    expect(await screen.findByText('PR so 35')).toBeInTheDocument();
    expect(screen.getByRole('link', {name: 'Đã đóng'})).toHaveAttribute('href', '/o/r/pulls?state=closed');
    expect(calls.length).toBeGreaterThan(0);
  });
});
