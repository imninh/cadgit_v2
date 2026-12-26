import {GitCommitIcon, GitPullRequestIcon, KeyIcon, PeopleIcon, RepoIcon, TagIcon} from '@primer/octicons-react';
import {Box, Button, FormControl, Heading, Label, Link, Select, Text} from '@primer/react';
import {Link as RouterLink, useParams} from 'react-router-dom';
import {useMemo, useState} from 'react';

import {ApiError, type EventItem} from '../api/client';
import {useRepo, useRepoEvents} from '../api/queries';
import {Avatar} from '../components/Avatar';
import {RepoHeader} from '../components/RepoHeader';
import {RepoTabsBar} from '../components/RepoTabsBar';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../components/states';
import {RelativeTime, useT} from '../i18n';
import {formatDateTime, translate, type MessageKey} from '../i18n';
import {feedSegments} from '../lib/feedText';
import {shortBranchName} from '../lib/modelProjection';

const EVENT_INFO: Record<string, {label: MessageKey; icon: typeof RepoIcon}> = {
  push: {label: 'history.activity.events.push', icon: GitCommitIcon},
  branch_create: {label: 'history.activity.events.branch_create', icon: TagIcon},
  branch_delete: {label: 'history.activity.events.branch_delete', icon: TagIcon},
  permission_change: {label: 'history.activity.events.permission_change', icon: PeopleIcon},
  repo_update: {label: 'history.activity.events.repo_update', icon: RepoIcon},
  pull_open: {label: 'history.activity.events.pull_open', icon: GitPullRequestIcon},
  pull_merge: {label: 'history.activity.events.pull_merge', icon: GitPullRequestIcon},
};

function eventPresentation(type: string): {label: string; icon: typeof RepoIcon} {
  const info = EVENT_INFO[type];
  return info === undefined ? {label: type, icon: KeyIcon} : {label: translate(info.label), icon: info.icon};
}

/**
 * Nhật ký hoạt động của repo (`/:owner/:repo/activity`, mới nhất trước):
 * câu kiểu GitHub dùng chung bộ dựng câu với dashboard, avatar,
 * thời gian tương đối (di chuột thấy giờ đầy đủ), lọc theo người và nhánh
 * trên các trang đã tải.
 */
