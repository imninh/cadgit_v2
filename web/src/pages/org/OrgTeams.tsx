import {useRef, useState} from 'react';
import {Box, Button, Flash, FormControl, Heading, Link, Text, TextInput} from '@primer/react';
import {Link as RouterLink, useNavigate, useParams} from 'react-router-dom';

import {
  useAddTeamMember,
  useCreateTeam,
  useDeleteTeam,
  useOrg,
  useOrgMembers,
  useRemoveTeamMember,
  useSetTeamRepoPermission,
  useTeam,
  useTeamMembers,
  useTeamRepos,
  useTeams,
} from '../../api/queries';
import {useAuth} from '../../auth/AuthContext';
import {Avatar} from '../../components/Avatar';
import {ConfirmDialog} from '../../components/ConfirmDialog';
import {EmptyState, ErrorState, LoadingState} from '../../components/states';
import {PermissionSelect, UserPicker} from '../../components/UserPicker';
import type {RepoPermission} from '../../lib/permissions';
import {apiErrorText, useT} from '../../i18n';
import {OrgShell, canSeeOrgMembers} from './OrgShell';

/** Tab Teams: danh sách team + tạo team (Owner). */
export function OrgTeamsPage() {
  const params = useParams();
  const orgLogin = params.org ?? params.owner ?? '';
  const {me} = useAuth();
  const t = useT();
  const orgQuery = useOrg(orgLogin);
  const teamsQuery = useTeams(orgLogin, orgQuery.isSuccess && canSeeOrgMembers(orgQuery.data, me));
  const createMutation = useCreateTeam();

  const [name, setName] = useState('');
  const [formError, setFormError] = useState<string | null>(null);

  const myRole = orgQuery.data?.myRole ?? null;
  const canEdit = myRole === 'owner' || me?.isSiteAdmin === true;
  const teams = teamsQuery.data ?? [];

  async function createTeam() {
    const trimmed = name.trim();
    if (trimmed === '') {
      setFormError(t('org.teams.nameEmpty'));
      return;
    }
    setFormError(null);
    try {
      await createMutation.mutateAsync({org: orgLogin, name: trimmed});
      setName('');
    } catch (error) {
      setFormError(apiErrorText(error, t('org.teams.createFailed')));
    }
  }

  return (
    <OrgShell tab="teams">
      <Heading as="h2" sx={{fontSize: 2, mb: 2}}>
        {t('org.teams.heading')}
      </Heading>
      {canEdit ? (
        <Box sx={{mb: 3, maxWidth: '480px'}}>
          <Box sx={{display: 'flex', gap: 2, alignItems: 'flex-end'}}>
            <Box sx={{flexGrow: 1}}>
              <FormControl>
                <FormControl.Label>{t('org.teams.newName')}</FormControl.Label>
                <TextInput
                  value={name}
                  onChange={e => {
                    setName(e.target.value);
                    setFormError(null);
                  }}
                  placeholder="tham-do"
                  block
                />
              </FormControl>
            </Box>
            <Button
              variant="primary"
              disabled={createMutation.isPending}
              onClick={() => {
                void createTeam();
              }}
            >
              {createMutation.isPending ? t('org.teams.creating') : t('org.teams.create')}
            </Button>
          </Box>
          {formError !== null ? (
            <Flash variant="danger" sx={{mt: 2}} role="alert">
              {formError}
            </Flash>
          ) : null}
        </Box>
      ) : null}
      {teamsQuery.isLoading ? (
        <LoadingState label={t('org.teams.loading')} />
      ) : teamsQuery.isError ? (
        <ErrorState
          message={t('org.teams.loadFailed')}
          onRetry={() => {
            void teamsQuery.refetch();
          }}
        />
      ) : teams.length === 0 ? (
        <EmptyState title={t('org.teams.empty')} />
      ) : (
        <Box
          as="ul"
          sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
        >
          {teams.map(team => (
            <Box
              as="li"
              key={team.id}
              sx={{p: 2, display: 'flex', alignItems: 'center', gap: 2, borderBottom: '1px solid var(--borderColor-default)', '&:last-child': {borderBottom: 0}}}
            >
              <Box>
                <RouterLink to={`/orgs/${orgLogin}/teams/${team.slug}`}>
                  <Text sx={{fontWeight: '600'}}>{team.name}</Text>
                </RouterLink>
                <Text sx={{color: 'fg.muted', fontSize: 1, display: 'block'}}>{team.slug}</Text>
              </Box>
              <Box sx={{flexGrow: 1}} />
              <Text sx={{color: 'fg.muted', fontSize: 1}}>
                {t('org.teams.counts', {members: team.memberCount ?? 0, repos: team.repoCount ?? 0})}
              </Text>
            </Box>
          ))}
        </Box>
      )}
    </OrgShell>
  );
}

