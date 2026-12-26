import {ChevronLeftIcon, ChevronRightIcon, GitPullRequestIcon} from '@primer/octicons-react';
import {Box, Button, Heading, Link} from '@primer/react';
import {Link as RouterLink, useParams, useSearchParams} from 'react-router-dom';

import {ApiError} from '../../api/client';
import {useRepo} from '../../api/queries';
import {usePulls, type PullFilter} from '../../api/pullQueries';
import {PullRow} from '../../components/PullRow';
import {RepoHeader} from '../../components/RepoHeader';
import {RepoTabsBar} from '../../components/RepoTabsBar';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../../components/states';
import {useT, type MessageKey} from '../../i18n';

const FILTERS: ReadonlyArray<{value: PullFilter; label: MessageKey}> = [
  {value: 'open', label: 'pulls.state.open'},
  {value: 'closed', label: 'pulls.state.closed'},
  {value: 'merged', label: 'pulls.state.merged'},
];

function parseFilter(value: string | null): PullFilter {
  return value === 'closed' || value === 'merged' || value === 'all' ? value : 'open';
}

/**
 * Các mốc `before` đã đi qua, trang đang xem là mốc cuối. Giữ cả chuỗi trong URL
 * để "Trang trước" đúng cả khi tải lại hay mở từ liên kết: máy chủ chỉ biết đi tới.
 */
function parseTrail(values: readonly string[]): number[] {
  return values.map(Number).filter(value => Number.isInteger(value) && value > 0);
}

function pageLink(filter: PullFilter, trail: readonly number[]): string {
  const params = new URLSearchParams({state: filter});
  for (const before of trail) params.append('before', String(before));
  return `?${params.toString()}`;
}

/**
 * Danh sách pull request. Lọc theo trạng thái qua
 * `?state=`; nút tạo PR đi tới trang so sánh như github.com.
 */
export function PullsPage() {
  const t = useT();
  const params = useParams();
  const owner = params.owner ?? '';
  const repoName = params.repo ?? '';
  const [search] = useSearchParams();
  const filter = parseFilter(search.get('state'));

  const repoQuery = useRepo(owner, repoName);
  const trail = parseTrail(search.getAll('before'));
  const pullsQuery = usePulls(owner, repoName, filter, trail[trail.length - 1], repoQuery.isSuccess);
  const pulls = pullsQuery.data?.items ?? [];
  const lastNumber = pulls[pulls.length - 1]?.number;
  const nextTrail = pullsQuery.data?.hasMore === true && lastNumber !== undefined ? [...trail, lastNumber] : null;

  if (repoQuery.isLoading) return <LoadingState label={t('pulls.repo.loading')} />;
  if (repoQuery.isError) {
    const error = repoQuery.error;
    if (error instanceof ApiError && (error.status === 404 || error.status === 401)) {
      return <NoAccessState title={t('pulls.repo.notFound')} />;
    }
    return (
      <ErrorState
        message={t('pulls.repo.loadFailed')}
        onRetry={() => {
          void repoQuery.refetch();
        }}
      />
    );
  }
  const data = repoQuery.data;
  if (data === undefined) return <LoadingState label={t('pulls.repo.loading')} />;

  const compareTo = `/${owner}/${repoName}/compare/${encodeURIComponent(data.defaultBranch)}...${encodeURIComponent(data.defaultBranch)}`;

  return (
    <Box>
      <RepoHeader repo={data} />
      <RepoTabsBar repo={data} current="pulls" />
      <Box sx={{py: 3}}>
        <Box sx={{display: 'flex', justifyContent: 'space-between', gap: 2, flexWrap: 'wrap', alignItems: 'center', mb: 3}}>
          <Heading as="h2" sx={{fontSize: 3}}>
            {t('pulls.list.heading')}
          </Heading>
          <Button as={RouterLink} to={compareTo} variant="primary">
            {t('pulls.list.create')}
          </Button>
        </Box>
        <Box as="nav" aria-label={t('pulls.list.filterNav')} sx={{display: 'flex', gap: 3, borderBottomWidth: 1, borderBottomStyle: 'solid', borderColor: 'border.default', mb: 0, pb: 2}}>
          {FILTERS.map(item => {
            const current = item.value === filter;
            return (
              <Link
                key={item.value}
                as={RouterLink}
                to={`?state=${item.value}`}
                aria-current={current ? 'page' : undefined}
                sx={{
                  display: 'inline-flex',
                  alignItems: 'center',
                  gap: 1,
                  fontWeight: current ? 'bold' : 'normal',
                  color: current ? 'fg.default' : 'fg.muted',
                  textDecoration: 'none',
                  borderBottomWidth: 2,
                  borderBottomStyle: 'solid',
                  borderColor: current ? 'primer.border.active' : 'transparent',
                  pb: 2,
                  mb: '-9px',
                }}
              >
                <GitPullRequestIcon aria-hidden="true" />
                {t(item.label)}
              </Link>
            );
          })}
        </Box>
        <Box sx={{mt: 3}}>
          {pullsQuery.isLoading ? (
            <LoadingState label={t('pulls.list.loading')} />
          ) : pullsQuery.isError ? (
            <ErrorState
              message={t('pulls.list.loadFailed')}
              onRetry={() => {
                void pullsQuery.refetch();
              }}
            />
          ) : pulls.length === 0 ? (
            <EmptyState
              title={filter === 'open' ? t('pulls.list.emptyOpen') : t('pulls.list.emptyAny')}
              description={t('pulls.list.emptyDescription')}
            />
          ) : (
            <Box as="ul" sx={{listStyle: 'none', p: 0, m: 0, borderWidth: 1, borderStyle: 'solid', borderColor: 'border.default', borderRadius: 2}}>
              {pulls.map(pull => (
                <PullRow key={pull.number} owner={data.owner.login} repo={data.name} pull={pull} />
              ))}
            </Box>
          )}
          {trail.length > 0 || nextTrail !== null ? (
            <Box as="nav" aria-label={t('pulls.list.pagination')} sx={{display: 'flex', justifyContent: 'center', gap: 2, mt: 3}}>
              <PageButton to={trail.length > 0 ? pageLink(filter, trail.slice(0, -1)) : null} icon="previous">
                {t('pulls.list.previous')}
              </PageButton>
              <PageButton to={nextTrail !== null ? pageLink(filter, nextTrail) : null} icon="next">
                {t('pulls.list.next')}
              </PageButton>
            </Box>
          ) : null}
        </Box>
      </Box>
    </Box>
  );
}

/** Nút sang trang; hết trang ở phía đó thì là nút mờ, không phải liên kết. */
function PageButton({to, icon, children}: {to: string | null; icon: 'previous' | 'next'; children: string}) {
  const visual = icon === 'previous' ? {leadingVisual: ChevronLeftIcon} : {trailingVisual: ChevronRightIcon};
  if (to === null) {
    return (
      <Button variant="invisible" disabled {...visual}>
        {children}
      </Button>
    );
  }
  return (
    <Button as={RouterLink} to={to} rel={icon === 'previous' ? 'prev' : 'next'} variant="invisible" {...visual}>
      {children}
    </Button>
  );
}
