/**
 * Cache tệp trên đĩa có trần dung lượng, bỏ mục lâu không dùng nhất.
 *
 * Chỉ mục nằm trong bộ nhớ, dựng lại từ thư mục khi khởi động; lần dùng gần nhất
 * ghi vào `mtime` để còn đúng sau khi khởi động lại. Cache hỏng hay đầy đĩa
 * không được làm hỏng yêu cầu: ghi log rồi coi như không có cache.
 */

import { randomUUID } from 'node:crypto';
import { mkdir, readFile, readdir, rename, rm, stat, utimes, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

/** Tệp nhỏ vẫn chiếm một khối đĩa; tính tối thiểu chừng này để tệp rỗng cũng có trần. */
const MIN_COST = 4096;
/** Khi vượt trần thì dọn xuống còn chừng này, để không phải dọn ở mỗi lần ghi. */
const EVICT_TO = 0.9;
/** Không ghi lại `mtime` nếu vừa ghi trong khoảng này. */
const TOUCH_INTERVAL_MS = 60_000;
/** Tệp ghi dở của tiến trình đã chết. */
const STALE_TEMP_MS = 3_600_000;

const NAME = /^[0-9a-f]{64}$/;

interface Entry {
  readonly cost: number;
  touchedAt: number;
}

function isMissing(error: unknown): boolean {
  return (error as NodeJS.ErrnoException).code === 'ENOENT';
}

function report(action: string, error: unknown): void {
  console.error(`cache o anh: ${action} loi (${error instanceof Error ? error.message : String(error)})`);
}

export class DiskCache {
  /** Thứ tự của Map là thứ tự dùng, cũ nhất trước. */
  private readonly entries = new Map<string, Entry>();
  private total = 0;
  private ready: Promise<void> | undefined;
  private evicting: Promise<void> | undefined;

  constructor(
    private readonly dir: string,
    private readonly maxBytes: number,
  ) {}

  /** Đọc một mục; `key` là SHA-256 dạng hex. */
  async get(key: string): Promise<Buffer | undefined> {
    const path = this.pathOf(key);
    let body: Buffer;
    try {
      body = await readFile(path);
    } catch (error) {
      if (!isMissing(error)) report('doc', error);
      return undefined;
    }
    await this.load();
    const now = Date.now();
    const known = this.entries.get(key);
    const touchedAt = known?.touchedAt ?? 0;
    this.remember(key, body.length, touchedAt);
    if (now - touchedAt > TOUCH_INTERVAL_MS) {
      this.remember(key, body.length, now);
      await utimes(path, now / 1000, now / 1000).catch((error: unknown) => {
        if (!isMissing(error)) report('ghi thoi diem dung', error);
      });
    }
    return body;
  }

  async set(key: string, body: Uint8Array): Promise<void> {
    await this.load();
    const path = this.pathOf(key);
    const temp = `${path}.${randomUUID()}.tmp`;
    try {
      await mkdir(join(this.dir, key.slice(0, 2)), { recursive: true, mode: 0o700 });
      // Ghi tệp tạm rồi đổi tên: người đọc không bao giờ thấy ảnh ghi dở.
      await writeFile(temp, body, { mode: 0o600 });
      await rename(temp, path);
    } catch (error) {
      report('ghi', error);
      await rm(temp, { force: true }).catch((cleanup: unknown) => report('xoa tep tam', cleanup));
      return;
    }
    this.remember(key, body.length, Date.now());
    await this.evict();
  }

  /** Tổng dung lượng đang tính (byte). */
  get size(): number {
    return this.total;
  }

  private pathOf(key: string): string {
    if (!NAME.test(key)) throw new Error('khoa cache khong hop le');
    return join(this.dir, key.slice(0, 2), key);
  }

  private remember(key: string, bytes: number, touchedAt: number): void {
    this.forget(key);
    const cost = Math.max(MIN_COST, bytes);
    this.entries.set(key, { cost, touchedAt });
    this.total += cost;
  }

  private forget(key: string): void {
    const entry = this.entries.get(key);
    if (entry === undefined) return;
    this.entries.delete(key);
    this.total -= entry.cost;
  }

  private evict(): Promise<void> {
    if (this.total <= this.maxBytes) return Promise.resolve();
    this.evicting ??= this.removeOldest().finally(() => {
      this.evicting = undefined;
    });
    return this.evicting;
  }

  private async removeOldest(): Promise<void> {
    while (this.total > this.maxBytes * EVICT_TO) {
      const oldest = this.entries.keys().next();
      if (oldest.done === true) return;
      this.forget(oldest.value);
      await rm(this.pathOf(oldest.value), { force: true }).catch((error: unknown) => report('don', error));
    }
  }

  private load(): Promise<void> {
    this.ready ??= this.scan().catch((error: unknown) => report('quet thu muc', error));
    return this.ready;
  }

  private async scan(): Promise<void> {
    await mkdir(this.dir, { recursive: true, mode: 0o700 });
    const found: Array<{ key: string; bytes: number; mtime: number }> = [];
    for (const sub of await readdir(this.dir, { withFileTypes: true })) {
      if (!sub.isDirectory() || !/^[0-9a-f]{2}$/.test(sub.name)) continue;
      for (const name of await readdir(join(this.dir, sub.name))) {
        const path = join(this.dir, sub.name, name);
        try {
          const info = await stat(path);
          if (NAME.test(name)) found.push({ key: name, bytes: info.size, mtime: info.mtimeMs });
          else if (name.endsWith('.tmp') && Date.now() - info.mtimeMs > STALE_TEMP_MS) await rm(path, { force: true });
        } catch (error) {
          if (!isMissing(error)) throw error;
        }
      }
    }
    found.sort((a, b) => a.mtime - b.mtime);
    for (const item of found) this.remember(item.key, item.bytes, item.mtime);
  }
}
