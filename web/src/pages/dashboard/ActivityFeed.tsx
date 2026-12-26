import {useMemo, useState} from 'react';
import {Box, Button, Flash, Heading, Link, Select, Text} from '@primer/react';
import {Link as RouterLink} from 'react-router-dom';

import type {FeedEvent} from '../../api/client';
import {useFeed} from '../../api/queries';
import {Avatar} from '../../components/Avatar';
import {ErrorState, LoadingState} from '../../components/states';
import {formatDateTime, useT} from '../../i18n';
import {dayLabel, groupActivity, relativeDay, type ActivityRow} from '../../lib/activityGroups';
import {feedSegments} from '../../lib/feedText';

/** Lời nhắn và phần so sánh của lần push duy nhất, hiện ngay dưới câu. */
function SinglePush({push}: {push: FeedEvent}) {
  const t = useT();
  const {old: before, new: after, headMessage}: Record<string, unknown> = push.data ?? {};
  if (typeof after !== 'string') return null;
  const repoTo = `/${push.repo.fullName}`;
  return (
    <Box sx={{overflowWrap: 'anywhere'}}>
      <Link as={RouterLink} to={`${repoTo}/commit/${after}`}>
        {typeof headMessage === 'string' && headMessage !== '' ? headMessage : t('account.dashboard.viewCommit')}
      </Link>
      {typeof before === 'string' && before !== after ? (
        <>
          {' '}
          <Link as={RouterLink} to={`${repoTo}/compare/${before}...${after}`} className="mono" sx={{color: 'fg.muted', fontSize: 0}}>
            {before.slice(0, 8)}...{after.slice(0, 8)}
          </Link>
        </>
      ) : null}
    </Box>
  );
}

function PushLine({push}: {push: FeedEvent}) {
  const t = useT();
  const data: Record<string, unknown> = push.data ?? {};
  const hash = typeof data.new === 'string' ? data.new : null;
  const count = typeof data.commitCount === 'number' ? data.commitCount : null;
  const message = typeof data.headMessage === 'string' && data.headMessage !== '' ? data.headMessage : null;
  return (
    <Box as="li" title={formatDateTime(push.at, t.locale)} sx={{overflowWrap: 'anywhere'}}>
      {hash !== null ? (
        <>
          <Text className="mono" sx={{color: 'fg.muted', fontSize: 0}}>
            {hash.slice(0, 8)}
          </Text>{' '}
          <Link as={RouterLink} to={`/${push.repo.fullName}/commit/${hash}`}>
            {message ?? t('account.dashboard.viewCommit')}
          </Link>
        </>
      ) : (
        formatDateTime(push.at, t.locale)
      )}
      {count !== null && count > 1 ? (
        <Text sx={{color: 'fg.muted'}}>
          {' '}
          {t('account.dashboard.pushSize', {count, plus: data.commitCountCapped === true ? '+' : ''})}
        </Text>
      ) : null}
    </Box>
  );
}

