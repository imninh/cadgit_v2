import {useState} from 'react';
import type {FormEvent} from 'react';
import {Box, Button, Flash, FormControl, Heading, Text, TextInput} from '@primer/react';
import {Link as RouterLink, useSearchParams} from 'react-router-dom';

import {ApiError} from '../api/client';
import {useForgotPassword, useResetPassword} from '../api/queries';
import {scorePassword} from '../lib/passwordStrength';
import {apiErrorText, useT} from '../i18n';

/** Quên mật khẩu: luôn báo đã nhận (không lộ email tồn tại hay không). */
export function ForgotPasswordPage() {
  const t = useT();
  const [email, setEmail] = useState('');
  const [sent, setSent] = useState(false);
  const [pending, setPending] = useState(false);
  const forgotMutation = useForgotPassword();

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    if (email.trim() === '') return;
    setPending(true);
    try {
      await forgotMutation.mutateAsync(email.trim());
    } catch {
      // Quên mật khẩu luôn 202 ở server; lỗi mạng mới tới đây.
    } finally {
      setPending(false);
      setSent(true);
    }
  }

  return (
    <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
      <Heading as="h1" sx={{fontSize: 4, mb: 1, textAlign: 'center'}}>
        {t('account.forgot.title')}
      </Heading>
      {sent ? (
        <Flash variant="success">
          {t('account.forgot.sent')}
        </Flash>
      ) : (
        <Box
          as="form"
          onSubmit={e => {
            void onSubmit(e);
          }}
          sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3, bg: 'canvas.default'}}
        >
          <FormControl required id="forgot-email">
            <FormControl.Label>{t('account.forgot.emailLabel')}</FormControl.Label>
            <TextInput
              type="email"
              value={email}
              onChange={e => {
                setEmail(e.target.value);
              }}
              autoComplete="email"
              aria-label={t('account.forgot.emailLabel')}
              block
            />
          </FormControl>
          <Button type="submit" variant="primary" block disabled={pending} sx={{mt: 3}}>
            {pending ? t('account.security.sending') : t('account.forgot.submit')}
          </Button>
        </Box>
      )}
      <Text sx={{display: 'block', mt: 2, textAlign: 'center'}}>
        <RouterLink to="/login">{t('account.forgot.backToLogin')}</RouterLink>
      </Text>
    </Box>
  );
}

/** Đặt lại mật khẩu bằng mã một lần (xóa mã khỏi URL sau khi dùng). */
export function ResetPasswordPage() {
  const t = useT();
  const [searchParams] = useSearchParams();
  const resetMutation = useResetPassword();
  const [password, setPassword] = useState('');
  const [done, setDone] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const token = searchParams.get('token') ?? '';
  const strength = scorePassword(password);

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    if (password.length < 8) {
      setFormError(t('account.passwordMin8'));
      return;
    }
    setFormError(null);
    try {
      await resetMutation.mutateAsync({token, password});
      window.history.replaceState(null, '', '/password/reset');
      setDone(true);
    } catch (error) {
      window.history.replaceState(null, '', '/password/reset');
      if (error instanceof ApiError && error.status === 400) {
        setFormError(t('account.reset.badToken'));
      } else if (error instanceof ApiError && error.status === 429) {
        setFormError(
          error.retryAfter !== null
            ? t('account.reset.tooManyAfter', {seconds: error.retryAfter})
            : t('account.reset.tooMany'),
        );
      } else {
        setFormError(apiErrorText(error, t('account.reset.failed')));
      }
    }
  }

  if (token === '') {
    return (
      <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
        <Heading as="h1" sx={{fontSize: 4, mb: 2, textAlign: 'center'}}>
          {t('account.reset.title')}
        </Heading>
        <Flash variant="danger" role="alert">
          {t('account.reset.missingToken')}
        </Flash>
      </Box>
    );
  }
  if (done) {
    return (
      <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
        <Heading as="h1" sx={{fontSize: 4, mb: 2, textAlign: 'center'}}>
          {t('account.reset.doneTitle')}
        </Heading>
        <Flash variant="success">{t('account.reset.done')}</Flash>
        <Text sx={{display: 'block', mt: 2, textAlign: 'center'}}>
          <RouterLink to="/login">{t('account.reset.signIn')}</RouterLink>
        </Text>
      </Box>
    );
  }
  return (
    <Box sx={{maxWidth: '480px', mx: 'auto', mt: 6}}>
      <Heading as="h1" sx={{fontSize: 4, mb: 1, textAlign: 'center'}}>
        {t('account.reset.title')}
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
        <FormControl required id="reset-password">
          <FormControl.Label>{t('account.reset.newPasswordLabel')}</FormControl.Label>
          <TextInput
            type="password"
            value={password}
            onChange={e => {
              setPassword(e.target.value);
            }}
            autoComplete="new-password"
            aria-label={t('account.reset.newPasswordLabel')}
            block
          />
          {password.length > 0 ? (
            <Text sx={{fontSize: 1, color: 'fg.muted', display: 'block', mt: 1}} aria-live="polite">
              {strength.label}
            </Text>
          ) : null}
        </FormControl>
        <Button type="submit" variant="primary" block disabled={resetMutation.isPending} sx={{mt: 3}}>
          {resetMutation.isPending ? t('account.reset.submitting') : t('account.reset.submit')}
        </Button>
      </Box>
    </Box>
  );
}
