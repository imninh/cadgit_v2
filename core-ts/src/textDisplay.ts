/**
 * Chữ để hiển thị của Text và MText: nội dung đã bỏ mã định dạng, chiều
 * cao, góc xoay và điểm neo so với hình Point (`spec/openapi.yaml`, `Feature.properties`).
 *
 * Như `geometry.ts`: chỉ để nhìn, không tham gia tính mã băm hay so sánh.
 */

import { parseCanonical } from './canonical.js';
import { storedBlobEntitySchema, type BlobEntity } from './entities.js';

export interface TextDisplay {
  readonly text: string;
  /** Đơn vị bản vẽ. */
  readonly height: number;
  /** Độ, ngược chiều kim đồng hồ. */
  readonly rotation: number;
  /** `<ngang>-<dọc>`; không có nghĩa là `left-baseline`. */
  readonly anchor?: string;
}

const COLUMNS = ['left', 'center', 'right'] as const;
const TEXT_ROWS = ['baseline', 'bottom', 'middle', 'top'] as const;
const MTEXT_ROWS = ['top', 'middle', 'bottom'] as const;

/** `TextHorizontalMode` của AutoCAD: Aligned, Middle, Fit. */
const H_ALIGNED = 3;
const H_MIDDLE = 4;
const H_FIT = 5;

/** Aligned và Fit: hai điểm do người vẽ đặt, chữ bắt đầu ở `position` dù có `alignPoint`. */
export function startsAtPosition(hAlign: number | undefined): boolean {
  return hAlign === H_ALIGNED || hAlign === H_FIT;
}

function textAnchor(hAlign = 0, vAlign = 0): string | undefined {
  if (hAlign === H_MIDDLE) return 'center-middle';
  if (startsAtPosition(hAlign)) return undefined;
  const anchor = `${COLUMNS[hAlign] ?? 'left'}-${TEXT_ROWS[vAlign] ?? 'baseline'}`;
  return anchor === 'left-baseline' ? undefined : anchor;
}

function mtextAnchor(attachment = 1): string {
  return `${COLUMNS[(attachment - 1) % 3] ?? 'left'}-${MTEXT_ROWS[Math.floor((attachment - 1) / 3)] ?? 'top'}`;
}

/** Bỏ ký tự điều khiển, giữ xuống dòng. */
function printable(text: string): string {
  return text.replace(/\r\n?/g, '\n').replace(/\t/g, ' ').replace(/[\u0000-\u0009\u000b-\u001f\u007f]/g, '');
}

const PERCENT_SIGNS: Readonly<Record<string, string>> = { c: 'Ø', d: '°', p: '±', '%': '%', u: '', o: '', k: '' };

/** Mã `%%c`, `%%d`, `%%p`, `%%u`… và `%%nnn`, dùng chung cho Text và MText. */
function decodePercent(text: string): string {
  return text.replace(/%%(\d{3}|[cdpuok%])/gi, (_, code: string) =>
    /^\d/.test(code) ? String.fromCharCode(Number(code)) : (PERCENT_SIGNS[code.toLowerCase()] ?? ''),
  );
}

/** Nội dung đọc được của Text (một dòng). */
export function plainText(contents: string): string {
  const text = contents.replace(/\\U\+([0-9A-Fa-f]{4})/g, (_, hex: string) => String.fromCharCode(parseInt(hex, 16)));
  return printable(decodePercent(text)).replace(/\n/g, ' ');
}

/** Phân số xếp chồng `\Stử^mẫu;`: `^`, `/`, `#` là dấu ngăn. */
function plainStack(body: string): string {
  const parts = /^((?:\\.|[^\\^/#])*)[\^/#](.*)$/s.exec(body);
  const clean = (part: string): string => part.replace(/\\(.)/gs, '$1').trim();
  if (parts === null) return clean(body);
  return [clean(parts[1] ?? ''), clean(parts[2] ?? '')].filter((part) => part !== '').join('/');
}

/**
 * Một mã của MText, thử theo thứ tự: ký tự thoát, `\U+XXXX` và `\M+nXXXX`,
 * phân số, mã có tham số tới `;`, mã một chữ (kể cả mã lạ), ngoặc nhóm.
 */
const MTEXT_CODE =
  /\\([\\{}])|\\U\+([0-9A-Fa-f]{4})|\\M\+[0-9A-Fa-f]{5}|\\S((?:\\.|[^\\;])*);|\\[ACFHQTWcfp][^\\;{}\n]*;|\\([A-Za-z~])|\\|[{}]|\^([IJM ])/gs;

/** Nội dung đọc được của MText: bỏ mã định dạng, `\P` thành xuống dòng. */
export function plainMText(contents: string): string {
  const text = contents.replace(
    MTEXT_CODE,
    (_code: string, literal?: string, hex?: string, stack?: string, letter?: string, caret?: string) => {
      if (literal !== undefined) return literal;
      if (hex !== undefined) return String.fromCharCode(parseInt(hex, 16));
      if (stack !== undefined) return plainStack(stack);
      if (letter !== undefined) {
        // \P: đoạn mới; \N: cột mới; \X: phần dưới đường kích thước. \p (chữ thường) là mã đoạn văn.
        if (letter === 'P' || letter === 'N' || letter === 'X') return '\n';
        return letter === '~' ? ' ' : '';
      }
      // Ký tự điều khiển viết bằng dấu mũ: ^J xuống dòng, ^I tab, ^M bỏ; "^ " là chính dấu mũ.
      return caret === 'J' ? '\n' : caret === 'I' ? ' ' : caret === ' ' ? '^' : '';
    },
  );
  return printable(decodePercent(text));
}

/** Bỏ sai số nhị phân ở chữ số thứ bảy. */
const round6 = (value: number): number => Math.round(value * 1e6) / 1e6;

/** Chữ của một entity; `null` khi không phải Text hay MText. */
export function textDisplayOf(entity: BlobEntity): TextDisplay | null {
  if (entity.type !== 'Text' && entity.type !== 'MText') return null;
  const { height, rotation, contents } = entity.geom;
  const anchor =
    entity.type === 'Text' ? textAnchor(entity.geom.hAlign, entity.geom.vAlign) : mtextAnchor(entity.geom.attachment);
  return {
    text: entity.type === 'Text' ? plainText(contents) : plainMText(contents),
    height: round6(height / 1e6),
    // `ang` là radian × 1e9 (`spec/format.md` §3.3).
    rotation: round6(((rotation / 1e9) * 180) / Math.PI),
    ...(anchor === undefined ? {} : { anchor }),
  };
}

/** Chữ của một blob; `null` khi không phải Text hay MText. */
export function blobTextDisplay(blobBody: string): TextDisplay | null {
  const parsed = storedBlobEntitySchema.safeParse(parseCanonical(blobBody));
  return parsed.success ? textDisplayOf(parsed.data) : null;
}
