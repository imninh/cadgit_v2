/**
 * Lịch sử commit — `GET …/commits`.
 *
 * Thứ tự xác định: `(generation DESC, hash DESC)`. Phân trang bằng **con trỏ
 * `before`** (keyset trên đúng cặp đó) — không dùng `pushed_at` vì hai commit
 * có thể trùng giây.
 */

import type { Pool } from 'pg';

import { diffTreeLayers, type Change, type ChangeKind, type LayerChange } from '@cadgit/core';

import { ApiError } from '../http/errors.js';
import { loadDifferingTrees, loaderOf } from '../git/treeObjects.js';
import { foreignLayersByCommit } from '../layers/owners.js';

import { assertDrawableDiff, emptyKinds, type ChangePage, type ChangePageOptions } from './changePage.js';
import { resolveRef } from './resolveRef.js';
import {
  ANCESTORS_CTE_ONE,
  COMMIT_COLUMNS,
  COMMIT_JOINS,
  USER_COLUMNS,
  sortForListing,
  toSummary,
  type CommitRowOut,
  type CommitSummaryOut,
} from './summary.js';

/** Số trang tối đa. */
export const MAX_LIMIT = 100;
/** Số trang mặc định. */
export const DEFAULT_LIMIT = 30;

/** Tham số lịch sử. */
export interface ListCommitsOptions {
  readonly ref?: string | undefined;
  readonly before?: string | undefined;
  readonly limit: number;
  readonly oid?: string | undefined;
  readonly layer?: string | undefined;
}

/** Kết quả lịch sử. */
export interface ListCommitsResult {
  readonly items: CommitSummaryOut[];
  readonly nextBefore: string | null;
}

/** Lấy lịch sử commit của một ref. */
export async function listCommits(
  pool: Pool,
  repoId: number,
  defaultBranch: string,
  options: ListCommitsOptions,
): Promise<ListCommitsResult> {
  const resolved = await resolveRef(pool, repoId, options.ref, defaultBranch);

  // Con tro `before`: phai thuoc lich su.
  let beforeGeneration: number | null = null;
  if (options.before !== undefined) {
    const cursor = await pool.query<{ generation: number; in_history: boolean }>(
      `WITH RECURSIVE anc(hash) AS (
         SELECT $3::text
         UNION
         SELECT unnest(c.parents)
           FROM commits c
           JOIN anc a ON c.hash = a.hash
          WHERE c.repo_id = $1
       )
       SELECT c.generation, (a.hash IS NOT NULL) AS in_history
         FROM commits c
         LEFT JOIN anc a ON a.hash = c.hash
        WHERE c.repo_id = $1 AND c.hash = $2`,
      [repoId, options.before, resolved.commit],
    );
    const row = cursor.rows[0];
    if (row === undefined) {
      throw new ApiError(422, 'validation_failed', 'Con trỏ `before` không thuộc lịch sử.', {
        fields: [{ path: 'before', message: 'Không thuộc lịch sử của ref.' }],
      });
    }
    if (!row.in_history) {
      throw new ApiError(422, 'validation_failed', 'Con trỏ `before` không thuộc lịch sử.', {
        fields: [{ path: 'before', message: 'Không thuộc lịch sử của ref.' }],
      });
    }
    beforeGeneration = row.generation;
  }

  // Lay limit + 1 dong de biet co trang sau hay khong.
  const limit = Math.min(options.limit, MAX_LIMIT);
  const result = await pool.query<CommitRowOut>(
    `${ANCESTORS_CTE_ONE},
     hist AS (
       SELECT ${COMMIT_COLUMNS.replace(/c\./g, 'c.')}
         FROM commits c
         JOIN anc a ON a.hash = c.hash
        WHERE c.repo_id = $1
          AND ($3::int IS NULL OR (c.generation, c.hash) < ($3::int, $4::text))
          AND ($5::text IS NULL OR EXISTS (
                SELECT 1 FROM commit_changes cc
                 WHERE cc.repo_id = $1 AND cc.commit_hash = c.hash AND cc.oid = $5))
          AND ($6::text IS NULL OR EXISTS (
                SELECT 1 FROM commit_layer_changes cl
                 WHERE cl.repo_id = $1 AND cl.commit_hash = c.hash AND cl.layer = $6))
     )
     SELECT ${COMMIT_COLUMNS},
            ${USER_COLUMNS},
            (SELECT count(*)::int FROM commit_changes cc
              WHERE cc.repo_id = $1 AND cc.commit_hash = c.hash) AS change_count
       FROM hist c
       ${COMMIT_JOINS}
      ORDER BY c.generation DESC, c.hash DESC
      LIMIT $7`,
    [
      repoId,
      resolved.commit,
      beforeGeneration,
      options.before ?? null,
      options.oid ?? null,
      options.layer ?? null,
      limit + 1,
    ],
  );

  const rows = sortForListing(result.rows);
  const hasMore = rows.length > limit;
  const page = hasMore ? rows.slice(0, limit) : rows;
  const flags = await foreignLayersByCommit(pool, repoId, page.map((row) => row.hash));
  const items = page.map((row) => {
    const summary = toSummary(row);
    return {
      ...summary,
      changeCount: row.change_count ?? 0,
      foreignLayers: flags.get(row.hash) ?? [],
    };
  });
  const last = page[page.length - 1];

  return {
    items,
    nextBefore: hasMore && last !== undefined ? last.hash : null,
  };
}

