import {GearIcon, GitBranchIcon, GitPullRequestIcon, GlobeIcon, HistoryIcon, PulseIcon} from '@primer/octicons-react';

import type {Repo} from '../api/client';
import {useStats} from '../api/queries';
import {useT} from '../i18n';
import {hasPermissionAtLeast} from '../lib/permissions';
import {RepoTabs} from './RepoTabs';

export type RepoTabId = 'drawing' | 'commits' | 'branches' | 'pulls' | 'activity' | 'settings';

/**
 * Thanh tab dùng chung mọi trang repo: Bản vẽ, Commits
 * (kèm số commit của nhánh mặc định), Branches (kèm số nhánh), Activity;
 * Settings chỉ khi có quyền Maintain trở lên (lấy từ repo). Số đếm lấy từ
 * `GET /stats` (nhánh mặc định); chưa nạp được thì không hiện số giả.
 */
export function RepoTabsBar({repo, current}: {repo: Repo; current: RepoTabId}) {
  const t = useT();
  const base = `/${repo.owner.login}/${repo.name}`;
  const statsQuery = useStats(repo.owner.login, repo.name);
  const stats = statsQuery.isSuccess ? statsQuery.data : undefined;
  return (
    <RepoTabs
      tabs={[
        {id: 'drawing', label: t('repo.tabs.drawing'), icon: GlobeIcon, to: base, current: current === 'drawing'},
        {id: 'commits', label: t('repo.tabs.commits'), icon: HistoryIcon, to: `${base}/commits/${repo.defaultBranch}`, count: stats?.commitCount, current: current === 'commits'},
        {id: 'branches', label: t('repo.tabs.branches'), icon: GitBranchIcon, to: `${base}/branches`, count: stats?.branchCount, current: current === 'branches'},
        {id: 'pulls', label: t('repo.tabs.pulls'), icon: GitPullRequestIcon, to: `${base}/pulls`, current: current === 'pulls'},
        {id: 'activity', label: t('repo.tabs.activity'), icon: PulseIcon, to: `${base}/activity`, current: current === 'activity'},
        ...(hasPermissionAtLeast(repo.myPermission, 'maintain')
          ? [{id: 'settings', label: t('repo.tabs.settings'), icon: GearIcon, to: `${base}/settings`, current: current === 'settings'}]
          : []),
      ]}
    />
  );
}
