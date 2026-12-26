import {getLocale, translate} from '../i18n/LocaleContext';

/**
 * Phần trăm theo ngôn ngữ đang chọn (bản Việt dấu phẩy thập phân), kiểu GitHub: dưới 0,1%
 * nhưng vẫn có object thì ghi "< 0,1%" thay vì "0,0%".
 */
export function formatPercent(count: number, total: number): string {
  if (total <= 0 || count <= 0) return '0%';
  const percent = (count / total) * 100;
  if (percent < 0.1) return translate('common.percentBelow');
  const fixed = percent.toFixed(1);
  return `${getLocale() === 'vi' ? fixed.replace('.', ',') : fixed}%`;
}
