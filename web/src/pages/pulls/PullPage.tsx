import {useMemo} from 'react';
import {Box, Heading, Text} from '@primer/react';
import {useParams, useSearchParams} from 'react-router-dom';

import {ApiError} from '../../api/client';
import {commitRange, useCompareSummary, useLayers, useMe, useRepo} from '../../api/queries';
import {usePull} from '../../api/pullQueries';
import {CommentBox} from '../../components/CommentBox';
import {CommentThread} from '../../components/CommentThread';
import {CommitGraphSlice} from '../../components/CommitGraph';
import {CommitRow} from '../../components/CommitRow';
import {DiffView} from '../../components/DiffView';
import {ForeignLayersNotice, unionForeignLayers} from '../../components/ForeignLayersLabel';
import {MergeBox} from '../../components/MergeBox';
import {PullImpactBox} from '../../components/PullImpactBox';
import {PullStateBadge} from '../../components/PullStateBadge';
import {RepoHeader} from '../../components/RepoHeader';
import {RepoTabs} from '../../components/RepoTabs';
import {RepoTabsBar} from '../../components/RepoTabsBar';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../../components/states';
import {hasPermissionAtLeast} from '../../lib/permissions';
import {layoutGraph} from '../../lib/layoutGraph';
import {renderMarkdown} from '../../lib/markdown';
import {useT} from '../../i18n';

type PullTab = 'conversation' | 'commits' | 'changes';

function parseTab(value: string | null): PullTab {
  return value === 'commits' || value === 'changes' ? value : 'conversation';
}

/**
 * Trang chi tiết pull request: tiêu đề, trạng thái, nhánh,
 * ba tab Conversation / Commits / Changes (chọn qua `?tab=`), khối merge.
 * Tab Conversation có mô tả, khối merge và luồng bình luận.
 */
