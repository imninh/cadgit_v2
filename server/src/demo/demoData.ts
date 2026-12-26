/**
 * Nạp dữ liệu demo vào một DB trống.
 *
 * Tệp là JSON Lines nén gzip: dòng đầu là {@link DemoHeader}, sau đó mỗi bảng
 * mở bằng `{"table":"<tên>"}` rồi tới các dòng dữ liệu. Các dòng được chuyển
 * nguyên văn cho PostgreSQL (`json_populate_recordset`), không parse ở JS, để
 * thân object giữ đúng từng byte (mã băm tính trên đó).
 */

import { randomInt } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { gunzipSync } from 'node:zlib';

import type { Pool, PoolClient } from 'pg';

import { hashPassword } from '../auth/password.js';
import { withTransaction } from '../db.js';

import { DEMO_TABLES, type DemoHeader, type DemoTable } from './demoTables.js';

const BATCH_ROWS = 1000;
/** Khóa tư vấn riêng của bước nạp demo, để hai lần chạy cùng lúc không nạp trùng. */
const SEED_LOCK = 907_2026;
/** Bỏ các ký tự dễ nhầm khi chép tay (0/O, 1/l/I). */
const PASSWORD_ALPHABET = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789';
const PASSWORD_LENGTH = 16;

export interface DemoAccount {
  readonly login: string;
  readonly password: string;
  readonly isSiteAdmin: boolean;
}

export function randomPassword(): string {
  let out = '';
  for (let i = 0; i < PASSWORD_LENGTH; i += 1) {
    out += PASSWORD_ALPHABET[randomInt(PASSWORD_ALPHABET.length)];
  }
  return out;
}

async function insertRows(client: PoolClient, table: DemoTable, lines: readonly string[]): Promise<void> {
  const columns = table.columns.map((name) => `"${name}"`).join(', ');
  // `users.password_hash` là NOT NULL: đặt chuỗi không bao giờ khớp, rồi ghi
  // băm thật ngay sau đó trong cùng transaction.
  const [extraColumn, extraValue] = table.name === 'users' ? [', password_hash', ", '!'"] : ['', ''];
  await client.query(
    `INSERT INTO "${table.name}" (${columns}${extraColumn}) ` +
      `SELECT ${columns}${extraValue} FROM json_populate_recordset(NULL::"${table.name}", $1::json)`,
    [`[${lines.join(',')}]`],
  );
}

async function loadTables(client: PoolClient, lines: readonly string[]): Promise<void> {
  const byName = new Map(DEMO_TABLES.map((table) => [table.name, table]));
  let current: DemoTable | undefined;
  let batch: string[] = [];
  const flush = async (): Promise<void> => {
    if (current !== undefined && batch.length > 0) await insertRows(client, current, batch);
    batch = [];
  };
  for (const line of lines) {
    if (line.startsWith('{"table":')) {
      await flush();
      const name = (JSON.parse(line) as { table: string }).table;
      current = byName.get(name);
      if (current === undefined) throw new Error(`Dữ liệu demo có bảng lạ: ${name}`);
      continue;
    }
    if (current === undefined) throw new Error('Dữ liệu demo sai định dạng: có dòng dữ liệu trước tên bảng.');
    batch.push(line);
    if (batch.length >= BATCH_ROWS) await flush();
  }
  await flush();

  for (const table of DEMO_TABLES) {
    if (!table.columns.includes('id')) continue;
    await client.query(
      `SELECT setval(pg_get_serial_sequence('${table.name}', 'id'), ` +
        `(SELECT coalesce(max(id), 0) + 1 FROM "${table.name}"), false)`,
    );
  }
}

async function setAccounts(client: PoolClient): Promise<DemoAccount[]> {
  const users = await client.query<{ id: number; login: string; is_site_admin: boolean }>(
    'SELECT a.id, a.login::text AS login, u.is_site_admin FROM users u JOIN accounts a ON a.id = u.account_id ' +
      'WHERE a.deleted_at IS NULL ORDER BY a.id',
  );
  const accounts: DemoAccount[] = [];
  for (const user of users.rows) {
    const password = randomPassword();
    await client.query(
      'UPDATE users SET password_hash = $2, email = $3, email_verified_at = now() WHERE account_id = $1',
      [user.id, hashPassword(password), `${user.login}@example.com`],
    );
    accounts.push({ login: user.login, password, isSiteAdmin: user.is_site_admin });
  }
  return accounts;
}

/**
 * Nạp dữ liệu demo nếu DB chưa có tài khoản nào. Trả `undefined` khi đã có dữ
 * liệu (không đụng gì). Tất cả nằm trong một transaction.
 *
 * `saveAccounts` chạy **trước** COMMIT: nếu không lưu được mật khẩu thì không
 * nạp, tránh một DB có dữ liệu mà không ai biết mật khẩu.
 */
export async function seedDemo(
  pool: Pool,
  dataFile: string,
  saveAccounts: (accounts: readonly DemoAccount[]) => void,
): Promise<DemoAccount[] | undefined> {
  const accounts = await withTransaction(pool, async (client) => {
    await client.query('SELECT pg_advisory_xact_lock($1)', [SEED_LOCK]);
    const existing = await client.query('SELECT 1 FROM accounts LIMIT 1');
    if (existing.rows.length > 0) return undefined;

    const lines = gunzipSync(readFileSync(dataFile)).toString('utf8').split('\n').filter((line) => line !== '');
    const header = JSON.parse(lines[0] ?? '{}') as Partial<DemoHeader>;
    if (header.format !== 1 || header.migrations === undefined) {
      throw new Error('Tệp dữ liệu demo sai định dạng.');
    }
    const applied = await client.query<{ name: string }>('SELECT name FROM schema_migrations');
    const names = new Set(applied.rows.map((row) => row.name));
    const missing = header.migrations.filter((name) => !names.has(name));
    if (missing.length > 0) {
      throw new Error(`DB thiếu migration mà dữ liệu demo cần: ${missing.join(', ')}`);
    }

    await loadTables(client, lines.slice(1));
    const created = await setAccounts(client);
    saveAccounts(created);
    return created;
  });
  if (accounts !== undefined) await pool.query('ANALYZE');
  return accounts;
}
