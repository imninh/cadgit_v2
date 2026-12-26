/**
 * Đồ thị commit: tổ tiên, generation, merge base (`spec/protocol.md` §6.7 và §9).
 *
 * ```
 * generation(c) = 0            nếu c không có cha
 *              = 1 + max(generation(p))   với p là các cha
 * ```
 *
 * `mergeBase(a, b)` chọn trong tập tổ tiên chung phần tử có `generation` **lớn
 * nhất**; hòa thì chọn **hash nhỏ nhất theo thứ tự byte**. Không có tổ tiên
 * chung thì trả `null` (dùng snapshot rỗng làm base).
 */

import { compareCodePoints } from './canonical.js';

/** Đồ thị commit: hàm trả về danh sách cha của một commit. */
export interface CommitGraph {
  parents(hash: string): string[];
}

/** Đồ thị hỏi lại cùng một commit thì không nạp lại: mỗi commit nạp tối đa một lần. */
function cached(graph: CommitGraph): CommitGraph {
  const loaded = new Map<string, string[]>();
  return {
    parents: (hash) => {
      let parents = loaded.get(hash);
      if (parents === undefined) {
        parents = graph.parents(hash);
        loaded.set(hash, parents);
      }
      return parents;
    },
  };
}

/**
 * Ghi vào `memo` generation của `commit` và mọi tổ tiên chưa có trong đó.
 *
 * Duyệt bằng stack (không đệ quy) để không vỡ ngăn xếp khi lịch sử dài.
 */
function fillGenerations(commit: string, graph: CommitGraph, memo: Map<string, number>): void {
  const stack: string[] = [commit];

  while (stack.length > 0) {
    const hash = stack[stack.length - 1];
    if (hash === undefined) break;

    if (memo.has(hash)) {
      stack.pop();
      continue;
    }

    let best = 0;
    let ready = true;
    for (const parent of graph.parents(hash)) {
      const parentGeneration = memo.get(parent);
      if (parentGeneration === undefined) {
        ready = false;
        stack.push(parent);
      } else if (parentGeneration + 1 > best) {
        best = parentGeneration + 1;
      }
    }

    if (ready) {
      memo.set(hash, best);
      stack.pop();
    }
  }
}

/** `generation` của một commit. */
export function generation(commit: string, graph: CommitGraph): number {
  const memo = new Map<string, number>();
  fillGenerations(commit, cached(graph), memo);
  return memo.get(commit) ?? 0;
}

/**
 * `a` có là tổ tiên của `b` không (`spec/protocol.md` §9).
 *
 * Không cắt tỉa theo `generation`: muốn biết generation thì phải nạp hết tổ
 * tiên, tốn hơn chính việc duyệt từ `b`.
 */
export function isAncestor(a: string, b: string, graph: CommitGraph): boolean {
  const seen = new Set<string>();
  const stack: string[] = [b];

  while (stack.length > 0) {
    const hash = stack.pop();
    if (hash === undefined) break;
    if (hash === a) return true;
    if (seen.has(hash)) continue;
    seen.add(hash);
    for (const parent of graph.parents(hash)) stack.push(parent);
  }

  return false;
}

/** Tập mọi tổ tiên của một commit, kể cả chính nó. */
export function ancestors(commit: string, graph: CommitGraph): Set<string> {
  const result = new Set<string>();
  const stack: string[] = [commit];

  while (stack.length > 0) {
    const hash = stack.pop();
    if (hash === undefined) break;
    if (result.has(hash)) continue;
    result.add(hash);
    for (const parent of graph.parents(hash)) stack.push(parent);
  }

  return result;
}

/**
 * Tổ tiên chung gần nhất của `a` và `b` (`spec/protocol.md` §6.7).
 *
 * Chọn phần tử có `generation` lớn nhất; hòa thì chọn hash nhỏ nhất theo thứ tự
 * byte. Không có tổ tiên chung thì `null`.
 */
export function mergeBase(a: string, b: string, graph: CommitGraph): string | null {
  const once = cached(graph);
  const ancestorsA = ancestors(a, once);
  const ancestorsB = ancestors(b, once);
  // Dùng chung cho mọi ứng viên: mỗi generation chỉ tính một lần.
  const generations = new Map<string, number>();

  let best: string | null = null;
  let bestGeneration = -1;

  for (const hash of ancestorsA) {
    if (!ancestorsB.has(hash)) continue;
    fillGenerations(hash, once, generations);
    const candidate = generations.get(hash) ?? 0;
    if (
      candidate > bestGeneration ||
      (candidate === bestGeneration && best !== null && compareCodePoints(hash, best) < 0)
    ) {
      best = hash;
      bestGeneration = candidate;
    }
  }

  return best;
}
