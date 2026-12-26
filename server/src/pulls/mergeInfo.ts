/**
 * Kết quả thử gộp của một cặp commit, nhớ trong bộ nhớ.
 *
 * Kết quả chỉ phụ thuộc hai commit nên không bao giờ cũ: nhánh đi tiếp thì cặp
 * commit khác, tức khóa khác. Tối đa `CONCURRENCY` phép thử chạy cùng lúc trong cả
 * tiến trình, vì mỗi phép giữ một kết nối và có thể nạp ba cây.
 */

import type { Pool } from 'pg';

import { planMerge, type BranchHead, type MergePlan } from './merge.js';
import type { PullConflict } from './repository.js';

const CONCURRENCY = 3;
const MAX_ENTRIES = 1000;

export interface MergeInfo {
  readonly mergeable: boolean;
  readonly ahead: number;
  readonly behind: number;
  /** Tối đa 50 xung đột; rỗng khi gộp được. */
  readonly conflicts: readonly PullConflict[];
}

/** Tối đa 50 xung đột, theo thứ tự của `planMerge` (dùng chung với lỗi 409). */
export function toPullConflicts(conflicts: MergePlan['conflicts']): PullConflict[] {
  return conflicts.slice(0, 50).map((conflict) => ({
    oid: conflict.oid,
    layer: conflict.layer,
    kind: conflict.kind,
  }));
}

export type MergeInfoReader = (repoId: number, base: BranchHead, head: BranchHead) => Promise<MergeInfo>;

/** Cho các danh sách: một pull request không thử gộp được (dữ liệu hỏng) thì ghi log và trả `null`. */
export async function mergeInfoOrNull(
  read: MergeInfoReader,
  repoId: number,
  base: BranchHead,
  head: BranchHead,
): Promise<MergeInfo | null> {
  try {
    return await read(repoId, base, head);
  } catch (error) {
    console.error(`[pulls] khong thu gop duoc kho ${repoId}: ${base.refName} <- ${head.refName}`, error);
    return null;
  }
}

/** Thêm bộ nhớ LRU và giới hạn số việc cùng lúc cho một phép tính. */
export function cachedMergeInfo(
  compute: MergeInfoReader,
  limits: { readonly concurrency: number; readonly maxEntries: number } = {
    concurrency: CONCURRENCY,
    maxEntries: MAX_ENTRIES,
  },
): MergeInfoReader {
  // `Map` giữ thứ tự chèn: đọc lại thì chèn lại cuối, phần tử đầu là cũ nhất.
  const done = new Map<string, MergeInfo>();
  const running = new Map<string, Promise<MergeInfo>>();
  const waiting: Array<() => void> = [];
  let active = 0;

  const run = async (repoId: number, base: BranchHead, head: BranchHead): Promise<MergeInfo> => {
    // Người vừa xong nhường thẳng chỗ cho người đang đợi, nên `active` không giảm lúc đó.
    if (active >= limits.concurrency) await new Promise<void>((resolve) => waiting.push(resolve));
    else active += 1;
    try {
      return await compute(repoId, base, head);
    } finally {
      const next = waiting.shift();
      if (next !== undefined) next();
      else active -= 1;
    }
  };

  return async (repoId, base, head) => {
    const key = `${repoId}:${base.commit}:${head.commit}`;
    const known = done.get(key);
    if (known !== undefined) {
      done.delete(key);
      done.set(key, known);
      return known;
    }
    const pending = running.get(key);
    if (pending !== undefined) return pending;

    const started = run(repoId, base, head);
    running.set(key, started);
    try {
      const info = await started;
      done.set(key, info);
      if (done.size > limits.maxEntries) {
        const oldest = done.keys().next().value;
        if (oldest !== undefined) done.delete(oldest);
      }
      return info;
    } finally {
      running.delete(key);
    }
  };
}

/** Bộ đọc dùng cho API: tính bằng `planMerge`. */
export function createMergeInfo(pool: Pool): MergeInfoReader {
  return cachedMergeInfo(async (repoId, base, head) => {
    const client = await pool.connect();
    try {
      const plan = await planMerge(client, repoId, base, head);
      return {
        mergeable: plan.conflicts.length === 0,
        ahead: plan.ahead,
        behind: plan.behind,
        conflicts: toPullConflicts(plan.conflicts),
      };
    } finally {
      client.release();
    }
  });
}
