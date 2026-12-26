export type Locale = 'vi' | 'en';

export const LOCALES: readonly Locale[] = ['vi', 'en'];

/** Tên ngôn ngữ viết bằng chính ngôn ngữ đó (giống nhau ở cả hai bản). */
export const LOCALE_NAMES: Record<Locale, string> = {vi: 'Tiếng Việt', en: 'English'};

/**
 * Cùng hình dạng với từ điển gốc: mọi lá là `string`. Từ điển `en` khai báo
 * theo kiểu này nên thiếu khóa hay thừa khóa so với `vi` là lỗi typecheck.
 */
export type SameShape<T> = {[K in keyof T]: T[K] extends string ? string : SameShape<T[K]>};

/** Mọi đường dẫn tới lá, dạng `"ns.group.key"`. */
export type Leaves<T, P extends string = ''> = {
  [K in keyof T & string]: T[K] extends string ? `${P}${K}` : Leaves<T[K], `${P}${K}.`>;
}[keyof T & string];
