import {QueryClientProvider} from '@tanstack/react-query';
import {render, screen, waitFor} from '@testing-library/react';
import {readFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {MemoryRouter, Route, Routes} from 'react-router-dom';
import {describe, expect, it, vi} from 'vitest';

vi.mock('@primer/live-region-element', () => ({
  announce: vi.fn(() => ({cancel: () => {}})),
  announceFromElement: vi.fn(() => ({cancel: () => {}})),
  getLiveRegionContainer: vi.fn(() => document.body),
}));

import {ApiError} from '../api/client';
import {AuthProvider} from '../auth/AuthContext';
import {LoginPage} from '../pages/LoginPage';
import {NewRepoPage} from '../pages/NewRepoPage';
import {SignupPage} from '../pages/SignupPage';
import {RepoSettingsPage} from '../pages/repoSettings/RepoSettingsPage';
import {mockFetch, renderWithProviders, testQueryClient, user} from '../testing';
import {ColorModeProvider} from '../theme/ColorMode';
import {apiErrorText, LocaleProvider, translate} from './index';
import {FIELD_MESSAGE_KEYS, fieldErrorText} from './fieldErrors';
import {en} from './en';
import {vi as viDictionary} from './vi';

/** mọi mã lỗi và câu lỗi theo trường của máy chủ đều có chữ English. */
const VIETNAMESE = /[\u00C0-\u1EF9]/;

interface Catalog {
  codes: string[];
  fieldMessages: string[];
}

const catalog = JSON.parse(
  readFileSync(resolve(process.cwd(), '..', 'server', 'error-codes.json'), 'utf8'),
) as Catalog;

describe('mã lỗi của máy chủ (server/error-codes.json)', () => {
  it('tệp danh sách không rỗng', () => {
    expect(catalog.codes.length).toBeGreaterThan(15);
    expect(catalog.fieldMessages.length).toBeGreaterThan(50);
  });

  it('từ điển en có câu cho mọi mã lỗi, không có chữ Việt', () => {
    const codes = en.errors.code as Record<string, string>;
    const viCodes = viDictionary.errors.code as Record<string, string>;
    for (const code of catalog.codes) {
      expect(codes[code], `thiếu câu English cho mã ${code}`).toBeTruthy();
      expect(viCodes[code], `thiếu câu Việt cho mã ${code}`).toBeTruthy();
      expect(codes[code]).not.toMatch(VIETNAMESE);
      const error = new ApiError(400, code, 'Câu tiếng Việt của máy chủ.');
      expect(apiErrorText(error, 'fallback', 'en')).toBe(codes[code]);
    }
  });

  it('bảng câu lỗi theo trường có đủ mọi câu của máy chủ, kết quả không có chữ Việt', () => {
    for (const message of catalog.fieldMessages) {
      expect(FIELD_MESSAGE_KEYS, `thiếu câu English cho: ${message}`).toContain(message);
    }
    const generic = en.errors.fieldGeneric;
    for (const message of catalog.fieldMessages) {
      // Câu có tham số: thay `${...}` bằng giá trị thật.
      const concrete = message.replace(/\$\{[^}]*\}/g, '12');
      const english = fieldErrorText(concrete, generic, 'en');
      expect(english, message).not.toMatch(VIETNAMESE);
      expect(english, message).not.toBe(generic);
      expect(english, message).not.toMatch(/\{\d\}/);
    }
  });

  it('bản Việt giữ câu của máy chủ', () => {
    expect(fieldErrorText('Thiếu mật khẩu.', 'x', 'vi')).toBe('Thiếu mật khẩu.');
    const error = new ApiError(422, 'validation_failed', 'Dữ liệu gửi lên không hợp lệ.', null, {
      fields: [{path: 'password', message: 'Thiếu mật khẩu.'}],
    });
    expect(apiErrorText(error, 'x', 'vi')).toBe('Dữ liệu gửi lên không hợp lệ.');
  });

  it('giữ tham số của câu động', () => {
    expect(fieldErrorText('Không có người dùng bob.', 'x', 'en')).toBe('There is no user "bob".');
    expect(fieldErrorText('Mật khẩu phải có ít nhất 8 ký tự.', 'x', 'en')).toBe('The password must be at least 8 characters.');
    expect(fieldErrorText('x phải trong [0; 3].', 'x', 'en')).toBe('x must be within [0; 3].');
  });

  it('mã chưa biết: câu chung kèm mã, không hiện câu Việt của máy chủ', () => {
    const error = new ApiError(418, 'mot_ma_moi', 'Câu tiếng Việt mới.');
    const text = apiErrorText(error, 'fallback', 'en');
    expect(text).toContain('mot_ma_moi');
    expect(text).not.toMatch(VIETNAMESE);
    expect(apiErrorText(error, 'fallback', 'vi')).toBe('Câu tiếng Việt mới.');
  });

  it('câu theo trường chưa có trong bảng: câu chung bằng tiếng Anh; câu zod tiếng Anh giữ nguyên', () => {
    expect(fieldErrorText('Một câu hoàn toàn mới.', 'Invalid value.', 'en')).toBe('Invalid value.');
    expect(fieldErrorText('Invalid input: expected string, received undefined', 'Invalid value.', 'en')).toBe(
      'Invalid input: expected string, received undefined',
    );
  });
});

const VALIDATION_BODY = {
  error: {
    code: 'validation_failed',
    message: 'Dữ liệu gửi lên không hợp lệ.',
    details: {
      fields: [
        {path: 'login', message: 'Tên đăng nhập không hợp lệ hoặc dành riêng.'},
        {path: 'password', message: 'Mật khẩu quá phổ biến, hãy chọn mật khẩu khác.'},
      ],
    },
  },
};