/** Chi tiết team: thành viên (thêm từ tổ chức), repo + đổi mức quyền, xóa team. */
export function OrgTeamPage() {
  return <OrgTeamInner />;
}

function OrgTeamInner() {
  const params = useParams();
  const navigate = useNavigate();
  const orgLogin = params.org ?? params.owner ?? '';
  const slug = params.slug !== undefined ? decodeURIComponent(params.slug) : '';
  const {me} = useAuth();
  const t = useT();
  const orgQuery = useOrg(orgLogin);
  const canSee = orgQuery.isSuccess && canSeeOrgMembers(orgQuery.data, me);
  const teamQuery = useTeam(orgLogin, slug, canSee);
  const membersQuery = useTeamMembers(orgLogin, slug, canSee);
  const orgMembersQuery = useOrgMembers(orgLogin, canSee);
  const reposQuery = useTeamRepos(orgLogin, slug, canSee);
  const addMember = useAddTeamMember();
  const removeMember = useRemoveTeamMember();
  const setPermission = useSetTeamRepoPermission();
  const deleteTeam = useDeleteTeam();

  const [memberError, setMemberError] = useState<string | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const deleteTrigger = useRef<HTMLButtonElement | null>(null);

  const myRole = orgQuery.data?.myRole ?? null;
  const canEdit = myRole === 'owner' || me?.isSiteAdmin === true;
  const team = teamQuery.data;
  const members = membersQuery.data ?? [];
  const orgMembers = (orgMembersQuery.data ?? []).map(m => m.user);
  const memberLogins = new Set(members.map(m => m.login.toLowerCase()));
  const candidates = orgMembers.filter(m => !memberLogins.has(m.login.toLowerCase()));
  const teamRepos = reposQuery.data ?? [];

  async function addLogin(login: string) {
    setMemberError(null);
    try {
      await addMember.mutateAsync({org: orgLogin, slug, login});
    } catch (error) {
      setMemberError(apiErrorText(error, t('org.teams.addFailed')));
    }
  }

  if (teamQuery.isLoading) {
    return (
      <OrgShell tab="teams">
        <LoadingState label={t('org.teams.loading')} />
      </OrgShell>
    );
  }
  if (teamQuery.isError || team === undefined) {
    return (
      <OrgShell tab="teams">
        <ErrorState
          message={t('org.teams.loadOneFailed')}
          onRetry={() => {
            void teamQuery.refetch();
          }}
        />
      </OrgShell>
    );
  }

  return (
    <OrgShell tab="teams">
      <Heading as="h2" sx={{fontSize: 2, mb: 1}}>
        {team.name}
      </Heading>
      <Text sx={{color: 'fg.muted', fontSize: 1, display: 'block', mb: 3}}>{team.slug}</Text>
      {memberError !== null ? (
        <Flash variant="danger" sx={{mb: 3}} role="alert">
          {memberError}
        </Flash>
      ) : null}
      <Heading as="h3" sx={{fontSize: 1, mb: 2}}>
        {t('org.teams.members', {count: members.length})}
      </Heading>
      {canEdit ? (
        <Box sx={{mb: 2, maxWidth: '480px'}}>
          <UserPicker
            mode="list"
            options={candidates}
            onPick={account => {
              void addLogin(account.login);
            }}
            label={t('org.teams.addFromOrg')}
          />
        </Box>
      ) : null}
      <Box
        as="ul"
        sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2, mb: 3}}
      >
        {members.length === 0 ? (
          <Box as="li" sx={{p: 2}}>
            <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('org.teams.noMembers')}</Text>
          </Box>
        ) : (
          members.map(member => (
          <Box
            as="li"
            key={member.id}
            sx={{p: 2, display: 'flex', alignItems: 'center', gap: 2, borderBottom: '1px solid var(--borderColor-default)', '&:last-child': {borderBottom: 0}}}
          >
            <Avatar login={member.login} kind="user" size={20} />
            <Text sx={{fontWeight: '600'}}>{member.login}</Text>
            <Box sx={{flexGrow: 1}} />
            {canEdit ? (
              <Button
                size="small"
                variant="danger"
                disabled={removeMember.isPending}
                onClick={() => {
                  setMemberError(null);
                  removeMember.mutate(
                    {org: orgLogin, slug, login: member.login},
                    {onError: error => {
                      setMemberError(apiErrorText(error, t('org.teams.removeFailed')));
                    }},
                  );
                }}
              >
                {t('org.teams.remove')}
              </Button>
            ) : null}
          </Box>
          )))}
      </Box>
      <Heading as="h3" sx={{fontSize: 1, mb: 2}}>
        {t('org.teams.repos', {count: teamRepos.length})}
      </Heading>
      <Box
        as="ul"
        sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2, mb: 3}}
      >
        {teamRepos.length === 0 ? (
          <Box as="li" sx={{p: 2}}>
            <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('org.teams.noRepos')}</Text>
          </Box>
        ) : (
          teamRepos.map(entry => (
          <Box
            as="li"
            key={entry.repo.id}
            sx={{p: 2, display: 'flex', alignItems: 'center', gap: 2, borderBottom: '1px solid var(--borderColor-default)', '&:last-child': {borderBottom: 0}, flexWrap: 'wrap'}}
          >
            <Link as={RouterLink} to={`/${entry.repo.owner.login}/${entry.repo.name}`} sx={{fontWeight: '600'}}>
              {entry.repo.owner.login}/{entry.repo.name}
            </Link>
            <Box sx={{flexGrow: 1}} />
            {canEdit ? (
              <PermissionSelect
                value={entry.permission as RepoPermission}
                onChange={permission => {
                  setPermission.mutate({
                    org: orgLogin,
                    slug,
                    owner: entry.repo.owner.login,
                    repo: entry.repo.name,
                    permission,
                  });
                }}
                label={t('org.teams.permissionOn', {repo: entry.repo.name})}
              />
            ) : (
              <Text sx={{color: 'fg.muted', fontSize: 1}}>{entry.permission}</Text>
            )}
          </Box>
          )))}
      </Box>
      {canEdit ? (
        <Box sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3}}>
          <Heading as="h3" sx={{fontSize: 1, mb: 1, color: 'danger.fg'}}>
            {t('org.teams.deleteHeading')}
          </Heading>
          <Button variant="danger" ref={deleteTrigger} onClick={() => setConfirmDelete(true)}>
            {t('org.teams.deleteButton', {slug: team.slug})}
          </Button>
        </Box>
      ) : null}
      {confirmDelete ? (
        <ConfirmDialog
          title={t('org.teams.deleteTitle', {slug: team.slug})}
          description={t('org.teams.deleteDescription')}
          expected={team.slug}
          confirmLabel={t('org.teams.deleteConfirm')}
          triggerRef={deleteTrigger}
          onConfirm={() => {
            setConfirmDelete(false);
            deleteTeam.mutate(
              {org: orgLogin, slug},
              {
                onSuccess: () => {
                  navigate(`/orgs/${orgLogin}/teams`);
                },
              },
            );
          }}
          onClose={() => {
            setConfirmDelete(false);
          }}
        />
      ) : null}
    </OrgShell>
  );
}
