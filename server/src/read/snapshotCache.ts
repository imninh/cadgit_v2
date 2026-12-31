/**
 * Cache snapshot theo **hash root**.
 *
 * Cây bất biến theo nội dung nên cache theo hash root là đúng: cùng một root
 * luôn cho cùng một snapshot, không cần vô hiệu hóa.
 *
 * Snapshot chỉ chứa mã băm của blob; không nạp thân blob.
 */

import type { Pool } from 'pg';

import { flatten, type LayerInfo } from '@cadgit/core';

import { loadTreeClosure } from '../git/commitIngest.js';

import { bodyTypeSql } from './blobTail.js';

/** Một kiểu entity và số object (dùng cho `GET /stats`). */
export interface SnapshotTypeCount {
  readonly type: string;
  readonly count: number;
}

/** Snapshot của một ref. */
export interface RepoSnapshot {
  /** Hash root. */
  readonly root: string;
  /** Layer theo KEY. */
  readonly layers: Record<string, LayerInfo>;
  /** Object theo `oid`. */
  readonly objects: Record<string, { layer: string; blob: string }>;
}

/** Số mục tối đa, chặn trường hợp rất nhiều bản vẽ nhỏ. */
export const DEFAULT_CACHE_SIZE = 256;

/**
 * Tổng số object (cộng layer) tối đa của mọi snapshot trong cache. Mỗi object
 * giữ một `oid`, một mã băm và một object JS, ước khoảng 300 byte: 1.000.000
 * object là khoảng 300 MB. Bảng hộp bao đi kèm snapshot (`tileIndex.ts`) thêm
 * khoảng 48 byte mỗi object cho mỗi hệ ô, tối đa hai hệ.
 */
export const DEFAULT_CACHE_OBJECTS = 1_000_000;

interface CacheEntry {
  readonly snapshot: RepoSnapshot;
  readonly weight: number;
}

/**
 * Bộ nhớ đệm LRU của snapshot, giới hạn theo tổng số object.
 *
 * Khi đầy, loại bỏ mục **ít dùng nhất**. Mục mới nhất luôn được giữ, kể cả khi
 * một mình nó vượt giới hạn: bỏ nó thì mọi yêu cầu của bản vẽ đó đều nạp lại.
 */
export class SnapshotCache {
  private readonly entries = new Map<string, CacheEntry>();
  private readonly pending = new Map<string, Promise<RepoSnapshot>>();
  private totalWeight = 0;

  constructor(
    private readonly maxSize: number = DEFAULT_CACHE_SIZE,
    private readonly maxObjects: number = DEFAULT_CACHE_OBJECTS,
  ) {}

  /** Lấy snapshot (đồng thời đánh dấu là mới dùng nhất). */
  get(root: string): RepoSnapshot | undefined {
    const entry = this.entries.get(root);
    if (entry === undefined) return undefined;
    // Chuyen len cuoi -> vua duoc dung nhat.
    this.entries.delete(root);
    this.entries.set(root, entry);
    return entry.snapshot;
  }

  /** Luu snapshot, loai cac muc it dung nhat neu day. */
  set(root: string, snapshot: RepoSnapshot): void {
    this.remove(root);
    const weight = Object.keys(snapshot.objects).length + Object.keys(snapshot.layers).length;
    this.entries.set(root, { snapshot, weight });
    this.totalWeight += weight;
    while (
      this.entries.size > 1 &&
      (this.entries.size > this.maxSize || this.totalWeight > this.maxObjects)
    ) {
      const oldest = this.entries.keys().next();
      if (oldest.done === true) break;
      this.remove(oldest.value);
    }
  }

  /**
   * Dùng chung một lượt nạp cho các yêu cầu cùng `key` đang chạy. Lượt lỗi
   * không bị giữ lại: yêu cầu sau nạp lại từ đầu.
   */
  share(key: string, load: () => Promise<RepoSnapshot>): Promise<RepoSnapshot> {
    const running = this.pending.get(key);
    if (running !== undefined) return running;
    const started = load().finally(() => {
      this.pending.delete(key);
    });
    this.pending.set(key, started);
    return started;
  }