export function PullPage() {
  const t = useT();
  const params = useParams();
  const owner = params.owner ?? '';
  const repoName = params.repo ?? '';
  const number = Number(params.number);
  const [search] = useSearchParams();
  const tab = parseTab(search.get('tab'));

  const repoQuery = useRepo(owner, repoName);
  const validNumber = Number.isInteger(number) && number > 0;
  const pullQuery = usePull(owner, repoName, number, repoQuery.isSuccess && validNumber);
  const pull = pullQuery.data;
  const range = pull !== undefined ? `${pull.base}...${pull.head}` : '';
  const summaryQuery = useCompareSummary(owner, repoName, range, pull !== undefined);
  const layersQuery = useLayers(owner, repoName, pull?.head ?? '', pull !== undefined && tab === 'changes');
  const meQuery = useMe();

  const commits = useMemo(() => summaryQuery.data?.commits ?? [], [summaryQuery.data]);
  const graph = useMemo(
    () => layoutGraph(commits.map(c => ({hash: c.hash, parents: c.parents}))),
    [commits],
  );

  if (!validNumber) return <NoAccessState title={t('pulls.page.notFound')} />;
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

  if (pullQuery.isLoading) return <LoadingState label={t('pulls.page.loading')} />;
  if (pullQuery.isError || pull === undefined) {
    const error = pullQuery.error;
    if (error instanceof ApiError && error.status === 404) {
      return <NoAccessState title={t('pulls.page.notFound')} />;
    }
    return (
      <ErrorState
        message={t('pulls.page.loadFailed')}
        onRetry={() => {
          void pullQuery.refetch();
        }}
      />
    );
  }

  const pullPath = `/${owner}/${repoName}/pull/${pull.number}`;
  const perm = data.myPermission;
  const canWrite = hasPermissionAtLeast(perm, 'write');
  const isAuthor = meQuery.data?.login !== undefined && meQuery.data.login === pull.author?.login;
  const canClose = hasPermissionAtLeast(perm, 'triage') || isAuthor;
  const ahead = pull.ahead ?? summaryQuery.data?.ahead;
  // Danh sách và bản đồ đi theo phép so ghi bằng mã băm; `pull` chỉ cho biết có thay đổi hay không.
  const summary = summaryQuery.data;
  // Bình luận còn lại sau khi đóng PR, lúc nhánh nguồn có thể đã xóa: không so được thì về nhánh mặc định.
  const commentRef = pull.state === 'merged' ? (pull.mergeCommit ?? undefined) : summaryQuery.isError ? undefined : (summary?.head ?? pull.head);
  const totalChanges = pull.totalChanges ?? pull.changes?.length;

  const tabs = [
    {id: 'conversation', label: t('pulls.page.tabConversation'), to: `${pullPath}?tab=conversation`, current: tab === 'conversation'},
    {
      id: 'commits',
      label: t('pulls.page.tabCommits'),
      to: `${pullPath}?tab=commits`,
      count: summaryQuery.isSuccess ? commits.length : undefined,
      current: tab === 'commits',
    },
    {
      id: 'changes',
      label: t('pulls.page.tabChanges'),
      to: `${pullPath}?tab=changes`,
      count: totalChanges,
      current: tab === 'changes',
    },
  ];

  return (
    <Box>
      <RepoHeader repo={data} />
      <RepoTabsBar repo={data} current="pulls" />
      <Box sx={{py: 3}}>
        <Heading as="h2" sx={{fontSize: 3, mb: 2, wordBreak: 'break-word'}}>
          {pull.title} <Text sx={{color: 'fg.muted', fontWeight: 'normal'}}>#{pull.number}</Text>
        </Heading>
        <Box sx={{display: 'flex', flexWrap: 'wrap', gap: 2, alignItems: 'center', mb: 2}}>
          <PullStateBadge state={pull.state} />
          <Text sx={{fontSize: 1, color: 'fg.muted'}}>
            {t.rich(
              pull.state === 'merged'
                ? 'pulls.page.summaryMerged'
                : ahead !== undefined
                  ? 'pulls.page.summaryOpenCount'
                  : 'pulls.page.summaryOpen',
              {
                author: <strong>{pull.author?.login ?? pull.author?.name ?? t('pulls.row.unknownAuthor')}</strong>,
                ahead: ahead ?? 0,
                head: <span className="mono">{pull.head}</span>,
                base: <span className="mono">{pull.base}</span>,
              },
            )}
          </Text>
        </Box>

        <Box sx={{mb: 3}}>
          <RepoTabs tabs={tabs} />
        </Box>

        {tab === 'conversation' ? (
          <Box>
            <ForeignLayersNotice layers={unionForeignLayers(commits)} />
            <MergeBox owner={owner} repo={repoName} pull={pull} canWrite={canWrite} canClose={canClose} />
            <PullImpactBox owner={owner} repo={repoName} number={pull.number} units={data.units} open={pull.state === 'open'} head={pull.head} base={pull.base} />
            <Box
              sx={{
                borderWidth: 1,
                borderStyle: 'solid',
                borderColor: 'border.default',
                borderRadius: 2,
                p: 3,
              }}
            >
              {pull.body && pull.body.trim().length > 0 ? (
                <Box sx={{fontSize: 1}}>{renderMarkdown(pull.body, 'pull-body')}</Box>
              ) : (
                <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('pulls.page.noDescription')}</Text>
              )}
            </Box>
            <Box sx={{mt: 4}}>
              <Heading as="h3" sx={{fontSize: 2, mb: 2}}>
                {t('pulls.page.comments')}
              </Heading>
              <CommentThread owner={owner} repo={repoName} number={pull.number} historyRef={commentRef} meLogin={meQuery.data?.login} />
              {meQuery.data !== undefined ? (
                <CommentBox owner={owner} repo={repoName} number={pull.number} />
              ) : (
                <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('pulls.page.signInToComment')}</Text>
              )}
            </Box>
          </Box>
        ) : null}

        {tab === 'commits' ? (
          summaryQuery.isLoading ? (
            <LoadingState label={t('pulls.page.commitsLoading')} />
          ) : summaryQuery.isError || summaryQuery.data === undefined ? (
            <ErrorState
              message={t('pulls.page.commitsFailed')}
              onRetry={() => {
                void summaryQuery.refetch();
              }}
            />
          ) : commits.length === 0 ? (
            <EmptyState
              title={t('pulls.page.noCommitsTitle')}
              description={
                pull.state === 'merged'
                  ? t('pulls.page.noCommitsMerged')
                  : t('pulls.page.noCommitsOpen')
              }
            />
          ) : (
            <Box sx={{display: 'flex', gap: 1, alignItems: 'stretch'}}>
              <CommitGraphSlice
                rows={commits.map((c, index) => ({hash: c.hash, parents: c.parents, row: index}))}
                lanes={graph.lanes}
                edges={graph.edges}
                maxLane={graph.maxLane}
              />
              <Box sx={{flexGrow: 1, minWidth: 0}}>
                {commits.map(commit => (
                  <CommitRow key={commit.hash} owner={data.owner.login} repo={data.name} commit={commit} />
                ))}
              </Box>
            </Box>
          )
        ) : null}

        {tab === 'changes' ? (
          <PullImpactBox owner={owner} repo={repoName} number={pull.number} units={data.units} open={pull.state === 'open'} head={pull.head} base={pull.base} />
        ) : null}

        {tab === 'changes' ? (
          pull.state === 'merged' ? (
            <EmptyState
              title={t('pulls.page.mergedChangesTitle')}
              description={t('pulls.page.mergedChangesDescription')}
            />
          ) : totalChanges === undefined ? (
            <EmptyState title={t('pulls.page.noChangeListTitle')} description={t('pulls.page.noChangeListDescription')} />
          ) : totalChanges === 0 ? (
            <EmptyState title={t('pulls.page.noChangesTitle')} description={t('pulls.page.noChangesDescription')} />
          ) : summaryQuery.isError ? (
            <ErrorState
              message={t('pulls.page.diffFailed')}
              onRetry={() => {
                void summaryQuery.refetch();
              }}
            />
          ) : summary === undefined ? (
            <LoadingState label={t('pulls.page.diffLoading')} />
          ) : (
            <DiffView
              key={commitRange(summary)}
              owner={data.owner.login}
              repo={data.name}
              source={{kind: 'compare', range: commitRange(summary)}}
              first={summary}
              layers={layersQuery.data ?? []}
              drawingRef={summary.head}
            />
          )
        ) : null}
      </Box>
    </Box>
  );
}
