/**
 * Đọc `props` và `type` của blob mà không phân tích cả thân.
 *
 * Thân là JSON chuẩn hóa với khóa cấp ngoài đúng bằng `geom, props, type, v`
 * (`spec/format.md` §6). Trong chuỗi JSON dấu `"` luôn bị thoát, nên `,"props":`
 * không thể xuất hiện bên trong một chuỗi. Không dùng `body::jsonb`: phải phân
 * tích toàn bộ tọa độ, và jsonb từ chối `\u0000` mà chuỗi trong blob được phép có.
 */

import { z } from 'zod';

const SEPARATOR = ',"props":';

/** Biểu thức SQL lấy phần thân sau `,"props":`, dạng `{…},"type":"Line","v":1}`. */
export function bodyTailSql(column: string): string {
  return `split_part(${column}, '${SEPARATOR}', 2)`;
}

/**
 * Phần `{"props":…,"type":…,"v":1}` dạng jsonb để đọc trong SQL. Khác với thân đầy đủ,
 * phần này không thể có `\u0000`: màu, linetype, lineweight không nhận ký tự điều khiển.
 */
export function bodyTailJsonbSql(column: string): string {
  return `('{"props":' || ${bodyTailSql(column)})::jsonb`;
}

/** Biểu thức SQL đọc `type` ở đuôi thân, không phân tích JSON; không thấy thì NULL. */
export function bodyTypeSql(column: string): string {
  return `NULLIF(split_part(split_part(right(${column}, 64), '"type":"', 2), '"', 1), '')`;
}

const tailSchema = z.object({
  props: z.object({
    color: z.string().optional(),
    linetype: z.string().optional(),
    lineweight: z.string().optional(),
  }),
  type: z.string(),
});

export type BodyTail = z.output<typeof tailSchema>;

export function parseBodyTail(tail: string): BodyTail {
  return tailSchema.parse(JSON.parse(`{"props":${tail}`));
}
