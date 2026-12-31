import {useMemo} from 'react';
import {Box, Heading, Text} from '@primer/react';
import {useNavigate, useParams} from 'react-router-dom';

import {ApiError} from '../api/client';
import {commitRange, pageTotal, useBranches, useCommitDetail, useCompareSummary, useLayers, useRepo} from '../api/queries';
import {CommitRow} from '../components/CommitRow';
import {CommitGraphSlice} from '../components/CommitGraph';
import {DiffView} from '../components/DiffView';
import {RefPicker} from '../components/RefPicker';
import {RepoHeader} from '../components/RepoHeader';
import {RepoTabsBar} from '../components/RepoTabsBar';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../components/states';
import {useT} from '../i18n';
import {aheadBehindText} from '../lib/aheadBehind';
import {isFullHash} from '../lib/compareRange';
import {layoutGraph} from '../lib/layoutGraph';
import {buildRange, splitUrlRange} from '../lib/parseRange';
import {shortBranchName} from '../lib/modelProjection';
import {hasPermissionAtLeast} from '../lib/permissions';
import {OpenPullForm} from '../components/OpenPullForm';

/**
 * Trang Compare (`base...head`, ba chấm = từ tổ tiên chung): hai ô chọn
 * vế, ahead/behind, danh sách commit, diff trên bản đồ + thay đổi. Hai
 * nhánh không liên quan (không tổ tiên chung) thì giải thích rõ.
 */
export function ComparePage() {
  const t = useT();
  const params = useParams();
  const owner = params.owner ?? '';
  const repo = params.repo ?? '';
  const urlRange = params.range !== undefined ? decodeURIComponent(params.range) : '';
  const navigate = useNavigate();

  const repoQuery = useRepo(owner, repo);
  const branchesQuery = useBranches(owner, repo, repoQuery.isSuccess);

  const branches = useMemo(() => branchesQuery.data ?? [], [branchesQuery.data]);
  const defaultBranch = repoQuery.data?.defaultBranch ?? 'main';
  const parsed = splitUrlRange(urlRange);
  // Vế mặc định khi thiếu: nhánh mặc định so với chính nó (trống, hợp lệ).
  const base = parsed?.base ?? defaultBranch;
  const head = parsed?.head ?? defaultBranch;
  const queryRange = `${base}...${head}`;

  const summaryQuery = useCompareSummary(owner, repo, queryRange, repoQuery.isSuccess);

  const summary = summaryQuery.data;
  const baseCommit = useCommitDetail(owner, repo, base, repoQuery.isSuccess && isFullHash(base), 1);
  const headCommit = useCommitDetail(owner, repo, head, repoQuery.isSuccess && isFullHash(head), 1);
  const commits = useMemo(() => summary?.commits ?? [], [summary]);
  const layersOfHead = useLayers(owner, repo, head, repoQuery.isSuccess);
  const graph = useMemo(
    () => layoutGraph(commits.map(c => ({hash: c.hash, parents: c.parents}))),
    [summary],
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

  function applyRange(range: string) {
    navigate(`/${owner}/${repo}/compare/${range}`);
  }

  const baseName = refName(base);
  const headName = refName(head);
  // `head` nằm trọn trong lịch sử của `base`: so theo chiều này không có gì.
  const headIsOlder = summary !== undefined && summary.ahead === 0 && summary.behind > 0;

  return (
    <Box>
      <RepoHeader repo={data} />
      <RepoTabsBar repo={data} current="branches" />
      <Box sx={{py: 3}}>
        <Heading as="h2" sx={{fontSize: 2, mb: 2}}>
          {t('history.compare.heading', {
            base: headingName(base, baseCommit.data?.message),
            head: headingName(head, headCommit.data?.message),
          })}
        </Heading>
        <RefPicker
          key={queryRange}
          branches={branches}
          initialBase={base}
          initialHead={head}
          onApply={applyRange}
        />
        {summaryQuery.isLoading ? (
          <Box sx={{mt: 3}}>
            <LoadingState label={t('history.compare.loading')} />
          </Box>
        ) : summaryQuery.isError || summary === undefined ? (
          <Box sx={{mt: 3}}>
            <ErrorState
              message={t('history.compare.failed')}
              onRetry={() => {
                void summaryQuery.refetch();
              }}
            />
          </Box>
        ) : summary.mergeBase === null || summary.mergeBase === undefined ? (
          <Box sx={{mt: 3}}>
            <EmptyState
              title={t('history.compare.unrelatedTitle')}
              description={t('history.compare.unrelatedDescription')}
            />
          </Box>
        ) : (
          <Box sx={{mt: 3}}>
            <Text sx={{fontSize: 1, display: 'block', mb: 2}}>
              {t('history.compare.fromMergeBase')} <Text className="mono">{summary.mergeBase.slice(0, 8)}</Text>
              {' · '}
              {aheadBehindText(headName, baseName, summary.ahead, summary.behind)}
            </Text>
            {summary.ahead > 0 && summary.behind > 0 ? (
              <Text sx={{fontSize: 1, color: 'fg.muted', display: 'block', mb: 2}}>
                {t('history.compare.divergedNote', {head: headName, base: baseName})}
              </Text>
            ) : null}
            {commits.length > 0 &&
            head !== base &&
            // Pull request chỉ mở được giữa hai nhánh, không phải giữa hai commit.
            !isFullHash(base) &&
            !isFullHash(head) &&
            hasPermissionAtLeast(data.myPermission, 'write') ? (
              <OpenPullForm
                key={queryRange}
                owner={data.owner.login}
                repo={data.name}
                base={base}
                head={head}
                defaultTitle={commits.length === 1 && commits[0] !== undefined ? firstLine(commits[0].message) : shortBranchName(head)}
              />
            ) : null}
            {commits.length > 0 ? (
              <Box sx={{mb: 3}}>
                <Heading as="h3" sx={{fontSize: 1, mb: 1}}>
                  {t('history.compare.commits', {count: commits.length})}
                </Heading>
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
              </Box>
            ) : null}
            {headIsOlder ? (
              <EmptyState
                title={t('history.compare.olderTitle', {head: headName, base: baseName})}
                description={t('history.compare.olderDescription', {head: headName, base: baseName})}
                action={{
                  label: t('repo.refPicker.swap'),
                  onClick: () => {
                    applyRange(buildRange(head, base));
                  },
                }}
              />
            ) : pageTotal(summary) === 0 ? (
              <EmptyState
                title={t('history.compare.noChangesTitle')}
                description={t('history.compare.noChangesDescription', {base: baseName, head: headName})}
              />
            ) : (
              <DiffView
                key={commitRange(summary)}
                owner={data.owner.login}
                repo={data.name}
                source={{kind: 'compare', range: commitRange(summary)}}
                first={summary}
                layers={layersOfHead.data ?? []}
                drawingRef={summary.head}
              />
            )}
          </Box>
        )}
      </Box>
    </Box>
  );
}

function firstLine(message: string): string {
  return message.split('\n')[0] ?? '';
}

/** Tên một vế trong câu chữ: mã băm đầy đủ rút còn 8 ký tự. */
function refName(ref: string): string {
  return isFullHash(ref) ? ref.slice(0, 8) : shortBranchName(ref);
}

/** Tên một vế ở tiêu đề: mã băm kèm dòng đầu lời nhắn commit. */
function headingName(ref: string, message: string | undefined): string {
  if (!isFullHash(ref) || message === undefined) return refName(ref);
  const line = firstLine(message);
  return `${refName(ref)} (${line.length > 50 ? `${line.slice(0, 49)}…` : line})`;
}
