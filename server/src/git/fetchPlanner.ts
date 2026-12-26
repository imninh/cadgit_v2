/**
 * Tính phản gửi cho `POST …/git/fetch` — `spec/protocol.md` §5.
 *
 * ```
 * C_have = mọi tổ tiên (kể cả chính nó) của các commit trong `have` mà server biết
 * C_new  = mọi tổ tiên của các commit trong `want`, TRỪ C_have,
 *          sắp theo thứ tự cha trước con (tăng dần generation, hòa thì theo hash)
 * X_have = mọi tree và blob đi tới được từ cây gốc của các commit ĐỈNH trong
 *          `have` (chỉ cây của chính các commit liệt kê, không đi ngược lịch sử)
 * ```
 *
 * Phản hồi theo từng commit của `C_new`: các blob, bucket, layer tree, root
 * chưa gửi và không thuộc `X_have`, rồi chính commit. **Luôn dừng ở ranh giới
 * commit** và luôn trả ít nhất một commit.
 *
 * Số truy vấn SQL **không tăng tuyến tính theo số commit**: tổ tiên lấy bằng một
 * CTE đệ quy, khung cây lấy theo từng cấp (root → layer → bucket) cho từng khúc
 * commit gấp đôi. Thân blob chỉ nạp cho những object thật sự gửi.
 */

import type { Pool, QueryResultRow } from 'pg';

import { compareCodePoints } from '@cadgit/core';

import { ApiError } from '../http/errors.js';

import { referencesOf } from './treeObjects.js';

/** Mặc định và trần của `maxBytes`. */
export const DEFAULT_MAX_BYTES = 4 * 1024 * 1024;
export const MAX_MAX_BYTES = 16 * 1024 * 1024;

/** Một object gửi đi. */
export interface WireObjectOut {
  readonly hash: string;
  readonly kind: 'blob' | 'tree' | 'commit';
  readonly body: string;
}

/** Kết quả một lô fetch. */
export interface FetchResult {
  readonly objects: WireObjectOut[];
  readonly commits: string[];
  readonly complete: boolean;
}

/** Tham số fetch. */
export interface FetchRequest {
  readonly want: readonly string[];
  readonly have: readonly string[];
  readonly maxBytes?: number | undefined;
}

/** Một commit trong đồ thị. */
interface CommitRow {
  readonly hash: string;
  readonly tree: string;
  readonly parents: readonly string[];
  readonly generation: number;
}

/**
 * Lấy mọi tổ tiên (kể cả chính nó) của một danh sách commit — **một** truy vấn.
 *
 * CTE đệ quy với `UNION` (không `UNION ALL`) nên vòng lặp không bao giờ quay
 * vô hạn. Commit mà server không biết chỉ đơn giản không xuất hiện.
 */
const ANCESTORS_SQL = `
  WITH RECURSIVE anc(hash) AS (
    SELECT unnest($2::text[])
    UNION
    SELECT unnest(c.parents)
      FROM commits c
      JOIN anc a ON c.hash = a.hash
     WHERE c.repo_id = $1
  )
  SELECT c.hash, c.tree, c.parents, c.generation
    FROM commits c
   WHERE c.repo_id = $1 AND c.hash IN (SELECT hash FROM anc)
`;

/** Lấy tổ tiên của một danh sách commit. */
async function loadAncestors(
  pool: Pool,
  repoId: number,
  hashes: readonly string[],
): Promise<Map<string, CommitRow>> {
  const map = new Map<string, CommitRow>();
  if (hashes.length === 0) return map;
  const result = await pool.query<{
    hash: string;
    tree: string;
    parents: string[];
    generation: number;
  }>(ANCESTORS_SQL, [repoId, [...hashes]]);
  for (const row of result.rows) {
    map.set(row.hash, {
      hash: row.hash,
      tree: row.tree,
      parents: row.parents,
      generation: row.generation,
    });
  }
  return map;
}

/** Sắp các commit theo thứ tự cha trước con (generation tăng dần, hòa thì theo hash). */
function sortCommits(rows: CommitRow[]): CommitRow[] {
  return [...rows].sort((a, b) => {
    if (a.generation !== b.generation) return a.generation - b.generation;
    return compareCodePoints(a.hash, b.hash);
  });
}

