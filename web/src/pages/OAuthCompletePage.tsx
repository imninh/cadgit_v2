import {useState} from 'react';
import type {FormEvent} from 'react';
import {Box, Button, Checkbox, Flash, FormControl, Heading, TextInput} from '@primer/react';
import {useNavigate, useSearchParams} from 'react-router-dom';

import {ApiError} from '../api/client';
import {useAuth} from '../auth/AuthContext';
import {useAuthConfig, useLoginAvailability, useOAuthComplete} from '../api/queries';
import {TermsLinks} from '../components/OAuthButtons';
import {EmptyState, LoadingState} from '../components/states';
import {apiErrorText, useT} from '../i18n';

const LOGIN_PATTERN = /^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$/;

/**
 * Hoàn tất đăng ký OAuth (`/signup/oauth?ticket=…`): chọn tên đăng nhập,
 * đồng ý điều khoản. Phiếu dùng một lần, hết hạn sau 10 phút.
 */
export function OAuthCompletePage() {
  const [searchParams] = useSearchParams();
  const navigate = useNavigate();
  const t = useT();
  const {refresh} = useAuth();
  const configQuery = useAuthConfig();
  const completeMutation = useOAuthComplete();

  const [login, setLogin] = useState('');
  const [acceptTerms, setAcceptTerms] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);

  const ticket = searchParams.get('ticket') ?? '';
  const availabilityQuery = useLoginAvailability(
    LOGIN_PATTERN.test(login.trim()) ? login.trim() : '',
    login.trim() !== '',
  );

  if (ticket === '') {
    return (
      <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
        <EmptyState
          title={t('account.oauthComplete.missingTicketTitle')}
          description={t('account.oauthComplete.missingTicketDescription')}
        />
      </Box>
    );
  }
  if (configQuery.isLoading) return <LoadingState label={t('account.settings.loading')} />;
  if (configQuery.isError || configQuery.data === undefined) {
    return (
      <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
        <EmptyState title={t('account.oauthComplete.loadFailedTitle')} description={t('account.signup.reload')} />
      </Box>
    );
  }

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    const trimmed = login.trim();
    if (!LOGIN_PATTERN.test(trimmed)) {
      setFormError(t('account.loginPattern'));
      return;
    }
    if (availabilityQuery.data === true) {
      setFormError(t('account.loginTaken'));
      return;
    }
    if (!acceptTerms) {
      setFormError(t('account.mustAcceptTerms'));
      return;
    }
    setFormError(null);
    try {
      await completeMutation.mutateAsync({
        ticket,
        login: trimmed,
        acceptTerms: true,
        termsVersion: configQuery.data?.termsVersion ?? '1',
      });
      await refresh();
      navigate('/');
    } catch (error) {
      if (error instanceof ApiError && error.status === 400) {
        setFormError(t('account.oauthComplete.badTicket'));
      } else if (error instanceof ApiError && error.status === 409) {
        setFormError(t('account.loginTaken'));
      } else {
        setFormError(apiErrorText(error, t('account.oauthComplete.failed')));
      }
    }
  }

  return (
    <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
      <Heading as="h1" sx={{fontSize: 4, mb: 1, textAlign: 'center'}}>
        {t('account.oauthComplete.title')}
      </Heading>
      <Box
        as="form"
        onSubmit={e => {
          void onSubmit(e);
        }}
        sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3, bg: 'canvas.default'}}
      >
        {formError !== null ? (
          <Flash variant="danger" sx={{mb: 3}} role="alert">
            {formError}
          </Flash>
        ) : null}
        <FormControl required id="oauth-login">
          <FormControl.Label>{t('account.fields.username')}</FormControl.Label>
          <TextInput
            value={login}
            onChange={e => {
              setLogin(e.target.value);
              setFormError(null);
            }}
            autoComplete="username"
            aria-label={t('account.fields.username')}
            block
          />
          {availabilityQuery.data === true ? (
            <FormControl.Validation variant="error">{t('account.loginTaken')}</FormControl.Validation>
          ) : (
            <FormControl.Caption>{t('account.loginHint')}</FormControl.Caption>
          )}
        </FormControl>
        <Box sx={{mt: 3}}>
          <FormControl>
            <Checkbox
              checked={acceptTerms}
              onChange={e => {
                setAcceptTerms(e.target.checked);
              }}
            />
            <FormControl.Label>
              {t.rich('account.iAgree', {terms: <TermsLinks />})}
            </FormControl.Label>
          </FormControl>
        </Box>
        <Button type="submit" variant="primary" block disabled={completeMutation.isPending} sx={{mt: 3}}>
          {completeMutation.isPending ? t('account.signup.submitting') : t('account.oauthComplete.submit')}
        </Button>
      </Box>
    </Box>
  );
}
