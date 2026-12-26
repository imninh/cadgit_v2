import {useEffect, useState} from 'react';
import type {FormEvent} from 'react';
import {Box, Button, Checkbox, Flash, FormControl, Heading, Text, TextInput} from '@primer/react';
import {Link as RouterLink, useNavigate} from 'react-router-dom';

import {ApiError} from '../api/client';
import {useAuth} from '../auth/AuthContext';
import {useAuthConfig, useLoginAvailability, useSignup} from '../api/queries';
import {OAuthButtons, TermsLinks} from '../components/OAuthButtons';
import {EmptyState, LoadingState} from '../components/states';
import {scorePassword} from '../lib/passwordStrength';
import {apiErrorText, translate, useT} from '../i18n';

const LOGIN_PATTERN = /^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$/;

function friendlySignupError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 409) return translate('account.signup.conflict');
    if (error.status === 403) return translate('account.signup.closed');
    if (error.status === 429) {
      return error.retryAfter !== null
        ? translate('account.signup.tooManyAfter', {seconds: error.retryAfter})
        : translate('account.signup.tooMany');
    }
    if (error.code === 'network_error') return apiErrorText(error, translate('account.signup.failed'));
    return apiErrorText(error, translate('account.signup.failed'));
  }
  return translate('account.signup.failed');
}

/**
 * Trang đăng ký (`/signup`): tên đăng nhập (báo trùng khi gõ, có độ trễ),
 * email, mật khẩu (thanh độ mạnh), đồng ý điều khoản, nút OAuth theo
 * `/auth/config`. `signupMode=closed` thì báo đóng.
 */
export function SignupPage() {
  const navigate = useNavigate();
  const t = useT();
  const {refresh} = useAuth();
  const configQuery = useAuthConfig();
  const signupMutation = useSignup();

  const [login, setLogin] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [acceptTerms, setAcceptTerms] = useState(false);
  const [loginError, setLoginError] = useState<string | null>(null);
  const [formError, setFormError] = useState<string | null>(null);

  // Báo trùng khi ngừng gõ 500ms (không gọi khi tên sai định dạng).
  const [debouncedLogin, setDebouncedLogin] = useState('');
  useEffect(() => {
    const timer = window.setTimeout(() => {
      setDebouncedLogin(LOGIN_PATTERN.test(login.trim()) ? login.trim() : '');
    }, 500);
    return () => {
      window.clearTimeout(timer);
    };
  }, [login]);
  const availabilityQuery = useLoginAvailability(debouncedLogin, debouncedLogin !== '');

  if (configQuery.isLoading) return <LoadingState label={t('account.signup.loadingConfig')} />;
  if (configQuery.isError || configQuery.data === undefined) {
    return (
      <EmptyState
        title={t('account.signup.loadFailedTitle')}
        description={t('account.signup.reload')}
      />
    );
  }
  const config = configQuery.data;
  if (config.signupMode === 'closed') {
    return (
      <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
        <Heading as="h1" sx={{fontSize: 4, mb: 2, textAlign: 'center'}}>
          {t('account.signup.closedHeading')}
        </Heading>
        <EmptyState
          title={t('account.signup.closedTitle')}
          description={t('account.signup.closedDescription')}
        />
      </Box>
    );
  }

  const strength = scorePassword(password);

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    const trimmed = login.trim();
    if (!LOGIN_PATTERN.test(trimmed)) {
      setLoginError(t('account.loginPattern'));
      return;
    }
    if (availabilityQuery.data === true) {
      setLoginError(t('account.loginTaken'));
      return;
    }
    if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email.trim())) {
      setFormError(t('account.emailInvalid'));
      return;
    }
    if (password.length < 8) {
      setFormError(t('account.passwordMin8'));
      return;
    }
    if (!acceptTerms) {
      setFormError(t('account.mustAcceptTerms'));
      return;
    }
    setLoginError(null);
    setFormError(null);
    try {
      await signupMutation.mutateAsync({
        login: trimmed,
        email: email.trim(),
        password,
        acceptTerms: true,
        termsVersion: config.termsVersion,
      });
      await refresh();
      navigate('/');
    } catch (error) {
      setFormError(friendlySignupError(error));
    }
  }

  return (
    <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
      <Heading as="h1" sx={{fontSize: 4, mb: 1, textAlign: 'center'}}>
        {t('account.signup.title')}
      </Heading>
      <Text sx={{color: 'fg.muted', display: 'block', textAlign: 'center', mb: 3}}>
        {t('account.signup.haveAccount')}{' '}
        <RouterLink to="/login">{t('account.signup.signIn')}</RouterLink>
      </Text>
      <OAuthButtons providers={config.oauthProviders} />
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
        <FormControl required id="signup-login">
          <FormControl.Label>{t('account.fields.username')}</FormControl.Label>
          <TextInput
            value={login}
            onChange={e => {
              setLogin(e.target.value);
              setLoginError(null);
            }}
            placeholder="ten-cua-ban"
            autoComplete="username"
            aria-label={t('account.fields.username')}
            block
            validationStatus={loginError !== null ? 'error' : undefined}
          />
          {loginError !== null ? (
            <FormControl.Validation variant="error">{loginError}</FormControl.Validation>
          ) : availabilityQuery.data === true ? (
            <FormControl.Validation variant="error">{t('account.loginTaken')}</FormControl.Validation>
          ) : availabilityQuery.data === false && debouncedLogin !== '' ? (
            <FormControl.Caption>{t('account.signup.loginAvailable')}</FormControl.Caption>
          ) : (
            <FormControl.Caption>{t('account.loginHint')}</FormControl.Caption>
          )}
        </FormControl>
        <Box sx={{mt: 3}}>
          <FormControl required id="signup-email">
            <FormControl.Label>{t('account.fields.email')}</FormControl.Label>
            <TextInput
              type="email"
              value={email}
              onChange={e => {
                setEmail(e.target.value);
              }}
              autoComplete="email"
              aria-label={t('account.fields.email')}
              block
            />
          </FormControl>
        </Box>
        <Box sx={{mt: 3}}>
          <FormControl required id="signup-password">
            <FormControl.Label>{t('account.signup.passwordLabel')}</FormControl.Label>
            <TextInput
              type="password"
              value={password}
              onChange={e => {
                setPassword(e.target.value);
              }}
              autoComplete="new-password"
              aria-label={t('account.signup.passwordLabel')}
              block
            />
            {password.length > 0 ? (
              <Box sx={{display: 'flex', alignItems: 'center', gap: 1, mt: 1}} aria-live="polite">
                {[1, 2, 3, 4].map(bar => (
                  <Box
                    key={bar}
                    aria-hidden="true"
                    sx={{
                      height: '6px',
                      flexGrow: 1,
                      borderRadius: 2,
                      bg:
                        bar <= strength.bars
                          ? strength.grade === 'manh'
                            ? 'success.emphasis'
                            : strength.grade === 'trung-binh'
                              ? 'attention.emphasis'
                              : 'danger.emphasis'
                          : 'neutral.muted',
                    }}
                  />
                ))}
                <Text sx={{fontSize: 1, color: 'fg.muted'}}>{strength.label}</Text>
              </Box>
            ) : null}
          </FormControl>
        </Box>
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
        <Button type="submit" variant="primary" block disabled={signupMutation.isPending} sx={{mt: 3}}>
          {signupMutation.isPending ? t('account.signup.submitting') : t('account.signup.submit')}
        </Button>
      </Box>
    </Box>
  );
}
