/** Bộ nhớ và giới hạn việc cùng lúc khi tính `mergeable`. Không cần DB. */

import { describe, expect, it } from 'vitest';

import type { BranchHead } from '../src/pulls/merge.js';
import { cachedMergeInfo, type MergeInfo } from '../src/pulls/mergeInfo.js';

const headOf = (commit: string): BranchHead => ({ commit, tree: `t${commit}`, refName: 'refs/heads/x' });
const INFO: MergeInfo = { mergeable: true, ahead: 1, behind: 0, conflicts: [] };
const tick = (): Promise<void> => new Promise((resolve) => setTimeout(resolve, 2));

describe('cachedMergeInfo', () => {
  it('không quá số việc cho phép chạy cùng lúc, và mọi việc đều xong', async () => {
    let active = 0;
    let peak = 0;
    const read = cachedMergeInfo(async () => {
      active += 1;
      peak = Math.max(peak, active);
      await tick();
      active -= 1;
      return INFO;
    });
    const all = await Promise.all(Array.from({ length: 20 }, (_, i) => read(1, headOf('b'), headOf(`h${i}`))));
    expect(all).toHaveLength(20);
    expect(peak).toBe(3);
  });

  it('cùng cặp commit chỉ tính một lần; khác kho hoặc khác commit thì tính riêng', async () => {
    const calls: string[] = [];
    const read = cachedMergeInfo(async (repoId, base, head) => {
      calls.push(`${repoId}:${base.commit}:${head.commit}`);
      await tick();
      return INFO;
    });
    await Promise.all([read(1, headOf('b'), headOf('h')), read(1, headOf('b'), headOf('h'))]);
    await read(1, headOf('b'), headOf('h'));
    expect(calls).toEqual(['1:b:h']);
    await read(2, headOf('b'), headOf('h'));
    await read(1, headOf('h'), headOf('b'));
    expect(calls).toHaveLength(3);
  });

  it('vượt trần thì bỏ cặp lâu không dùng nhất', async () => {
    const calls: string[] = [];
    const read = cachedMergeInfo(
      (_repo, _base, head) => {
        calls.push(head.commit);
        return Promise.resolve(INFO);
      },
      { concurrency: 3, maxEntries: 2 },
    );
    for (const name of ['1', '2', '1', '3', '1', '2']) await read(1, headOf('b'), headOf(name));
    expect(calls).toEqual(['1', '2', '3', '2']);
  });

  it('lỗi không được nhớ và không giữ mất chỗ', async () => {
    let failing = true;
    const read = cachedMergeInfo(
      async () => {
        await tick();
        if (failing) throw new Error('hong');
        return INFO;
      },
      { concurrency: 1, maxEntries: 10 },
    );
    const results = await Promise.allSettled([read(1, headOf('b'), headOf('1')), read(1, headOf('b'), headOf('2'))]);
    expect(results.map((result) => result.status)).toEqual(['rejected', 'rejected']);
    failing = false;
    expect(await read(1, headOf('b'), headOf('1'))).toEqual(INFO);
  });
});
