import {GitBranchIcon} from '@primer/octicons-react';
import {Box, Button, Heading, Label, Link, Text} from '@primer/react';
import {Link as RouterLink, useParams} from 'react-router-dom';

import {ApiError, type Branch} from '../api/client';
import {useBranches, useRepo} from '../api/queries';
import {useBranchProtections} from '../api/protectionQueries';
import {useAuth} from '../auth/AuthContext';
import {Avatar} from '../components/Avatar';
import {RepoHeader} from '../components/RepoHeader';
import {RepoTabsBar} from '../components/RepoTabsBar';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../components/states';
import {RelativeTime, useT} from '../i18n';
import {shortBranchName} from '../lib/modelProjection';
import {buildRange} from '../lib/parseRange';
import {protectionNote, ruleFor, type BranchRule} from '../lib/branchProtection';

/**
 * Hai thanh Sau/Trước đối xứng quanh một trục giữa (kiểu GitHub), kèm số
 * mỗi phía. Độ dài mỗi nửa tỉ lệ với phía lớn hơn, nên thấy ngay nhánh lệch
 * về phía nào; số và chữ "sau"/"trước" đọc được cả khi không phân biệt màu.
 */
export function AheadBehindBars({ahead, behind}: {ahead: number; behind: number}) {
  const t = useT();
  const largest = Math.max(ahead, behind);
  const behindWidth = largest === 0 ? 0 : (behind / largest) * 100;
  const aheadWidth = largest === 0 ? 0 : (ahead / largest) * 100;
  return (
    <Box
      role="img"
      aria-label={t('history.branches.barsLabel', {behind, ahead})}
      sx={{display: 'flex', alignItems: 'center', gap: 2}}
    >
      <Text sx={{color: 'fg.muted', fontSize: 1, minWidth: '52px', textAlign: 'right'}}>
        {t('history.branches.behind')} <Text sx={{fontWeight: '600', color: 'fg.default'}}>{behind}</Text>
      </Text>
      <Box
        aria-hidden="true"
        sx={{
          display: 'flex',
          alignItems: 'stretch',
          width: '96px',
          height: 8,
          borderRadius: 2,
          overflow: 'hidden',
          bg: 'canvas.subtle',
          flexShrink: 0,
        }}
      >
        <Box sx={{width: '50%', display: 'flex', justifyContent: 'flex-end'}}>
          <Box
            sx={{
              width: `${behindWidth}%`,
              minWidth: behind > 0 ? 2 : 0,
              bg: 'attention.fg',
            }}
          />
        </Box>
        <Box sx={{width: '1px', bg: 'border.default', flexShrink: 0}} />
        <Box sx={{width: '50%', display: 'flex', justifyContent: 'flex-start'}}>
          <Box sx={{width: `${aheadWidth}%`, minWidth: ahead > 0 ? 2 : 0, bg: 'success.fg'}} />
        </Box>
      </Box>
      <Text sx={{color: 'fg.muted', fontSize: 1, minWidth: '64px'}}>
        {t('history.branches.ahead')} <Text sx={{fontWeight: '600', color: 'fg.default'}}>{ahead}</Text>
      </Text>
    </Box>
  );
}

function BranchRow({
  branch,
  base,
  defaultName,
  isDefault,
  rules,
}: {
  branch: Branch;
  base: string;
  defaultName: string;
  isDefault: boolean;
  rules: BranchRule[];
}) {
  const t = useT();
  const short = shortBranchName(branch.name);
  const note = protectionNote(ruleFor(rules, short));
  const ahead = branch.ahead ?? 0;
  const behind = branch.behind ?? 0;
  return (
    <Box
      as="li"
      sx={{p: 2, borderBottom: '1px solid var(--borderColor-default)', '&:last-child': {borderBottom: 0}}}
    >
      <Box sx={{display: 'flex', alignItems: 'center', gap: 2, flexWrap: 'wrap'}}>
        <GitBranchIcon size={16} aria-hidden="true" />
        <Link as={RouterLink} to={`${base}/commits/${encodeURIComponent(short)}`} sx={{fontWeight: '600'}}>
          {short}
        </Link>
        {isDefault ? (
          <Label variant="primary" size="small">
            {t('history.branches.default')}
          </Label>
        ) : null}
        {note !== null ? (
          <Label variant="success" size="small" title={note}>
            {t('history.branches.protected')}
          </Label>
        ) : null}
        <Box sx={{flexGrow: 1}} />
        {!isDefault && (ahead > 0 || behind > 0) ? (
          <AheadBehindBars ahead={ahead} behind={behind} />
        ) : !isDefault ? (
          <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('history.branches.even')}</Text>
        ) : null}
        {!isDefault ? (
          <Button
            as={RouterLink}
            to={`${base}/compare/${buildRange(defaultName, short)}`}
            size="small"
            variant="default"
          >
            {t('history.branches.compare')}
          </Button>
        ) : null}
      </Box>
      <Box sx={{display: 'flex', alignItems: 'center', gap: 2, mt: 1}}>
        <Avatar login={branch.commit.author.login ?? branch.commit.author.name} kind="user" size={16} />
        <Text sx={{color: 'fg.muted', fontSize: 1}}>
          {branch.commit.author.name} · {branch.commit.message} ·{' '}
          <RelativeTime datetime={branch.commit.time} />
        </Text>
      </Box>
    </Box>
  );
}

