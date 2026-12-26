import type {FeedEvent} from '../api/client';
import type {Locale} from '../i18n/types';

/** Các lần push liền ngày của cùng người, cùng kho, cùng nhánh; hoặc một sự kiện khác. */
export interface ActivityRow {
  readonly id: number;
  /** Sự kiện để dựng câu; với push thì `data` chỉ còn số commit đã cộng. */
  readonly event: FeedEvent;
  /** Các lần push được gộp, mới nhất trước; rỗng với sự kiện khác. */
  readonly pushes: readonly FeedEvent[];
}

export interface ActivityDay {
  /** `YYYY-MM-DD` theo múi giờ của máy người xem. */
  readonly key: string;
  readonly rows: readonly ActivityRow[];
}

function localDay(date: Date): string {
  const pad = (value: number) => String(value).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

/** Tổng số commit; một lần push không rõ số (sự kiện cũ) thì cả hàng không ghi số. */
function pushTotals(pushes: readonly FeedEvent[]): Record<string, unknown> {
  let commitCount = 0;
  let commitCountCapped = false;
  for (const push of pushes) {
    const data: Record<string, unknown> = push.data ?? {};
    if (typeof data.commitCount !== 'number') return {};
    commitCount += data.commitCount;
    commitCountCapped ||= data.commitCountCapped === true;
  }
  return {commitCount, commitCountCapped};
}

/**
 * Chia hoạt động theo ngày rồi gộp push. Luôn tính trên toàn bộ sự kiện đã tải,
 * nên trang tải thêm tự nhập vào ngày và hàng đang có.
 */
export function groupActivity(events: readonly FeedEvent[]): ActivityDay[] {
  const days = new Map<string, Map<string, FeedEvent[]>>();
  for (const event of events) {
    const dayKey = localDay(new Date(event.at));
    let rows = days.get(dayKey);
    if (rows === undefined) {
      rows = new Map();
      days.set(dayKey, rows);
    }
    const rowKey =
      event.type === 'push'
        ? JSON.stringify([event.repo.owner, event.repo.name, event.ref, event.actor?.id ?? null])
        : String(event.id);
    const row = rows.get(rowKey);
    if (row === undefined) rows.set(rowKey, [event]);
    else row.push(event);
  }
  return [...days].map(([key, rows]) => ({
    key,
    rows: [...rows.values()].map(items => {
      const first = items[0] as FeedEvent;
      return first.type === 'push'
        ? {id: first.id, event: {...first, data: pushTotals(items)}, pushes: items}
        : {id: first.id, event: first, pushes: []};
    }),
  }));
}

/** Ngày hôm nay hay hôm qua thì trả tên gọi, còn lại `null`. */
export function relativeDay(key: string, now: Date): 'today' | 'yesterday' | null {
  if (key === localDay(now)) return 'today';
  const yesterday = new Date(now.getFullYear(), now.getMonth(), now.getDate() - 1);
  return key === localDay(yesterday) ? 'yesterday' : null;
}

/** "25 tháng 11" / "November 25"; khác năm nay thì kèm năm. */
export function dayLabel(key: string, now: Date, locale: Locale): string {
  const [year, month, day] = key.split('-').map(Number) as [number, number, number];
  return new Intl.DateTimeFormat(locale === 'vi' ? 'vi-VN' : 'en-US', {
    day: 'numeric',
    month: 'long',
    ...(year === now.getFullYear() ? {} : {year: 'numeric'}),
  }).format(new Date(year, month - 1, day));
}
