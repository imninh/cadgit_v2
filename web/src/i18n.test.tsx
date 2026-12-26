import {screen} from '@testing-library/react';
import {describe, expect, it} from 'vitest';

import {AppHeader} from './components/AppHeader';
import {apiErrorText, LOCALE_STORAGE_KEY, makeT, translate, useT} from './i18n';
import {formatText} from './i18n/format';
import {en} from './i18n/en';
import {vi} from './i18n/vi';
import {ApiError} from './api/client';
import {mockFetch, renderWithProviders, user} from './testing';

function keyPaths(node: unknown, prefix = ''): string[] {
  if (typeof node === 'string') return [prefix];
  return Object.entries(node as Record<string, unknown>).flatMap(([key, value]) =>
    keyPaths(value, prefix === '' ? key : `${prefix}.${key}`),
  );
}

const anonymous = [
  {match: (url: string) => url.endsWith('/api/v1/me'), status: 401, body: {error: {code: 'unauthenticated', message: 'Cần đăng nhập.'}}},
];

function Probe() {
  const t = useT();
  return <p data-testid="probe">{t('header.signIn')}</p>;
}

describe('i18n: từ điển', () => {
  it('vi và en có cùng tập khóa, không lá nào rỗng', () => {
    const viKeys = keyPaths(vi).sort();
    expect(keyPaths(en).sort()).toEqual(viKeys);
    for (const key of viKeys) {
      expect(makeT('vi')(key as never).length, key).toBeGreaterThan(0);
      expect(makeT('en')(key as never).length, key).toBeGreaterThan(0);
    }
  });

  it('thay tham số, giữ nguyên số không định dạng ở {name}', () => {
    expect(formatText('Thông báo: {count} chưa đọc', 'vi', {count: 3})).toBe('Thông báo: 3 chưa đọc');
    expect(formatText('EPSG:{code}', 'en', {code: 4326})).toBe('EPSG:4326');
    expect(formatText('Thiếu {x}', 'vi')).toBe('Thiếu {x}');
  });

  it('{n, number} theo ngôn ngữ', () => {
    expect(formatText('{n, number} object', 'vi', {n: 2148})).toBe('2.148 object');
    expect(formatText('{n, number} objects', 'en', {n: 2148})).toBe('2,148 objects');
  });

  it('số nhiều tiếng Anh (one/other, =0) và tham số lồng trong nhánh', () => {
    const tpl = '{count, plural, =0 {No commits} one {# commit on {branch}} other {# commits on {branch}}}';
    expect(formatText(tpl, 'en', {count: 0, branch: 'main'})).toBe('No commits');
    expect(formatText(tpl, 'en', {count: 1, branch: 'main'})).toBe('1 commit on main');
    expect(formatText(tpl, 'en', {count: 1200, branch: 'dev'})).toBe('1,200 commits on dev');
    expect(formatText('{count, plural, other {# commit}}', 'vi', {count: 5})).toBe('5 commit');
  });

  it('lỗi API: bản Anh theo mã, bản Việt giữ câu server, mã lạ: bản Việt giữ câu server, bản Anh câu chung kèm mã', () => {
    const known = new ApiError(429, 'rate_limited', 'Quá nhiều lần đăng nhập sai. Hãy thử lại sau.');
    expect(apiErrorText(known, 'x', 'vi')).toBe('Quá nhiều lần đăng nhập sai. Hãy thử lại sau.');
    expect(apiErrorText(known, 'x', 'en')).toBe('Too many attempts. Try again later.');
    const unknown = new ApiError(400, 'some_new_code', 'Câu của server.');
    expect(apiErrorText(unknown, 'x', 'vi')).toBe('Câu của server.');
    expect(apiErrorText(unknown, 'x', 'en')).toBe('The server returned an error (some_new_code).');
    expect(apiErrorText(new Error('boom'), 'Dự phòng', 'vi')).toBe('Dự phòng');
  });

  it('ngoài provider: mặc định tiếng Việt', () => {
    expect(translate('header.signIn')).toBe('Đăng nhập');
  });
});

describe('i18n: đổi ngôn ngữ', () => {
  it('mặc định tiếng Việt và đặt <html lang="vi">', async () => {
    mockFetch(anonymous);
    renderWithProviders(<Probe />);
    expect(screen.getByTestId('probe')).toHaveTextContent('Đăng nhập');
    expect(document.documentElement.lang).toBe('vi');
  });

  it('nút ở đầu trang đổi sang English khi chưa đăng nhập, lưu localStorage, đặt lang', async () => {
    mockFetch(anonymous);
    renderWithProviders(<AppHeader />);
    expect(await screen.findByRole('link', {name: 'Đăng nhập'})).toBeInTheDocument();
    await user.click(screen.getByRole('button', {name: /Ngôn ngữ: Tiếng Việt/}));
    const vietnamese = await screen.findByRole('menuitemradio', {name: 'Tiếng Việt'});
    expect(vietnamese).toHaveAttribute('aria-checked', 'true');
    await user.click(screen.getByRole('menuitemradio', {name: 'English'}));
    expect(await screen.findByRole('link', {name: 'Sign in'})).toBeInTheDocument();
    expect(screen.getByRole('link', {name: 'Sign up'})).toBeInTheDocument();
    expect(screen.getByRole('button', {name: /Language: English/})).toBeInTheDocument();
    expect(window.localStorage.getItem(LOCALE_STORAGE_KEY)).toBe('en');
    expect(document.documentElement.lang).toBe('en');
  });

  it('nhớ lựa chọn: lần mở sau đọc từ localStorage', () => {
    window.localStorage.setItem(LOCALE_STORAGE_KEY, 'en');
    mockFetch(anonymous);
    renderWithProviders(<Probe />);
    expect(screen.getByTestId('probe')).toHaveTextContent('Sign in');
  });

  it('giá trị lạ trong localStorage thì về tiếng Việt', () => {
    window.localStorage.setItem(LOCALE_STORAGE_KEY, 'fr');
    mockFetch(anonymous);
    renderWithProviders(<Probe />);
    expect(screen.getByTestId('probe')).toHaveTextContent('Đăng nhập');
  });
});
