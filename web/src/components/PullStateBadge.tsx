import {GitMergeIcon, GitPullRequestClosedIcon, GitPullRequestIcon} from '@primer/octicons-react';
import {Label} from '@primer/react';

import type {Pull} from '../api/client';
import {useT} from '../i18n';

/**
 * Trạng thái PR: có biểu tượng và chữ (không chỉ dựa vào màu, quy tắc giao diện §7.2).
 * Chữ theo github.com: "Open", "Closed", "Merged" được Việt hóa.
 */
export function PullStateBadge({state}: {state: Pull['state']}) {
  const t = useT();
  if (state === 'merged') {
    return (
      <Label variant="done" size="large" sx={{display: 'inline-flex', gap: 1, alignItems: 'center'}}>
        <GitMergeIcon aria-hidden="true" /> {t('pulls.state.merged')}
      </Label>
    );
  }
  if (state === 'closed') {
    return (
      <Label variant="danger" size="large" sx={{display: 'inline-flex', gap: 1, alignItems: 'center'}}>
        <GitPullRequestClosedIcon aria-hidden="true" /> {t('pulls.state.closed')}
      </Label>
    );
  }
  return (
    <Label variant="success" size="large" sx={{display: 'inline-flex', gap: 1, alignItems: 'center'}}>
      <GitPullRequestIcon aria-hidden="true" /> {t('pulls.state.open')}
    </Label>
  );
}
