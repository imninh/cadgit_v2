import {describe, expect, it} from 'vitest';

import type {FeedEvent} from './api/client';
import {dayLabel, groupActivity, relativeDay} from './lib/activityGroups';

/** Giờ địa phương của máy chạy test, nên kết quả không phụ thuộc múi giờ. */
const at = (day: number, hour: number) => new Date(2026, 11, day, hour, 30).toISOString();
const REPO = {owner: 'mo-than-a', name: 'hien-trang', fullName: 'mo-than-a/hien-trang'};

let nextId = 1000;
function event(day: number, hour: number, extra: Partial<FeedEvent> = {}): FeedEvent {
  nextId -= 1;
  return {
    id: nextId,
    type: 'push',
    actor: {id: 1, login: 'tham-do', name: 'Thăm dò'},
    at: at(day, hour),
    ref: 'refs/heads/main',
    data: {commitCount: 2, commitCountCapped: false},
    repo: REPO,
    ...extra,
  };
}

describe('gộp hoạt động', () => {
  it('push cùng người, kho, nhánh trong ngày thành một hàng, cộng số commit', () => {
    const days = groupActivity([event(23, 10), event(23, 0), event(22, 23)]);
    expect(days.map(day => [day.key, day.rows.length])).toEqual([['2026-12-23', 1], ['2026-12-22', 1]]);
    expect(days[0]?.rows[0]?.pushes).toHaveLength(2);
    expect(days[0]?.rows[0]?.event.data).toEqual({commitCount: 4, commitCountCapped: false});
  });

  it('khác người, kho hay nhánh thì tách hàng; push xen giữa vẫn gộp', () => {
    const days = groupActivity([
      event(23, 12),
      event(23, 11, {actor: {id: 2, login: 'thiet-ke', name: 'Thiết kế'}}),
      event(23, 10, {ref: 'refs/heads/phu'}),
      event(23, 9, {repo: {owner: 'mo-than-a', name: 'du-an', fullName: 'mo-than-a/du-an'}}),
      event(23, 8, {type: 'pull_open', data: {number: 1, title: 'a'}}),
      event(23, 7, {type: 'pull_open', data: {number: 2, title: 'b'}}),
      event(23, 6),
    ]);
    expect(days[0]?.rows.map(row => row.pushes.length)).toEqual([2, 1, 1, 1, 0, 0]);
  });

  it('một lần push quá 100 thì tổng giữ dấu cộng; thiếu số thì không ghi số', () => {
    const capped = event(23, 9, {data: {commitCount: 100, commitCountCapped: true}});
    expect(groupActivity([event(23, 10), capped])[0]?.rows[0]?.event.data).toEqual({commitCount: 102, commitCountCapped: true});
    expect(groupActivity([event(23, 10), event(23, 9, {data: {}})])[0]?.rows[0]?.event.data).toEqual({});
  });

  it('trang tải thêm nhập vào ngày và hàng đang có, hàng giữ nguyên khóa', () => {
    const first = [event(23, 12), event(23, 11)];
    const more = [event(23, 10), event(22, 10)];
    const before = groupActivity(first);
    const after = groupActivity([...first, ...more]);
    expect(after).toHaveLength(2);
    expect(after[0]?.rows[0]?.id).toBe(before[0]?.rows[0]?.id);
    expect(after[0]?.rows[0]?.pushes).toHaveLength(3);
  });

  it('tên ngày: hôm nay, hôm qua, ngày tháng, kèm năm khi khác năm', () => {
    const now = new Date(2026, 11, 23, 0, 5);
    expect(relativeDay('2026-12-23', now)).toBe('today');
    expect(relativeDay('2026-12-22', now)).toBe('yesterday');
    expect(relativeDay('2026-11-25', now)).toBeNull();
    expect(relativeDay('2026-12-31', new Date(2027, 0, 1))).toBe('yesterday');
    expect(dayLabel('2026-11-25', now, 'vi')).toBe('25 tháng 11');
    expect(dayLabel('2026-11-25', now, 'en')).toBe('November 25');
    expect(dayLabel('2025-11-25', now, 'en')).toBe('November 25, 2025');
  });
});
