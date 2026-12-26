import {ApiError} from '../api/client';
import {fieldErrorText, viWording} from './fieldErrors';
import {getLocale, hasMessage, translateDynamic} from './LocaleContext';
import type {Locale} from './types';

/** Các câu lỗi theo trường (`details.fields[].message`) của một `ApiError`. */
export function apiFieldMessages(error: ApiError): Array<{path: string; message: string}> {
  const fields = (error.details as {fields?: unknown} | undefined)?.fields;
  if (!Array.isArray(fields)) return [];
  const out: Array<{path: string; message: string}> = [];
  for (const field of fields) {
    if (typeof field !== 'object' || field === null) continue;
    const {path, message} = field as {path?: unknown; message?: unknown};
    if (typeof message === 'string' && message !== '') out.push({path: typeof path === 'string' ? path : '', message});
  }
  return out;
}

/** Câu lỗi của một trường theo ngôn ngữ (bản English không bao giờ hiện chữ Việt). */
export function apiFieldText(message: string, locale: Locale = getLocale()): string {
  return fieldErrorText(message, translateDynamic('errors.fieldGeneric', undefined, locale), locale);
}

/**
 * Chữ hiển thị cho một lỗi.
 * - Bản Việt: câu của server (server chỉ trả tiếng Việt và cụ thể hơn câu chung
 *   theo mã); mã không có trong từ điển thì cũng hiện câu của server.
 * - Bản English: lỗi theo trường (`details.fields`) hiện câu đã dịch của từng
 *   trường; không thì câu theo mã; mã chưa biết thì câu chung kèm mã lỗi. Không
 *   bao giờ hiện câu tiếng Việt của server.
 * - Lỗi khác (không phải `ApiError`): `fallback`.
 */
export function apiErrorText(error: unknown, fallback: string, locale: Locale = getLocale()): string {
  if (!(error instanceof ApiError)) return fallback;
  const key = `errors.code.${error.code}`;
  if (locale === 'vi') {
    if (!hasMessage(key)) return error.message !== '' ? viWording(error.message) : fallback;
    return error.message !== '' ? viWording(error.message) : translateDynamic(key, undefined, locale);
  }
  const fields = apiFieldMessages(error);
  if (fields.length > 0) {
    const texts = [...new Set(fields.map(field => apiFieldText(field.message, locale)))];
    return texts.join(' ');
  }
  if (!hasMessage(key)) return translateDynamic('errors.unknownCode', {code: error.code}, locale);
  return translateDynamic(key, undefined, locale);
}
