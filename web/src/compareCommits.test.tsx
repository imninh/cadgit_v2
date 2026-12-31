/** Chọn hai commit ở trang Commits để so sánh; chiều so ở trang Compare. */
import {screen, waitFor, within} from '@testing-library/react';
import {Route, Routes, useLocation} from 'react-router-dom';
import {describe, expect, it} from 'vitest';

import {ROW_HEIGHT} from './components/CommitGraph';
import {pickedRange} from './lib/compareRange';
import {CommitsPage} from './pages/CommitsPage';
import {ComparePage} from './pages/ComparePage';
import {mockFetch, renderWithProviders, user, type MockRoute} from './testing';

const A = 'a'.repeat(64);
const B = 'b'.repeat(64);
const C = 'c'.repeat(64);
const AUTHOR = {id: 1, name: 'O', login: 'o'};

function commit(hash: string, generation: number, day: string, parents: string[] = []) {
  return {
    hash, parents, generation, author: AUTHOR, message: `sua ${hash[0]}\n\nchi tiet`,
    time: `${day}T08:00:00Z`, changeCount: 1,
  };
}

const NEWEST = commit(C, 3, '2026-12-21', [B]);
const MIDDLE = commit(B, 2, '2026-12-21', [A]);
const OLDEST = commit(A, 1, '2026-12-19');

const base: MockRoute[] = [
  {match: url => url.endsWith('/api/v1/me'), status: 200, body: {id: 1, login: 'o', kind: 'user'}},
  {
    match: url => url.endsWith('/repos/o/r'),
    status: 200,
    body: {id: 1, owner: {id: 1, login: 'o', kind: 'user'}, name: 'r', visibility: 'private', defaultBranch: 'main', units: 'm', myPermission: 'write'},
  },
  {match: url => url.includes('/branches'), status: 200, body: [{name: 'main', commit: C}]},
  {match: url => url.includes('/layers'), status: 200, body: [{key: 'NHA', name: 'Nhà', objectCount: 1, props: {}}]},
];

function Where() {
  return <p data-testid="where">{useLocation().pathname}</p>;
}

function renderCommits() {
  mockFetch([
    ...base,
    {match: url => url.includes('layer=NHA'), status: 200, body: {items: [MIDDLE], nextBefore: null}},
    {match: url => url.includes('before='), status: 200, body: {items: [OLDEST], nextBefore: null}},
    {match: url => url.includes('/commits?'), status: 200, body: {items: [NEWEST, MIDDLE], nextBefore: B}},
  ]);
  renderWithProviders(
    <>
      <Routes>
        <Route path="/:owner/:repo/commits/:branch" element={<CommitsPage />} />
        <Route path="*" element={null} />
      </Routes>
      <Where />
    </>,
    '/o/r/commits/main',
  );
}

const box = (hash: string) => screen.getByRole('checkbox', {name: new RegExp(`Chọn commit ${hash.slice(0, 8)} để so sánh`)});
const bar = () => screen.getByRole('region', {name: 'So sánh commit đã chọn'});

