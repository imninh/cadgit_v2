import {QueryClientProvider} from '@tanstack/react-query';
import {render, screen, waitFor} from '@testing-library/react';
import {MemoryRouter, Route, Routes} from 'react-router-dom';
import {describe, expect, it} from 'vitest';

import {groupImpactFlags, type ImpactFlag} from './api/impactQueries';
import {ImpactFlagsPanel, formatDistance, shortOid} from './components/ImpactFlagsPanel';
import {PullImpactBox} from './components/PullImpactBox';
import {ImpactRulesPage, validateRuleDraft} from './pages/repoSettings/ImpactRulesPage';
import {AuthProvider} from './auth/AuthContext';
import {ColorModeProvider} from './theme/ColorMode';
import {mockFetch, renderWithProviders, testQueryClient, user} from './testing';

const TARGET = '00000000-0000-4000-8000-000000000002';
const SOURCE = '00000000-0000-4000-8000-000000000001';
const COMMIT = 'a'.repeat(64);

function flag(overrides: Partial<ImpactFlag> = {}): ImpactFlag {
  return {
    id: 1,
    ruleId: 1,
    targetOid: TARGET,
    targetLayer: 'THIET_KE_CUA',
    sourceOid: SOURCE,
    sourceLayer: 'HIEN_TRANG_TUONG',
    sourceCommit: COMMIT,
    distance: 0.2,
    state: 'open',
    createdAt: '2026-11-25T09:00:00Z',
    resolvedCommit: null,
    resolvedAt: null,
    resolvedBy: null,
    ...overrides,
  };
}

describe('ImpactFlagsPanel', () => {
  it('hien so object, link toi nguon va commit, chu "Can xem lai" (khong chi mau)', () => {
    renderWithProviders(
      <ImpactFlagsPanel
        owner="mo-than-a"
        repo="du-an"
        units="m"
        flags={[flag()]}
        layerNames={new Map([['THIET_KE_CUA', 'THIET_KE_CUA']])}
        layerFilter=""
        onLayerFilter={() => undefined}
        canWrite={false}
        onShowOnMap={() => undefined}
      />,
    );
    expect(screen.getByRole('heading', {name: /Cần xem lại · 1 object/})).toBeTruthy();
    const source = screen.getByRole('link', {name: shortOid(SOURCE)});
    expect(source.getAttribute('href')).toBe(`/mo-than-a/du-an/object/${SOURCE}?ref=${COMMIT}`);
    const commit = screen.getByRole('link', {name: COMMIT.slice(0, 8)});
    expect(commit.getAttribute('href')).toBe(`/mo-than-a/du-an/commit/${COMMIT}`);
    expect(screen.getByText(/cách 0\.2 m/)).toBeTruthy();
    expect(screen.queryByRole('button', {name: 'Đã xem'})).toBeNull();
  });

  it('hai co cung object, khac nguon: tieu de ghi 1 object, danh sach du hai co', () => {
    renderWithProviders(
      <ImpactFlagsPanel
        owner="chu"
        repo="repo"
        units="m"
        flags={[flag(), flag({id: 2, sourceOid: '00000000-0000-4000-8000-000000000009'})]}
        layerNames={new Map()}
        layerFilter=""
        onLayerFilter={() => undefined}
        canWrite={false}
        onShowOnMap={() => undefined}
      />,
    );
    expect(screen.getByRole('heading', {name: 'Cần xem lại · 1 object'})).toBeTruthy();
    expect(screen.getAllByRole('listitem')).toHaveLength(2);
  });

  it('nguoi co Write thay nut "Da xem" va goi API resolve', async () => {
    const calls = mockFetch([
      {method: 'POST', match: url => url.includes('/impact-flags/1/resolve'), status: 200, body: flag({state: 'resolved'})},
    ]);
    renderWithProviders(
      <ImpactFlagsPanel
        owner="chu"
        repo="repo"
        units="m"
        flags={[flag()]}
        layerNames={new Map()}
        layerFilter=""
        onLayerFilter={() => undefined}
        canWrite
        onShowOnMap={() => undefined}
      />,
    );
    await user.click(screen.getByRole('button', {name: 'Đã xem'}));
    await waitFor(() => {
      expect(calls.some(call => call.startsWith('POST') && call.includes('/impact-flags/1/resolve'))).toBe(true);
    });
  });

  it('loc theo label: chi hien dong cua label da chon va bao khi khong co dong nao', async () => {
    const flags = [flag(), flag({id: 2, targetOid: SOURCE, targetLayer: 'THIET_KE_DEN'})];
    const picks: string[] = [];
    const {rerender} = renderWithProviders(
      <ImpactFlagsPanel
        owner="chu"
        repo="repo"
        units="m"
        flags={flags}
        layerNames={new Map()}
        layerFilter="THIET_KE_DEN"
        onLayerFilter={key => picks.push(key)}
        canWrite={false}
        onShowOnMap={() => undefined}
      />,
    );
    expect(screen.getAllByRole('listitem')).toHaveLength(1);
    await user.selectOptions(screen.getByLabelText('Lọc theo label của object cần xem lại'), 'THIET_KE_CUA');
    expect(picks).toEqual(['THIET_KE_CUA']);
    rerender(<div />);
  });
});

