import {readFileSync} from 'node:fs';
import {dirname, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';
import type {Plugin} from 'vite';

/* Thu muc web/ (file plugin nam ngay trong do). */
const webDir =
  typeof __dirname === 'string' ? __dirname : dirname(fileURLToPath(import.meta.url));

/**
 * Doc van ban phap ly o legal/ (ngoai root web) thanh module ?raw.
 *
 * Import thuong khong vuot duoc root; plugin nay giai quyet bang doc file
 * truc tiep, dung cho dev, build va vitest (khai bao o ca hai config).
 * Dung mot nguon that: legal/*.md và bản dịch English legal/en/*.md.
 */
export function legalRawPlugin(): Plugin {
  const root = resolve(webDir, '..');
  const files: Record<string, string> = {
    '\0legal-terms': resolve(root, 'legal/terms.md'),
    '\0legal-privacy': resolve(root, 'legal/privacy.md'),
    '\0legal-terms-en': resolve(root, 'legal/en/terms.md'),
    '\0legal-privacy-en': resolve(root, 'legal/en/privacy.md'),
  };
  return {
    name: 'cadgit-legal-raw',
    resolveId(id) {
      if (
        id === 'legal-terms' ||
        id === 'legal-privacy' ||
        id === 'legal-terms-en' ||
        id === 'legal-privacy-en'
      ) {
        return `\0${id}`;
      }
      return null;
    },
    load(id) {
      const path = files[id];
      if (path === undefined) return null;
      return `export default ${JSON.stringify(readFileSync(path, 'utf8'))};`;
    },
  };
}
