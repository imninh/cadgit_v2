/**
 * Quét `server/src` để liệt kê mã lỗi API và câu lỗi theo trường (tiếng Việt)
 * mà máy chủ có thể trả; kết quả ghi ở `error-codes.json`. Web đọc tệp này để
 * bảo đảm từ điển English đủ câu. Máy chủ không đổi câu hay mã lỗi.
 *
 * Chạy: `npm run scan:errors` (ghi lại tệp). Test `test/errorCodes.test.ts` so
 * tệp với mã nguồn.
 */

import { readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

export interface ErrorCatalog {
  /** Mọi `error.code` máy chủ có thể trả. */
  codes: string[];
  /** Câu tiếng Việt của `details.fields[].message`; `${...}` giữ nguyên như trong mã nguồn. */
  fieldMessages: string[];
}

const VIETNAMESE = /[\u00C0-\u1EF9]/;
const LITERAL = /'((?:[^'\\\n]|\\.)*)'|`((?:[^`\\]|\\.)*)`/g;
const ZOD_LINE = /\bz\.|\.(?:min|max|regex|refine|int|positive|finite|email)\(/;
const SKIP_FILES = new Set(['config.ts', 'migrate.ts']);

function listFiles(dir: string): string[] {
  const out: string[] = [];
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const full = join(dir, entry.name);
    if (entry.isDirectory()) {
      if (entry.name !== 'mail') out.push(...listFiles(full));
    } else if (entry.name.endsWith('.ts') && !SKIP_FILES.has(entry.name)) {
      out.push(full);
    }
  }
  return out;
}

export function scanErrorCatalog(srcDir: string): ErrorCatalog {
  const codes = new Set<string>();
  const fieldMessages = new Set<string>();
  for (const file of listFiles(srcDir)) {
    const text = readFileSync(file, 'utf8');
    for (const match of text.matchAll(/new ApiError\(\s*\d+,\s*'([a-z_]+)'/g)) codes.add(match[1] as string);
    for (const match of text.matchAll(/sendError\(\s*\w+,\s*\d+,\s*'([a-z_]+)'/g)) codes.add(match[1] as string);
    const rulesFile = relative(srcDir, file).replace(/\\/g, '/') === 'protection/rules.ts';
    for (const line of text.split(/\r?\n/)) {
      const trimmed = line.trim();
      if (/^(\/\/|\*|\/\*)/.test(trimmed)) continue;
      if (/ApiError\(|enforceRateLimit|console\./.test(line)) continue;
      const wanted = /\bmessage:\s*['`]/.test(line) || ZOD_LINE.test(line) || rulesFile;
      if (!wanted) continue;
      for (const literal of line.matchAll(LITERAL)) {
        const value = literal[1] ?? literal[2] ?? '';
        if (VIETNAMESE.test(value)) fieldMessages.add(value);
      }
    }
  }
  return { codes: [...codes].sort(), fieldMessages: [...fieldMessages].sort() };
}

const here = dirname(fileURLToPath(import.meta.url));
export const CATALOG_PATH = join(here, '..', 'error-codes.json');
export const SRC_DIR = join(here, '..', 'src');

export function renderCatalog(catalog: ErrorCatalog): string {
  return `${JSON.stringify(catalog, null, 2)}\n`;
}

if (process.argv[1] !== undefined && fileURLToPath(import.meta.url) === process.argv[1]) {
  writeFileSync(CATALOG_PATH, renderCatalog(scanErrorCatalog(SRC_DIR)), 'utf8');
  console.log(`Đã ghi ${CATALOG_PATH}`);
}
