/**
 * Chạy `mergeContents` của `core-ts` trên blob trong kho (`spec/protocol.md` §6.10).
 *
 * Đọc thân blob theo lô để một pull request có hàng nghìn object sửa ở cả hai bên
 * không giữ mọi thân cùng lúc. Chỉ đọc: blob mới trả về cho người gọi.
 */

import {
  compareCodePoints,
  mergeContents,
  type Conflict,
  type ContentMergeResult,
  type MergeResult,
  type ObjectState,
} from '@cadgit/core';
import type { PoolClient } from 'pg';

/** Trần một lô; một xung đột lớn hơn trần thì đi một mình. */
export interface BatchLimits {
  readonly conflicts: number;
  readonly bytes: number;
}

const DEFAULT_LIMITS: BatchLimits = { conflicts: 500, bytes: 8 * 1024 * 1024 };

interface EditedObject {
  readonly oid: string;
  readonly conflict: Conflict;
  readonly hashes: readonly string[];
}

function editedObject(conflict: Conflict): EditedObject | null {
  if (conflict.kind !== 'edit-edit' || conflict.oid === null) return null;
  const hashes: string[] = [];
  for (const state of [conflict.base, conflict.ours, conflict.theirs]) {
    if (state !== null && 'blob' in state) hashes.push(state.blob);
  }
  return { oid: conflict.oid, conflict, hashes };
}

async function blobSizes(
  client: PoolClient,
  repoId: number,
  hashes: readonly string[],
): Promise<Map<string, number>> {
  const result = await client.query<{ hash: string; size: number }>(
    `SELECT hash, size FROM objects WHERE repo_id = $1 AND kind = 'blob' AND hash = ANY($2::text[])`,
    [repoId, [...new Set(hashes)]],
  );
  return new Map(result.rows.map((row) => [row.hash, row.size]));
}

async function blobBodies(
  client: PoolClient,
  repoId: number,
  hashes: readonly string[],
): Promise<Map<string, string>> {
  const result = await client.query<{ hash: string; body: string }>(
    `SELECT hash, body FROM objects WHERE repo_id = $1 AND kind = 'blob' AND hash = ANY($2::text[])`,
    [repoId, [...new Set(hashes)]],
  );
  return new Map(result.rows.map((row) => [row.hash, row.body]));
}

function* batchesOf(
  edited: readonly EditedObject[],
  sizes: ReadonlyMap<string, number>,
  limits: BatchLimits,
): Generator<EditedObject[]> {
  let batch: EditedObject[] = [];
  let bytes = 0;
  for (const item of edited) {
    const size = item.hashes.reduce((sum, hash) => sum + (sizes.get(hash) ?? 0), 0);
    if (batch.length > 0 && (batch.length >= limits.conflicts || bytes + size > limits.bytes)) {
      yield batch;
      batch = [];
      bytes = 0;
    }
    batch.push(item);
    bytes += size;
  }
  if (batch.length > 0) yield batch;
}

/** Bằng `mergeContents(result, …)` trên mọi xung đột, nhưng đọc kho theo lô. */
export async function mergeStoredContents(
  client: PoolClient,
  repoId: number,
  result: MergeResult,
  limits: BatchLimits = DEFAULT_LIMITS,
): Promise<ContentMergeResult> {
  const edited = result.conflicts.map(editedObject).filter((item) => item !== null);
  if (edited.length === 0) return { ...result, blobs: [] };

  const objects: Record<string, ObjectState> = { ...result.merged.objects };
  const kept = new Set<Conflict>(result.conflicts);
  const blobs = new Map<string, string>();
  const sizes = await blobSizes(client, repoId, edited.flatMap((item) => item.hashes));

  for (const batch of batchesOf(edited, sizes, limits)) {
    const bodies = await blobBodies(client, repoId, batch.flatMap((item) => item.hashes));
    const part = mergeContents(
      {
        merged: { layers: result.merged.layers, objects: {} },
        conflicts: batch.map((item) => item.conflict),
      },
      (hash) => bodies.get(hash),
    );
    // Chỉ object đã gộp được mới có mặt trong `part.merged.objects`.
    for (const { oid, conflict } of batch) {
      const state = part.merged.objects[oid];
      if (state === undefined) continue;
      objects[oid] = state;
      kept.delete(conflict);
    }
    for (const blob of part.blobs) blobs.set(blob.hash, blob.body);
  }

  return {
    merged: { layers: result.merged.layers, objects },
    conflicts: result.conflicts.filter((conflict) => kept.has(conflict)),
    blobs: [...blobs]
      .map(([hash, body]) => ({ hash, body }))
      .sort((a, b) => compareCodePoints(a.hash, b.hash)),
  };
}
