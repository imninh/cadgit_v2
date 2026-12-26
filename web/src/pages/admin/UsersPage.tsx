import {useState} from 'react';
import type {FormEvent} from 'react';
import {Box, Button, Checkbox, Flash, FormControl, Heading, Label, Text, TextInput} from '@primer/react';

import {useAllUsers, useCreateUser, usePatchUser} from '../../api/queries';
import {useAuth} from '../../auth/AuthContext';
import {Avatar} from '../../components/Avatar';
import {Breadcrumb} from '../../components/Breadcrumb';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../../components/states';
import {apiErrorText, useT} from '../../i18n';

/**
 * Quản trị site (`/admin/users`, chỉ site admin — người khác thấy 404):
 * danh sách người dùng, tạo tài khoản (tối thiểu 10 ký tự mật khẩu),
 * khóa/mở khóa, đặt lại mật khẩu, gắn/gỡ site admin.
 */
export function AdminUsersPage() {
  const {me} = useAuth();
  const t = useT();
  const usersQuery = useAllUsers(me?.isSiteAdmin === true);
  const createMutation = useCreateUser();
  const patchMutation = usePatchUser();

  const [login, setLogin] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [password, setPassword] = useState('');
  const [makeAdmin, setMakeAdmin] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [rowError, setRowError] = useState<string | null>(null);
  const [resetFor, setResetFor] = useState<string | null>(null);
  const [newPassword, setNewPassword] = useState('');

  if (me?.isSiteAdmin !== true) {
    return <NoAccessState title={t('account.admin.notFound')} />;
  }

  const users = usersQuery.data ?? [];

  async function onCreate(event: FormEvent) {
    event.preventDefault();
    const trimmed = login.trim();
    if (trimmed === '') {
      setFormError(t('account.admin.usernameEmpty'));
      return;
    }
    if (password.length < 10) {
      setFormError(t('account.admin.passwordMin10'));
      return;
    }
    setFormError(null);
    try {
      await createMutation.mutateAsync({
        login: trimmed,
        displayName: displayName.trim() === '' ? undefined : displayName.trim(),
        password,
        isSiteAdmin: makeAdmin,
      });
      setLogin('');
      setDisplayName('');
      setPassword('');
      setMakeAdmin(false);
    } catch (error) {
      setFormError(apiErrorText(error, t('account.admin.createFailed')));
    }
  }

  async function setDisabled(targetLogin: string, disabled: boolean) {
    setRowError(null);
    try {
      await patchMutation.mutateAsync({login: targetLogin, body: {disabled}});
    } catch (error) {
      setRowError(apiErrorText(error, t('account.admin.toggleFailed')));
    }
  }

  async function setSiteAdmin(targetLogin: string, isSiteAdmin: boolean) {
    setRowError(null);
    try {
      await patchMutation.mutateAsync({login: targetLogin, body: {isSiteAdmin}});
    } catch (error) {
      setRowError(apiErrorText(error, t('account.admin.siteAdminFailed')));
    }
  }

  async function resetPassword(targetLogin: string) {
    if (newPassword.length < 10) {
      setRowError(t('account.admin.newPasswordMin10'));
      return;
    }
    setRowError(null);
    try {
      await patchMutation.mutateAsync({login: targetLogin, body: {password: newPassword}});
      setResetFor(null);
      setNewPassword('');
    } catch (error) {
      setRowError(apiErrorText(error, t('account.admin.resetFailed')));
    }
  }

  return (
    <Box>
      <Breadcrumb items={[{label: t('account.home'), to: '/'}, {label: t('account.admin.breadcrumb')}]} />
      <Heading as="h1" sx={{fontSize: 4, fontWeight: '600', mb: 3}}>
        {t('account.admin.title')}
      </Heading>
      {rowError !== null ? (
        <Flash variant="danger" sx={{mb: 3, maxWidth: '720px'}} role="alert">
          {rowError}
        </Flash>
      ) : null}
      <Box
        sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3, mb: 3, maxWidth: '720px'}}
      >
        <Heading as="h2" sx={{fontSize: 2, mb: 2}}>
          {t('account.admin.createTitle')}
        </Heading>
        {formError !== null ? (
          <Flash variant="danger" sx={{mb: 2}} role="alert">
            {formError}
          </Flash>
        ) : null}
        <Box
          as="form"
          onSubmit={e => {
            void onCreate(e);
          }}
        >
          <Box sx={{display: 'flex', gap: 2, flexWrap: 'wrap'}}>
            <Box sx={{flexGrow: 1, minWidth: '160px'}}>
              <FormControl required id="new-user-login">
                <FormControl.Label>{t('account.fields.username')}</FormControl.Label>
                <TextInput
                  value={login}
                  onChange={e => {
                    setLogin(e.target.value);
                    setFormError(null);
                  }}
                  aria-label={t('account.fields.username')}
                  block
                />
              </FormControl>
            </Box>
            <Box sx={{flexGrow: 1, minWidth: '160px'}}>
              <FormControl>
                <FormControl.Label>{t('account.admin.displayName')}</FormControl.Label>
                <TextInput
                  value={displayName}
                  onChange={e => {
                    setDisplayName(e.target.value);
                  }}
                  block
                />
              </FormControl>
            </Box>
            <Box sx={{flexGrow: 1, minWidth: '160px'}}>
              <FormControl required id="new-user-password">
                <FormControl.Label>{t('account.admin.passwordLabel')}</FormControl.Label>
                <TextInput
                  type="password"
                  value={password}
                  onChange={e => {
                    setPassword(e.target.value);
                    setFormError(null);
                  }}
                  aria-label={t('account.admin.passwordLabel')}
                  block
                />
              </FormControl>
            </Box>
          </Box>
          <Box sx={{display: 'flex', gap: 2, alignItems: 'center', mt: 2, flexWrap: 'wrap'}}>
            <FormControl>
              <Checkbox
                checked={makeAdmin}
                onChange={e => {
                  setMakeAdmin(e.target.checked);
                }}
              />
              <FormControl.Label>{t('account.admin.siteAdmin')}</FormControl.Label>
            </FormControl>
            <Button type="submit" variant="primary" disabled={createMutation.isPending}>
              {createMutation.isPending ? t('account.admin.submitting') : t('account.admin.submit')}
            </Button>
          </Box>
        </Box>
      </Box>
      {usersQuery.isLoading ? (
        <LoadingState label={t('account.admin.loading')} />
      ) : usersQuery.isError ? (
        <ErrorState
          message={t('account.admin.loadFailed')}
          onRetry={() => {
            void usersQuery.refetch();
          }}
        />
      ) : users.length === 0 ? (
        <EmptyState title={t('account.admin.empty')} />
      ) : (
        <Box
          as="ul"
          sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2, maxWidth: '720px'}}
        >
          {users.map(user => (
            <Box
              as="li"
              key={user.id}
              sx={{
                p: 2,
                borderBottom: '1px solid var(--borderColor-default)',
                '&:last-child': {borderBottom: 0},
              }}
            >
              <Box sx={{display: 'flex', alignItems: 'center', gap: 2, flexWrap: 'wrap'}}>
                <Avatar login={user.login} kind="user" size={20} />
                <Text sx={{fontWeight: '600'}}>{user.login}</Text>
                {user.isSiteAdmin === true ? (
                  <Label variant="attention" size="small">
                    {t('account.admin.siteAdminBadge')}
                  </Label>
                ) : null}
                {user.disabled === true ? (
                  <Label variant="danger" size="small">
                    {t('account.admin.disabledBadge')}
                  </Label>
                ) : null}
                <Box sx={{flexGrow: 1}} />
                <Button
                  size="small"
                  variant={user.disabled === true ? 'primary' : 'danger'}
                  disabled={patchMutation.isPending}
                  onClick={() => {
                    void setDisabled(user.login, user.disabled !== true);
                  }}
                >
                  {user.disabled === true ? t('account.admin.unlock') : t('account.admin.lock')}
                </Button>
                <Button
                  size="small"
                  variant="invisible"
                  disabled={patchMutation.isPending}
                  onClick={() => {
                    void setSiteAdmin(user.login, user.isSiteAdmin !== true);
                  }}
                >
                  {user.isSiteAdmin === true ? t('account.admin.removeSiteAdmin') : t('account.admin.grantSiteAdmin')}
                </Button>
                <Button
                  size="small"
                  variant="invisible"
                  onClick={() => {
                    setResetFor(resetFor === user.login ? null : user.login);
                    setNewPassword('');
                    setRowError(null);
                  }}
                >
                  {t('account.admin.resetPassword')}
                </Button>
              </Box>
              {resetFor === user.login ? (
                <Box sx={{display: 'flex', gap: 2, alignItems: 'flex-end', mt: 2, maxWidth: '480px'}}>
                  <Box sx={{flexGrow: 1}}>
                    <FormControl required id="reset-password">
                      <FormControl.Label>{t('account.admin.newPasswordLabel')}</FormControl.Label>
                      <TextInput
                        type="password"
                        value={newPassword}
                        onChange={e => {
                          setNewPassword(e.target.value);
                        }}
                        block
                      />
                    </FormControl>
                  </Box>
                  <Button
                    variant="primary"
                    disabled={patchMutation.isPending}
                    onClick={() => {
                      void resetPassword(user.login);
                    }}
                  >
                    {t('account.admin.save')}
                  </Button>
                </Box>
              ) : null}
            </Box>
          ))}
        </Box>
      )}
    </Box>
  );
}
