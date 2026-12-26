import {Box} from '@primer/react';

import {useDashboard, useMyRepos} from '../api/queries';
import {useAuth} from '../auth/AuthContext';
import {EmptyState, ErrorState, LoadingState, PageHeading} from '../components/states';
import {useT} from '../i18n';

import {ActivityFeed} from './dashboard/ActivityFeed';
import {AttentionBox} from './dashboard/AttentionBox';
import {DrawingsHeading, RecentDrawings} from './dashboard/RecentDrawings';
import {OrgNav, Sidebar} from './dashboard/Sidebar';

/** Vùng nội dung khi không có ba cột: trang này không có lề của `PageShell`. */
const plainSx = {width: '100%', maxWidth: '1280px', mx: 'auto', px: [3, 4, 5], py: 4} as const;
const mainSx = {width: '100%', maxWidth: '1080px', mx: 'auto', minWidth: 0} as const;

/**
 * Trang chủ, trang duy nhất dùng hết bề ngang.
 * Thứ tự trong mã là thứ tự ở khổ hẹp: bản vẽ, việc cần xử lý, hoạt động, kho;
 * từ khổ lớn trở lên lưới đưa kho sang trái và việc cần xử lý sang phải.
 */
export function DashboardPage() {
  const {me} = useAuth();
  const t = useT();
  const reposQuery = useMyRepos();
  const dashboardQuery = useDashboard();

  if (reposQuery.isLoading) {
    return (
      <Box sx={plainSx}>
        <LoadingState label={t('account.dashboard.loading')} />
      </Box>
    );
  }
  if (reposQuery.data === undefined) {
    return (
      <Box sx={plainSx}>
        <ErrorState
          message={t('account.dashboard.loadFailed')}
          onRetry={() => {
            void reposQuery.refetch();
            void dashboardQuery.refetch();
          }}
        />
      </Box>
    );
  }

  const repos = reposQuery.data;
  if (repos.length === 0) {
    return (
      <Box sx={plainSx}>
        <PageHeading
          title={t('account.dashboard.greeting', {name: me?.displayName ?? me?.login ?? t('account.dashboard.greetingFallback')})}
          description={t('account.dashboard.description')}
        />
        <EmptyState
          title={t('account.dashboard.emptyTitle')}
          description={t('account.dashboard.emptyDescription')}
          action={{label: t('account.dashboard.createRepo'), href: '/new'}}
        />
        <Box sx={{mt: 4}}>
          <OrgNav />
        </Box>
      </Box>
    );
  }

  const dashboard = dashboardQuery.data;
  const retry = () => {
    void dashboardQuery.refetch();
  };
  return (
    <Box
      sx={{
        flexGrow: 1,
        display: 'grid',
        gridTemplateColumns: ['minmax(0, 1fr)', null, null, '296px minmax(0, 1fr)', '296px minmax(0, 1fr) 312px'],
        gridTemplateRows: ['auto', null, null, 'auto auto 1fr', 'auto 1fr'],
        gridTemplateAreas: [
          '"drawings" "attention" "activity" "sidebar"',
          null,
          null,
          '"sidebar drawings" "sidebar attention" "sidebar activity"',
          '"sidebar drawings attention" "sidebar activity attention"',
        ],
      }}
    >
      <Box sx={{gridArea: 'drawings', minWidth: 0, px: [3, 4], pt: 4}}>
        <Box as="section" aria-label={t('account.dashboard.drawings')} sx={mainSx}>
          <DrawingsHeading />
          {dashboard !== undefined ? (
            <RecentDrawings dashboard={dashboard} />
          ) : dashboardQuery.isError ? (
            <ErrorState message={t('account.dashboard.drawingsFailed')} onRetry={retry} />
          ) : (
            <LoadingState label={t('account.dashboard.loadingDrawings')} />
          )}
        </Box>
      </Box>
      <Box sx={{gridArea: 'attention', minWidth: 0, px: [3, 4], pt: 4, pl: [3, 4, 4, 4, 0], pr: [3, 4, 4, 4, 4]}}>
        <Box sx={mainSx}>
          <AttentionBox attention={dashboard?.attention} failed={dashboardQuery.isError} onRetry={retry} />
        </Box>
      </Box>
      <Box sx={{gridArea: 'activity', minWidth: 0, px: [3, 4], py: 4}}>
        <Box sx={mainSx}>
          <ActivityFeed repos={repos.map(repo => `${repo.owner.login}/${repo.name}`)} />
        </Box>
      </Box>
      <Box
        sx={{
          gridArea: 'sidebar',
          minWidth: 0,
          bg: 'canvas.subtle',
          borderColor: 'border.default',
          borderStyle: 'solid',
          borderWidth: ['1px 0 0 0', null, null, '0 1px 0 0'],
          px: 3,
          py: 4,
        }}
      >
        <Sidebar repos={repos} />
      </Box>
    </Box>
  );
}
