/**
 * Lệnh của gói Docker demo (`docker-compose.demo.yml`).
 *
 *   secrets   sinh mật khẩu DB và SESSION_SECRET vào volume nếu chưa có
 *   seed      migrate, rồi nạp dữ liệu demo nếu DB còn trống
 *   accounts  in lại các tài khoản thử đã lưu trong volume
 */

import { randomBytes } from 'node:crypto';
import { existsSync, readFileSync, renameSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

import { loadConfig } from '../config.js';
import { createPool } from '../db.js';
import { migrate } from '../migrate.js';

import { seedDemo, type DemoAccount } from './demoData.js';

function requireEnv(name: string): string {
  const value = process.env[name];
  if (value === undefined || value === '') throw new Error(`thiếu biến ${name}`);
  return value;
}

/** Ghi qua tệp tạm rồi đổi tên: bị ngắt giữa chừng không để lại tệp dở dang. */
function writePrivate(path: string, content: string): void {
  const temporary = `${path}.tmp`;
  writeFileSync(temporary, content, { mode: 0o600 });
  renameSync(temporary, path);
}

function createSecrets(): void {
  const directory = requireEnv('DEMO_SECRETS_DIR');
  for (const name of ['db_password', 'session_secret']) {
    const path = join(directory, name);
    if (existsSync(path)) {
      console.log(`${name}: đã có, giữ nguyên`);
      continue;
    }
    writePrivate(path, randomBytes(32).toString('hex'));
    console.log(`${name}: đã sinh ngẫu nhiên`);
  }
}

function accountsText(accounts: readonly DemoAccount[]): string {
  const width = Math.max(...accounts.map((account) => account.login.length));
  return accounts
    .map((account) => `  ${account.login.padEnd(width)}  ${account.password}${account.isSiteAdmin ? '  (site admin)' : ''}`)
    .join('\n');
}

async function seed(): Promise<void> {
  const accountsFile = requireEnv('DEMO_ACCOUNTS_FILE');
  const dataFile = requireEnv('DEMO_DATA_FILE');
  const config = loadConfig();
  const pool = createPool(config);
  try {
    const migrated = await migrate(pool);
    console.log(`migration: chạy ${migrated.applied.length}, bỏ qua ${migrated.skipped.length}`);
    const accounts = await seedDemo(pool, dataFile, (created) => {
      writePrivate(accountsFile, `${accountsText(created)}\n`);
    });
    if (accounts === undefined) {
      console.log('Dữ liệu demo đã có từ trước, không nạp lại.');
      console.log(`Địa chỉ web: ${config.publicUrl}`);
      console.log('Xem lại tài khoản thử:');
      console.log('  docker compose -f docker-compose.demo.yml run --rm --no-deps seed accounts');
      return;
    }
    console.log('Đã nạp dữ liệu demo.');
    console.log('');
    console.log(`Địa chỉ web: ${config.publicUrl}`);
    console.log('Tài khoản thử (tên đăng nhập, mật khẩu):');
    console.log(accountsText(accounts));
  } finally {
    await pool.end();
  }
}

function showAccounts(): void {
  const path = requireEnv('DEMO_ACCOUNTS_FILE');
  if (!existsSync(path)) throw new Error('chưa có tài khoản thử: dịch vụ seed chưa chạy xong');
  process.stdout.write(readFileSync(path, 'utf8'));
}

async function main(): Promise<void> {
  const command = process.argv[2];
  if (command === 'secrets') createSecrets();
  else if (command === 'seed') await seed();
  else if (command === 'accounts') showAccounts();
  else throw new Error('dùng: cli.js secrets | seed | accounts');
}

main().catch((error: unknown) => {
  console.error(error instanceof Error ? error.message : String(error));
  process.exit(1);
});
