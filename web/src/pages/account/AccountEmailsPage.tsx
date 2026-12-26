import {useState} from 'react';
import type {FormEvent} from 'react';
import {Box, Button, Flash, FormControl, Heading, Label, Text, TextInput} from '@primer/react';

import {ApiError} from '../../api/client';
import {useAuth} from '../../auth/AuthContext';
import {useResendEmail, useUpdateEmail} from '../../api/queries';
import {LoadingState} from '../../components/states';
import {apiErrorText, useT} from '../../i18n';

/**
 * Email (`/settings/emails`): địa chỉ hiện tại + trạng thái xác thực, nút
 * gửi lại, đổi email (cần mật khẩu; địa chỉ mới phải xác thực trước khi có
 * hiệu lực).
 */
export function AccountEmailsPage() {
  const {me, loading} = useAuth();
  const t = useT();
  const resendMutation = useResendEmail();
  const updateMutation = useUpdateEmail();

  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  if (loading) return <LoadingState label={t('account.settings.loading')} />;
  if (me === null) return null;

  const verified = me.emailVerified === true;

  async function resend() {
    setNotice(null);
    try {
      await resendMutation.mutateAsync();
      setNotice(t('account.emails.resent'));
    } catch (error) {
      setNotice(apiErrorText(error, t('account.emails.resendFailed')));
    }
  }

  async function onChangeEmail(event: FormEvent) {
    event.preventDefault();
    if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email.trim())) {
      setFormError(t('account.emailInvalid'));
      return;
    }
    if (password === '') {
      setFormError(t('account.emails.needPassword'));
      return;
    }
    setFormError(null);
    setNotice(null);
    try {
      await updateMutation.mutateAsync({email: email.trim(), password});
      setEmail('');
      setPassword('');
      setNotice(t('account.emails.changed'));
    } catch (error) {
      const mailFailed = error instanceof ApiError && error.status === 503;
      setFormError(mailFailed ? t('account.emails.mailFailed') : apiErrorText(error, t('account.emails.changeFailed')));
    }
  }

  return (
    <Box sx={{maxWidth: '640px'}}>
      <Heading as="h2" sx={{fontSize: 2, mb: 2}}>
        {t('account.emails.title')}
      </Heading>
      {notice !== null ? (
        <Flash variant="success" sx={{mb: 3}}>
          {notice}
        </Flash>
      ) : null}
      <Box sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3, mb: 3}}>
        <Box sx={{display: 'flex', alignItems: 'center', gap: 2, flexWrap: 'wrap'}}>
          <Text sx={{fontWeight: '600'}}>{me.email ?? t('account.emails.noEmail')}</Text>
          {verified ? (
            <Label variant="success" size="small">
              {t('account.emails.verified')}
            </Label>
          ) : (
            <Label variant="attention" size="small">
              {t('account.emails.unverified')}
            </Label>
          )}
          <Box sx={{flexGrow: 1}} />
          {!verified && me.email !== null && me.email !== undefined && me.email !== '' ? (
            <Button
              size="small"
              disabled={resendMutation.isPending}
              onClick={() => {
                void resend();
              }}
            >
              {resendMutation.isPending ? t('account.emails.sending') : t('account.emails.resend')}
            </Button>
          ) : null}
        </Box>
        {!verified ? (
          <Text sx={{color: 'fg.muted', fontSize: 1, display: 'block', mt: 2}}>
            {t('account.emails.unverifiedHint')}
          </Text>
        ) : null}
      </Box>
      <Box sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3}}>
        <Heading as="h3" sx={{fontSize: 1, mb: 2}}>
          {t('account.emails.changeTitle')}
        </Heading>
        {formError !== null ? (
          <Flash variant="danger" sx={{mb: 2}} role="alert">
            {formError}
          </Flash>
        ) : null}
        <Box
          as="form"
          onSubmit={e => {
            void onChangeEmail(e);
          }}
        >
          <FormControl required id="change-email">
            <FormControl.Label>{t('account.emails.newEmail')}</FormControl.Label>
            <TextInput
              type="email"
              value={email}
              onChange={e => {
                setEmail(e.target.value);
              }}
              autoComplete="email"
              aria-label={t('account.emails.newEmail')}
              block
            />
          </FormControl>
          <Box sx={{mt: 2}}>
            <FormControl required id="change-email-password">
              <FormControl.Label>{t('account.fields.currentPassword')}</FormControl.Label>
              <TextInput
                type="password"
                value={password}
                onChange={e => {
                  setPassword(e.target.value);
                }}
                autoComplete="current-password"
                aria-label={t('account.fields.currentPassword')}
                block
              />
            </FormControl>
          </Box>
          <Button type="submit" variant="primary" disabled={updateMutation.isPending} sx={{mt: 3}}>
            {updateMutation.isPending ? t('account.emails.changing') : t('account.emails.change')}
          </Button>
        </Box>
      </Box>
    </Box>
  );
}