describe('trang Commits: chọn hai commit', () => {
  it('nhãn ô chọn; một thì nhắc chọn thêm, hai thì có nút So sánh, ô khác khóa; bỏ chọn', async () => {
    renderCommits();
    expect(await screen.findByRole('checkbox', {name: 'Chọn commit cccccccc để so sánh: sua c'})).not.toBeChecked();
    expect(screen.queryByRole('region', {name: 'So sánh commit đã chọn'})).toBeNull();
    await user.click(screen.getByRole('button', {name: 'Tải thêm'}));
    await screen.findByRole('checkbox', {name: /aaaaaaaa/});

    await user.click(box(C));
    expect(within(bar()).getByRole('status')).toHaveTextContent('Chọn thêm một commit để so sánh.');
    expect(within(bar()).queryByRole('button', {name: 'So sánh'})).toBeNull();
    expect(box(B)).toBeEnabled();

    await user.click(box(A));
    expect(within(bar()).getByRole('status')).toHaveTextContent('Đã chọn 2 commit');
    expect(within(bar()).getByRole('button', {name: 'So sánh'})).toBeInTheDocument();
    expect(box(B)).toBeDisabled();
    expect(box(A)).toBeEnabled();
    expect(bar()).toHaveStyle({borderTopStyle: 'solid'});
    // Thanh không đổi chiều cao dòng và đứng sau danh sách.
    const row = box(B).closest(`div[class]`)?.parentElement;
    expect(row).toHaveStyle({height: `${ROW_HEIGHT}px`});
    expect(box(A).compareDocumentPosition(bar()) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();

    await user.click(within(bar()).getByRole('button', {name: 'Bỏ chọn'}));
    expect(screen.queryByRole('region', {name: 'So sánh commit đã chọn'})).toBeNull();
    expect(box(B)).toBeEnabled();
    expect(box(A)).not.toBeChecked();
  });

  it('giữ qua "Tải thêm" và đổi lọc label; hai ngày khác nhau; tổ tiên làm base dù bấm trước hay sau', async () => {
    renderCommits();
    await screen.findByRole('checkbox', {name: /cccccccc/});
    await user.click(box(C));
    await user.click(screen.getByRole('button', {name: 'Tải thêm'}));
    await screen.findByRole('checkbox', {name: /aaaaaaaa/});
    expect(box(C)).toBeChecked();

    await user.selectOptions(screen.getByRole('combobox'), 'NHA');
    await waitFor(() => expect(screen.queryByRole('checkbox', {name: /cccccccc/})).toBeNull());
    expect(bar()).toHaveTextContent('cccccccc');
    await user.selectOptions(screen.getByRole('combobox'), '');
    await screen.findByRole('checkbox', {name: /aaaaaaaa/});
    expect(box(C)).toBeChecked();

    await user.click(box(A));
    await user.click(within(bar()).getByRole('button', {name: 'So sánh'}));
    expect(screen.getByTestId('where')).toHaveTextContent(`/o/r/compare/${A}...${C}`);
  });

  it('không quan hệ cha con: commit đứng dưới trong danh sách là base', () => {
    const at = (hash: string, generation: number) => ({hash, generation, time: '2026-12-20T00:00:00Z'});
    expect(pickedRange(at(C, 2), at(A, 5))).toBe(`${C}...${A}`);
    // Cùng generation: danh sách xếp mã băm giảm dần nên mã nhỏ đứng dưới.
    expect(pickedRange(at(C, 2), at(A, 2))).toBe(`${A}...${C}`);
    expect(pickedRange(at(A, 2), at(C, 2))).toBe(`${A}...${C}`);
  });
});

function compareRoutes(range: string, body: object): MockRoute[] {
  return [
    ...base,
    {match: url => url.includes(`/compare/${encodeURIComponent(range)}`) || url.includes(`/compare/${range}`), status: 200, body: {
      commits: [], layerChanges: [], changes: [], totalChanges: 0, ...body,
    }},
    {match: url => url.includes(`/commits/${A}`), status: 200, body: {...OLDEST, message: 'ban ve dau\n\nthem'}},
    {match: url => url.includes(`/commits/${C}`), status: 200, body: NEWEST},
  ];
}

function renderCompare(path: string) {
  renderWithProviders(
    <>
      <Routes><Route path="/:owner/:repo/compare/:range" element={<ComparePage />} /></Routes>
      <Where />
    </>,
    path,
  );
}

describe('trang Compare: chiều so sánh', () => {
  it('head cũ hơn base: nói rõ, có "Đổi chiều"; tiêu đề mã rút gọn kèm lời nhắn', async () => {
    mockFetch(compareRoutes(`${C}...${A}`, {base: C, head: A, mergeBase: A, ahead: 0, behind: 2}));
    renderCompare(`/o/r/compare/${C}...${A}`);
    expect(await screen.findByRole('heading', {name: 'aaaaaaaa cũ hơn cccccccc'})).toBeInTheDocument();
    expect(screen.queryByText('Không có thay đổi')).toBeNull();
    expect(await screen.findByRole('heading', {name: 'So sánh cccccccc (sua c)...aaaaaaaa (ban ve dau)'})).toBeInTheDocument();
    // Một nút cạnh hai ô chọn, một nút trong khung giải thích.
    const swaps = screen.getAllByRole('button', {name: 'Đổi chiều'});
    expect(swaps).toHaveLength(2);
    await user.click(swaps[1] as HTMLElement);
    expect(screen.getByTestId('where')).toHaveTextContent(`/o/r/compare/${A}...${C}`);
  });

  it('rẽ nhánh: thêm câu về bản đồ; "Đổi chiều" cạnh ô chọn đảo hai vế', async () => {
    mockFetch(compareRoutes('main...khac', {base: B, head: C, mergeBase: A, ahead: 1, behind: 1, commits: [NEWEST]}));
    renderCompare('/o/r/compare/main...khac');
    expect(await screen.findByText(/bản đồ chỉ vẽ thay đổi của khac kể từ tổ tiên chung/)).toBeInTheDocument();
    // Giữa hai nhánh thì vẫn mở được pull request.
    expect(screen.getByRole('button', {name: /pull request/i})).toBeInTheDocument();
    await user.click(screen.getByRole('button', {name: 'Đổi chiều'}));
    expect(screen.getByTestId('where')).toHaveTextContent('/o/r/compare/khac...main');
  });

  it('một chiều tiến: không có câu rẽ nhánh; so hai commit không mời mở pull request', async () => {
    mockFetch(compareRoutes(`${A}...${C}`, {base: A, head: C, mergeBase: A, ahead: 2, behind: 0, commits: [NEWEST]}));
    renderCompare(`/o/r/compare/${A}...${C}`);
    expect(await screen.findByText(/cccccccc đi trước aaaaaaaa 2 commit/)).toBeInTheDocument();
    expect(screen.queryByText(/kể từ tổ tiên chung/)).toBeNull();
    expect(screen.queryByRole('button', {name: /pull request/i})).toBeNull();
    expect(screen.getAllByRole('button', {name: 'Đổi chiều'})).toHaveLength(1);
  });
});
