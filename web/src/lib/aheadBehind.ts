import {translate} from '../i18n/LocaleContext';

/**
 * Câu "đi trước / đi sau" của trang Compare, viết theo kiểu GitHub bằng
 * tiếng Việt: "`head` đi trước `base` N commit và đi sau M commit".
 */
export function aheadBehindText(head: string, base: string, ahead: number, behind: number): string {
  if (ahead > 0 && behind > 0) {
    return translate('history.compare.aheadBehind', {head, base, ahead, behind});
  }
  if (ahead > 0) {
    return translate('history.compare.ahead', {head, base, ahead});
  }
  if (behind > 0) {
    return translate('history.compare.behind', {head, base, behind});
  }
  return translate('history.compare.identical');
}
