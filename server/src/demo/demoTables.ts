/**
 * Bảng và cột của gói dữ liệu demo.
 *
 * Là danh sách **cho phép**: script xuất chỉ đọc đúng các cột này, nên băm mật
 * khẩu, email, phiên, token và định danh OAuth không bao giờ rời DB nguồn.
 * Thứ tự bảng là thứ tự nạp (bảng cha trước bảng con).
 */

/** Tài khoản và tổ chức có trong gói. */
export const DEMO_LOGINS: readonly string[] = ['seedadmin', 'tham-do', 'thiet-ke', 'quan-ly', 'mo-than-a'];

/**
 * Kho có trong gói, dạng `chủ/kho` **theo tên ở DB nguồn**. DB demo còn có kho
 * tạm do bộ kiểm trong AutoCAD tạo rồi xóa, nên phải kể tên.
 */
export const DEMO_REPOS: readonly string[] = [
  'mo-than-a/hien-trang',
  'mo-than-a/thiet-ke',
  'mo-than-a/du-an',
  'tham-do/pr-thu-p7-02',
];

/** Kho mang tên khác trong gói so với DB nguồn. */
const DEMO_REPO_RENAMES: Readonly<Record<string, { readonly name: string; readonly description: string }>> = {
  'pr-thu-p7-02': {
    name: 'khao-sat-diem',
    description: 'Khảo sát điểm (dữ liệu thử cho giao diện pull request)',
  },
};

/** Đổi tên một dòng bảng `repos` (JSON một dòng) trước khi ghi vào gói; dòng khác giữ nguyên văn. */
export function renameDemoRepoRow(line: string): string {
  const row = JSON.parse(line) as { name: string; description: string };
  const rename = DEMO_REPO_RENAMES[row.name];
  return rename === undefined ? line : JSON.stringify({ ...row, ...rename });
}

export interface DemoTable {
  readonly name: string;
  readonly columns: readonly string[];
  readonly orderBy: string;
}

