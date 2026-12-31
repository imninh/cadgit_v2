/**
 * Gói dữ liệu demo: tệp đã làm sạch, nạp một lần, đăng nhập được.
 *
 * Dùng đúng tệp giao kèm `deploy/demo/demo-data.jsonl.gz` trên DB thật.
 */

import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { gunzipSync } from 'node:zlib';

import { hashObject } from '@cadgit/core';
import type { Pool } from 'pg';
import request from 'supertest';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { seedDemo, type DemoAccount } from '../src/demo/demoData.js';
import { DEMO_REPOS, renameDemoRepoRow } from '../src/demo/demoTables.js';

import { createTestApp, resetDb, testPool } from './helpers.js';

const DATA_FILE = resolve(import.meta.dirname, '..', '..', 'deploy', 'demo', 'demo-data.jsonl.gz');

describe('du lieu demo', () => {
  let pool: Pool;

  beforeAll(async () => {
    pool = testPool();
    await resetDb(pool);
  });

  afterAll(async () => {
    await resetDb(pool);
    await pool.end();
  });

  async function counts(): Promise<Record<string, number>> {
    const out: Record<string, number> = {};
    for (const table of ['accounts', 'repos', 'commits', 'objects', 'refs']) {
      const result = await pool.query<{ n: number }>(`SELECT count(*) AS n FROM ${table}`);
      out[table] = result.rows[0]?.n ?? -1;
    }
    return out;
  }

  it('tep khong co bam mat khau, email, token hay bang bi mat', () => {
    const text = gunzipSync(readFileSync(DATA_FILE)).toString('utf8');
    expect(text).not.toMatch(/scrypt\$/);
    expect(text).not.toMatch(/[\w.+-]+@[\w-]+\.\w+/);
    expect(text).not.toMatch(/"(password_hash|token_hash|email|subject|prefix)":/);
    expect(text).not.toMatch(/"table":"(sessions|access_tokens|email_tokens|identities)"/);
  });

  it('tep va buoc xuat khong mang ma cong viec noi bo trong ten kho hay loi nhan', () => {
    const text = gunzipSync(readFileSync(DATA_FILE)).toString('utf8');
    expect(text).not.toMatch(/\bp\d-\d\d/i);
    expect(text).toContain('"name":"khao-sat-diem"');

    const renamed = renameDemoRepoRow('{"id":3,"name":"pr-thu-p7-02","description":"Kho thử P7-02","georef":null}');
    expect(JSON.parse(renamed)).toMatchObject({ id: 3, name: 'khao-sat-diem', georef: null });
    expect(renamed).not.toMatch(/p7-02/i);
    const other = '{"id":1,"name":"hien-trang","description":"x"}';
    expect(renameDemoRepoRow(other)).toBe(other);
  });

  it('khong luu duoc mat khau thi khong nap gi', async () => {
    await expect(
      seedDemo(pool, DATA_FILE, () => {
        throw new Error('o dia day');
      }),
    ).rejects.toThrow('o dia day');
    expect((await counts()).accounts).toBe(0);
  });

  it('nap lan dau, dang nhap duoc, lan hai khong nap trung', async () => {
    let saved: readonly DemoAccount[] = [];
    const accounts = await seedDemo(pool, DATA_FILE, (created) => {
      saved = created;
    });
    expect(accounts).toEqual(saved);
    expect(new Set(saved.map((account) => account.password)).size).toBe(saved.length);
    const first = await counts();
    expect(first.repos).toBe(DEMO_REPOS.length);
    const names = await pool.query<{ name: string }>('SELECT name::text AS name FROM repos');
    expect(names.rows.map((row) => row.name)).toContain('khao-sat-diem');

    const again = await seedDemo(pool, DATA_FILE, () => {
      throw new Error('khong duoc goi');
    });
    expect(again).toBeUndefined();
    expect(await counts()).toEqual(first);

    const account = saved.find((item) => item.login === 'tham-do');
    const agent = request.agent(createTestApp(pool));
    const login = await agent
      .post('/api/v1/auth/login')
      .send({ username: account?.login, password: account?.password });
    expect(login.status).toBe(200);
    const branches = await agent.get('/api/v1/repos/mo-than-a/hien-trang/branches');
    expect(branches.status).toBe(200);

    // Bộ đếm id phải đi tiếp sau dữ liệu đã nạp.
    const created = await agent.post('/api/v1/repos').send({ name: 'kho-moi', units: 'm' });
    expect(created.status).toBe(201);
  });

  it('than object con nguyen tung byte: ma bam tinh lai khop', async () => {
    const rows = await pool.query<{ hash: string; kind: 'blob' | 'tree' | 'commit'; body: string }>(
      'SELECT hash, kind, body FROM objects',
    );
    expect(rows.rows.length).toBeGreaterThan(0);
    const wrong = rows.rows.filter((row) => hashObject(row.kind, row.body) !== row.hash);
    expect(wrong).toHaveLength(0);
  });
});