export function ActivityPage() {
  const t = useT();
  const params = useParams();
  const owner = params.owner ?? '';
  const repo = params.repo ?? '';

  const repoQuery = useRepo(owner, repo);
  const eventsQuery = useRepoEvents(owner, repo, repoQuery.isSuccess);
  const [actorFilter, setActorFilter] = useState('');
  const [branchFilter, setBranchFilter] = useState('');

  const events = useMemo(() => eventsQuery.data ?? [], [eventsQuery.data]);
  const actors = useMemo(
    () =>
      [...new Set(events.map(event => event.actor?.login ?? event.actor?.name ?? t('history.feed.system')))].sort(),
    [events, t],
  );
  const branches = useMemo(
    () =>
      [...new Set(events.map(event => shortBranchName(event.ref ?? '')).filter(name => name !== ''))].sort(),
    [events],
  );
  const shown = useMemo(
    () =>
      events.filter(
        event =>
          (actorFilter === '' ||
            (event.actor?.login ?? event.actor?.name ?? t('history.feed.system')) === actorFilter) &&
          (branchFilter === '' || shortBranchName(event.ref ?? '') === branchFilter),
      ),
    [events, actorFilter, branchFilter, t],
  );

  if (repoQuery.isLoading) return <LoadingState label={t('history.repo.loading')} />;
  if (repoQuery.isError) {
    const error = repoQuery.error;
    if (error instanceof ApiError && (error.status === 404 || error.status === 401)) {
      return <NoAccessState title={t('history.repo.notFound')} />;
    }
    return (
      <ErrorState
        message={t('history.repo.loadFailed')}
        onRetry={() => {
          void repoQuery.refetch();
        }}
      />
    );
  }
  const data = repoQuery.data;
  if (data === undefined) return <LoadingState label={t('history.repo.loading')} />;

  return (
    <Box>
      <RepoHeader repo={data} />
      <RepoTabsBar repo={data} current="activity" />
      <Box sx={{py: 3}}>
        <Heading as="h2" sx={{fontSize: 2, mb: 2}}>
          {t('history.activity.heading')}
        </Heading>
        {eventsQuery.isLoading ? (
          <LoadingState label={t('history.activity.loading')} />
        ) : eventsQuery.isError ? (
          <ErrorState
            message={t('history.activity.loadFailed')}
            onRetry={() => {
              void eventsQuery.refetch();
            }}
          />
        ) : events.length === 0 ? (
          <EmptyState title={t('history.activity.empty')} />
        ) : (
          <Box>
            <Box sx={{display: 'flex', gap: 2, mb: 2, flexWrap: 'wrap'}}>
              <FormControl sx={{width: ['100%', '240px']}}>
                <FormControl.Label>{t('history.activity.filterActorLabel')}</FormControl.Label>
                <Select
                  aria-label={t('history.activity.filterActorAria')}
                  value={actorFilter}
                  onChange={e => {
                    setActorFilter(e.target.value);
                  }}
                >
                  <Select.Option value="">{t('history.activity.allActors')}</Select.Option>
                  {actors.map(login => (
                    <Select.Option key={login} value={login}>
                      {login}
                    </Select.Option>
                  ))}
                </Select>
              </FormControl>
              <FormControl sx={{width: ['100%', '240px']}}>
                <FormControl.Label>{t('history.activity.filterBranchLabel')}</FormControl.Label>
                <Select
                  aria-label={t('history.activity.filterBranchAria')}
                  value={branchFilter}
                  onChange={e => {
                    setBranchFilter(e.target.value);
                  }}
                  disabled={branches.length === 0}
                >
                  <Select.Option value="">{t('history.activity.allBranches')}</Select.Option>
                  {branches.map(name => (
                    <Select.Option key={name} value={name}>
                      {name}
                    </Select.Option>
                  ))}
                </Select>
              </FormControl>
              {actorFilter !== '' || branchFilter !== '' ? (
                <Button
                  variant="invisible"
                  size="small"
                  sx={{alignSelf: 'flex-end'}}
                  onClick={() => {
                    setActorFilter('');
                    setBranchFilter('');
                  }}
                >
                  {t('history.activity.clear')}
                </Button>
              ) : null}
            </Box>
            {shown.length === 0 ? (
              <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('history.activity.noMatch')}</Text>
            ) : (
              <Box
                as="ul"
                sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
              >
                {shown.map(event => (
                  <EventRow key={event.id} event={event} owner={data.owner.login} repo={data.name} />
                ))}
              </Box>
            )}
            <Text sx={{color: 'fg.muted', fontSize: 1, display: 'block', mt: 2}}>
              {t('history.activity.end', {shown: shown.length, total: events.length})}
            </Text>
          </Box>
        )}
      </Box>
    </Box>
  );
}

export function EventRow({event, owner, repo}: {event: EventItem; owner: string; repo: string}) {
  const t = useT();
  const presented = eventPresentation(event.type);
  const Icon = presented.icon;
  const asSiteAdmin = (event.data as Record<string, unknown> | undefined)?.asSiteAdmin === true;
  const segments = feedSegments({
    ...event,
    repo: {owner, name: repo, fullName: `${owner}/${repo}`},
  });
  return (
    <Box
      as="li"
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
      <Icon size={16} aria-hidden="true" />
      <Avatar login={event.actor?.login ?? event.actor?.name ?? 'he-thong'} kind="user" size={16} />
      <Text sx={{fontSize: 1, minWidth: 0}}>
        {segments.map((segment, index) =>
          segment.to !== undefined ? (
            <Link key={index} as={RouterLink} to={segment.to}>
              {segment.text}
            </Link>
          ) : (
            <span key={index}>{segment.text}</span>
          ),
        )}
      </Text>
      <Box sx={{flexGrow: 1}} />
      {asSiteAdmin ? (
        <Label variant="attention" size="small">
          {t('history.activity.asSiteAdmin')}
        </Label>
      ) : null}
      <Text sx={{color: 'fg.muted', fontSize: 1}} title={formatDateTime(event.at, t.locale)}>
        <RelativeTime datetime={event.at} />
      </Text>
    </Box>
  );
}
