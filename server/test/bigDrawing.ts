/**
 * Tiện ích cho test P3-16: nạp bản vẽ nhiều object qua API thật và đếm số thân
 * blob mà server đọc từ PostgreSQL (nghe kết quả truy vấn, không thay DB).
 */

import type { Express } from 'express';
import { Client } from 'pg';
import request from 'supertest';

import { blobOf, commitObject, lineEntity, type FactoryObject } from './factories.js';
import { buildTree, type LayerSpec } from './readFixtures.js';

/** Đường dẫn của kho dùng trong test. */
export const REPO_URL = '/api/v1/repos/chu/repo';

/** Giới hạn một lô khi nạp (dưới mức 5.000 object và 5 MiB của server). */
const BATCH_OBJECTS = 4000;
const BATCH_BYTES = 4 * 1024 * 1024;

/** `oid` UUID v4 rải đều trên 256 bucket. */
export function oidAt(index: number): string {
  const prefix = (index % 256).toString(16).padStart(2, '0');
  return `${prefix}aaaaaa-aaaa-4aaa-8aaa-${index.toString(16).padStart(12, '0')}`;
}

/** Bản vẽ fixture: `count` đoạn thẳng khác nhau. */
export function lineBlobs(count: number): FactoryObject[] {
  return Array.from({ length: count }, (_, i) => blobOf(lineEntity(i, 0, i + 1, 1)));
}

/** Gửi object theo lô (blob trước, cây sau, commit cuối). */
export async function upload(app: Express, cookie: string, objects: readonly FactoryObject[]): Promise<void> {
  let batch: FactoryObject[] = [];
  let bytes = 0;
  const flush = async (): Promise<void> => {
    if (batch.length === 0) return;
    const response = await request(app)
      .post(`${REPO_URL}/git/objects`)
      .set('Cookie', cookie)
      .send({ objects: batch });
    if (response.status !== 200) {
      throw new Error(`nap object that bai: ${response.status} ${JSON.stringify(response.body)}`);
    }
    batch = [];
    bytes = 0;
  };
  for (const object of objects) {
    const size = Buffer.byteLength(object.body, 'utf8');
    if (batch.length >= BATCH_OBJECTS || (batch.length > 0 && bytes + size > BATCH_BYTES)) await flush();
    batch.push(object);
    bytes += size;
  }
  await flush();
}

/** Dựng cây và commit; trả các object phải gửi (chưa gồm blob). */
export function commitOf(input: {
  readonly authorId: number;
  readonly layers: readonly LayerSpec[];
  readonly parents: readonly string[];
  readonly message: string;
}): { readonly objects: FactoryObject[]; readonly commit: string; readonly root: string } {
  const tree = buildTree(input.layers);
  const commit = commitObject({
    authorId: input.authorId,
    authorName: 'Chu',
    message: input.message,
    parents: input.parents,
    tree: tree.rootHash,
  });
  return { objects: [...tree.objects, commit], commit: commit.hash, root: tree.rootHash };
}

/** Tạo hoặc dời một ref. */
export async function setRef(
  app: Express,
  cookie: string,
  ref: string,
  old: string | null,
  next: string,
): Promise<void> {
  const response = await request(app)
    .post(`${REPO_URL}/git/refs/update`)
    .set('Cookie', cookie)
    .send({ ref, old, new: next });
  if (response.status !== 200) {
    throw new Error(`doi ref that bai: ${response.status} ${JSON.stringify(response.body)}`);
  }
}

/** Nghe mọi dòng mà `pg` trả về trong lúc chạy `work`. */
export async function watchRows<T>(
  onRows: (rows: ReadonlyArray<Record<string, unknown>>) => void,
  work: () => Promise<T>,
): Promise<T> {
  type AnyQuery = (...args: unknown[]) => unknown;
  const prototype = Client.prototype as unknown as { query: AnyQuery };
  const original = prototype.query;
  const seen = (result: unknown): void => {
    const rows = (result as { rows?: unknown } | undefined)?.rows;
    if (Array.isArray(rows)) onRows(rows as Array<Record<string, unknown>>);
  };
  prototype.query = function patched(this: unknown, ...args: unknown[]): unknown {
    // `Pool.query` gọi `client.query(text, values, callback)`; transaction dùng promise.
    const last = args[args.length - 1];
    if (typeof last === 'function') {
      const callback = last as (error: unknown, result: unknown) => void;
      args[args.length - 1] = (error: unknown, result: unknown): void => {
        seen(result);
        callback(error, result);
      };
      return original.apply(this, args);
    }
    const pending = original.apply(this, args);
    return pending instanceof Promise
      ? pending.then((result: unknown) => {
          seen(result);
          return result;
        })
      : pending;
  };
  try {
    return await work();
  } finally {
    prototype.query = original;
  }
}

/** Đếm số thân của các object trong `hashes` được đọc từ DB khi chạy `work`. */
export async function countBodies<T>(
  hashes: ReadonlySet<string>,
  work: () => Promise<T>,
): Promise<{ readonly result: T; readonly bodies: number }> {
  let bodies = 0;
  const result = await watchRows((rows) => {
    for (const row of rows) {
      if (typeof row.body === 'string' && typeof row.hash === 'string' && hashes.has(row.hash)) bodies += 1;
    }
  }, work);
  return { result, bodies };
}
