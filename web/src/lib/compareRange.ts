import type {CommitSummary} from '../api/client';
import {buildRange} from './parseRange';

export type PickedCommit = Pick<CommitSummary, 'hash' | 'time' | 'generation'>;

/**
 * Khoảng so sánh của hai commit đã chọn: base là commit đứng dưới trong danh
 * sách (`generation DESC, hash DESC`). Tổ tiên luôn có `generation` nhỏ hơn nên
 * cũng luôn là base, kể cả khi các commit ở giữa chưa nạp hoặc bị lọc.
 */
export function pickedRange(a: PickedCommit, b: PickedCommit): string {
  const [base, head] = isBelow(a, b) ? [a, b] : [b, a];
  return buildRange(base.hash, head.hash);
}

function isBelow(a: PickedCommit, b: PickedCommit): boolean {
  if (a.generation !== undefined && b.generation !== undefined && a.generation !== b.generation) {
    return a.generation < b.generation;
  }
  if (a.generation === undefined && a.time !== b.time) return a.time < b.time;
  return a.hash < b.hash;
}

export function isFullHash(ref: string): boolean {
  return /^[0-9a-f]{64}$/.test(ref);
}
