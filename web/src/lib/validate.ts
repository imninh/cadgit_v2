import {translate} from '../i18n/LocaleContext';

/** Validation phía client cho form tạo repo (trùng quy tắc server, nhưng server vẫn là chuẩn). */
export function validateRepoName(name: string): string | null {
  const trimmed = name.trim();
  if (trimmed.length === 0) return translate('common.validate.repoNameEmpty');
  if (trimmed.length > 100) return translate('common.validate.repoNameTooLong');
  if (!/^[A-Za-z0-9._-]+$/.test(trimmed)) {
    return translate('common.validate.repoNameChars');
  }
  return null;
}

export function validateDescription(description: string): string | null {
  if (description.length > 500) return translate('common.validate.descriptionTooLong');
  return null;
}

export function validateLoginForm(username: string, password: string): {username?: string; password?: string} {
  const errors: {username?: string; password?: string} = {};
  if (username.trim().length === 0) errors.username = translate('common.validate.usernameEmpty');
  if (password.length === 0) errors.password = translate('common.validate.passwordEmpty');
  return errors;
}
