import {createContext, Fragment, useCallback, useContext, useEffect, useMemo, useState} from 'react';
import type {ReactNode} from 'react';

import {en} from './en';
import {formatParts, formatText, type Param} from './format';
import type {Leaves, Locale} from './types';
import {vi} from './vi';

export type MessageKey = Leaves<typeof vi>;
export type Params = Record<string, Param>;

export const LOCALE_STORAGE_KEY = 'cadgit.locale';

const DICTS = {vi, en} as const;

/**
 * Ngôn ngữ hiện hành cho mã không phải React (lib/*.ts tạo chữ). Provider
 * đặt giá trị này mỗi lần render, trước khi con của nó render, nên hàm lib
 * gọi trong lúc render luôn thấy đúng ngôn ngữ.
 */
let currentLocale: Locale = 'vi';

export function getLocale(): Locale {
  return currentLocale;
}

/** Cho test: trả ngôn ngữ hiện hành về mặc định giữa các test. */
export function resetLocale(): void {
  currentLocale = 'vi';
}

function lookup(locale: Locale, key: string): string {
  let node: unknown = DICTS[locale];
  for (const part of key.split('.')) {
    if (typeof node !== 'object' || node === null) return key;
    node = (node as Record<string, unknown>)[part];
  }
  return typeof node === 'string' ? node : key;
}

/** Có khóa này trong từ điển không (dùng cho mã lỗi API tra theo `code`). */
export function hasMessage(key: string): boolean {
  return lookup('vi', key) !== key;
}

/** Dịch ngoài React (theo ngôn ngữ hiện hành). */
export function translate(key: MessageKey, params?: Params): string {
  return formatText(lookup(currentLocale, key), currentLocale, params);
}

/** Dịch theo khóa động (đã kiểm `hasMessage`). */
export function translateDynamic(key: string, params?: Params, locale: Locale = currentLocale): string {
  return formatText(lookup(locale, key), locale, params);
}

export interface TFunction {
  (key: MessageKey, params?: Params): string;
  /** Như `t` nhưng tham số có thể là phần tử React (liên kết, chữ đậm…). */
  rich: (key: MessageKey, params: Record<string, Param | ReactNode>) => ReactNode;
  locale: Locale;
}

export function makeT(locale: Locale): TFunction {
  const t = ((key: MessageKey, params?: Params) => formatText(lookup(locale, key), locale, params)) as TFunction;
  t.rich = (key, params) => {
    const parts = formatParts<ReactNode>(lookup(locale, key), locale, params as Record<string, Param | ReactNode>);
    return <>{parts.map((part, index) => <Fragment key={index}>{part}</Fragment>)}</>;
  };
  t.locale = locale;
  return t;
}

function readSaved(): Locale {
  try {
    const saved = window.localStorage.getItem(LOCALE_STORAGE_KEY);
    if (saved === 'vi' || saved === 'en') return saved;
  } catch {
    // localStorage không dùng được: dùng mặc định.
  }
  return 'vi';
}

interface LocaleState {
  locale: Locale;
  setLocale: (locale: Locale) => void;
  t: TFunction;
}

/**
 * Ngoài provider (test render thẳng một thành phần): tiếng Việt, không đổi được.
 */
const DEFAULT_STATE: LocaleState = {locale: 'vi', setLocale: () => {}, t: makeT('vi')};

const LocaleContext = createContext<LocaleState>(DEFAULT_STATE);

/**
 * Ngôn ngữ giao diện: mặc định `vi`, không dò theo trình duyệt;
 * lựa chọn lưu ở localStorage `cadgit.locale`; đặt `<html lang>`.
 */
export function LocaleProvider({children, initial}: {children: ReactNode; initial?: Locale}) {
  const [locale, setLocaleState] = useState<Locale>(() => initial ?? readSaved());
  currentLocale = locale;

  const setLocale = useCallback((next: Locale) => {
    currentLocale = next;
    setLocaleState(next);
    try {
      window.localStorage.setItem(LOCALE_STORAGE_KEY, next);
    } catch {
      // Bỏ qua khi không ghi được.
    }
  }, []);

  useEffect(() => {
    document.documentElement.lang = locale;
    document.title = lookup(locale, 'header.documentTitle');
  }, [locale]);

  const value = useMemo(() => ({locale, setLocale, t: makeT(locale)}), [locale, setLocale]);
  return <LocaleContext.Provider value={value}>{children}</LocaleContext.Provider>;
}

function useLocaleState(): LocaleState {
  return useContext(LocaleContext);
}

export function useLocale(): {locale: Locale; setLocale: (locale: Locale) => void} {
  const {locale, setLocale} = useLocaleState();
  return {locale, setLocale};
}

export function useT(): TFunction {
  return useLocaleState().t;
}
