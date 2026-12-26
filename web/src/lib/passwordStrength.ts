/**
 * Thang độ mạnh mật khẩu phía client (chỉ gợi ý; server mới là hàng rào:
 * 8–256 ký tự, khác login/email, chặn mật khẩu phổ biến).
 */

import {translate} from '../i18n/LocaleContext';

export type PasswordGrade = 'yeu' | 'trung-binh' | 'manh';

export interface PasswordScore {
  grade: PasswordGrade;
  label: string;
  /** 0–4 để vẽ thanh. */
  bars: number;
}

export function scorePassword(password: string): PasswordScore {
  if (password.length < 8) {
    return {grade: 'yeu', label: translate('account.passwordStrength.tooShort'), bars: password.length === 0 ? 0 : 1};
  }
  let classes = 0;
  if (/[a-z]/.test(password)) classes++;
  if (/[A-Z]/.test(password)) classes++;
  if (/[0-9]/.test(password)) classes++;
  if (/[^A-Za-z0-9]/.test(password)) classes++;
  const long = password.length >= 12;
  const points = classes + (long ? 1 : 0);
  if (points <= 2) return {grade: 'yeu', label: translate('account.passwordStrength.weak'), bars: 2};
  if (points === 3) return {grade: 'trung-binh', label: translate('account.passwordStrength.medium'), bars: 3};
  return {grade: 'manh', label: translate('account.passwordStrength.strong'), bars: 4};
}

/** Mật khẩu trùng login/email thì server từ chối — báo sớm phía client. */
export function passwordMatchesIdentity(password: string, login: string, email: string): boolean {
  const normalized = password.trim().toLowerCase();
  if (normalized === '') return false;
  return normalized === login.trim().toLowerCase() || normalized === email.trim().toLowerCase();
}
