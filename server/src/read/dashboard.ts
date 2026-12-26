/**
 * Bản vẽ gần đây và việc đang chờ người gọi — `GET /me/dashboard`.
 *
 * Quyền theo cùng quy tắc với `/me/events`: site admin không thấy thêm repo. Số
 * truy vấn cố định, trừ phép thử gộp của tối đa `PULLS_CHECKED` pull request mà
 * bộ nhớ của `pulls/mergeInfo.ts` chưa có.
 */

import type { Pool } from 'pg';

import { countTreeObjects } from '../git/treeObjects.js';
import { unreadCount } from '../notifications/routes.js';
import { listEffectivePermissions } from '../permissions/effective.js';
import { permissionRank } from '../permissions/levels.js';
import type { BranchHead } from '../pulls/merge.js';
import { mergeInfoOrNull, type MergeInfoReader } from '../pulls/mergeInfo.js';

import { THUMBNAIL_KEY } from './raster/service.js';
import type { UserRefOut } from './summary.js';

const RECENT_REPOS = 6;
const LISTED = 5;
/** Số pull request mới nhất được xét xung đột. */
const PULLS_CHECKED = 20;

interface RepoName {
  readonly owner: string;
  readonly name: string;
  readonly fullName: string;
}

/** `spec/openapi.yaml` — `Dashboard`. */
export interface DashboardOut {
  readonly thumbnailKey: string;
  readonly recent: ReadonlyArray<{
    readonly repo: RepoName;
    readonly visibility: 'private' | 'public';
    readonly commit: string;
    readonly objectCount: number;
    readonly updatedAt: string;
    readonly updatedBy: UserRefOut;
    readonly openReviewCount: number;
  }>;
  readonly attention: {
    readonly openPullCount: number;
    readonly pulls: ReadonlyArray<{
      readonly repo: RepoName;
      readonly number: number;
      readonly title: string;
      readonly mergeable: boolean | null;
    }>;
    readonly reviews: ReadonlyArray<{
      readonly repo: RepoName;
      readonly objectCount: number;
      readonly causeCount: number;
    }>;
    readonly unreadNotifications: number;
  };
}

interface RepoNameRow {
  readonly owner_login: string;
  readonly repo_name: string;
}

function repoName(row: RepoNameRow): RepoName {
  return { owner: row.owner_login, name: row.repo_name, fullName: `${row.owner_login}/${row.repo_name}` };
}

export async function userDashboard(pool: Pool, accountId: number, mergeInfo: MergeInfoReader): Promise<DashboardOut> {
  const permissions = await listEffectivePermissions(pool, accountId, false);
  const readable = [...permissions.keys()];
  const writable = new Set(
    readable.filter((id) => permissionRank(permissions.get(id)?.permission ?? null) >= permissionRank('write')),
  );

  const [recent, reviews, pulls, unreadNotifications] = await Promise.all([
    recentRepos(pool, readable),
    openReviews(pool, readable),
    openPulls(pool, [...writable], mergeInfo),
    unreadCount(pool, accountId, readable),
  ]);
  const reviewCounts = new Map(reviews.map((row) => [row.repo_id, row.object_count]));

  return {
    thumbnailKey: THUMBNAIL_KEY,
    recent: recent.map(({ repoId, ...repo }) => ({ ...repo, openReviewCount: reviewCounts.get(repoId) ?? 0 })),
    attention: {
      ...pulls,
      reviews: reviews
        .filter((row) => writable.has(row.repo_id))
        .slice(0, LISTED)
        .map((row) => ({ repo: repoName(row), objectCount: row.object_count, causeCount: row.cause_count })),
      unreadNotifications,
    },
  };
}

async function recentRepos(pool: Pool, repoIds: readonly number[]) {
  const result = await pool.query<
    RepoNameRow & {
      repo_id: number;
      visibility: 'private' | 'public';
      commit_hash: string;
      tree: string;
      pushed_at: Date;
      author_id: number;
      author_name: string;
      author_login: string | null;
      pusher_id: number | null;
      pusher_login: string | null;
      pusher_display_name: string | null;
    }
  >(
    `SELECT r.id AS repo_id, r.visibility, o.login::text AS owner_login, r.name::text AS repo_name,
            f.commit_hash, c.tree, c.pushed_at, c.author_id, c.author_name, au.login::text AS author_login,
            pu.id AS pusher_id, pu.login::text AS pusher_login, pu.display_name AS pusher_display_name
       FROM repos r
       JOIN accounts o ON o.id = r.owner_id
       JOIN refs f ON f.repo_id = r.id AND f.name = 'refs/heads/' || r.default_branch
       JOIN commits c ON c.repo_id = r.id AND c.hash = f.commit_hash
       LEFT JOIN accounts au ON au.id = c.author_id
       LEFT JOIN accounts pu ON pu.id = c.pushed_by
      WHERE r.id = ANY($1::bigint[])
      ORDER BY f.updated_at DESC, r.id DESC
      LIMIT ${RECENT_REPOS}`,
    [repoIds],
  );
  const counts = await countTreeObjects(
    pool,
    result.rows.map((row) => ({ repoId: row.repo_id, root: row.tree })),
  );
  return result.rows.map((row, index) => ({
    repoId: row.repo_id,
    repo: repoName(row),
    visibility: row.visibility,
    commit: row.commit_hash,
    objectCount: counts[index] ?? 0,
    updatedAt: row.pushed_at.toISOString(),
    updatedBy:
      row.pusher_id === null
        ? { id: row.author_id, name: row.author_name, login: row.author_login }
        : { id: row.pusher_id, name: row.pusher_display_name ?? row.pusher_login ?? '', login: row.pusher_login },
  }));
}

