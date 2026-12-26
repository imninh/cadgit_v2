/** Cache ô ảnh trên đĩa: trần dung lượng, dọn theo lần dùng, còn sau khi khởi động lại. */

import { createHash } from 'node:crypto';
import { mkdtemp, readdir, rm, utimes, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { DiskCache } from '../src/read/raster/diskCache.js';

const key = (name: string): string => createHash('sha256').update(name).digest('hex');
const KB = 1024;
const body = (fill: number): Buffer => Buffer.alloc(10 * KB, fill);

describe('DiskCache', () => {
  let dir: string;

  beforeEach(async () => {
    dir = await mkdtemp(join(tmpdir(), 'cadgit-disk-cache-'));
  });

  afterEach(async () => {
    vi.restoreAllMocks();
    await rm(dir, { recursive: true, force: true });
  });

  const pathOf = (name: string): string => join(dir, key(name).slice(0, 2), key(name));

  it('ghi rồi đọc lại, kể cả mục rỗng; mục lạ là undefined', async () => {
    const cache = new DiskCache(dir, 100 * KB);
    await cache.set(key('a'), body(1));
    await cache.set(key('rong'), new Uint8Array(0));
    expect(await cache.get(key('a'))).toEqual(body(1));
    expect((await cache.get(key('rong')))?.length).toBe(0);
    expect(await cache.get(key('khong-co'))).toBeUndefined();
    await expect(cache.get('../../bay-ra-ngoai')).rejects.toThrow();
  });

  it('vượt trần thì bỏ mục lâu không dùng nhất và không vượt trần nữa', async () => {
    const cache = new DiskCache(dir, 35 * KB);
    for (const name of ['a', 'b', 'c']) await cache.set(key(name), body(1));
    await cache.get(key('a'));
    await cache.set(key('d'), body(1));
    expect(cache.size).toBeLessThanOrEqual(35 * KB);
    expect(await cache.get(key('b'))).toBeUndefined();
    expect(await cache.get(key('a'))).toBeDefined();
    expect(await cache.get(key('d'))).toBeDefined();
  });

  it('khởi động lại: đếm lại dung lượng, giữ thứ tự theo mtime, dọn tệp ghi dở đã cũ', async () => {
    const before = new DiskCache(dir, 100 * KB);
    for (const name of ['a', 'b', 'c']) await before.set(key(name), body(1));
    const old = Date.now() / 1000 - 10_000;
    await utimes(pathOf('a'), old + 2, old + 2);
    await utimes(pathOf('b'), old + 1, old + 1);
    await utimes(pathOf('c'), old + 3, old + 3);
    const temp = `${pathOf('a')}.x.tmp`;
    await writeFile(temp, 'do dang');
    await utimes(temp, old, old);

    const after = new DiskCache(dir, 35 * KB);
    await after.set(key('d'), body(1));
    expect(await after.get(key('b'))).toBeUndefined();
    expect(await after.get(key('a'))).toBeDefined();
    expect(await after.get(key('c'))).toBeDefined();
    expect((await readdir(join(dir, key('a').slice(0, 2)))).some((name) => name.endsWith('.tmp'))).toBe(false);
  });

  it('thư mục không ghi được: ghi log, không ném lỗi', async () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const file = join(dir, 'la-tep');
    await writeFile(file, 'x');
    const cache = new DiskCache(join(file, 'con'), 100 * KB);
    await cache.set(key('a'), body(1));
    expect(await cache.get(key('a'))).toBeUndefined();
    expect(log).toHaveBeenCalled();
  });
});