/** Một dòng thay đổi của commit. */
export interface CommitChangeOut extends Change {
  readonly type: string | null;
}

/** Chi tiết commit (`spec/openapi.yaml` — `CommitDetail`). */
export interface CommitDetailOut extends CommitSummaryOut, ChangePage<CommitChangeOut> {
  readonly tree: string;
  readonly layerChanges: LayerChange[];
  readonly isMerge: boolean;
}

const CHANGE_COLUMNS = `oid, change, old_layer AS "oldLayer", new_layer AS "newLayer",
            old_blob AS "oldBlob", new_blob AS "newBlob", type`;

/**
 * Chi tiết một commit kèm một trang thay đổi.
 *
 * `changes` đọc từ `commit_changes`: bảng này ghi lúc nạp commit, bằng chính
 * phép so của `core-ts` với cha thứ nhất, nên không so lại hai cây.
 * `layerChanges` không có đủ trong DB (thiếu tên layer) nên vẫn so bằng
 * `core-ts`, nhưng chỉ nạp gốc và các layer tree khác nhau.
 */
export async function getCommitDetail(
  pool: Pool,
  repoId: number,
  hash: string,
  page: ChangePageOptions,
): Promise<CommitDetailOut> {
  const result = await pool.query<CommitRowOut & { readonly parent_tree: string | null }>(
    `SELECT ${COMMIT_COLUMNS},
            ${USER_COLUMNS},
            (SELECT parent.tree FROM commits parent
              WHERE parent.repo_id = $1 AND parent.hash = c.parents[1]) AS parent_tree
       FROM commits c
       ${COMMIT_JOINS}
      WHERE c.repo_id = $1 AND c.hash = $2`,
    [repoId, hash],
  );
  const row = result.rows[0];
  if (row === undefined) {
    throw new ApiError(404, 'not_found', 'Không tìm thấy commit.', { hash });
  }

  const layer = page.layer ?? null;
  const [counts, changes, store, foreign] = await Promise.all([
    pool.query<{ change: ChangeKind; total: number; matching: number }>(
      `SELECT change, count(*)::int AS total,
              (count(*) FILTER (WHERE $3::text IS NULL OR old_layer = $3 OR new_layer = $3))::int AS matching
         FROM commit_changes
        WHERE repo_id = $1 AND commit_hash = $2
        GROUP BY change`,
      [repoId, hash, layer],
    ),
    pool.query<CommitChangeOut>(
      `SELECT ${CHANGE_COLUMNS}
         FROM commit_changes
        WHERE repo_id = $1 AND commit_hash = $2
          AND ($3::text IS NULL OR old_layer = $3 OR new_layer = $3)
        ORDER BY COALESCE(new_layer, old_layer) COLLATE "C", oid COLLATE "C"
        LIMIT $4 OFFSET $5`,
      [repoId, hash, layer, page.limit, page.offset],
    ),
    loadDifferingTrees(pool, repoId, row.parent_tree, row.tree, 'layers'),
    foreignLayersByCommit(pool, repoId, [hash]),
  ]);

  const changeKinds = emptyKinds();
  let changeCount = 0;
  let totalChanges = 0;
  for (const count of counts.rows) {
    changeKinds[count.change] = count.matching;
    changeCount += count.total;
    totalChanges += count.matching;
  }

  return {
    ...toSummary(row),
    changeCount,
    foreignLayers: foreign.get(hash) ?? [],
    tree: row.tree,
    changes: changes.rows,
    totalChanges,
    changeKinds,
    layerChanges: diffTreeLayers(row.parent_tree, row.tree, loaderOf(store)),
    isMerge: row.parents.length > 1,
  };
}

/** Mọi thay đổi của một commit để vẽ diff; đếm trước, quá lớn thì 409 mà chưa nạp dòng nào. */
export async function commitChangesForDiff(pool: Pool, repoId: number, hash: string): Promise<Change[]> {
  const found = await pool.query<{ total: number }>(
    `SELECT (SELECT count(*)::int FROM commit_changes cc
              WHERE cc.repo_id = $1 AND cc.commit_hash = c.hash) AS total
       FROM commits c
      WHERE c.repo_id = $1 AND c.hash = $2`,
    [repoId, hash],
  );
  const total = found.rows[0]?.total;
  if (total === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy commit.', { hash });
  assertDrawableDiff(total);
  const result = await pool.query<CommitChangeOut>(
    `SELECT ${CHANGE_COLUMNS}
       FROM commit_changes
      WHERE repo_id = $1 AND commit_hash = $2
      ORDER BY oid COLLATE "C"`,
    [repoId, hash],
  );
  return result.rows;
}
