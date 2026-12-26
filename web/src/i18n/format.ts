import type {Locale} from './types';

export type Param = string | number;

/**
 * Định dạng chuỗi từ điển. Cú pháp (một phần nhỏ của ICU MessageFormat):
 * - `{name}`: thay bằng tham số, giữ nguyên (không tự thêm dấu phân cách số,
 *   để mã EPSG, số PR, năm… không bị đổi);
 * - `{n, number}`: số theo ngôn ngữ (`1.234` ở vi, `1,234` ở en);
 * - `{n, plural, one {...} other {...}}` (và `=0 {...}`): chọn nhánh theo
 *   `Intl.PluralRules`; `#` trong nhánh là số đã định dạng theo ngôn ngữ.
 * Tham số thiếu được giữ nguyên `{name}` để dễ thấy khi rà.
 */
export function formatParts<T>(
  template: string,
  locale: Locale,
  params: Record<string, Param | T> | undefined,
): (string | T)[] {
  const out: (string | T)[] = [];
  let text = '';
  let i = 0;
  while (i < template.length) {
    const ch = template[i];
    if (ch !== '{') {
      text += ch;
      i += 1;
      continue;
    }
    const end = matchingBrace(template, i);
    if (end === -1) {
      text += template.slice(i);
      break;
    }
    const inner = template.slice(i + 1, end);
    i = end + 1;
    const replaced = expand(inner, locale, params);
    for (const part of replaced) {
      if (typeof part === 'string') text += part;
      else {
        if (text !== '') out.push(text);
        text = '';
        out.push(part);
      }
    }
  }
  if (text !== '' || out.length === 0) out.push(text);
  return out;
}

export function formatText(template: string, locale: Locale, params?: Record<string, Param>): string {
  return formatParts<never>(template, locale, params).join('');
}

function matchingBrace(text: string, start: number): number {
  let depth = 0;
  for (let i = start; i < text.length; i += 1) {
    if (text[i] === '{') depth += 1;
    else if (text[i] === '}') {
      depth -= 1;
      if (depth === 0) return i;
    }
  }
  return -1;
}

function formatNumber(value: number, locale: Locale): string {
  return new Intl.NumberFormat(locale === 'vi' ? 'vi-VN' : 'en-US').format(value);
}

function expand<T>(inner: string, locale: Locale, params: Record<string, Param | T> | undefined): (string | T)[] {
  const comma = inner.indexOf(',');
  const name = (comma === -1 ? inner : inner.slice(0, comma)).trim();
  const value = params?.[name];
  if (comma === -1) {
    if (value === undefined) return [`{${inner}}`];
    if (typeof value === 'number') return [String(value)];
    return [value];
  }
  const rest = inner.slice(comma + 1);
  const comma2 = rest.indexOf(',');
  const kind = (comma2 === -1 ? rest : rest.slice(0, comma2)).trim();
  if (kind === 'number') {
    return [typeof value === 'number' ? formatNumber(value, locale) : String(value ?? `{${name}}`)];
  }
  if (kind === 'plural' && comma2 !== -1) {
    const count = typeof value === 'number' ? value : Number(value);
    const branches = parseBranches(rest.slice(comma2 + 1));
    const exact = branches.get(`=${count}`);
    const category = new Intl.PluralRules(locale === 'vi' ? 'vi-VN' : 'en-US').select(count);
    const chosen = exact ?? branches.get(category) ?? branches.get('other') ?? '';
    const withCount = chosen.replace(/#/g, Number.isFinite(count) ? formatNumber(count, locale) : String(value));
    return formatParts(withCount, locale, params);
  }
  return [`{${inner}}`];
}

function parseBranches(text: string): Map<string, string> {
  const branches = new Map<string, string>();
  let i = 0;
  while (i < text.length) {
    while (i < text.length && /\s/.test(text[i] ?? '')) i += 1;
    const open = text.indexOf('{', i);
    if (open === -1) break;
    const key = text.slice(i, open).trim();
    const close = matchingBrace(text, open);
    if (close === -1) break;
    branches.set(key, text.slice(open + 1, close));
    i = close + 1;
  }
  return branches;
}