function expectNoVietnamese() {
  const text = document.body.textContent ?? '';
  expect(text).not.toMatch(VIETNAMESE);
}

describe('lỗi theo trường ở bản English (form với dữ liệu sai)', () => {
  it('đăng nhập: máy chủ trả 422 thì hiện câu English', async () => {
    mockFetch([{method: 'POST', match: url => url.endsWith('/auth/login'), status: 422, body: VALIDATION_BODY}]);
    renderWithProviders(<LoginPage />, '/login', 'en');
    await user.type(screen.getByLabelText(/Username/), 'x');
    await user.type(screen.getByLabelText(/Password/), 'y');
    await user.click(screen.getByRole('button', {name: 'Sign in'}));
    expect(await screen.findByText(/The username is invalid or reserved\./)).toBeInTheDocument();
    expectNoVietnamese();
  });

  it('đăng ký: máy chủ trả 422 thì hiện câu English', async () => {
    mockFetch([
      {match: url => url.endsWith('/auth/config'), status: 200, body: {signupMode: 'open', emailVerificationRequired: true, termsVersion: '1', oauthProviders: []}},
      {method: 'POST', match: url => url.endsWith('/auth/signup'), status: 422, body: VALIDATION_BODY},
      {match: url => url.includes('/users/'), status: 404, body: {error: {code: 'not_found', message: 'Không thấy.'}}},
    ]);
    renderWithProviders(<SignupPage />, '/signup', 'en');
    await user.type(await screen.findByLabelText(/Username/), 'tham-do');
    await user.type(screen.getByLabelText(/^Email/), 'tham@example.test');
    await user.type(screen.getByLabelText(/^Password/), 'Mat-khau-123');
    await user.click(screen.getByRole('checkbox'));
    await user.click(screen.getByRole('button', {name: /Sign up|Create account/}));
    expect(await screen.findByText(/This password is too common/)).toBeInTheDocument();
    expectNoVietnamese();
  });

  it('tạo kho: máy chủ trả 422 thì hiện câu English', async () => {
    mockFetch([
      {match: url => url.endsWith('/me'), status: 200, body: {id: 1, login: 'alice', kind: 'user', isSiteAdmin: false, emailVerified: true}},
      {match: url => url.includes('/orgs'), status: 200, body: []},
      {
        method: 'POST',
        match: url => url.endsWith('/repos'),
        status: 422,
        body: {
          error: {
            code: 'validation_failed',
            message: 'Dữ liệu gửi lên không hợp lệ.',
            details: {fields: [{path: 'name', message: 'Tên kho bản vẽ không hợp lệ.'}]},
          },
        },
      },
    ]);
    renderWithProviders(<NewRepoPage />, '/new', 'en');
    await user.type(await screen.findByLabelText(/Repository name/), 'abc');
    await user.click(screen.getByRole('button', {name: /Create repository/}));
    expect(await screen.findByText('The repository name is invalid.')).toBeInTheDocument();
    expectNoVietnamese();
  });

  it('cài đặt kho: lỗi theo trường của vị trí địa lý hiện câu English', async () => {
    const repo = {
      id: 7,
      owner: {id: 1, login: 'alice', kind: 'user', isSiteAdmin: false},
      name: 'site-plan',
      fullName: 'alice/site-plan',
      visibility: 'private',
      defaultBranch: 'refs/heads/main',
      units: 'm',
      description: 'Fixture',
      myPermission: 'admin',
      createdAt: '2026-11-01T00:00:00Z',
    };
    mockFetch([
      {match: url => url.endsWith('/me'), status: 200, body: {id: 1, login: 'alice', kind: 'user', isSiteAdmin: false, emailVerified: true}},
      {match: url => url.endsWith('/repos/alice/site-plan'), status: 200, body: repo},
      {match: url => url.endsWith('/permission'), status: 200, body: {permission: 'admin', sources: ['owner']}},
      {match: url => url.includes('/branches'), status: 200, body: []},
      {
        method: 'PATCH',
        match: url => url.endsWith('/repos/alice/site-plan'),
        status: 422,
        body: {
          error: {
            code: 'validation_failed',
            message: 'Dữ liệu gửi lên không hợp lệ.',
            details: {fields: [{path: 'georef.epsg', message: 'Mã EPSG không có trong spatial_ref_sys.'}]},
          },
        },
      },
    ]);
    render(
      <QueryClientProvider client={testQueryClient()}>
        <LocaleProvider initial="en">
          <ColorModeProvider>
            <AuthProvider>
              <MemoryRouter initialEntries={['/alice/site-plan/settings']}>
                <Routes>
                  <Route path="/:owner/:repo/settings" element={<RepoSettingsPage />} />
                </Routes>
              </MemoryRouter>
            </AuthProvider>
          </ColorModeProvider>
        </LocaleProvider>
      </QueryClientProvider>,
    );
    await user.type(await screen.findByLabelText(/EPSG code/), '99999');
    await user.type(screen.getByLabelText(/Origin X/), '1');
    await user.type(screen.getByLabelText(/Origin Y/), '1');
    await user.click(screen.getByRole('button', {name: 'Save settings'}));
    await waitFor(() => {
      expect(screen.getByText('The EPSG code is not in spatial_ref_sys.')).toBeInTheDocument();
    });
    expectNoVietnamese();
    expect(translate('errors.generic')).toBeTruthy();
  });
});
