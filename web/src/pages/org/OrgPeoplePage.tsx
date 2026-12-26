import {useRef, useState} from 'react';
import {Box, Button, Flash, Heading, Label, Text} from '@primer/react';
import {useParams} from 'react-router-dom';

import type {Account} from '../../api/client';
import {useAddOrgMember, useOrg, useOrgMembers, useRemoveOrgMember} from '../../api/queries';
import {useAuth} from '../../auth/AuthContext';
import {Avatar} from '../../components/Avatar';
import {ErrorState, LoadingState} from '../../components/states';
import {RoleSelect, UserPicker} from '../../components/UserPicker';
import type {OrgRole} from '../../lib/permissions';
import {ConfirmDialog} from '../../components/ConfirmDialog';
import {apiErrorText, useT} from '../../i18n';
import {OrgShell, canSeeOrgMembers} from './OrgShell';

/**
 * Tab People: bảng thành viên (avatar chữ cái, tên, vai trò). Owner thêm
 * người bằng tìm kiếm (chọn từ kết quả), đổi vai trò, bỏ; mọi người có nút
 * Rời tổ chức (server chặn owner cuối, hiện đúng thông báo).
 */
export function OrgPeoplePage() {
  const params = useParams();
  const orgLogin = params.org ?? params.owner ?? '';
  const {me} = useAuth();
  const t = useT();
  const orgQuery = useOrg(orgLogin);
  const membersQuery = useOrgMembers(orgLogin, orgQuery.isSuccess && canSeeOrgMembers(orgQuery.data, me));
  const addMutation = useAddOrgMember();
  const removeMutation = useRemoveOrgMember();

  const [newRole, setNewRole] = useState<OrgRole>('member');
  const [formError, setFormError] = useState<string | null>(null);
  const [confirmLeave, setConfirmLeave] = useState(false);
  const [confirmRemove, setConfirmRemove] = useState<string | null>(null);
  const leaveTrigger = useRef<HTMLButtonElement | null>(null);
  const removeTrigger = useRef<HTMLButtonElement | null>(null);

  const org = orgQuery.data;
  const myRole = org?.myRole ?? null;
  const isOwner = myRole === 'owner';
  const isSiteAdmin = me?.isSiteAdmin === true;
  const canEdit = isOwner || isSiteAdmin;
  const members = membersQuery.data ?? [];
  const myLogin = me?.login.toLowerCase() ?? '';

  async function addMember(account: Account) {
    setFormError(null);
    try {
      await addMutation.mutateAsync({org: orgLogin, login: account.login, role: newRole});
    } catch (error) {
      setFormError(apiErrorText(error, t('org.people.addFailed')));
    }
  }

  async function changeRole(login: string, role: OrgRole) {
    setFormError(null);
    try {
      await addMutation.mutateAsync({org: orgLogin, login, role});
    } catch (error) {
      setFormError(apiErrorText(error, t('org.people.changeRoleFailed')));
    }
  }

  async function removeMember(login: string) {
    setFormError(null);
    try {
      await removeMutation.mutateAsync({org: orgLogin, login});
    } catch (error) {
      setFormError(apiErrorText(error, t('org.people.removeFailed')));
    }
  }

  return (
    <OrgShell tab="people">
      {isSiteAdmin && !isOwner ? (
        <Flash variant="warning" sx={{mb: 3}}>
          {t('org.siteAdminWarning')}
        </Flash>
      ) : null}
      <Heading as="h2" sx={{fontSize: 2, mb: 2}}>
        {t('org.people.heading', {count: members.length})}
      </Heading>
      {formError !== null ? (
        <Flash variant="danger" sx={{mb: 3}} role="alert">
          {formError}
        </Flash>
      ) : null}
      {canEdit ? (
        <Box sx={{mb: 3, maxWidth: '480px', display: 'flex', gap: 2, alignItems: 'flex-end'}}>
          <Box sx={{flexGrow: 1}}>
            <UserPicker mode="search" onPick={addMember} label={t('org.people.add')} />
          </Box>
          <RoleSelect value={newRole} onChange={setNewRole} label={t('org.people.role')} />
        </Box>
      ) : null}
      {membersQuery.isLoading ? (
        <LoadingState label={t('org.people.loading')} />
      ) : membersQuery.isError ? (
        <ErrorState
          message={t('org.people.loadFailed')}
          onRetry={() => {
            void membersQuery.refetch();
          }}
        />
      ) : (
        <Box
          as="ul"
          sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
        >
          {members.map(member => {
            const login = member.user.login;
            const isMe = login.toLowerCase() === myLogin;
            return (
              <Box
                as="li"
                key={member.user.id}
                sx={{
                  p: 2,
                  display: 'flex',
                  alignItems: 'center',
                  gap: 2,
                  borderBottom: '1px solid var(--borderColor-default)',
                  '&:last-child': {borderBottom: 0},
                  flexWrap: 'wrap',
                }}
              >
                <Avatar login={login} kind="user" size={24} />
                <Box sx={{minWidth: '160px'}}>
                  <Text sx={{fontWeight: '600', display: 'block'}}>{login}</Text>
                  {member.user.displayName !== undefined && member.user.displayName !== '' ? (
                    <Text sx={{color: 'fg.muted', fontSize: 1}}>{member.user.displayName}</Text>
                  ) : null}
                </Box>
                {canEdit && !isMe ? (
                  <RoleSelect
                    value={member.role}
                    onChange={role => {
                      void changeRole(login, role);
                    }}
                    label={t('org.people.roleOf', {login})}
                  />
                ) : (
                  <Label variant={member.role === 'owner' ? 'accent' : 'default'}>
                    {member.role === 'owner' ? t('org.roles.owner') : t('org.roles.member')}
                  </Label>
                )}
                <Box sx={{flexGrow: 1}} />
                {isMe ? (
                  <Button
                    size="small"
                    variant="danger"
                    ref={leaveTrigger}
                    onClick={() => {
                      setConfirmLeave(true);
                    }}
                  >
                    {t('org.people.leave')}
                  </Button>
                ) : canEdit ? (
                  <Button
                    size="small"
                    variant="danger"
                    ref={removeTrigger}
                    onClick={() => {
                      setConfirmRemove(login);
                    }}
                  >
                    {t('org.people.remove')}
                  </Button>
                ) : null}
              </Box>
            );
          })}
        </Box>
      )}
      {confirmLeave ? (
        <ConfirmDialog
          title={t('org.people.leaveTitle')}
          description={t('org.people.leaveDescription', {org: orgLogin})}
          expected={orgLogin}
          confirmLabel={t('org.people.leave')}
          triggerRef={leaveTrigger}
          onConfirm={() => {
            setConfirmLeave(false);
            void removeMember(me?.login ?? '');
          }}
          onClose={() => {
            setConfirmLeave(false);
          }}
        />
      ) : null}
      {confirmRemove !== null ? (
        <ConfirmDialog
          title={t('org.people.removeTitle', {login: confirmRemove})}
          description={t('org.people.removeDescription')}
          expected={confirmRemove}
          confirmLabel={t('org.people.removeConfirm')}
          triggerRef={removeTrigger}
          onConfirm={() => {
            const login = confirmRemove;
            setConfirmRemove(null);
            void removeMember(login);
          }}
          onClose={() => {
            setConfirmRemove(null);
          }}
        />
      ) : null}
    </OrgShell>
  );
}
