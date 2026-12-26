/**
 * Tóm tắt layer — `GET …/layers`.
 *
 * `objectCount` đếm từ bucket trong cây (không đọc blob). `lastCommit` là
 * commit **gần nhất** trong tổ tiên của ref có thay đổi chạm vào layer: object
 * thêm/sửa/xoá/chuyển vào-ra, hoặc đổi thuộc tính của layer.
 */

import type { Pool } from 'pg';

import { resolveRef } from './resolveRef.js';
import { snapshotOf } from './snapshotCache.js';
import {
  COMMIT_COLUMNS,
  COMMIT_JOINS,
  USER_COLUMNS,
  toSummary,
  type CommitRowOut,
  type CommitSummaryOut,
} from './summary.js';

/** Tóm tắt một layer (`spec/openapi.yaml` — `LayerSummary`). */
export interface LayerSummaryOut {
  readonly key: string;
  readonly name: string;
  readonly props: Record<string, unknown>;
  readonly objectCount: number;
  readonly lastCommit?: CommitSummaryOut;
}

/** Lấy tóm tắt các layer của một ref. */
export async function layers(
  pool: Pool,
  repoId: number,
  defaultBranch: string,
  ref: string | undefined,
): Promise<LayerSummaryOut[]> {
  const resolved = await resolveRef(pool, repoId, ref, defaultBranch);
  const snapshot = await snapshotOf(pool, repoId, resolved.tree);

  // 1. Cac commit cham vao tung layer (trong to tien cua ref).
  const touched = await pool.query<{ layer: string; commit_hash: string }>(
    `WITH RECURSIVE anc(hash) AS (
       SELECT $2::text
       UNION
       SELECT unnest(c.parents)
         FROM commits c
         JOIN anc a ON c.hash = a.hash
        WHERE c.repo_id = $1
     )
     SELECT DISTINCT layer, commit_hash FROM (
       SELECT cc.new_layer AS layer, cc.commit_hash
         FROM commit_changes cc JOIN anc a ON a.hash = cc.commit_hash
        WHERE cc.repo_id = $1 AND cc.new_layer IS NOT NULL
       UNION ALL
       SELECT cc.old_layer, cc.commit_hash
         FROM commit_changes cc JOIN anc a ON a.hash = cc.commit_hash
        WHERE cc.repo_id = $1 AND cc.old_layer IS NOT NULL
       UNION ALL
       SELECT cl.layer, cl.commit_hash
         FROM commit_layer_changes cl JOIN anc a ON a.hash = cl.commit_hash
        WHERE cl.repo_id = $1
     ) t`,
    [repoId, resolved.commit],
  );

  // 2. Voi moi layer, commit moi nhat (generation lon nhat, hoa thì hash nho nhat).
  const byLayer = new Map<string, Set<string>>();
  for (const row of touched.rows) {
    const set = byLayer.get(row.layer) ?? new Set<string>();
    set.add(row.commit_hash);
    byLayer.set(row.layer, set);
  }

  const allHashes = [...new Set([...byLayer.values()].flatMap((set) => [...set]))];
  let commits = new Map<string, CommitRowOut>();
  if (allHashes.length > 0) {
    const rows = await pool.query<CommitRowOut>(
      `SELECT ${COMMIT_COLUMNS}, ${USER_COLUMNS}
         FROM commits c
         ${COMMIT_JOINS}
        WHERE c.repo_id = $1 AND c.hash = ANY($2::text[])`,
      [repoId, allHashes],
    );
    commits = new Map(rows.rows.map((row) => [row.hash, row]));
  }

  // 3. Tom tat tung layer.
  const counts = new Map<string, number>();
  for (const object of Object.values(snapshot.objects)) {
    counts.set(object.layer, (counts.get(object.layer) ?? 0) + 1);
  }
  const out: LayerSummaryOut[] = [];
  for (const key of Object.keys(snapshot.layers).sort()) {
    const info = snapshot.layers[key];
    if (info === undefined) continue;
    let last: CommitRowOut | undefined;
    for (const hash of byLayer.get(key) ?? []) {
      const row = commits.get(hash);
      if (row === undefined) continue;
      if (
        last === undefined ||
        row.generation > last.generation ||
        (row.generation === last.generation && row.hash < last.hash)
      ) {
        last = row;
      }
    }
    out.push({
      key,
      name: info.name,
      props: info.props as unknown as Record<string, unknown>,
      objectCount: counts.get(key) ?? 0,
      ...(last !== undefined ? { lastCommit: toSummary(last) } : {}),
    });
  }

  return out;
}
