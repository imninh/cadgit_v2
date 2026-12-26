/**
 * Chữ của các blob Text và MText cho `/tiles` và `/features`.
 */

import type { Pool } from 'pg';

import { blobTextDisplay, type TextDisplay } from '@cadgit/core';

/**
 * Điều kiện SQL "blob là Text hoặc MText" mà không phân tích thân. Thân chuẩn hóa
 * luôn kết thúc bằng `type` rồi `v`, và dấu `"` trong chuỗi luôn bị thoát
 * (xem `blobTail.ts`), nên nội dung chữ không giả được phần đuôi này.
 */
export function isTextBodySql(column: string): string {
  return `(${column} LIKE '%"type":"Text","v":1}' OR ${column} LIKE '%"type":"MText","v":1}')`;
}

/** Chữ theo mã băm; blob kiểu khác không có trong kết quả. */
export async function textsOf(
  pool: Pool,
  repoId: number,
  hashes: readonly string[],
): Promise<Map<string, TextDisplay>> {
  const result = await pool.query<{ hash: string; body: string }>(
    `SELECT hash, body FROM objects
      WHERE repo_id = $1 AND hash = ANY($2::text[]) AND ${isTextBodySql('body')}`,
    [repoId, hashes],
  );
  const texts = new Map<string, TextDisplay>();
  for (const { hash, body } of result.rows) {
    const text = blobTextDisplay(body);
    if (text !== null) texts.set(hash, text);
  }
  return texts;
}
