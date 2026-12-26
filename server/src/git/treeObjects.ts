/**
 * Nạp object cây (root → layer tree → bucket) theo từng cấp cho API đọc
 * và đọc tham chiếu trong thân cây cho `fetch`.
 */

import type { Pool } from 'pg';

import type { ObjectLoader } from '@cadgit/core';

/** Một object trong kho. */
export interface ObjectRow {
  readonly hash: string;
  readonly kind: string;
  readonly body: string;
}

/** Các trường tham chiếu trong thân của một object cây. */
export function referencesOf(body: string): string[] {
  const value = JSON.parse(body) as {
    layers?: Array<[string, string]>;
    buckets?: Array<[string, string]>;
    objects?: Array<[string, string]>;
  };
  const refs: string[] = [];
  for (const entry of value.layers ?? []) if (entry[1] !== undefined) refs.push(entry[1]);
  for (const entry of value.buckets ?? []) if (entry[1] !== undefined) refs.push(entry[1]);
  for (const entry of value.objects ?? []) if (entry[1] !== undefined) refs.push(entry[1]);
  return refs;
}

/** Các cặp (khóa, mã băm) con của một object cây. */
function childrenOf(row: ObjectRow | undefined): Array<[string, string]> {
  if (row === undefined) return [];
  const value = JSON.parse(row.body) as {
    layers?: Array<[string, string]>;
    buckets?: Array<[string, string]>;
  };
  return value.layers ?? value.buckets ?? [];
}

/**
 * Nạp các object cây **khác nhau** giữa hai gốc, vừa đủ cho `diffTrees`
 * (`depth = 'buckets'`) hay `diffTreeLayers` (`depth = 'layers'`). Nhánh có cùng
 * mã băm ở hai phía không nạp; thân blob không bao giờ nạp, vì so sánh chỉ cần
 * mã băm. `from = null` là cây rỗng.
 *
 * Mỗi cấp một truy vấn, không phụ thuộc cỡ cây.
 */
export async function loadDifferingTrees(
  pool: Pool,
  repoId: number,
  from: string | null,
  to: string,
  depth: 'layers' | 'buckets',
): Promise<Map<string, ObjectRow>> {
  const store = new Map<string, ObjectRow>();
  if (from === to) return store;

  const loadLevel = async (pairs: ReadonlyArray<readonly [string | undefined, string | undefined]>): Promise<void> => {
    const hashes = [...new Set(pairs.flat().filter((hash) => hash !== undefined))];
    if (hashes.length === 0) return;
    const result = await pool.query<ObjectRow>(
      'SELECT hash, kind, body FROM objects WHERE repo_id = $1 AND hash = ANY($2::text[])',
      [repoId, hashes],
    );
    for (const row of result.rows) store.set(row.hash, row);
  };
  /** Con khác nhau của hai object cùng vị trí, ghép theo khóa. */
  const differing = (
    [oldHash, newHash]: readonly [string | undefined, string | undefined],
  ): Array<[string | undefined, string | undefined]> => {
    const oldChildren = new Map(oldHash === undefined ? [] : childrenOf(store.get(oldHash)));
    const newChildren = new Map(newHash === undefined ? [] : childrenOf(store.get(newHash)));
    return [...new Set([...oldChildren.keys(), ...newChildren.keys()])]
      .map((key): [string | undefined, string | undefined] => [oldChildren.get(key), newChildren.get(key)])
      .filter(([oldChild, newChild]) => oldChild !== newChild);
  };

  const roots: [string | undefined, string | undefined] = [from ?? undefined, to];
  await loadLevel([roots]);
  const layers = differing(roots);
  await loadLevel(layers);
  if (depth === 'buckets') await loadLevel(layers.flatMap(differing));
  return store;
}

/** Hàm nạp **đồng bộ** cho `core-ts` từ một kho đã nạp trong bộ nhớ. */
export function loaderOf(store: ReadonlyMap<string, ObjectRow>): ObjectLoader {
  return (hash: string) => {
    const row = store.get(hash);
    if (row === undefined) return undefined;
    return { kind: row.kind as 'blob' | 'tree' | 'commit', body: row.body };
  };
}

/** Cỡ thân bucket không có object nào: `{"objects":[],"t":"bucket","v":1}` (`spec/format.md` §7.1). */
const BUCKET_SHELL = 33;
/** Cỡ một mục `["<oid>","<blobHash>"],`: oid luôn 36 ký tự, mã băm luôn 64. */
const BUCKET_ENTRY = 108;

/**
 * Số object của nhiều cây, ba truy vấn bất kể số cây. Mục trong bucket
 * dài cố định nên tính được từ `objects.size`, không đọc thân bucket nào.
 */
export async function countTreeObjects(
  pool: Pool,
  trees: ReadonlyArray<{ readonly repoId: number; readonly root: string }>,
): Promise<number[]> {
  type Node = { readonly tree: number; readonly hash: string };
  const childrenOfAll = async (nodes: readonly Node[]): Promise<Node[]> => {
    if (nodes.length === 0) return [];
    const result = await pool.query<ObjectRow & { ord: number }>(
      `SELECT t.ord, o.hash, o.kind, o.body
         FROM unnest($1::bigint[], $2::text[]) WITH ORDINALITY AS t(repo_id, hash, ord)
         JOIN objects o ON o.repo_id = t.repo_id AND o.hash = t.hash`,
      [nodes.map((node) => trees[node.tree]?.repoId), nodes.map((node) => node.hash)],
    );
    return result.rows.flatMap((row) => {
      const { tree } = nodes[row.ord - 1] as Node;
      return childrenOf(row).map(([, hash]) => ({ tree, hash }));
    });
  };

  const layers = await childrenOfAll(trees.map(({ root }, tree) => ({ tree, hash: root })));
  const buckets = await childrenOfAll(layers);
  const counts = trees.map(() => 0);
  if (buckets.length === 0) return counts;
  // Mỗi bucket không rỗng dài BUCKET_SHELL + n × BUCKET_ENTRY - 1 (mục cuối không có dấu phẩy).
  const result = await pool.query<{ tree: number; count: number }>(
    `SELECT t.tree, SUM((o.size - ${BUCKET_SHELL - 1}) / ${BUCKET_ENTRY})::bigint AS count
       FROM unnest($1::bigint[], $2::text[], $3::int[]) AS t(repo_id, hash, tree)
       JOIN objects o ON o.repo_id = t.repo_id AND o.hash = t.hash
      GROUP BY t.tree`,
    [
      buckets.map((node) => trees[node.tree]?.repoId),
      buckets.map((node) => node.hash),
      buckets.map((node) => node.tree),
    ],
  );
  for (const row of result.rows) counts[row.tree] = Number(row.count);
  return counts;
}
