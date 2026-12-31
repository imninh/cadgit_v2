import {screen} from '@testing-library/react';
import {readFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {describe, expect, it} from 'vitest';

import {renderMarkdown} from './lib/markdown';
import {renderWithProviders} from './testing';
import {LegalDocPage} from './pages/LegalDocPage';

describe('renderMarkdown (an toan, khong innerHTML)', () => {
  it('tieu de, doan, dam, danh sach', async () => {
    const {container} = renderWithProviders(
      <div>{renderMarkdown('# Tieu de\n\nDoan **dam**.\n\n- mot\n- hai\n', 't')}</div>,
      '/',
    );
    expect(container.querySelector('h1')?.textContent).toBe('Tieu de');
    expect(container.querySelector('strong')?.textContent).toBe('dam');
    expect(container.querySelectorAll('li')).toHaveLength(2);
  });

  it('thoat HTML thay vi thuc thi', async () => {
    const {container} = renderWithProviders(
      <div>{renderMarkdown('<script>alert(1)</script>\n\n<img src=x onerror=y>\n', 'x')}</div>,
      '/',
    );
    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('img')).toBeNull();
    expect(container.textContent).toContain('<script>alert(1)</script>');
  });

  it('code span hien dang ma', async () => {
    const {container} = renderWithProviders(
      <div>{renderMarkdown('Dung `GET /auth/config` de xem.\n', 'c')}</div>,
      '/',
    );
    expect(container.querySelector('code')?.textContent).toBe('GET /auth/config');
  });

  it('lien ket la thi giu, javascript: thi vo hieu', async () => {
    const {container} = renderWithProviders(
      <div>{renderMarkdown('[trong](/terms) [ngoai](https://example.test) [xau](javascript:alert(1))\n', 'l')}</div>,
      '/',
    );
    const links = container.querySelectorAll('a');
    expect(links).toHaveLength(2);
    expect(links[0]?.getAttribute('href')).toBe('/terms');
    expect(container.textContent).toContain('xau (javascript:alert(1))');
  });

  it('bang du lieu', async () => {
    const {container} = renderWithProviders(
      <div>{renderMarkdown('| A | B |\n|---|---|\n| 1 | 2 |\n', 'b')}</div>,
      '/',
    );
    expect(container.querySelector('table')).not.toBeNull();
    expect(container.querySelector('th')?.textContent).toBe('A');
    expect(container.querySelector('td')?.textContent).toBe('1');
  });
});

describe('LegalDocPage', () => {
  it('trang terms hien noi dung that tu legal/terms.md', async () => {
    renderWithProviders(<LegalDocPage kind="terms" />, '/terms');
    expect(await screen.findByRole('heading', {name: 'Điều khoản dịch vụ'})).toBeInTheDocument();
    expect(screen.queryByText(/Bản nháp/)).toBeNull();
    expect(screen.getAllByRole('heading', {level: 1})).toHaveLength(1);
    expect(screen.getByText(/Phiên bản:/)).toBeInTheDocument();
  });

  it('trang privacy hien bang du lieu', async () => {
    const {container} = renderWithProviders(<LegalDocPage kind="privacy" />, '/privacy');
    expect(await screen.findByRole('heading', {name: 'Chính sách quyền riêng tư'})).toBeInTheDocument();
    expect(container.querySelector('table')).not.toBeNull();
    expect(screen.getByText(/Nghị định 13\/2023/)).toBeInTheDocument();
  });
});

/** Bản dịch English của văn bản pháp lý (`legal/en/*.md`). */
describe('LegalDocPage bản English', () => {
  const VIETNAMESE = /[\u00C0-\u1EF9]/;
  const read = (name: string) => readFileSync(resolve(process.cwd(), '..', 'legal', name), 'utf8');

  it('trang terms hiện bản dịch, không còn dòng "chỉ có tiếng Việt"', async () => {
    const {container} = renderWithProviders(<LegalDocPage kind="terms" />, '/terms', 'en');
    expect(await screen.findByRole('heading', {name: 'Terms of Service'})).toBeInTheDocument();
    expect(screen.getByText(/Reference translation only/)).toBeInTheDocument();
    expect(screen.getByText(/Who can use it/)).toBeInTheDocument();
    expect(screen.queryByText(/only available in Vietnamese/)).toBeNull();
    expect(container.querySelector('[lang="vi"]')).toBeNull();
    expect(container.textContent ?? '').not.toMatch(VIETNAMESE);
  });

  it('trang privacy hiện bản dịch và bảng dữ liệu', async () => {
    const {container} = renderWithProviders(<LegalDocPage kind="privacy" />, '/privacy', 'en');
    expect(await screen.findByRole('heading', {name: 'Privacy Policy'})).toBeInTheDocument();
    expect(container.querySelector('table')).not.toBeNull();
    expect(screen.getByText(/Decree 13\/2023/)).toBeInTheDocument();
    expect(container.textContent ?? '').not.toMatch(VIETNAMESE);
  });

  it('bản Việt vẫn hiện bản Việt', async () => {
    renderWithProviders(<LegalDocPage kind="terms" />, '/terms', 'vi');
    expect(await screen.findByText(/Ai được dùng/)).toBeInTheDocument();
  });

  it('ba tệp bản dịch giữ nguyên các chỗ trống, ghi rõ là bản tham khảo, không có chữ Việt', () => {
    for (const name of ['terms.md', 'privacy.md', 'eula.md']) {
      const vi = read(name);
      const en = read(`en/${name}`);
      const placeholders = (text: string) => [...new Set(text.match(/<[a-z]+(?:-[a-z]+)+>/g) ?? [])].filter(p => !p.startsWith('<id'));
      expect(placeholders(en).sort(), name).toEqual(placeholders(vi).sort());
      expect(en).toMatch(/Reference translation only/);
      expect(en, name).not.toMatch(VIETNAMESE);
    }
  });
});