  /** So phan tu hien co. */
  get size(): number {
    return this.entries.size;
  }

  /** Xoa het. */
  clear(): void {
    this.entries.clear();
    this.totalWeight = 0;
  }

  private remove(root: string): void {
    const entry = this.entries.get(root);
    if (entry === undefined) return;
    this.entries.delete(root);
    this.totalWeight -= entry.weight;
  }
}

/** Cache dung chung cho server. */
export const snapshotCache = new SnapshotCache();

/** Dung snapshot tu cay (flatten) va dua vao cache. */
export async function snapshotOf(
  pool: Pool,
  repoId: number,
  root: string,
  cache: SnapshotCache = snapshotCache,
): Promise<RepoSnapshot> {
  const cached = cache.get(root);
  if (cached !== undefined) return cached;

  // Khoa gom ca repo: luot nap doc object cua dung repo do.
  return cache.share(`${repoId}:${root}`, async () => {
    const store = await loadTreeClosure(pool, repoId, [root], false);
    const { layers, objects } = flatten(root, (hash) => store.get(hash));
    const value: RepoSnapshot = { root, layers, objects };
    cache.set(root, value);
    return value;
  });
}

const typeCounts = new WeakMap<RepoSnapshot, Promise<readonly SnapshotTypeCount[]>>();

/**
 * Số object theo kiểu entity, nhiều nhất trước (`GET /stats`). Tính một lần cho
 * mỗi snapshot trong cache và chỉ khi có người hỏi.
 */
export function objectTypesOf(
  pool: Pool,
  repoId: number,
  snapshot: RepoSnapshot,
): Promise<readonly SnapshotTypeCount[]> {
  const known = typeCounts.get(snapshot);
  if (known !== undefined) return known;
  const started = countTypes(pool, repoId, snapshot).catch((error: unknown) => {
    typeCounts.delete(snapshot);
    throw error;
  });
  typeCounts.set(snapshot, started);
  return started;
}

/**
 * Đếm trong PostgreSQL, không đưa thân blob về Node. Thân là JSON chuẩn hóa với
 * khóa cấp ngoài đúng bằng `geom, props, type, v` (`spec/format.md` §6) nên thân
 * luôn kết thúc bằng `"type":"<kiểu>","v":1}`. Không dùng `body::jsonb`: jsonb
 * từ chối `\u0000`, mà chuỗi trong blob được phép có; biểu thức chính quy thì
 * chậm gấp đôi.
 */
async function countTypes(
  pool: Pool,
  repoId: number,
  snapshot: RepoSnapshot,
): Promise<readonly SnapshotTypeCount[]> {
  // Khong bo trung: hai object chung mot blob la hai object.
  const hashes = Object.values(snapshot.objects).map((object) => object.blob);
  const byType = new Map<string, number>();
  // Khuc lon: PostgreSQL co the chon hash join, tuc doc het object cua kho mot
  // lan cho moi khuc (do 50.000 object: 5 khuc 10.000 cham gap doi mot khuc).
  const chunk = 100_000;
  for (let start = 0; start < hashes.length; start += chunk) {
    const result = await pool.query<{ type: string; count: number }>(
      `SELECT CASE WHEN right(o.body, 8) = '","v":1}'
                   THEN ${bodyTypeSql('o.body')}
                   ELSE 'unknown' END AS type,
              COUNT(*) AS count
         FROM unnest($2::text[]) AS t(hash)
         JOIN objects o ON o.repo_id = $1 AND o.hash = t.hash
        GROUP BY 1`,
      [repoId, hashes.slice(start, start + chunk)],
    );
    for (const row of result.rows) byType.set(row.type, (byType.get(row.type) ?? 0) + row.count);
  }
  return [...byType.entries()]
    .map(([type, count]) => ({ type, count }))
    .sort((a, b) => (b.count !== a.count ? b.count - a.count : a.type < b.type ? -1 : 1));
}
