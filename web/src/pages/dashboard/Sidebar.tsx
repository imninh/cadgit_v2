import {useState} from 'react';
import {SearchIcon} from '@primer/octicons-react';
import {Box, Button, Heading, Link, Text, TextInput} from '@primer/react';
import {Link as RouterLink} from 'react-router-dom';

import type {Repo} from '../../api/client';
import {useMyOrgs} from '../../api/queries';
import {Avatar} from '../../components/Avatar';
import {ErrorState} from '../../components/states';
import {useT} from '../../i18n';

const SHORT_LIST = 10;

const listSx = {listStyle: 'none', m: 0, p: 0, display: 'flex', flexDirection: 'column', gap: '12px'} as const;
const itemSx = {display: 'flex', alignItems: 'center', gap: 2, minWidth: 0, fontSize: 1, overflowWrap: 'anywhere'} as const;

function RepoNav({repos}: {repos: readonly Repo[]}) {
  const t = useT();
  const [filter, setFilter] = useState('');
  const [showAll, setShowAll] = useState(false);
  const needle = filter.trim().toLowerCase();
  const found = repos.filter(repo => `${repo.owner.login}/${repo.name}`.toLowerCase().includes(needle));
  return (
    <Box as="section" aria-labelledby="dashboard-repos">
      <Box sx={{display: 'flex', alignItems: 'center', justifyContent: 'space-between', mb: 2}}>
        <Heading as="h2" id="dashboard-repos" sx={{fontSize: 2}}>
          {t('account.dashboard.repos')}
        </Heading>
        <Button as={RouterLink} to="/new" variant="primary" size="small">
          {t('account.dashboard.new')}
        </Button>
      </Box>
      <TextInput
        leadingVisual={SearchIcon}
        aria-label={t('account.dashboard.filterLabel')}
        placeholder={t('account.dashboard.filterPlaceholder')}
        value={filter}
        onChange={event => {
          setFilter(event.target.value);
        }}
        block
        sx={{mb: 3}}
      />
      {found.length === 0 ? (
        <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('account.dashboard.noRepoMatch')}</Text>
      ) : (
        <Box as="ul" sx={listSx}>
          {(showAll ? found : found.slice(0, SHORT_LIST)).map(repo => (
            <Box as="li" key={repo.id} sx={itemSx}>
              <Avatar login={repo.owner.login} kind={repo.owner.kind === 'org' ? 'org' : 'user'} size={20} />
              <Link as={RouterLink} to={`/${repo.owner.login}/${repo.name}`} sx={{minWidth: 0}}>
                {repo.owner.login}/{repo.name}
              </Link>
            </Box>
          ))}
        </Box>
      )}
      {found.length > SHORT_LIST ? (
        <Button
          variant="invisible"
          size="small"
          sx={{mt: 2}}
          onClick={() => {
            setShowAll(shown => !shown);
          }}
        >
          {showAll ? t('account.dashboard.showLess') : t('account.dashboard.showMore', {count: found.length - SHORT_LIST})}
        </Button>
      ) : null}
    </Box>
  );
}

export function OrgNav() {
  const t = useT();
  const orgsQuery = useMyOrgs();
  const orgs = orgsQuery.data;
  return (
    <Box as="section" aria-labelledby="dashboard-orgs">
      <Heading as="h2" id="dashboard-orgs" sx={{fontSize: 2, mb: 2}}>
        {t('account.dashboard.orgs')}
      </Heading>
      {orgsQuery.isError ? (
        <ErrorState
          message={t('account.dashboard.orgsFailed')}
          onRetry={() => {
            void orgsQuery.refetch();
          }}
        />
      ) : orgs !== undefined && orgs.length === 0 ? (
        <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('account.dashboard.noOrgs')}</Text>
      ) : (
        <Box as="ul" sx={listSx}>
          {(orgs ?? []).map(org => (
            <Box as="li" key={org.login} sx={itemSx}>
              <Avatar login={org.login} kind="org" size={20} />
              <Link as={RouterLink} to={`/${org.login}`} title={org.displayName ?? undefined} sx={{fontWeight: 'bold', minWidth: 0}}>
                {org.login}
              </Link>
            </Box>
          ))}
        </Box>
      )}
      <Link as={RouterLink} to="/orgs/new" sx={{display: 'inline-block', mt: 3, fontSize: 1}}>
        {t('account.dashboard.newOrg')}
      </Link>
    </Box>
  );
}

export function Sidebar({repos}: {repos: readonly Repo[]}) {
  return (
    <>
      <RepoNav repos={repos} />
      <Box sx={{borderTop: '1px solid', borderColor: 'border.default', my: 4}} />
      <OrgNav />
    </>
  );
}