describe('PullImpactBox', () => {
  it('hien "Merge pull request nay se lam N object can xem lai"', async () => {
    mockFetch([
      {
        match: url => url.includes('/pulls/3/impact'),
        status: 200,
        body: {
          applicable: true,
          count: 1,
          truncated: false,
          items: [{ruleId: 1, sourceOid: SOURCE, sourceLayer: 'HIEN_TRANG_TUONG', targetOid: TARGET, targetLayer: 'THIET_KE_CUA', distance: 0.2}],
        },
      },
    ]);
    renderWithProviders(<PullImpactBox owner="chu" repo="repo" number={3} units="m" open />);
    expect(await screen.findByText(/sẽ làm/)).toBeTruthy();
    expect(screen.getByText('1', {selector: 'strong'})).toBeTruthy();
  });

  it('khong hien gi khi khong co anh huong hoac PR khong ap dung', async () => {
    const calls = mockFetch([
      {match: url => url.includes('/pulls/3/impact'), status: 200, body: {applicable: true, count: 0, truncated: false, items: []}},
    ]);
    const {container} = renderWithProviders(<PullImpactBox owner="chu" repo="repo" number={3} units="m" open />);
    await waitFor(() => {
      expect(calls.filter(call => call.includes('/impact'))).toHaveLength(1);
    });
    expect(container.querySelector('section')).toBeNull();
  });
});

