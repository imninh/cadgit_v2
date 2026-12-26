import {RelativeTime as PrimerRelativeTime} from '@primer/react';
import type {ComponentProps} from 'react';

import {useLocale} from './LocaleContext';

/**
 * `RelativeTime` của Primer theo ngôn ngữ đang chọn ("2 tuần trước" /
 * "2 weeks ago"): phần tử `relative-time` đọc thuộc tính `lang`, đổi `lang`
 * thì nó tự vẽ lại.
 */
export function RelativeTime(props: ComponentProps<typeof PrimerRelativeTime>) {
  const {locale} = useLocale();
  // Ngày cũ hơn một tháng hiện "on 2 thg 11": chữ "on" là tiền tố mặc định của phần tử.
  return <PrimerRelativeTime lang={locale} {...(locale === 'vi' ? {prefix: 'vào'} : {})} {...props} />;
}

/** Ngày giờ đầy đủ cho `title` (thay `toLocaleString('vi-VN')`). */
export function formatDateTime(value: string | number | Date, locale: 'vi' | 'en'): string {
  return new Date(value).toLocaleString(locale === 'vi' ? 'vi-VN' : 'en-US');
}
