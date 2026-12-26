import {Navigate, useLocation} from 'react-router-dom';

import {useAuth} from './AuthContext';
import {LoadingState} from '../components/states';
import {useT} from '../i18n';

/** Route cần đăng nhập: chưa đăng nhập thì về /login (nhớ trang đích). */
export function RequireAuth({children}: {children: JSX.Element}) {
  const {me, loading} = useAuth();
  const location = useLocation();
  const t = useT();
  if (loading) return <LoadingState label={t('header.checkingSession')} />;
  if (me === null) {
    const next = `${location.pathname}${location.search}`;
    return <Navigate to={`/login?next=${encodeURIComponent(next)}`} replace />;
  }
  return children;
}
