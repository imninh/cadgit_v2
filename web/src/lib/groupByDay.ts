import {getLocale} from '../i18n/LocaleContext';
import type {Locale} from '../i18n/types';

export interface DatedItem {
  time: string;
}

export interface DayGroup<T> {
  /** Khóa `YYYY-MM-DD` (UTC) để React key. */
  key: string;
  /** Tiêu đề hiển thị theo ngôn ngữ đang chọn. */
  label: string;
  commits: T[];
}

const dayFormats = new Map<Locale, Intl.DateTimeFormat>();

function dayFormat(locale: Locale): Intl.DateTimeFormat {
  let format = dayFormats.get(locale);
  if (format === undefined) {
    format = new Intl.DateTimeFormat(locale === 'vi' ? 'vi-VN' : 'en-US', {
      weekday: 'long',
      day: 'numeric',
      month: locale === 'vi' ? 'numeric' : 'long',
      year: 'numeric',
      timeZone: 'UTC',
    });
    dayFormats.set(locale, format);
  }
  return format;
}

/** Gom commit theo ngày (giữ đúng thứ tự server đưa vào). */
export function groupByDay<T extends DatedItem>(items: T[]): Array<DayGroup<T>> {
  const format = dayFormat(getLocale());
  const groups: Array<DayGroup<T>> = [];
  for (const item of items) {
    const key = item.time.slice(0, 10);
    const last = groups[groups.length - 1];
    if (last !== undefined && last.key === key) {
      last.commits.push(item);
    } else {
      groups.push({key, label: format.format(new Date(`${key}T00:00:00Z`)), commits: [item]});
    }
  }
  return groups;
}