/**
 * Trang Branches kiểu GitHub: nhóm Mặc định / Của bạn / Đang hoạt
 * động; mỗi nhánh có cột Sau|Trước dạng hai thanh đối xứng kèm số (so với
 * nhánh mặc định); nút Compare dạng nút viền.
 */
export function BranchesPage() {
  const t = useT();
  const params = useParams();
  const owner = params.owner ?? '';
  const repo = params.repo ?? '';
  const {me} = useAuth();

  const repoQuery = useRepo(owner, repo);
  const branchesQuery = useBranches(owner, repo, repoQuery.isSuccess);
  const rulesQuery = useBranchProtections(owner, repo, repoQuery.isSuccess);
  const rules = rulesQuery.data ?? [];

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

  const base = `/${data.owner.login}/${data.name}`;
  const defaultName = shortBranchName(data.defaultBranch);
  const branches = branchesQuery.data ?? [];
  const isDefault = (name: string): boolean =>
    branches.find(branch => shortBranchName(branch.name) === shortBranchName(name))?.isDefault === true ||
    shortBranchName(name) === defaultName;
  const myLogin = me?.login.toLowerCase() ?? null;
  const mine = branches.filter(
    branch =>
      !isDefault(branch.name) &&
      (branch.commit.author.login ?? branch.commit.author.name).toLowerCase() === myLogin,
  );
  const active = branches.filter(
    branch =>
      !isDefault(branch.name) &&
      (branch.commit.author.login ?? branch.commit.author.name).toLowerCase() !== myLogin,
  );
  const defaults = branches.filter(branch => isDefault(branch.name));

  function group(title: string, items: Branch[]) {
    if (items.length === 0) return null;
    return (
      <Box sx={{mb: 3}}>
        <Heading as="h3" sx={{fontSize: 1, mb: 1}}>
          {title} ({items.length})
        </Heading>
        <Box
          as="ul"
          sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
        >
          {items.map(branch => (
            <BranchRow
              key={branch.name}
              branch={branch}
              base={base}
              defaultName={defaultName}
              isDefault={isDefault(branch.name)}
              rules={rules}
            />
          ))}
        </Box>
      </Box>
    );
  }

  return (
    <Box>
      <RepoHeader repo={data} />
      <RepoTabsBar repo={data} current="branches" />
      <Box sx={{py: 3}}>
        <Heading as="h2" sx={{fontSize: 2, mb: 2}}>
          {t('history.branches.heading')}
        </Heading>
        {branchesQuery.isLoading ? (
          <LoadingState label={t('history.branches.loading')} />
        ) : branchesQuery.isError || branchesQuery.data === undefined ? (
          <ErrorState
            message={t('history.branches.loadFailed')}
            onRetry={() => {
              void branchesQuery.refetch();
            }}
          />
        ) : branches.length === 0 ? (
          <EmptyState title={t('history.branches.emptyTitle')} description={t('history.branches.emptyDescription')} />
        ) : (
          <Box>
            {group(t('history.branches.groupDefault'), defaults)}
            {group(t('history.branches.groupMine'), mine)}
            {group(t('history.branches.groupActive'), active)}
          </Box>
        )}
      </Box>
    </Box>
  );
}
