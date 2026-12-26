import {QueryClientProvider} from '@tanstack/react-query';
import {render, waitFor} from '@testing-library/react';
import {createMemoryRouter, RouterProvider} from 'react-router-dom';
import {describe, expect, it, vi} from 'vitest';

// Như basemap.test: jsdom không có custom element <live-region> của Primer.
vi.mock('@primer/live-region-element', () => ({
  announce: vi.fn(() => ({cancel: () => {}})),
  announceFromElement: vi.fn(() => ({cancel: () => {}})),
  getLiveRegionContainer: vi.fn(() => document.body),
}));

import {appRoutes} from './App';
import {AuthProvider} from './auth/AuthContext';
import {LocaleProvider} from './i18n';
import {ColorModeProvider} from './theme/ColorMode';
import {testQueryClient} from './testing';

/**
 * duyệt các trang chính ở bản English, kiểm không còn ký tự có
 * dấu tiếng Việt trong chữ giao diện (cả aria-label, title, placeholder).
 * Fixture ở đây chỉ dùng chữ ASCII nên mọi chữ có dấu tìm thấy đều là chữ
 * giao diện. Phần nội dung văn bản pháp lý (`lang="vi"`, chỉ có bản Việt)
 * được bỏ qua. Endpoint không giả lập trả lỗi 500: trang hiện trạng thái lỗi,
 * cũng phải là tiếng Anh.
 */
const VIETNAMESE = /[ăâđêôơưáàảãạéèẻẽẹíìỉĩịóòỏõọúùủũụýỳỷỹỵ]/i;

const ME = {
  id: 1,
  login: 'alice',
  kind: 'user',
  isSiteAdmin: true,
  email: 'alice@example.test',
  emailVerified: true,
  displayName: 'Alice',
};
const ALICE = {id: 1, login: 'alice', kind: 'user', isSiteAdmin: true};
const REPO = {
  id: 7,
  owner: ALICE,
  name: 'site-plan',
  fullName: 'alice/site-plan',
  visibility: 'private',
  defaultBranch: 'refs/heads/main',
  units: 'm',
  description: 'Fixture repository',
  myPermission: 'admin',
  createdAt: '2026-11-01T00:00:00Z',
};
const ORG = {id: 9, login: 'acme', kind: 'org', description: 'Fixture org', myRole: 'owner'};

const LIST_SUFFIXES = [
  '/branches',
  '/pulls',
  '/commits',
  '/members',
  '/teams',
  '/repos',
  '/tokens',
  '/events',
  '/identities',
  '/branch-protection',
  '/layer-owners',
  '/impact-rules',
  '/layer-subscriptions',
  '/collaborators',
  '/users',
  '/orgs',
];

function respond(url: string): {status: number; body: unknown} {
  const path = url.replace(/^\/api\/v1/, '').split('?')[0] ?? '';
  if (path === '/me') return {status: 200, body: ME};
  if (path === '/auth/config') {
    return {status: 200, body: {signupMode: 'open', emailVerificationRequired: true, termsVersion: '1', oauthProviders: []}};
  }
  if (path.startsWith('/notifications')) return {status: 200, body: {unreadCount: 0, items: []}};
  if (path === '/repos/alice/site-plan') return {status: 200, body: REPO};
  if (path === '/repos/alice/site-plan/permission') return {status: 200, body: {permission: 'admin', sources: ['owner']}};
  if (path === '/orgs/acme') return {status: 200, body: ORG};
  if (path === '/users/alice') return {status: 200, body: {...ALICE, displayName: 'Alice'}};
  if (LIST_SUFFIXES.some(suffix => path.endsWith(suffix))) return {status: 200, body: []};
  return {status: 500, body: {error: {code: 'unknown_error', message: 'not mocked'}}};
}

function renderEnglish(path: string) {
  global.fetch = (async (input: unknown) => {
    const {status, body} = respond(typeof input === 'string' ? input : String(input));
    return new Response(JSON.stringify(body), {status, headers: {'Content-Type': 'application/json'}});
  }) as typeof fetch;
  const router = createMemoryRouter(appRoutes, {initialEntries: [path]});
  return render(
    <QueryClientProvider client={testQueryClient()}>
      <LocaleProvider initial="en">
        <ColorModeProvider>
          <AuthProvider>
            <RouterProvider router={router} />
          </AuthProvider>
        </ColorModeProvider>
      </LocaleProvider>
    </QueryClientProvider>,
  );
}

function vietnameseLeftovers(root: HTMLElement): string[] {
  const clone = root.cloneNode(true) as HTMLElement;
  for (const node of Array.from(clone.querySelectorAll('[lang="vi"]'))) node.remove();
  const found: string[] = [];
  const walker = document.createTreeWalker(clone, NodeFilter.SHOW_TEXT);
  for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
    const text = node.textContent ?? '';
    if (VIETNAMESE.test(text)) found.push(text.trim());
  }
  for (const element of Array.from(clone.querySelectorAll('[aria-label],[title],[placeholder],[alt]'))) {
    for (const attr of ['aria-label', 'title', 'placeholder', 'alt']) {
      const value = element.getAttribute(attr);
      if (value !== null && VIETNAMESE.test(value)) found.push(`${attr}=${value}`);
    }
  }
  return found;
}

const PAGES = [
  '/',
  '/login',
  '/signup',
  '/password/forgot',
  '/new',
  '/notifications',
  '/terms',
  '/alice/site-plan',
  '/alice/site-plan/commits/main',
  '/alice/site-plan/branches',
  '/alice/site-plan/pulls',
  '/alice/site-plan/activity',
  '/alice/site-plan/settings',
  '/alice/site-plan/settings/access',
  '/alice/site-plan/settings/branches',
  '/alice/site-plan/settings/impact',
  '/alice/site-plan/settings/layers',
  '/settings/tokens',
  '/settings/profile',
  '/settings/emails',
  '/settings/security',
  '/settings/connections',
  '/admin/users',
  '/orgs/new',
  '/orgs/acme',
  '/orgs/acme/people',
  '/orgs/acme/teams',
  '/orgs/acme/settings',
  '/alice',
  '/no/such/page/here',
];

describe('bản English không còn chữ tiếng Việt', () => {
  it.each(PAGES)('%s', async path => {
    const {container} = renderEnglish(path);
    // Đợi dữ liệu giả về và trạng thái đang tải biến mất.
    await waitFor(
      () => {
        expect(container.textContent ?? '').not.toMatch(/Loading…|Checking your session…/);
        expect(container.querySelector('header')).not.toBeNull();
      },
      {timeout: 3000},
    );
    expect(vietnameseLeftovers(document.body)).toEqual([]);
  });
});
