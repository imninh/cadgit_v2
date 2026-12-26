import {useState} from 'react';
import type {FormEvent} from 'react';
import {Box, Button, Flash, FormControl, Heading, Link, TextInput} from '@primer/react';
import {Link as RouterLink, Navigate, useLocation, useNavigate} from 'react-router-dom';

import {ApiError} from '../api/client';
import {useAuth} from '../auth/AuthContext';
import {useAuthConfig} from '../api/queries';
import {OAuthButtons} from '../components/OAuthButtons';
import {validateLoginForm} from '../lib/validate';
import {apiErrorText, translate, useT} from '../i18n';

function friendlyLoginError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 401) return translate('account.login.wrongCredentials');
    if (error.status === 429) {
      return error.retryAfter !== null
        ? translate('account.login.tooManyAfter', {seconds: error.retryAfter})
        : translate('account.login.tooMany');
    }
    if (error.code === 'network_error') return apiErrorText(error, translate('account.login.failed'));
    return apiErrorText(error, translate('account.login.failed'));
  }
  return translate('account.login.failed');
}

/** Trang đăng nhập: lỗi gần ô nhập, giữ nguyên tên đã nhập, 429 thân thiện. */
export function LoginPage() {
  const {me, loading, login} = useAuth();
  const t = useT();
  const configQuery = useAuthConfig();
  const navigate = useNavigate();
  const location = useLocation();
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [fieldErrors, setFieldErrors] = useState<{username?: string; password?: string}>({});
  const [serverError, setServerError] = useState<string | null>(null);
  const [pending, setPending] = useState(false);

  if (!loading && me !== null) {
    return <Navigate to="/" replace />;
  }

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    const errors = validateLoginForm(username, password);
    setFieldErrors(errors);
    setServerError(null);
    if (errors.username !== undefined || errors.password !== undefined) return;
    setPending(true);
    try {
      await login(username.trim(), password);
      const params = new URLSearchParams(location.search);
      const next = params.get('next');
      navigate(next !== null && next.startsWith('/') ? next : '/', {replace: true});
    } catch (error) {
      setServerError(friendlyLoginError(error));
    } finally {
      setPending(false);
    }
  }

  return (
    <Box sx={{maxWidth: '340px', mx: 'auto', mt: 6}}>
      <Heading as="h1" sx={{fontSize: 4, mb: 1, textAlign: 'center'}}>
        {t('account.login.title')}
      </Heading>
      {configQuery.data !== undefined && configQuery.data.oauthProviders.length > 0 ? (
        <Box sx={{mb: 2}}>
          <OAuthButtons providers={configQuery.data.oauthProviders} />
        </Box>
      ) : null}
      <Box
        as="form"
        onSubmit={e => {
          void onSubmit(e);
        }}
        sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3, bg: 'canvas.default'}}
      >
        {serverError !== null ? (
          <Flash variant="danger" sx={{mb: 3}} role="alert">
            {serverError}
          </Flash>
        ) : null}
        <FormControl required id="login-username">
          <FormControl.Label>{t('account.fields.username')}</FormControl.Label>
          <TextInput
            value={username}
            onChange={e => {
              setUsername(e.target.value);
            }}
            autoComplete="username"
            aria-label={t('account.fields.username')}
            block
            validationStatus={fieldErrors.username !== undefined ? 'error' : undefined}
            aria-describedby={fieldErrors.username !== undefined ? 'login-username-error' : undefined}
          />
          {fieldErrors.username !== undefined ? (
            <FormControl.Validation id="login-username-error" variant="error">
              {fieldErrors.username}
            </FormControl.Validation>
          ) : null}
        </FormControl>
        <Box sx={{mt: 3}}>
          <FormControl required id="login-password">
            <FormControl.Label>{t('account.fields.password')}</FormControl.Label>
            <TextInput
              type="password"
              value={password}
              onChange={e => {
                setPassword(e.target.value);
              }}
              autoComplete="current-password"
              aria-label={t('account.fields.password')}
              block
              validationStatus={fieldErrors.password !== undefined ? 'error' : undefined}
              aria-describedby={fieldErrors.password !== undefined ? 'login-password-error' : undefined}
            />
            {fieldErrors.password !== undefined ? (
              <FormControl.Validation id="login-password-error" variant="error">
                {fieldErrors.password}
              </FormControl.Validation>
            ) : null}
          </FormControl>
        </Box>
        <Button type="submit" variant="primary" block disabled={pending} sx={{mt: 3}}>
          {pending ? t('account.login.submitting') : t('account.login.submit')}
        </Button>
        <Box sx={{display: 'flex', justifyContent: 'space-between', mt: 2, fontSize: 1}}>
          <Link as={RouterLink} to="/password/forgot">
            {t('account.login.forgot')}
          </Link>
          <Link as={RouterLink} to="/signup">
            {t('account.login.createAccount')}
          </Link>
        </Box>
      </Box>
    </Box>
  );
}