/** Cờ "cần xem lại" đang mở theo repo, nhiều object nhất trước. */
async function openReviews(pool: Pool, repoIds: readonly number[]) {
  const result = await pool.query<RepoNameRow & { repo_id: number; object_count: number; cause_count: number }>(
    `SELECT f.repo_id, f.object_count, f.cause_count, o.login::text AS owner_login, r.name::text AS repo_name
       FROM (SELECT repo_id, COUNT(DISTINCT target_oid)::int AS object_count,
                    COUNT(DISTINCT (source_oid, source_commit))::int AS cause_count
               FROM impact_flags
              WHERE resolved_commit IS NULL AND repo_id = ANY($1::bigint[])
              GROUP BY repo_id) f
       JOIN repos r ON r.id = f.repo_id
       JOIN accounts o ON o.id = r.owner_id
      ORDER BY f.object_count DESC, f.repo_id`,
    [repoIds],
  );
  return result.rows;
}

async function openPulls(
  pool: Pool,
  repoIds: readonly number[],
  mergeInfo: MergeInfoReader,
): Promise<Pick<DashboardOut['attention'], 'openPullCount' | 'pulls'>> {
  const result = await pool.query<
    RepoNameRow & {
      repo_id: number;
      number: number;
      title: string;
      base_ref: string;
      base_commit: string | null;
      base_tree: string | null;
      head_ref: string;
      head_commit: string | null;
      head_tree: string | null;
      open_count: number;
    }
  >(
    `WITH newest AS (
       SELECT id, repo_id, number, title, base_ref, head_ref, created_at, COUNT(*) OVER ()::int AS open_count
         FROM pull_requests
        WHERE state = 'open' AND repo_id = ANY($1::bigint[])
        ORDER BY created_at DESC, id DESC
        LIMIT ${PULLS_CHECKED}
     )
     SELECT p.repo_id, p.number, p.title, p.open_count, o.login::text AS owner_login, r.name::text AS repo_name,
            bc.hash AS base_commit, bc.tree AS base_tree, 'refs/heads/' || p.base_ref AS base_ref,
            hc.hash AS head_commit, hc.tree AS head_tree, 'refs/heads/' || p.head_ref AS head_ref
       FROM newest p
       JOIN repos r ON r.id = p.repo_id
       JOIN accounts o ON o.id = r.owner_id
       LEFT JOIN refs b ON b.repo_id = p.repo_id AND b.name = 'refs/heads/' || p.base_ref
       LEFT JOIN commits bc ON bc.repo_id = b.repo_id AND bc.hash = b.commit_hash
       LEFT JOIN refs h ON h.repo_id = p.repo_id AND h.name = 'refs/heads/' || p.head_ref
       LEFT JOIN commits hc ON hc.repo_id = h.repo_id AND hc.hash = h.commit_hash
      ORDER BY p.created_at DESC, p.id DESC`,
    [repoIds],
  );
  const headOf = (commit: string | null, tree: string | null, refName: string): BranchHead | null =>
    commit === null || tree === null ? null : { commit, tree, refName };

  const pulls = await Promise.all(
    result.rows.map(async (row) => {
      const base = headOf(row.base_commit, row.base_tree, row.base_ref);
      const head = headOf(row.head_commit, row.head_tree, row.head_ref);
      const info = base === null || head === null ? null : await mergeInfoOrNull(mergeInfo, row.repo_id, base, head);
      return { repo: repoName(row), number: row.number, title: row.title, mergeable: info?.mergeable ?? null };
    }),
  );
  // Sắp xếp ổn định: trong mỗi nhóm vẫn mới nhất trước.
  pulls.sort((a, b) => Number(b.mergeable === false) - Number(a.mergeable === false));
  return { openPullCount: result.rows[0]?.open_count ?? 0, pulls: pulls.slice(0, LISTED) };
}
