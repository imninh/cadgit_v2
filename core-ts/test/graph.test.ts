import { describe, expect, it } from 'vitest';

import { ancestors, generation, isAncestor, mergeBase, type CommitGraph } from '../src/index.js';

/** Đồ thị commit viết tay: hash ngắn là đủ (vector `mergebase` cũng vậy). */
function graphOf(parents: Readonly<Record<string, string[]>>): CommitGraph {
  return { parents: (hash) => parents[hash] ?? [] };
}

describe('generation (spec/protocol.md §9)', () => {
  const graph = graphOf({
    a: [],
    b: ['a'],
    c: ['b'],
    d: ['c'],
    e: ['c'],
    f: ['d', 'e'],
  });

  it('commit goc co generation 0', () => {
    expect(generation('a', graph)).toBe(0);
  });

  it('generation = 1 + max(generation của cha)', () => {
    expect(generation('b', graph)).toBe(1);
    expect(generation('c', graph)).toBe(2);
    expect(generation('d', graph)).toBe(3);
    expect(generation('e', graph)).toBe(3);
    expect(generation('f', graph)).toBe(4);
  });
});

describe('isAncestor (spec/protocol.md §9)', () => {
  const graph = graphOf({
    a: [],
    b: ['a'],
    c: ['b'],
    d: ['c'],
    e: ['c'],
  });

  it('mot commit la to tien cua chinh no', () => {
    expect(isAncestor('a', 'a', graph)).toBe(true);
  });

  it('a la to tien cua b', () => {
    expect(isAncestor('a', 'd', graph)).toBe(true);
    expect(isAncestor('b', 'd', graph)).toBe(true);
  });

  it('khong phai to tien thi false', () => {
    expect(isAncestor('d', 'a', graph)).toBe(false);
    expect(isAncestor('d', 'e', graph)).toBe(false);
  });
});

describe('ancestors', () => {
  const graph = graphOf({ a: [], b: ['a'], c: ['b'], d: ['c'], e: ['c'] });

  it('gom ca chinh no', () => {
    expect([...ancestors('d', graph)].sort()).toEqual(['a', 'b', 'c', 'd']);
  });
});

describe('mergeBase (spec/protocol.md §6.7)', () => {
  it('duong thang: base la commit chung gan nhat', () => {
    const graph = graphOf({ a: [], b: ['a'], c: ['b'] });
    // "b" là tổ tiên của "c" nên nó là ứng viên có generation lớn nhất.
    expect(mergeBase('b', 'c', graph)).toBe('b');
    expect(mergeBase('a', 'c', graph)).toBe('a');
  });

  it('a la to tien cua b thi base la a', () => {
    const graph = graphOf({ a: [], b: ['a'], c: ['b'] });
    expect(mergeBase('a', 'c', graph)).toBe('a');
    expect(mergeBase('c', 'a', graph)).toBe('a');
  });

  it('re nhanh don gian', () => {
    const graph = graphOf({ a: [], b: ['a'], c: ['a'], d: ['b'], e: ['c'] });
    expect(mergeBase('d', 'e', graph)).toBe('a');
  });

  it('da merge mot lan: chon phan tu co generation lon nhat', () => {
    const graph = graphOf({ a: [], b: ['a'], c: ['b'], d: ['c'], e: ['c'], m: ['d', 'e'] });
    // "d" và "e" đều là tổ tiên chung; "d" và "e" cùng generation, "m" lớn hơn.
    expect(mergeBase('m', 'd', graph)).toBe('d');
  });

  it('criss-cross: hai to tien chung cung generation thi chon hash nho theo byte', () => {
    // a -> b -> d ┐
    // a -> c -> e ┘  m1 = (d, e), m2 = (e, d)
    const graph = graphOf({
      a: [],
      b: ['a'],
      c: ['a'],
      d: ['b'],
      e: ['c'],
      m1: ['d', 'e'],
      m2: ['e', 'd'],
    });
    // "d" và "e" cùng generation 2, "d" < "e" theo byte.
    expect(mergeBase('m1', 'm2', graph)).toBe('d');
  });

  it('hai lich su khong lien quan: khong co base', () => {
    const graph = graphOf({ a: [], b: ['a'], x: [], y: ['x'] });
    expect(mergeBase('b', 'y', graph)).toBeNull();
  });
});

