import {fireEvent, screen, waitFor, within} from '@testing-library/react';
import {describe, expect, it} from 'vitest';

import type {Dashboard} from './api/client';
import {DashboardPage} from './pages/DashboardPage';
import {cardsPerRow} from './pages/dashboard/RecentDrawings';
import {mockFetch, renderWithProviders, user, type MockRoute} from './testing';

const ME = {id: 7, login: 'tham-do', kind: 'user', isSiteAdmin: false};
const REPOS = [
  {
    id: 1,
    owner: {id: 10, login: 'mo-than-a', kind: 'org'},
    name: 'hien-trang',
    fullName: 'mo-than-a/hien-trang',
    description: 'Hiện trạng',
    visibility: 'private',
    defaultBranch: 'main',
    units: 'm',
  },
  {
    id: 2,
    owner: {id: 7, login: 'tham-do', kind: 'user'},
    name: 'nhap',
    fullName: 'tham-do/nhap',
    description: '',
    visibility: 'public',
    defaultBranch: 'main',
    units: 'm',
  },
];
const ORGS = [{id: 10, login: 'mo-than-a', kind: 'org', displayName: 'Mo Than A', myRole: 'member'}];
const QUY_HOACH = {owner: 'mo-than-a', name: 'quy-hoach', fullName: 'mo-than-a/quy-hoach'};
const HIEN_TRANG = {owner: 'mo-than-a', name: 'hien-trang', fullName: 'mo-than-a/hien-trang'};

/** Push thứ `n` (id giảm dần theo thời gian), cách nhau một giây trong cùng một ngày. */
const push = (n: number) => ({
  id: 1000 - n,
  type: 'push',
  actor: {id: 4, login: 'quan-ly', name: 'Quản lý'},
  at: new Date(2026, 9, 30, 12, 0, 60 - n).toISOString(),
  ref: 'refs/heads/main',
  data: {old: 'a'.repeat(64), new: 'b'.repeat(64), commitCount: 1, commitCountCapped: false, headMessage: `lần ${n}`},
  repo: QUY_HOACH,
});

const DASHBOARD: Dashboard = {
  thumbnailKey: '2.1',
  recent: [
    {
      repo: HIEN_TRANG,
      visibility: 'private',
      commit: 'c'.repeat(64),
      objectCount: 2147,
      updatedAt: '2026-10-30T05:33:03.000Z',
      updatedBy: {id: 4, name: 'Quản lý', login: 'quan-ly'},
      openReviewCount: 619,
    },
  ],
  attention: {
    openPullCount: 8,
    pulls: [
      {repo: QUY_HOACH, number: 2, title: 'Dời điểm A', mergeable: false},
      {repo: QUY_HOACH, number: 5, title: 'Thêm nhà', mergeable: true},
    ],
    reviews: [{repo: HIEN_TRANG, objectCount: 1619, causeCount: 248}],
    unreadNotifications: 35,
  },
};
const QUIET = {openPullCount: 0, pulls: [], reviews: [], unreadNotifications: 0};

function mockDashboard(first: MockRoute[] = []) {
  return mockFetch([
    ...first,
    {match: url => url.endsWith('/api/v1/me'), status: 200, body: ME},
    {match: url => url.endsWith('/api/v1/me/dashboard'), status: 200, body: DASHBOARD},
    {match: url => url.includes('/api/v1/me/events'), status: 200, body: [push(1)]},
    {match: url => url.includes('/api/v1/repos'), status: 200, body: REPOS},
    {match: url => url.endsWith('/api/v1/orgs'), status: 200, body: ORGS},
  ]);
}
const section = async (name: string) => within(await screen.findByRole('region', {name}));

