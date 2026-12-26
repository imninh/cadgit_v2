/**
 * Giới hạn số lần đăng nhập sai: 10 lần / 15 phút theo cặp (tên đăng nhập, IP).
 *
 * Bộ đếm nằm trong bộ nhớ tiến trình. Với nhiều tiến trình server thì giới hạn
 * không dùng chung — phiên bản 1 chạy một tiến trình.
 */

import { ApiError } from '../http/errors.js';

/** Số lần sai tối đa trong một cửa sổ thời gian. */
export const MAX_FAILURES = 10;

/** Cửa sổ thời gian (ms). */
export const WINDOW_MS = 15 * 60 * 1000;

interface Bucket {
  failures: number[];
}

/** Khoảng cách tối thiểu giữa hai lần quét bỏ khóa hết hạn. */
const SWEEP_INTERVAL_MS = 60 * 1000;

const buckets = new Map<string, Bucket>();
let lastFailureSweep = 0;

/** Bỏ khóa không còn lần sai nào trong cửa sổ, để bộ đếm không lớn mãi theo số tên đã thử. */
function sweepFailures(now: number): void {
  if (now - lastFailureSweep < SWEEP_INTERVAL_MS) return;
  lastFailureSweep = now;
  for (const [key, bucket] of buckets) {
    if (bucket.failures.every((time) => now - time >= WINDOW_MS)) buckets.delete(key);
  }
}

/** Số khóa đang giữ trong hai bộ đếm (dùng trong test). */
export function rateLimitSizes(): { readonly failures: number; readonly generic: number } {
  return { failures: buckets.size, generic: genericBuckets.size };
}

function keyFor(login: string, ip: string): string {
  return `${login.toLowerCase()}|${ip}`;
}

/** Xoá bộ đếm (dùng trong test). */
export function resetRateLimit(): void {
  buckets.clear();
  lastFailureSweep = 0;
}

/**
 * Ghi nhận một lần đăng nhập sai.
 *
 * @throws ApiError 429 khi đã vượt giới hạn.
 */
export function recordFailure(login: string, ip: string, now: number = Date.now()): void {
  sweepFailures(now);
  const key = keyFor(login, ip);
  const bucket = buckets.get(key) ?? { failures: [] };
  bucket.failures = bucket.failures.filter((time) => now - time < WINDOW_MS);
  bucket.failures.push(now);
  buckets.set(key, bucket);

  assertLoginAllowed(login, ip, now);
}

/**
 * Chặn cặp (tên, IP) đã vượt giới hạn, gọi ngay trước khi so mật khẩu để mật khẩu
 * đúng cũng không vào được. Lần bị chặn ở đây không bị đếm thêm, nên khóa tự hết hạn.
 *
 * @throws ApiError 429 kèm `Retry-After`.
 */
export function assertLoginAllowed(login: string, ip: string, now: number = Date.now()): void {
  const recent = (buckets.get(keyFor(login, ip))?.failures ?? []).filter((time) => now - time < WINDOW_MS);
  if (recent.length <= MAX_FAILURES) return;
  const waitSeconds = Math.max(1, Math.ceil((Math.min(...recent) + WINDOW_MS - now) / 1000));
  throw new ApiError(429, 'rate_limited', 'Quá nhiều lần đăng nhập sai. Hãy thử lại sau.', undefined, {
    'Retry-After': String(waitSeconds),
  });
}

/** Số lần sai hiện tại của một cặp (tên, IP). */
export function failureCount(login: string, ip: string, now: number = Date.now()): number {
  const bucket = buckets.get(keyFor(login, ip));
  if (bucket === undefined) return 0;
  return bucket.failures.filter((time) => now - time < WINDOW_MS).length;
}

/** Xoá bộ đếm sau khi đăng nhập thành công. */
export function clearFailures(login: string, ip: string): void {
  buckets.delete(keyFor(login, ip));
}

/** Bộ đếm chung cho giới hạn tần suất (đăng ký, gửi mail, quên mật khẩu). */
const genericBuckets = new Map<string, { times: number[]; expiresAt: number }>();
let lastGenericSweep = 0;

function sweepGeneric(now: number): void {
  if (now - lastGenericSweep < SWEEP_INTERVAL_MS) return;
  lastGenericSweep = now;
  for (const [key, bucket] of genericBuckets) {
    if (bucket.expiresAt <= now) genericBuckets.delete(key);
  }
}

/** Số giây còn phải chờ trước khi được thử lại (0 là được phép ngay). */
export function checkRateLimit(key: string, limit: number, windowMs: number, now: number = Date.now()): number {
  sweepGeneric(now);
  const recent = (genericBuckets.get(key)?.times ?? []).filter((time) => now - time < windowMs);
  if (recent.length >= limit) {
    const oldest = Math.min(...recent);
    return Math.max(1, Math.ceil((oldest + windowMs - now) / 1000));
  }
  recent.push(now);
  genericBuckets.set(key, { times: recent, expiresAt: now + windowMs });
  return 0;
}

/** Xoá mọi bộ đếm chung (dùng trong test). */
export function resetRateLimits(): void {
  genericBuckets.clear();
  lastGenericSweep = 0;
}

/**
 * Giới hạn tần suất cho ẩn danh: `limit` yêu cầu / phút / IP.
 * Đã đăng nhập thì bỏ qua. Vượt thì 429 kèm `Retry-After` (giây).
 */
export function anonymousRateLimit(limitPerMinute: number): import('express').RequestHandler {
  return (req, _res, next): void => {
    try {
      const user = (req as { user?: { accountId?: number } }).user;
      if (user?.accountId !== undefined) {
        next();
        return;
      }
      const ip = req.ip ?? req.socket.remoteAddress ?? 'khong-ro';
      enforceRateLimit(`anon:${ip}`, limitPerMinute, 60 * 1000, 'Quá nhiều yêu cầu. Hãy thử lại sau.');
      next();
    } catch (error) {
      next(error);
    }
  };
}

/**
 * Ném `429 rate_limited` kèm header `Retry-After` khi vượt giới hạn.
 *
 * @returns số giây phải chờ (để test) — không ném khi còn trong hạn.
 */
export function enforceRateLimit(key: string, limit: number, windowMs: number, message: string): void {
  const waitSeconds = checkRateLimit(key, limit, windowMs);
  if (waitSeconds > 0) {
    throw new ApiError(429, 'rate_limited', message, undefined, { 'Retry-After': String(waitSeconds) });
  }
}
