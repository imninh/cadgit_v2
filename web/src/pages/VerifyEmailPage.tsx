import {useEffect, useState} from 'react';
import {Box, Button, Flash, Heading, Text} from '@primer/react';
import {Link as RouterLink, useSearchParams} from 'react-router-dom';

import {useVerifyEmail} from '../api/queries';
import {EmptyState, LoadingState} from '../components/states';
import {useT} from '../i18n';

/**
 * Xác thực email (`/verify-email?token=…`): dùng mã một lần rồi XÓA KHỎI
 * THANH ĐỊA CHỈ (`history.replaceState`, bẫy P6-08 — không để mã lọt vào
 * log hay công cụ phân tích).
 */
export function VerifyEmailPage() {
  const [searchParams] = useSearchParams();
  const t = useT();
  const verifyMutation = useVerifyEmail();
  const [done, setDone] = useState(false);
  const [failed, setFailed] = useState(false);
  const token = searchParams.get('token') ?? '';

  useEffect(() => {
    if (token === '' || done || failed) return;
    verifyMutation.mutate(token, {
      onSuccess: () => {
        window.history.replaceState(null, '', '/verify-email');
        setDone(true);
      },
      onError: () => {
        window.history.replaceState(null, '', '/verify-email');
        setFailed(true);
      },
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [token]);

  if (token === '') {
    return (
      <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
        <EmptyState
          title={t('account.verify.missingTitle')}
          description={t('account.verify.missingDescription')}
        />
      </Box>
    );
  }
  if (failed) {
    return (
      <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
        <Heading as="h1" sx={{fontSize: 4, mb: 2, textAlign: 'center'}}>
          {t('account.verify.title')}
        </Heading>
        <Flash variant="danger" role="alert">
          {t('account.verify.failed')}
        </Flash>
        <Text sx={{display: 'block', mt: 2, textAlign: 'center'}}>
          <RouterLink to="/settings/emails">{t('account.verify.toSettings')}</RouterLink>
        </Text>
      </Box>
    );
  }
  if (done) {
    return (
      <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
        <Heading as="h1" sx={{fontSize: 4, mb: 2, textAlign: 'center'}}>
          {t('account.verify.doneTitle')}
        </Heading>
        <Flash variant="success">{t('account.verify.done')}</Flash>
        <Text sx={{display: 'block', mt: 2, textAlign: 'center'}}>
          <RouterLink to="/new">{t('account.verify.newRepo')}</RouterLink>
        </Text>
      </Box>
    );
  }
  return <LoadingState label={t('account.verify.verifying')} />;
}
