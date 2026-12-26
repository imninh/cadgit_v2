import {NoAccessState} from '../components/states';
import {useT} from '../i18n';

/** Route không tồn tại. */
export function NotFoundPage() {
  const t = useT();
  return <NoAccessState title={t('header.notFound.title')} hint={<>{t('header.notFound.hint')}</>} />;
}