/** Lịch sử thẳng `c0 → c1 → …`, đếm số lần gọi hàm nạp cha. */
function linearHistory(): { graph: CommitGraph; loads: () => number } {
  let count = 0;
  const graph: CommitGraph = {
    parents: (hash) => {
      count += 1;
      const index = Number(hash.slice(1));
      return index === 0 ? [] : [`c${index - 1}`];
    },
  };
  return { graph, loads: () => count };
}

describe('so lan nap commit', () => {
  it('mergeBase nap moi commit dung mot lan', () => {
    const { graph, loads } = linearHistory();
    expect(mergeBase('c1999', 'c1998', graph)).toBe('c1998');
    expect(loads()).toBe(2000);
  });

  it('isAncestor nap moi commit toi da mot lan', () => {
    const { graph, loads } = linearHistory();
    expect(isAncestor('c0', 'c1999', graph)).toBe(true);
    expect(loads()).toBe(1999);
  });

  it('generation nap moi commit dung mot lan', () => {
    const { graph, loads } = linearHistory();
    expect(generation('c1999', graph)).toBe(1999);
    expect(loads()).toBe(2000);
  });
});

describe('lich su dai', () => {
  it('10.000 commit thang khong tran ngan xep', () => {
    const { graph } = linearHistory();
    expect(generation('c9999', graph)).toBe(9999);
    expect(isAncestor('c0', 'c9999', graph)).toBe(true);
    expect(isAncestor('c9999', 'c0', graph)).toBe(false);
    expect(mergeBase('c9999', 'c9998', graph)).toBe('c9998');
  });
});

/**
 * Đồ thị ngẫu nhiên có nhánh và merge (hạt giống cố định). Cha luôn đứng trước
 * con nên không có chu trình; hash ngẫu nhiên để luật hòa theo byte được dùng.
 */
function randomHistory(seed: number): { hashes: string[]; parents: Map<string, string[]> } {
  let state = seed;
  const next = (bound: number): number => {
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return (state >>> 8) % bound;
  };
  const hashes: string[] = [];
  const parents = new Map<string, string[]>();
  const size = 2 + next(40);
  for (let index = 0; index < size; index += 1) {
    const hash = `${next(1 << 20).toString(16).padStart(5, '0')}-${index}`;
    const chosen = new Set<string>();
    // Thỉnh thoảng thêm commit gốc mới để có lịch sử không liên quan.
    if (index > 0 && next(10) !== 0) {
      const wanted = next(4) === 0 ? 2 : 1;
      for (let i = 0; i < wanted; i += 1) {
        const parent = hashes[index - 1 - next(Math.min(index, 6))];
        if (parent !== undefined) chosen.add(parent);
      }
    }
    hashes.push(hash);
    parents.set(hash, [...chosen]);
  }
  return { hashes, parents };
}

describe('doi chieu voi cach tinh cu tren do thi ngau nhien', () => {
  it('mergeBase, isAncestor va generation khong doi', () => {
    for (let seed = 1; seed <= 200; seed += 1) {
      const { hashes, parents } = randomHistory(seed);
      const graph: CommitGraph = { parents: (hash) => parents.get(hash) ?? [] };

      // Cách cũ: tính lại từ đầu cho từng commit, không chia sẻ gì.
      const slowGeneration = (hash: string): number =>
        Math.max(0, ...graph.parents(hash).map((parent) => slowGeneration(parent) + 1));
      const generations = new Map(hashes.map((hash) => [hash, 0]));
      for (const hash of hashes) {
        for (const parent of graph.parents(hash)) {
          generations.set(
            hash,
            Math.max(generations.get(hash) ?? 0, (generations.get(parent) ?? 0) + 1),
          );
        }
      }

      for (const a of hashes) {
        const ancestorsA = ancestors(a, graph);
        for (const b of hashes) {
          const ancestorsB = ancestors(b, graph);
          const common = [...ancestorsA]
            .filter((hash) => ancestorsB.has(hash))
            .sort(
              (x, y) =>
                (generations.get(y) ?? 0) - (generations.get(x) ?? 0) || (x < y ? -1 : 1),
            );
          const label = `seed ${seed}: ${a} ${b}`;
          expect(mergeBase(a, b, graph), label).toBe(common[0] ?? null);
          expect(isAncestor(a, b, graph), label).toBe(ancestorsB.has(a));
        }
      }
      const tip = hashes[hashes.length - 1] ?? '';
      if (hashes.length <= 20) expect(generation(tip, graph)).toBe(slowGeneration(tip));
      expect(generation(tip, graph)).toBe(generations.get(tip));
    }
  }, 60_000);
});