/** Đọc các dòng object theo mã băm, chia khúc để tham số không quá lớn. */
async function selectObjects<T extends QueryResultRow>(
  pool: Pool,
  repoId: number,
  columns: string,
  hashes: readonly string[],
): Promise<T[]> {
  const rows: T[] = [];
  const chunk = 100_000;
  for (let start = 0; start < hashes.length; start += chunk) {
    const result = await pool.query<T>(
      `SELECT ${columns} FROM objects WHERE repo_id = $1 AND hash = ANY($2::text[])`,
      [repoId, hashes.slice(start, start + chunk)],
    );
    for (const row of result.rows) rows.push(row);
  }
  return rows;
}

/** Các mã băm chưa có trong những tập cho trước, bỏ trùng, giữ thứ tự. */
function unseen(hashes: Iterable<string>, ...seen: ReadonlyArray<{ has(hash: string): boolean }>): string[] {
  const out = new Set<string>();
  for (const hash of hashes) {
    if (!seen.some((set) => set.has(hash))) out.add(hash);
  }
  return [...out];
}

/** Khung cây của một lô: thân của root, layer tree, bucket; blob chỉ có mã băm. */
interface TreeFrame {
  /** Thân của cây, theo mã băm. */
  readonly trees: Map<string, string>;
  /** Mã băm blob mà các bucket trong khung tham chiếu tới. */
  readonly blobs: Set<string>;
}

/**
 * Nạp khung cây của nhiều root (ba truy vấn gộp), **không** nạp thân blob.
 *
 * Cây đã có trong `skip` thì bỏ qua cùng mọi thứ bên dưới nó: tập đó luôn khép
 * kín theo tham chiếu (có một cây là có mọi object đi tới được từ cây đó).
 */
async function loadTreeFrame(
  pool: Pool,
  repoId: number,
  roots: readonly string[],
  ...skip: ReadonlyArray<{ has(hash: string): boolean }>
): Promise<TreeFrame> {
  const trees = new Map<string, string>();
  const loadLevel = async (hashes: Iterable<string>): Promise<Set<string>> => {
    const references = new Set<string>();
    const rows = await selectObjects<{ hash: string; body: string }>(
      pool,
      repoId,
      'hash, body',
      unseen(hashes, trees, ...skip),
    );
    for (const row of rows) {
      trees.set(row.hash, row.body);
      for (const reference of referencesOf(row.body)) references.add(reference);
    }
    return references;
  };

  const layers = await loadLevel(roots);
  const buckets = await loadLevel(layers);
  const blobs = await loadLevel(buckets);
  return { trees, blobs };
}

/** Một object sẽ gửi: chưa có thân. */
interface PlannedObject {
  readonly hash: string;
  readonly kind: 'blob' | 'tree' | 'commit';
}

/** Số commit của khúc đầu khi chọn commit; mỗi khúc sau gấp đôi khúc trước. */
const FIRST_COMMIT_CHUNK = 4;

/**
 * Lập kế hoạch một lô fetch.
 *
 * Chọn commit theo `maxBytes` bằng cột `objects.size` trước, rồi mới nạp thân
 * của đúng những object sẽ gửi.
 */