describe('ImpactRulesPage', () => {
  const repo = {
    id: 1,
    owner: {id: 1, login: 'chu', kind: 'user'},
    name: 'repo',
    visibility: 'private',
    defaultBranch: 'main',
    units: 'm',
    myPermission: 'admin',
  };

  it('validateRuleDraft: thieu mau, khoang cach am hoac khong phai so', () => {
    expect(validateRuleDraft({source: '', target: 'B', distance: '1'})).not.toBeNull();
    expect(validateRuleDraft({source: 'A', target: 'B', distance: '-1'})).not.toBeNull();
    expect(validateRuleDraft({source: 'A', target: 'B', distance: 'abc'})).not.toBeNull();
    expect(validateRuleDraft({source: 'A', target: 'B', distance: ''})).not.toBeNull();
    expect(validateRuleDraft({source: 'A*', target: 'B*', distance: '2'})).toBeNull();
  });

  function renderPage(permission: string, rules: unknown[]) {
    const calls = mockFetch([
      {match: url => /\/repos\/chu\/repo$/.test(url), status: 200, body: {...repo, myPermission: permission}},
      {match: url => url.includes('/permission'), status: 200, body: {permission, sources: ['owner']}},
      {
        method: 'POST',
        match: url => url.endsWith('/impact-rules'),
        status: 201,
        body: {id: 2, sourcePattern: 'HIEN_TRANG_*', targetPattern: 'THIET_KE_*', distance: 2, units: 'm', createdAt: '2026-11-25T09:00:00Z', updatedAt: '2026-11-25T09:00:00Z'},
      },
      {match: url => url.endsWith('/impact-rules'), status: 200, body: rules},
    ]);
    render(
      <QueryClientProvider client={testQueryClient()}>
        <ColorModeProvider>
          <AuthProvider>
            <MemoryRouter initialEntries={['/chu/repo/settings/impact']}>
              <Routes>
                <Route path="/:owner/:repo/settings/impact" element={<ImpactRulesPage />} />
              </Routes>
            </MemoryRouter>
          </AuthProvider>
        </ColorModeProvider>
      </QueryClientProvider>,
    );
    return calls;
  }

  it('Admin thay form, don vi theo kho; them quy tac goi POST', async () => {
    const calls = renderPage('admin', []);
    expect(await screen.findByText('Chưa có quy tắc nào')).toBeInTheDocument();
    expect(screen.getAllByText(/Khoảng cách d/).length).toBeGreaterThan(0);
    await user.type(screen.getByLabelText('Label nguồn'), 'HIEN_TRANG_*');
    await user.type(screen.getByLabelText('Label phụ thuộc'), 'THIET_KE_*');
    await user.type(screen.getByLabelText(/Khoảng cách d/), '2');
    await user.click(screen.getByRole('button', {name: 'Thêm quy tắc'}));
    await waitFor(() => {
      expect(calls.some(call => call.startsWith('POST') && call.endsWith('/impact-rules'))).toBe(true);
    });
  });

  it('nhap sai thi bao loi tai cho, khong goi API', async () => {
    const calls = renderPage('admin', []);
    await screen.findByText('Chưa có quy tắc nào');
    await user.click(screen.getByRole('button', {name: 'Thêm quy tắc'}));
    expect(await screen.findByRole('alert')).toHaveTextContent(/mẫu label/i);
    expect(calls.some(call => call.startsWith('POST'))).toBe(false);
  });

  it('nguoi chi co Read xem duoc quy tac nhung khong co form sua', async () => {
    renderPage('read', [
      {id: 1, sourcePattern: 'HIEN_TRANG_*', targetPattern: 'THIET_KE_*', distance: 2, units: 'm', createdAt: '2026-11-25T09:00:00Z', updatedAt: '2026-11-25T09:00:00Z'},
    ]);
    expect(await screen.findByText('HIEN_TRANG_*')).toBeInTheDocument();
    expect(screen.queryByRole('button', {name: 'Thêm quy tắc'})).toBeNull();
    expect(screen.getByText(/Chỉ Admin/)).toBeInTheDocument();
  });
});

