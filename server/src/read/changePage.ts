/**
 * Phân trang danh sách thay đổi — dùng chung cho chi tiết commit, so
 * sánh và chi tiết pull request.
 *
 * Thứ tự cố định: layer KEY (layer mới, không có thì layer cũ), rồi `oid`, đều
 * theo thứ tự mã ký tự. Commit phân trang trong SQL (`COLLATE "C"`), so sánh cắt
 * trong bộ nhớ; hai nơi phải ra cùng thứ tự.
 */

import { compareCodePoints, type Change, type ChangeKind } from '@cadgit/core';

import { ApiError } from '../http/errors.js';

/** Số dòng mặc định của một trang, cũng là số dòng đầu trong chi tiết PR. */
export const DEFAULT_CHANGES = 500;
/** Số dòng tối đa của một trang. */
export const MAX_CHANGES = 1000;
/** Trên số này không dựng GeoJSON của diff. */
export const MAX_DIFF_CHANGES = 20_000;

/** Tham số trang. */
export interface ChangePageOptions {
  readonly offset: number;
  readonly limit: number;
  /** KEY: chỉ lấy thay đổi có layer cũ hoặc layer mới đúng KEY này. */
  readonly layer?: string | undefined;
}

export const FIRST_CHANGES: ChangePageOptions = { offset: 0, limit: DEFAULT_CHANGES };

/** Số thay đổi theo từng loại. */
export type ChangeKinds = Record<ChangeKind, number>;

export function emptyKinds(): ChangeKinds {
  return { add: 0, delete: 0, modify: 0, move: 0 };
}

/** Một trang thay đổi kèm tổng số (tổng tính trên mọi trang, theo `layer`). */
export interface ChangePage<T> {
  readonly changes: T[];
  readonly totalChanges: number;
  readonly changeKinds: ChangeKinds;
}

/** Cắt một trang từ danh sách đầy đủ. */
export function pageOf(all: readonly Change[], options: ChangePageOptions): ChangePage<Change> {
  const { layer } = options;
  const matching =
    layer === undefined ? [...all] : all.filter((change) => change.oldLayer === layer || change.newLayer === layer);
  const kinds = emptyKinds();
  for (const change of matching) kinds[change.change] += 1;
  const keyOf = (change: Change): string => change.newLayer ?? change.oldLayer ?? '';
  matching.sort((a, b) => compareCodePoints(keyOf(a), keyOf(b)) || compareCodePoints(a.oid, b.oid));
  return {
    changes: matching.slice(options.offset, options.offset + options.limit),
    totalChanges: matching.length,
    changeKinds: kinds,
  };
}

/** Diff quá lớn thì không dựng hình: trả 409 để người gọi chuyển sang danh sách. */
export function assertDrawableDiff(changeCount: number): void {
  if (changeCount <= MAX_DIFF_CHANGES) return;
  throw new ApiError(409, 'diff_too_large', 'Quá nhiều thay đổi để vẽ trên một bản đồ.', {
    changeCount,
    max: MAX_DIFF_CHANGES,
  });
}