export const DEMO_TABLES: readonly DemoTable[] = [
  { name: 'accounts', columns: ['id', 'kind', 'login', 'display_name', 'created_at', 'deleted_at'], orderBy: 'id' },
  {
    // Không có `password_hash`, `email`: bước nạp tự đặt.
    name: 'users',
    columns: ['account_id', 'is_site_admin', 'disabled_at', 'terms_version', 'terms_accepted_at', 'repo_limit'],
    orderBy: 'account_id',
  },
  { name: 'organizations', columns: ['account_id', 'description', 'default_repo_permission'], orderBy: 'account_id' },
  { name: 'org_members', columns: ['org_id', 'user_id', 'role', 'created_at'], orderBy: 'org_id, user_id' },
  { name: 'teams', columns: ['id', 'org_id', 'slug', 'name', 'description', 'created_at'], orderBy: 'id' },
  { name: 'team_members', columns: ['team_id', 'user_id', 'created_at'], orderBy: 'team_id, user_id' },
  {
    name: 'repos',
    columns: [
      'id', 'owner_id', 'owner_kind', 'name', 'description', 'visibility', 'default_branch', 'units', 'org_id',
      'created_at', 'georef',
    ],
    orderBy: 'id',
  },
  {
    name: 'team_repo_permissions',
    columns: ['team_id', 'repo_id', 'permission', 'created_at'],
    orderBy: 'team_id, repo_id',
  },
  {
    name: 'repo_collaborators',
    columns: ['repo_id', 'user_id', 'permission', 'outside_collaborator', 'created_at'],
    orderBy: 'repo_id, user_id',
  },
  { name: 'objects', columns: ['repo_id', 'hash', 'kind', 'body', 'size', 'created_at'], orderBy: 'repo_id, hash' },
  {
    name: 'commits',
    columns: [
      'repo_id', 'hash', 'tree', 'parents', 'author_id', 'author_name', 'message', 'authored_at', 'pushed_by',
      'pushed_at', 'generation',
    ],
    orderBy: 'repo_id, generation, hash',
  },
  {
    name: 'commit_changes',
    columns: ['repo_id', 'commit_hash', 'oid', 'change', 'old_layer', 'new_layer', 'old_blob', 'new_blob', 'type'],
    orderBy: 'repo_id, commit_hash, oid',
  },
  {
    name: 'commit_layer_changes',
    columns: ['repo_id', 'commit_hash', 'layer', 'change', 'old_props', 'new_props'],
    orderBy: 'repo_id, commit_hash, layer',
  },
  {
    name: 'commit_layer_flags',
    columns: ['repo_id', 'commit_hash', 'layer', 'owner_summary'],
    orderBy: 'repo_id, commit_hash, layer',
  },
  { name: 'blob_geom', columns: ['repo_id', 'hash', 'geom', 'bbox'], orderBy: 'repo_id, hash' },
  { name: 'refs', columns: ['repo_id', 'name', 'commit_hash', 'updated_at'], orderBy: 'repo_id, name' },
  {
    name: 'ref_log',
    columns: ['id', 'repo_id', 'name', 'old', 'new', 'user_id', 'at', 'as_site_admin'],
    orderBy: 'id',
  },
  { name: 'events', columns: ['id', 'repo_id', 'type', 'actor_id', 'at', 'ref', 'data', 'org_id'], orderBy: 'id' },
  {
    name: 'branch_protections',
    columns: ['repo_id', 'pattern', 'require_pull_request', 'required_approvals', 'created_at', 'updated_at'],
    orderBy: 'repo_id, pattern',
  },
  { name: 'pull_numbers', columns: ['repo_id', 'next'], orderBy: 'repo_id' },
  {
    name: 'pull_requests',
    columns: [
      'id', 'repo_id', 'number', 'title', 'body', 'head_ref', 'base_ref', 'state', 'author_id', 'created_at',
      'updated_at', 'merged_commit', 'merged_by', 'merged_at',
    ],
    orderBy: 'id',
  },
  {
    name: 'pull_comments',
    columns: ['id', 'repo_id', 'pull_id', 'author_id', 'body', 'oid', 'created_at', 'updated_at'],
    orderBy: 'id',
  },
  {
    name: 'impact_rules',
    columns: [
      'id', 'repo_id', 'source_pattern', 'target_pattern', 'distance', 'created_by', 'created_at', 'updated_at',
    ],
    orderBy: 'id',
  },
  {
    name: 'impact_flags',
    columns: [
      'id', 'repo_id', 'rule_id', 'target_oid', 'target_layer', 'source_oid', 'source_layer', 'source_commit',
      'distance', 'created_at', 'resolved_commit', 'resolved_by', 'resolved_at',
    ],
    orderBy: 'id',
  },
  {
    name: 'layer_owners',
    columns: ['repo_id', 'pattern', 'owner_kind', 'owner_id', 'created_at'],
    orderBy: 'repo_id, pattern, owner_kind, owner_id',
  },
  {
    name: 'layer_subscriptions',
    columns: ['user_id', 'repo_id', 'pattern', 'created_at'],
    orderBy: 'user_id, repo_id, pattern',
  },
  {
    name: 'repo_subscriptions',
    columns: ['account_id', 'repo_id', 'subscribed', 'updated_at'],
    orderBy: 'account_id, repo_id',
  },
  {
    name: 'notifications',
    columns: ['id', 'account_id', 'repo_id', 'kind', 'actor_id', 'data', 'created_at', 'read_at'],
    orderBy: 'id',
  },
];

/** Bảng cố ý không xuất: bí mật, định danh ngoài, hoặc do migration/PostGIS tự tạo. */
export const EXCLUDED_TABLES: readonly string[] = [
  'sessions',
  'access_tokens',
  'email_tokens',
  'identities',
  'schema_migrations',
  'spatial_ref_sys',
];

/** Cột cố ý không xuất của bảng có trong gói. */
export const EXCLUDED_COLUMNS: readonly string[] = ['users.password_hash', 'users.email', 'users.email_verified_at'];

/** Dòng đầu của tệp dữ liệu. */
export interface DemoHeader {
  readonly format: 1;
  readonly migrations: readonly string[];
}
