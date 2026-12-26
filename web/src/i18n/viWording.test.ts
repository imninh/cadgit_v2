import {describe, expect, it} from 'vitest';

import {FIELD_MESSAGE_KEYS, viWording} from './fieldErrors';
import {en} from './en';
import {vi} from './vi';

/**
 * Bản tiếng Việt không được lẫn chữ tiếng Anh. Mọi từ chỉ gồm chữ
 * ASCII, dài từ 3 ký tự, trong từ điển `vi` phải nằm trong một trong hai danh
 * sách dưới đây; từ tiếng Anh mới lọt vào thì test đỏ.
 */

/** Từ tiếng Anh (hoặc tên riêng, từ kỹ thuật) được giữ ở bản Việt. */
const KEEP = new Set([
  // thuật ngữ Git chốt giữ: commit, pull request, push, pull, clone
  'commit', 'pull', 'request', 'push', 'clone',
  // đối tượng của bản vẽ (layer gọi là label)
  'label', 'object', 'text', 'mtext',
  // tên mức quyền và vai trò
  'read', 'triage', 'write', 'maintain', 'admin', 'owner', 'member',
  // tên riêng và từ kỹ thuật không dịch
  'cadgit', 'autocad', 'openstreetmap', 'github', 'google', 'oauth', 'epsg', 'utm', 'wgs',
  'url', 'uuid', 'oid', 'email', 'token', 'plugin', 'cli', 'vector', 'web', 'esc', 'main',
]);

/** Từ tiếng Việt viết không dấu hợp lệ (tên nhánh ví dụ, từ chỉ có chữ ASCII). */
const VI_ASCII = new Set([
  'cha', 'cho', 'chung', 'danh', 'dung', 'duy', 'ghi', 'gia', 'gian', 'hai', 'hoa', 'khai', 'khi', 'kho', 'kinh',
  'nay', 'ngay', 'nguy', 'nha', 'nhau', 'quan', 'qua', 'quanh', 'quy', 'sai', 'sang', 'sao', 'sau', 'sua', 'tham', 'thao',
  'thay', 'theo', 'thu', 'tin', 'tra', 'trang', 'trong', 'trung', 'truy', 'vai', 'xem', 'xoay', 'xong', 'xung',
]);

/** Tên trường trong câu lỗi của máy chủ (`Phải có dạng minX,minY,maxX,maxY.`). */
const IDENTIFIERS = new Set(['minx', 'miny', 'maxx', 'maxy']);

/** Câu ghi công bắt buộc theo chính sách ô bản đồ OSM, giữ nguyên ở cả hai bản. */
const EXEMPT_KEYS = new Set(['repo.basemap.attribution']);

/** Các từ ASCII dài từ 3 ký tự còn lại trong `text` sau khi bỏ phần không phải chữ thường. */
function suspectWords(text: string): string[] {
  const cleaned = text
    .replace(/\$\{[^}]*\}/g, ' ')
    .replace(/\{[^}]*\}/g, ' ')
    .replace(/`[^`]*`/g, ' ');
  const out: string[] = [];
  for (const chunk of cleaned.split(/\s+/)) {
    // Mã lệnh, mẫu, đường dẫn, số: CG_PULL, HIEN_TRANG_*, release/*, team:tên, ?tiles=1, 48N…
    if (/[=_*:/\d@#?]/.test(chunk)) continue;
    for (const word of chunk.split(/[^A-Za-zÀ-ỹ]+/)) {
      if (/^[A-Za-z]{3,}$/.test(word)) out.push(word.toLowerCase());
    }
  }
  return out;
}

function unknownWords(text: string, extra: ReadonlySet<string> = new Set()): string[] {
  return suspectWords(text).filter(word => !KEEP.has(word) && !VI_ASCII.has(word) && !extra.has(word));
}

function leaves(node: unknown, path = ''): Array<[string, string]> {
  if (typeof node === 'string') return [[path, node]];
  if (typeof node !== 'object' || node === null) return [];
  return Object.entries(node).flatMap(([key, value]) => leaves(value, path === '' ? key : `${path}.${key}`));
}

describe('bản tiếng Việt không lẫn tiếng Anh', () => {
  it('mọi giá trị của từ điển vi chỉ có từ ASCII trong danh sách giữ', () => {
    const found: string[] = [];
    for (const [key, value] of leaves(vi)) {
      if (EXEMPT_KEYS.has(key)) continue;
      const words = unknownWords(value);
      if (words.length > 0) found.push(`${key}: ${words.join(', ')}`);
    }
    expect(found).toEqual([]);
  });

  it('câu lỗi theo trường của máy chủ, sau khi đổi chữ, cũng không lẫn tiếng Anh', () => {
    const found: string[] = [];
    for (const message of FIELD_MESSAGE_KEYS) {
      const words = unknownWords(viWording(message), IDENTIFIERS);
      if (words.length > 0) found.push(`${message}: ${words.join(', ')}`);
    }
    expect(found).toEqual([]);
  });

  it('bắt được từ tiếng Anh lọt vào, bỏ qua mã lệnh và phần trong ngoặc nhọn', () => {
    expect(unknownWords('Branches của {login} và merge')).toEqual(['branches', 'merge']);
    expect(unknownWords('Nhánh {branch} chạy CG_PULL, HIEN_TRANG_*, team:doi-a và ?tiles=1')).toEqual([]);
    expect(unknownWords('Nhập hash của diff')).toEqual(['hash', 'diff']);
  });

  it('viWording đổi chữ tiếng Anh trong câu của máy chủ, giữ nguyên đoạn trong dấu huyền', () => {
    expect(viWording('Chỉ merge được PR đang mở.')).toBe('Chỉ gộp được pull request đang mở.');
    expect(viWording('Không có team x trong tổ chức.')).toBe('Không có nhóm x trong tổ chức.');
    expect(viWording('Phải còn ít nhất một site admin.')).toBe('Phải còn ít nhất một quản trị trang.');
    expect(viWording('Mail xác thực đã gửi. Cần `ids` hoặc `merge`.')).toBe('Email xác thực đã gửi. Cần `ids` hoặc `merge`.');
    expect(viWording('Phải trùng owner/repo.')).toBe('Phải trùng owner/repo.');
    expect(viWording('Mẫu layer quá dài.')).toBe('Mẫu label quá dài.');
  });

  it('cả hai từ điển không còn chữ layer trong giá trị', () => {
    const found = [...leaves(vi), ...leaves(en)].filter(([, value]) => /layer/i.test(value.replace(/\{[a-z]*[Ll]ayers?(?=[},])/g, '')));
    expect(found).toEqual([]);
  });
});
