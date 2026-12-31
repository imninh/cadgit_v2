/**
 * Tạo lại `deploy/demo/demo-data.jsonl.gz` từ DB demo.
 *
 * Chỉ đọc (transaction READ ONLY), chỉ lấy các cột trong `DEMO_TABLES` và các
 * dòng thuộc `DEMO_LOGINS`, `DEMO_REPOS`. Dừng
 * khi DB có bảng hay cột chưa được phân loại, hoặc khi kết quả có dấu hiệu lộ
 * bí mật, để schema mới không lặng lẽ lọt vào gói.
 *
 * Chạy ở `server/`: `npm run export:demo` (DB nguồn: `DEMO_DB_NAME`, mặc định
 * `cadgit_demo`; thông tin kết nối lấy từ `.env`).
 */

import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';

import { loadConfig, loadEnvFiles } from '../src/config.js';
import { createPool } from '../src/db.js';
import {
  DEMO_LOGINS,
  DEMO_REPOS,
  DEMO_TABLES,
  EXCLUDED_COLUMNS,
  EXCLUDED_TABLES,
  renameDemoRepoRow,
  type DemoHeader,
  type DemoTable,
} from '../src/demo/demoTables.js';

const OUTPUT = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', 'deploy', 'demo', 'demo-data.jsonl.gz');
const MAX_BYTES = 5 * 1024 * 1024;

const FORBIDDEN: readonly (readonly [string, RegExp])[] = [
  ['băm mật khẩu', /scrypt\$/],
  ['email', /[\w.+-]+@[\w-]+\.\w+/],
  ['cột bí mật', /"(password_hash|token_hash|email|subject|prefix)":/],
  ['khóa riêng', /-----BEGIN/],
];

/** Điều kiện dòng: `$1` là id tài khoản, `$2` là id kho được phép. */
function rowFilter(table: DemoTable): string {
  if (table.name === 'accounts') return 'id = ANY($1::bigint[])';
  if (table.name === 'repos') return 'id = ANY($2::bigint[])';
  const conditions: string[] = [];
  if (table.columns.includes('repo_id')) conditions.push('repo_id = ANY($2::bigint[])');
  if (table.columns.includes('account_id')) conditions.push('account_id = ANY($1::bigint[])');
  // Bảng quan hệ người dùng; `ref_log.user_id` chỉ là nhật ký của kho đã lọc.
  if (table.columns.includes('user_id') && table.name !== 'ref_log') conditions.push('user_id = ANY($1::bigint[])');
  if (table.columns.includes('org_id') && !table.columns.includes('repo_id')) {
    conditions.push('org_id = ANY($1::bigint[])');
  }
  return conditions.length === 0 ? 'true' : conditions.join(' AND ');
}

function requireAll(what: string, expected: readonly string[], found: readonly string[]): void {
  const missing = expected.filter((name) => !found.includes(name));
  if (missing.length > 0) throw new Error(`DB nguồn thiếu ${what}: ${missing.join(', ')}`);
}

async function main(): Promise<void> {
  loadEnvFiles();
  const pool = createPool(loadConfig(), process.env.DEMO_DB_NAME ?? 'cadgit_demo');
  const client = await pool.connect();
  try {
    await client.query('BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY');

    const columns = await client.query<{ table_name: string; column_name: string }>(
      'SELECT c.table_name, c.column_name FROM information_schema.columns c ' +
        'JOIN information_schema.tables t USING (table_schema, table_name) ' +
        "WHERE c.table_schema = 'public' AND t.table_type = 'BASE TABLE'",
    );
    const known = new Set([
      ...DEMO_TABLES.flatMap((table) => table.columns.map((column) => `${table.name}.${column}`)),
      ...EXCLUDED_COLUMNS,
    ]);
    const unknown = columns.rows
      .filter((row) => !EXCLUDED_TABLES.includes(row.table_name))
      .map((row) => `${row.table_name}.${row.column_name}`)
      .filter((name) => !known.has(name));
    if (unknown.length > 0) {
      throw new Error(`Cột chưa được phân loại trong demoTables.ts: ${unknown.join(', ')}`);
    }

    const accounts = await client.query<{ id: number; login: string }>(
      'SELECT id, login::text AS login FROM accounts WHERE login = ANY($1::citext[])',
      [DEMO_LOGINS],
    );
    requireAll('tài khoản', DEMO_LOGINS, accounts.rows.map((row) => row.login));
    const repos = await client.query<{ id: number; path: string }>(
      "SELECT r.id, a.login::text || '/' || r.name::text AS path FROM repos r JOIN accounts a ON a.id = r.owner_id " +
        "WHERE a.login::text || '/' || r.name::text = ANY($1::text[])",
      [DEMO_REPOS],
    );
    requireAll('kho', DEMO_REPOS, repos.rows.map((row) => row.path));
    const ids = [accounts.rows.map((row) => row.id), repos.rows.map((row) => row.id)];

    const migrations = await client.query<{ name: string }>('SELECT name FROM schema_migrations ORDER BY name');
    const header: DemoHeader = { format: 1, migrations: migrations.rows.map((row) => row.name) };
    const lines: string[] = [JSON.stringify(header)];
    for (const table of DEMO_TABLES) {
      // PostGIS đổi geometry sang GeoJSON khi vào JSON; ép ra text để giữ EWKB.
      const select = table.columns
        .map((name) => (table.name === 'blob_geom' && name !== 'repo_id' ? `"${name}"::text AS "${name}"` : `"${name}"`))
        .join(', ');
      const rows = await client.query<{ line: string }>(
        `SELECT row_to_json(q)::text AS line FROM (SELECT ${select} FROM "${table.name}" ` +
          `WHERE (${rowFilter(table)}) AND $1::bigint[] IS NOT NULL AND $2::bigint[] IS NOT NULL ` +
          `ORDER BY ${table.orderBy}) q`,
        ids,
      );
      lines.push(
        JSON.stringify({ table: table.name }),
        ...rows.rows.map((row) => (table.name === 'repos' ? renameDemoRepoRow(row.line) : row.line)),
      );
      console.log(`${table.name}: ${rows.rows.length}`);
    }
    await client.query('COMMIT');

    for (const line of lines) {
      for (const [what, pattern] of FORBIDDEN) {
        if (pattern.test(line)) throw new Error(`Dữ liệu xuất có dấu hiệu chứa ${what}; không ghi tệp.`);
      }
    }
    const text = `${lines.join('\n')}\n`;
    const packed = gzipSync(text, { level: 9 });
    if (packed.length > MAX_BYTES) {
      throw new Error(`Tệp nén ${packed.length} byte, vượt trần ${MAX_BYTES} byte; không ghi tệp.`);
    }
    mkdirSync(dirname(OUTPUT), { recursive: true });
    writeFileSync(OUTPUT, packed);
    console.log(`${OUTPUT}: ${packed.length} byte (chưa nén ${Buffer.byteLength(text)} byte)`);
  } finally {
    client.release();
    await pool.end();
  }
}

main().catch((error: unknown) => {
  console.error(error instanceof Error ? error.message : String(error));
  process.exit(1);
});
