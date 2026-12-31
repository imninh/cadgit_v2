import {useMemo, useState} from 'react';
import {Box, Button, Heading} from '@primer/react';
import {useNavigate, useParams} from 'react-router-dom';

import {ApiError, type CommitSummary} from '../api/client';
import {useBranches, useCommits, useLayers, useRepo} from '../api/queries';
import {CommitGraphSlice, ROW_HEIGHT} from '../components/CommitGraph';
import {CommitRow} from '../components/CommitRow';
import {CompareSelectionBar} from '../components/CompareSelectionBar';
import {RepoHeader} from '../components/RepoHeader';
import {RepoTabsBar} from '../components/RepoTabsBar';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../components/states';
import {useT} from '../i18n';
import {LayerFilter} from '../components/ChangeList';
import {groupByDay} from '../lib/groupByDay';
import {pickedRange, type PickedCommit} from '../lib/compareRange';
import {layoutGraph} from '../lib/layoutGraph';
import {shortBranchName} from '../lib/modelProjection';

const PAGE_SIZE = 30;

/**
 * Trang Commits: lịch sử gom theo ngày, đồ thị nhánh một cột, lọc theo
 * layer, tải thêm bằng `nextBefore` (không cuộn vô hạn).
 */
export function CommitsPage() {
  const t = useT();
  const params = useParams();
  const owner = params.owner ?? '';
  const repo = params.repo ?? '';
  const branchParam = params.branch !== undefined ? decodeURIComponent(params.branch) : null;

  const repoQuery = useRepo(owner, repo);
  const branchesQuery = useBranches(owner, repo, repoQuery.isSuccess);
  const [layer, setLayer] = useState('');

  const branches = useMemo(() => branchesQuery.data ?? [], [branchesQuery.data]);
  const defaultBranch = repoQuery.data?.defaultBranch ?? 'main';
  const resolvedBranch = branchParam ?? defaultBranch;

  // Lựa chọn giữ qua "Tải thêm" và đổi bộ lọc; sang kho hay nhánh khác thì bỏ.
  const navigate = useNavigate();
  const scope = `${owner}/${repo}/${resolvedBranch}`;
  const [selection, setSelection] = useState<{scope: string; items: PickedCommit[]}>({scope, items: []});
  const picked = selection.scope === scope ? selection.items : [];
  function togglePick(commit: CommitSummary) {
    const has = picked.some(p => p.hash === commit.hash);
    if (!has && picked.length >= 2) return;
    setSelection({
      scope,
      items: has ? picked.filter(p => p.hash !== commit.hash) : [...picked, commit],
    });
  }
  function comparePicked() {
    const [a, b] = picked;
    if (a === undefined || b === undefined) return;
    navigate(`/${data?.owner.login ?? owner}/${data?.name ?? repo}/compare/${pickedRange(a, b)}`);
  }

  const commitsQuery = useCommits(
    owner,
    repo,
    {ref: resolvedBranch, layer: layer === '' ? undefined : layer, limit: PAGE_SIZE},
    branchesQuery.isSuccess,
  );

  const layersQuery = useLayers(owner, repo, resolvedBranch, branchesQuery.isSuccess);

  // Mọi hook gọi trước mọi early return (quy tắc React).
  const graphPages = commitsQuery.data?.pages;
  const graph = useMemo(
    () =>
      layoutGraph(
        (graphPages ?? []).flatMap(page => page.items).map(c => ({hash: c.hash, parents: c.parents})),
      ),
    [graphPages],
  );

  if (branchesQuery.isSuccess && branches.length === 0) {
    return <EmptyState title={t('history.commits.noBranchesTitle')} description={t('history.commits.noBranchesDescription')} />;
  }
  if (branchesQuery.isLoading) {
    return <LoadingState label={t('history.commits.loadingBranches')} />;
  }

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

  const commits = (commitsQuery.data?.pages ?? []).flatMap(page => page.items);
  const groups = groupByDay(commits);
  const hasMore = commitsQuery.hasNextPage;

  return (
    <Box>
      <RepoHeader repo={data} />
      <RepoTabsBar repo={data} current="commits" />
      <Box sx={{py: 3}}>
        <Box sx={{display: 'flex', alignItems: 'center', gap: 3, flexWrap: 'wrap', mb: 3}}>
          <Heading as="h2" sx={{fontSize: 2}}>
            {t('history.commits.heading', {branch: shortBranchName(resolvedBranch)})}
          </Heading>
          <Box sx={{flexGrow: 1}} />
          {layersQuery.data !== undefined && layersQuery.data.length > 0 ? (
            <LayerFilter layers={layersQuery.data} value={layer} onChange={setLayer} />
          ) : null}
        </Box>
        {commitsQuery.isLoading ? (
          <LoadingState label={t('history.commits.loading')} />
        ) : commitsQuery.isError ? (
          <ErrorState
            message={t('history.commits.loadFailed')}
            onRetry={() => {
              void commitsQuery.refetch();
            }}
          />
        ) : commits.length === 0 ? (
          <EmptyState
            title={layer === '' ? t('history.commits.empty') : t('history.commits.emptyLayer')}
          />
        ) : (
          <Box>
            {groups.map(group => {
              const start = commits.findIndex(c => c.hash === group.commits[0]?.hash);
              const rows = group.commits.map((c, index) => ({
                hash: c.hash,
                parents: c.parents,
                row: (start === -1 ? 0 : start) + index,
              }));
              return (
                <Box key={group.key} sx={{mb: 3}}>
                  <Heading as="h3" sx={{fontSize: 1, color: 'fg.muted', mb: 1}}>
                    {group.label}
                  </Heading>
                  <Box sx={{display: 'flex', gap: 1, alignItems: 'stretch'}}>
                    <CommitGraphSlice rows={rows} lanes={graph.lanes} edges={graph.edges} maxLane={graph.maxLane} />
                    <Box sx={{flexGrow: 1, minWidth: 0}}>
                      {group.commits.map(commit => {
                        const checked = picked.some(p => p.hash === commit.hash);
                        return (
                          <CommitRow
                            key={commit.hash}
                            owner={data.owner.login}
                            repo={data.name}
                            commit={commit}
                            selection={{
                              checked,
                              disabled: !checked && picked.length >= 2,
                              onToggle: () => {
                                togglePick(commit);
                              },
                            }}
                          />
                        );
                      })}
                    </Box>
                  </Box>
                </Box>
              );
            })}
            {hasMore === true ? (
              <Button
                onClick={() => {
                  void commitsQuery.fetchNextPage();
                }}
                disabled={commitsQuery.isFetchingNextPage}
              >
                {commitsQuery.isFetchingNextPage ? t('history.commits.loadingMore') : t('history.commits.loadMore')}
              </Button>
            ) : (
              <Box sx={{color: 'fg.muted', fontSize: 1, mt: 2, minHeight: `${ROW_HEIGHT}px`}}>
                {t('history.commits.end', {count: commits.length})}
              </Box>
            )}
          </Box>
        )}
        <CompareSelectionBar
          picked={picked}
          onCompare={comparePicked}
          onClear={() => {
            setSelection({scope, items: []});
          }}
        />
      </Box>
    </Box>
  );
}