function Row({row}: {row: ActivityRow}) {
  const t = useT();
  const [open, setOpen] = useState(false);
  const {event, pushes} = row;
  return (
    <Box
      as="li"
      sx={{
        display: 'flex',
        gap: '12px',
        px: 3,
        py: '12px',
        borderTop: '1px solid',
        borderColor: 'border.default',
        '&:first-of-type': {borderTop: 0},
      }}
    >
      <Avatar login={event.actor?.login ?? event.actor?.name ?? 'he-thong'} kind="user" size={24} />
      <Box sx={{minWidth: 0, flexGrow: 1, fontSize: 1}}>
        <Box title={formatDateTime(event.at, t.locale)} sx={{overflowWrap: 'anywhere', lineHeight: '24px'}}>
          {feedSegments(event).map((segment, index) =>
            segment.to !== undefined ? (
              <Link key={index} as={RouterLink} to={segment.to}>
                {segment.text}
              </Link>
            ) : (
              <Text key={index} sx={segment.actor === true ? {fontWeight: 'bold'} : undefined}>
                {segment.text}
              </Text>
            ),
          )}
        </Box>
        {pushes.length === 1 ? <SinglePush push={pushes[0] as FeedEvent} /> : null}
        {pushes.length > 1 ? (
          <Button
            size="small"
            sx={{mt: 1}}
            aria-expanded={open}
            onClick={() => {
              setOpen(shown => !shown);
            }}
          >
            {open ? t('account.dashboard.hidePushes') : t('account.dashboard.showPushes', {count: pushes.length})}
          </Button>
        ) : null}
        {open && pushes.length > 1 ? (
          <Box
            as="ul"
            sx={{
              listStyle: 'none',
              m: 0,
              mt: 2,
              p: 0,
              pl: '12px',
              borderLeft: '2px solid',
              borderColor: 'border.default',
              display: 'flex',
              flexDirection: 'column',
              gap: 1,
            }}
          >
            {pushes.map(push => (
              <PushLine key={push.id} push={push} />
            ))}
          </Box>
        ) : null}
      </Box>
    </Box>
  );
}

/** Hoạt động gộp theo ngày, lọc theo kho ở máy chủ. */
export function ActivityFeed({repos}: {repos: readonly string[]}) {
  const t = useT();
  const [repo, setRepo] = useState('');
  const feed = useFeed(repo);
  const days = useMemo(() => groupActivity((feed.data?.pages ?? []).flatMap(page => page.items)), [feed.data]);
  const now = new Date();
  return (
    <Box as="section" aria-labelledby="dashboard-activity">
      <Box sx={{display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 3, mb: 3}}>
        <Heading as="h2" id="dashboard-activity" sx={{fontSize: 2}}>
          {t('account.dashboard.activity')}
        </Heading>
        <Select
          aria-label={t('account.dashboard.activityFilter')}
          value={repo}
          onChange={event => {
            setRepo(event.target.value);
          }}
          sx={{maxWidth: '60%'}}
        >
          <Select.Option value="">{t('account.dashboard.allRepos')}</Select.Option>
          {repos.map(name => (
            <Select.Option key={name} value={name}>
              {name}
            </Select.Option>
          ))}
        </Select>
      </Box>
      {feed.data === undefined ? (
        feed.isError ? (
          <ErrorState
            message={t('account.dashboard.activityFailed')}
            onRetry={() => {
              void feed.refetch();
            }}
          />
        ) : (
          <LoadingState label={t('account.dashboard.loadingActivity')} />
        )
      ) : days.length === 0 ? (
        <Text sx={{color: 'fg.muted', fontSize: 1}}>
          {t(repo === '' ? 'account.dashboard.noActivity' : 'account.dashboard.noRepoActivity')}
        </Text>
      ) : (
        days.map(day => {
          const near = relativeDay(day.key, now);
          return (
            <Box key={day.key} sx={{mb: 3}}>
              <Heading as="h3" sx={{fontSize: 0, color: 'fg.muted', mb: 2}}>
                {near === null ? dayLabel(day.key, now, t.locale) : t(`account.dashboard.${near}`)}
              </Heading>
              <Box
                as="ul"
                sx={{listStyle: 'none', m: 0, p: 0, border: '1px solid', borderColor: 'border.default', borderRadius: 2}}
              >
                {day.rows.map(row => (
                  <Row key={row.id} row={row} />
                ))}
              </Box>
            </Box>
          );
        })
      )}
      {feed.isFetchNextPageError ? (
        <Flash variant="danger" sx={{mb: 2}}>
          {t('account.dashboard.activityFailed')}
        </Flash>
      ) : null}
      {feed.hasNextPage ? (
        <Button
          disabled={feed.isFetchingNextPage}
          onClick={() => {
            void feed.fetchNextPage();
          }}
        >
          {feed.isFetchingNextPage ? t('account.dashboard.loadingMore') : t('account.dashboard.loadMore')}
        </Button>
      ) : null}
    </Box>
  );
}