describe('DashboardPage', () => {
  it('cột trái: kho bản vẽ và tổ chức', async () => {
    mockDashboard();
    renderWithProviders(<DashboardPage />, '/');

    const repos = await section('Kho bản vẽ');
    expect(repos.getByRole('link', {name: 'mo-than-a/hien-trang'})).toHaveAttribute('href', '/mo-than-a/hien-trang');
    expect(repos.getByRole('link', {name: 'tham-do/nhap'})).toBeInTheDocument();
    expect(repos.getByRole('link', {name: 'Mới'})).toHaveAttribute('href', '/new');
    const orgs = await section('Tổ chức');
    expect(await orgs.findByRole('link', {name: 'mo-than-a'})).toHaveAttribute('href', '/mo-than-a');
    expect(orgs.getByRole('link', {name: 'Tạo tổ chức mới'})).toHaveAttribute('href', '/orgs/new');
  });

  it('ô lọc thu hẹp danh sách, không khớp thì báo rỗng', async () => {
    mockDashboard();
    renderWithProviders(<DashboardPage />, '/');

    const repos = await section('Kho bản vẽ');
    await user.type(repos.getByLabelText('Lọc kho bản vẽ theo tên'), 'nhap');
    await waitFor(() => {
      expect(repos.queryByText('mo-than-a/hien-trang')).not.toBeInTheDocument();
    });
    expect(repos.getByText('tham-do/nhap')).toBeInTheDocument();

    await user.clear(repos.getByLabelText('Lọc kho bản vẽ theo tên'));
    await user.type(repos.getByLabelText('Lọc kho bản vẽ theo tên'), 'khong-co');
    expect(await repos.findByText('Không có kho nào khớp.')).toBeInTheDocument();
  });

  it('chưa có kho bản vẽ thì rỗng kèm nút tạo', async () => {
    mockDashboard([
      {match: url => url.includes('/api/v1/repos'), status: 200, body: []},
      {match: url => url.endsWith('/api/v1/orgs'), status: 200, body: []},
    ]);
    renderWithProviders(<DashboardPage />, '/');

    expect(await screen.findByText('Chưa có kho bản vẽ nào')).toBeInTheDocument();
    const newLinks = screen.getAllByRole('link', {name: 'Tạo kho bản vẽ'});
    expect(newLinks.length).toBeGreaterThanOrEqual(1);
    for (const link of newLinks) {
      expect(link).toHaveAttribute('href', '/new');
    }
    expect(screen.queryByText('Bản vẽ gần đây')).not.toBeInTheDocument();
  });

  it('thẻ bản vẽ: ảnh theo commit và theme, số liệu; ảnh lỗi hay 204 thì hiện hình thay thế', async () => {
    mockDashboard();
    renderWithProviders(<DashboardPage />, '/');

    const cards = await section('Bản vẽ gần đây');
    const card = await cards.findByRole('listitem');
    expect(card).toHaveTextContent('2.147 object');
    expect(card).toHaveTextContent('quan-ly, ');
    expect(card).toHaveTextContent('619 cần xem lại');
    expect(within(card).getByRole('link', {name: 'mo-than-a/hien-trang'})).toHaveAttribute('href', '/mo-than-a/hien-trang');
    const image = card.querySelector('img') as HTMLImageElement;
    expect(image).toHaveAttribute(
      'src',
      `/api/v1/repos/mo-than-a/hien-trang/thumbnail?ref=${'c'.repeat(64)}&theme=light&k=2.1`,
    );
    expect(within(card).getByLabelText('Đang tải ảnh bản vẽ')).toBeInTheDocument();
    fireEvent.error(image);
    expect(within(card).getByText('Chưa có hình')).toBeInTheDocument();
    expect(card.querySelector('img')).toBeNull();
  });

  it('cần bạn xử lý: mỗi mục dẫn tới đúng trang, chỉ PR xung đột có nhãn', async () => {
    mockDashboard();
    renderWithProviders(<DashboardPage />, '/');

    const box = await section('Cần bạn xử lý');
    expect(await box.findByRole('link', {name: 'Dời điểm A'})).toHaveAttribute('href', '/mo-than-a/quy-hoach/pull/2');
    expect(box.getByText('mo-than-a/quy-hoach #2')).toBeInTheDocument();
    expect(box.getAllByText('Có xung đột')).toHaveLength(1);
    expect(box.getByText('Và 6 pull request khác đang mở')).toBeInTheDocument();
    expect(box.getByRole('link', {name: '1.619 object cần xem lại'})).toHaveAttribute('href', '/mo-than-a/hien-trang');
    expect(box.getByText('mo-than-a/hien-trang, do 248 thay đổi gây ra')).toBeInTheDocument();
    expect(box.getByRole('link', {name: 'Thông báo chưa đọc'})).toHaveAttribute('href', '/notifications');
  });

  it('không có việc gì thì nói rõ', async () => {
    mockDashboard([{match: url => url.endsWith('/me/dashboard'), status: 200, body: {...DASHBOARD, attention: QUIET}}]);
    renderWithProviders(<DashboardPage />, '/');
    expect(await screen.findByText('Không có gì đang chờ bạn')).toBeInTheDocument();
  });

  it('lỗi ở bản vẽ và việc cần xử lý không làm hỏng hoạt động và danh sách kho', async () => {
    mockDashboard([{match: url => url.endsWith('/me/dashboard'), status: 404, body: {error: {code: 'x', message: 'x'}}}]);
    renderWithProviders(<DashboardPage />, '/');
    expect(await screen.findByText('Không tải được việc cần xử lý.')).toBeInTheDocument();
    expect(screen.getByText('Không tải được bản vẽ gần đây.')).toBeInTheDocument();
    expect(await screen.findByText(/đã push/)).toBeInTheDocument();
    expect((await section('Kho bản vẽ')).getByRole('link', {name: 'tham-do/nhap'})).toBeInTheDocument();
  });

  it('hoạt động: gộp push, tải thêm nhập vào hàng đang mở, bấm xem từng lần', async () => {
    const calls = mockDashboard([
      {match: url => url.includes('before='), status: 200, body: [push(31), push(32)]},
      {match: url => url.includes('/me/events'), status: 200, body: Array.from({length: 30}, (_, i) => push(i + 1))},
    ]);
    renderWithProviders(<DashboardPage />, '/');

    const feed = await section('Hoạt động gần đây');
    expect(await feed.findByText(/đã push/)).toBeInTheDocument();
    expect(feed.getByRole('listitem')).toHaveTextContent('quan-ly đã push 30 commit lên main trong mo-than-a/quy-hoach');
    await user.click(feed.getByRole('button', {name: 'Xem 30 lần push'}));
    expect(feed.getByRole('link', {name: 'lần 1'})).toHaveAttribute('href', `/mo-than-a/quy-hoach/commit/${'b'.repeat(64)}`);

    await user.click(feed.getByRole('button', {name: 'Tải thêm'}));
    expect(await feed.findByRole('link', {name: 'lần 32'})).toBeInTheDocument();
    expect(feed.getByText(/đã push/).closest('li')).toHaveTextContent('đã push 32 commit');
    expect(feed.getAllByRole('heading', {level: 3})).toHaveLength(1);
    expect(calls.some(call => call.includes('before=970'))).toBe(true);
    await user.click(feed.getByRole('button', {name: 'Ẩn bớt'}));
    expect(feed.queryByRole('link', {name: 'lần 1'})).not.toBeInTheDocument();
  });

  it('một lần push: không có nút, hiện luôn lời nhắn và phần so sánh', async () => {
    mockDashboard();
    renderWithProviders(<DashboardPage />, '/');
    const feed = await section('Hoạt động gần đây');
    expect(await feed.findByRole('link', {name: 'lần 1'})).toHaveAttribute(
      'href',
      `/mo-than-a/quy-hoach/commit/${'b'.repeat(64)}`,
    );
    expect(feed.getByRole('link', {name: 'aaaaaaaa...bbbbbbbb'})).toHaveAttribute(
      'href',
      `/mo-than-a/quy-hoach/compare/${'a'.repeat(64)}...${'b'.repeat(64)}`,
    );
    expect(feed.queryByRole('button', {name: /lần push/})).not.toBeInTheDocument();
  });

  it('số thẻ bản vẽ theo bề rộng, không dựng thẻ dư', async () => {
    expect([1080, 888, 887, 784, 662, 661, 624, 358, 0].map(cardsPerRow)).toEqual([4, 4, 3, 3, 3, 2, 2, 2, 2]);
    const recent = Array.from({length: 6}, (_, i) => ({...DASHBOARD.recent[0]!, repo: {...HIEN_TRANG, fullName: `mo-than-a/kho-${i}`}}));
    mockDashboard([{match: url => url.endsWith('/me/dashboard'), status: 200, body: {...DASHBOARD, recent}}]);
    renderWithProviders(<DashboardPage />, '/');
    const cards = await section('Bản vẽ gần đây');
    expect(await cards.findAllByRole('listitem')).toHaveLength(2);
  });

  it('lọc hoạt động theo kho ở máy chủ', async () => {
    const calls = mockDashboard([{match: url => url.includes('repo=tham-do'), status: 200, body: []}]);
    renderWithProviders(<DashboardPage />, '/');
    const feed = await section('Hoạt động gần đây');
    await user.selectOptions(feed.getByLabelText('Lọc hoạt động theo kho bản vẽ'), 'tham-do/nhap');
    expect(await feed.findByText('Kho này chưa có hoạt động gần đây.')).toBeInTheDocument();
    expect(calls.some(call => call.includes('repo=tham-do%2Fnhap'))).toBe(true);
  });

  it('lỗi tải thì báo lỗi kèm Thử lại', async () => {
    mockFetch([]);
    renderWithProviders(<DashboardPage />, '/');

    expect(await screen.findByText(/Không tải được trang chủ/)).toBeInTheDocument();
    expect(screen.getByRole('button', {name: 'Thử lại'})).toBeInTheDocument();
  });

  it('bản tiếng Anh', async () => {
    mockDashboard();
    renderWithProviders(<DashboardPage />, '/', 'en');
    const box = await section('Needs your attention');
    expect(await box.findByRole('link', {name: '1,619 objects to review'})).toBeInTheDocument();
    expect(await screen.findByText('1 commit', {exact: false})).toBeInTheDocument();
    expect(screen.getByText('2,147 objects')).toBeInTheDocument();
  });
});