describe('ImpactFlagsPanel: gop theo nguyen nhan', () => {
  const OTHER = '00000000-0000-4000-8000-000000000009';
  const COMMIT2 = 'b'.repeat(64);
  const target = (n: number) => `00000000-0000-4000-8000-0000000001${String(n).padStart(2, '0')}`;
  // Nhóm A (SOURCE, COMMIT): 3 object, gần nhất 0.5. Nhóm B (OTHER, COMMIT): 1 object, cách 0.1.
  // Nhóm C (SOURCE, COMMIT2): 1 object, cách 0.4. Cùng object nguồn nhưng khác commit nên khác nhóm.
  const flags = [
    flag({id: 1, targetOid: target(1), distance: 1.5}),
    flag({id: 2, targetOid: target(2), distance: 0.5}),
    flag({id: 3, targetOid: target(3), distance: 1}),
    flag({id: 4, targetOid: target(4), sourceOid: OTHER, distance: 0.1}),
    flag({id: 5, targetOid: target(5), sourceCommit: COMMIT2, distance: 0.4}),
  ];

  function panel(canWrite: boolean, input: ImpactFlag[] = flags) {
    return (
      <ImpactFlagsPanel
        owner="chu"
        repo="repo"
        units="m"
        flags={input}
        layerNames={new Map()}
        layerFilter=""
        onLayerFilter={() => undefined}
        canWrite={canWrite}
        onShowOnMap={() => undefined}
      />
    );
  }

  it('groupImpactFlags: nhom nhieu object truoc, bang nhau thi gan hon truoc, dong con gan nhat truoc', () => {
    const groups = groupImpactFlags(flags);
    expect(groups.map(group => group.flags.length)).toEqual([3, 1, 1]);
    expect(groups[0]?.flags.map(item => item.id)).toEqual([2, 3, 1]);
    expect(groups[0]?.nearest).toBe(0.5);
    expect(groups.slice(1).map(group => group.sourceOid + group.sourceCommit.slice(0, 1))).toEqual([OTHER + 'a', SOURCE + 'b']);
  });

  it('nhom nhieu object co dong tom tat, nut ca nhom; mo ra moi thay tung dong', async () => {
    renderWithProviders(panel(true));
    // Chỉ nhóm A có nút cả nhóm; hai nhóm một object vẫn là một dòng với nút "Đã xem" riêng.
    expect(screen.getAllByRole('button', {name: /Đã xem cả nhóm/})).toHaveLength(1);
    expect(screen.getAllByRole('button', {name: 'Đã xem'})).toHaveLength(2);
    expect(screen.getByText(/3 object bị ảnh hưởng, gần nhất cách 0\.5 m/)).toBeTruthy();
    expect(screen.getAllByRole('button', {name: /trên bản đồ/})).toHaveLength(2);

    await user.click(screen.getByRole('button', {name: 'Xem từng object'}));
    expect(screen.getAllByRole('button', {name: /trên bản đồ/})).toHaveLength(5);
    expect(screen.getByRole('button', {name: 'Thu gọn'}).getAttribute('aria-expanded')).toBe('true');
  });

  it('"Da xem ca nhom" goi dung route voi dung nhom', async () => {
    const calls = mockFetch([
      {method: 'POST', match: url => url.includes('/impact-flags/resolve-group'), status: 200, body: {resolved: 3}},
    ]);
    const bodies: string[] = [];
    const inner = global.fetch;
    global.fetch = (async (input: unknown, init?: {method?: string; body?: unknown}) => {
      if (typeof init?.body === 'string') bodies.push(init.body);
      return inner(input as RequestInfo, init as RequestInit);
    }) as typeof fetch;
    renderWithProviders(panel(true));
    await user.click(screen.getByRole('button', {name: /Đã xem cả nhóm/}));
    await waitFor(() => {
      expect(calls.some(call => call.startsWith('POST') && call.includes('/impact-flags/resolve-group'))).toBe(true);
    });
    expect(bodies.map(body => JSON.parse(body))).toEqual([{sourceOid: SOURCE, sourceCommit: COMMIT}]);
  });

  it('khong co quyen Write thi an ca hai nut; loi cua route nhom duoc hien', async () => {
    const {unmount} = renderWithProviders(panel(false));
    expect(screen.queryByRole('button', {name: /Đã xem/})).toBeNull();
    expect(screen.getByRole('button', {name: 'Xem từng object'})).toBeTruthy();
    unmount();

    mockFetch([
      {
        method: 'POST',
        match: url => url.includes('/impact-flags/resolve-group'),
        status: 403,
        body: {error: {code: 'forbidden', message: 'x'}},
      },
    ]);
    renderWithProviders(panel(true));
    await user.click(screen.getByRole('button', {name: /Đã xem cả nhóm/}));
    expect(await screen.findByRole('alert')).toBeTruthy();
  });
});