export async function planFetch(
  pool: Pool,
  repoId: number,
  request: FetchRequest,
): Promise<FetchResult> {
  const maxBytes = Math.min(request.maxBytes ?? DEFAULT_MAX_BYTES, MAX_MAX_BYTES);

  if (request.want.length === 0) {
    return { objects: [], commits: [], complete: true };
  }

  // 1. C_have: moi to tien cua cac commit trong `have` ma server biet.
  //    Hash server khong biet thi bo qua, khong loi.
  const cHave = await loadAncestors(pool, repoId, request.have);

  // 2. C_new: moi to tien cua `want` tru C_have.
  const wanted = await loadAncestors(pool, repoId, request.want);

  // Commit trong `want` ma server khong biet -> 404 unknown_commit.
  for (const hash of request.want) {
    if (!wanted.has(hash)) {
      throw new ApiError(404, 'unknown_commit', 'Commit không tồn tại trong kho bản vẽ này.', { hash });
    }
  }

  const ordered = sortCommits([...wanted.values()].filter((row) => !cHave.has(row.hash)));
  if (ordered.length === 0) return { objects: [], commits: [], complete: true };

  // 3. X_have: cay va blob di toi duoc tu cay goc cua CHINH cac commit liet ke
  //    trong `have` (khong di nguoc lich su), chi can ma bam.
  const haveRoots: string[] = [];
  for (const hash of request.have) {
    const commit = cHave.get(hash);
    if (commit !== undefined) haveRoots.push(commit.tree);
  }
  const haveFrame = await loadTreeFrame(pool, repoId, haveRoots);
  const xHave = new Set<string>(haveFrame.blobs);
  for (const hash of haveFrame.trees.keys()) xHave.add(hash);

  // 4. Chon commit toi khi qua maxBytes. Nap khung cay theo khuc gap doi: so truy
  //    van tang theo log so commit, va khong doc qua xa phan se gui.
  const planned: PlannedObject[] = [];
  const treeBodies = new Map<string, string>();
  const sent = new Set<string>();
  const commits: string[] = [];
  let bytes = 0;
  let complete = true;

  let chunkSize = FIRST_COMMIT_CHUNK;
  for (let start = 0; start < ordered.length && complete; start += chunkSize, chunkSize *= 2) {
    const chunk = ordered.slice(start, start + chunkSize);
    const frame = await loadTreeFrame(pool, repoId, chunk.map((commit) => commit.tree), xHave, sent);
    const sizes = new Map<string, number>();
    const sizeRows = await selectObjects<{ hash: string; size: number }>(pool, repoId, 'hash, size', [
      ...unseen(frame.blobs, xHave, sent),
      ...frame.trees.keys(),
      ...chunk.map((commit) => commit.hash),
    ]);
    for (const row of sizeRows) sizes.set(row.hash, row.size);

    for (const commit of chunk) {
      const objects = objectsOfCommit(commit, frame.trees, sizes, xHave, sent);
      const commitBytes = objects.reduce((sum, object) => sum + (sizes.get(object.hash) ?? 0), 0);
      // Luon tra it nhat mot commit, ke ca khi no vuot maxBytes.
      if (commits.length > 0 && bytes + commitBytes > maxBytes) {
        complete = false;
        break;
      }
      for (const object of objects) {
        planned.push(object);
        sent.add(object.hash);
        const body = frame.trees.get(object.hash);
        if (body !== undefined) treeBodies.set(object.hash, body);
      }
      bytes += commitBytes;
      commits.push(commit.hash);
    }
  }

  // 5. Nap than cua dung nhung blob va commit se gui (than cay da co o buoc 4).
  const bodies = treeBodies;
  const rest = planned.filter((object) => !bodies.has(object.hash)).map((object) => object.hash);
  for (const row of await selectObjects<{ hash: string; body: string }>(pool, repoId, 'hash, body', rest)) {
    bodies.set(row.hash, row.body);
  }
  const objects = planned.map((object): WireObjectOut => {
    const body = bodies.get(object.hash);
    if (body === undefined) throw new Error(`fetch: object ${object.hash} bien mat giua hai truy van`);
    return { hash: object.hash, kind: object.kind, body };
  });

  return { objects, commits, complete };
}

/**
 * Các object của một commit chưa gửi và client chưa có, theo thứ tự tham chiếu
 * trước: blob → bucket → layer tree → root → commit.
 */
function objectsOfCommit(
  commit: CommitRow,
  trees: ReadonlyMap<string, string>,
  sizes: ReadonlyMap<string, number>,
  xHave: ReadonlySet<string>,
  sent: ReadonlySet<string>,
): PlannedObject[] {
  const below = (hashes: readonly string[]): string[] =>
    unseen(
      hashes.flatMap((hash) => referencesOf(trees.get(hash) ?? '{}')),
      xHave,
      sent,
    );

  const roots = unseen([commit.tree], xHave, sent);
  const layers = below(roots);
  const buckets = below(layers);
  const blobs = below(buckets);

  const out: PlannedObject[] = [];
  const push = (hashes: readonly string[], kind: PlannedObject['kind']): void => {
    for (const hash of hashes) if (sizes.has(hash)) out.push({ hash, kind });
  };
  push(blobs, 'blob');
  push(buckets, 'tree');
  push(layers, 'tree');
  push(roots, 'tree');
  push([commit.hash], 'commit');
  return out;
}
