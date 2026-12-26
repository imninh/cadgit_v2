import {useState} from 'react';
import {Box, Button, Checkbox, Flash, FormControl, Heading, Label, Text, TextInput} from '@primer/react';
import {useParams} from 'react-router-dom';

import {ApiError} from '../../api/client';
import {apiErrorText, translate, useT} from '../../i18n';
import {useMyPermission, useRepo} from '../../api/queries';
import {
  useBranchProtections,
  useDeleteBranchProtection,
  useSaveBranchProtection,
} from '../../api/protectionQueries';
import {RepoHeader} from '../../components/RepoHeader';
import {RepoTabsBar} from '../../components/RepoTabsBar';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../../components/states';
import type {BranchRule} from '../../lib/branchProtection';
import {hasPermissionAtLeast} from '../../lib/permissions';

/** Kiểm tra mẫu ở phía giao diện (server kiểm lại và là nơi quyết định). */
function patternError(pattern: string): string | null {
  if (pattern.length === 0) return translate('settings.branches.patternEmpty');
  if (pattern.length > 100) return translate('settings.branches.patternTooLong');
  if (pattern.includes('*') && (!pattern.endsWith('*') || pattern.indexOf('*') !== pattern.length - 1)) {
    return translate('settings.branches.patternStar');
  }
  return null;
}

/**
 * Quy tắc bảo vệ nhánh (cần Admin). Có thể chặn push trực tiếp để nhánh
 * chỉ nhận thay đổi qua pull request, và đặt số lượt duyệt. Chưa có tính năng
 * duyệt, nên số lượt > 0 thì nhánh không merge được; giao diện nói rõ điều này.
 */
export function BranchesSettings() {
  const params = useParams();
  const owner = params.owner ?? '';
  const repo = params.repo ?? '';
  const t = useT();

  const repoQuery = useRepo(owner, repo);
  const permissionQuery = useMyPermission(owner, repo, repoQuery.isSuccess);
  const permission = permissionQuery.data?.permission ?? repoQuery.data?.myPermission ?? null;
  const isAdmin = hasPermissionAtLeast(permission, 'admin');
  const rulesQuery = useBranchProtections(owner, repo, repoQuery.isSuccess && isAdmin);

  if (repoQuery.isLoading) return <LoadingState label={t('settings.shared.loadingRepo')} />;
  if (repoQuery.isError) {
    const error = repoQuery.error;
    if (error instanceof ApiError && (error.status === 404 || error.status === 401)) {
      return <NoAccessState title={t('settings.shared.repoNotFound')} />;
    }
    return (
      <ErrorState
        message={t('settings.shared.repoLoadFailed')}
        onRetry={() => {
          void repoQuery.refetch();
        }}
      />
    );
  }
  const data = repoQuery.data;
  if (data === undefined) return <LoadingState label={t('settings.shared.loadingRepo')} />;

  if (!isAdmin) {
    return (
      <Box>
        <RepoHeader repo={data} />
        <RepoTabsBar repo={data} current="settings" />
        <Box sx={{py: 3}}>
          <NoAccessState
            title={t('settings.shared.noPermissionTitle')}
            hint={<>{t('settings.branches.noPermissionHint', {permission: permission ?? t('settings.shared.none')})}</>}
          />
        </Box>
      </Box>
    );
  }

  return (
    <Box>
      <RepoHeader repo={data} />
      <RepoTabsBar repo={data} current="settings" />
      <Box sx={{py: 3}}>
        <Heading as="h2" sx={{fontSize: 2, mb: 1}}>
          {t('settings.branches.heading')}
        </Heading>
        <Text sx={{color: 'fg.muted', fontSize: 1, display: 'block', mb: 3}}>
          {t('settings.branches.intro')}
        </Text>
        <RuleForm
          owner={owner}
          repo={data.name}
          rules={rulesQuery.data ?? []}
        />
        <RuleList owner={owner} repo={data.name} query={rulesQuery} />
      </Box>
    </Box>
  );
}

function RuleForm({owner, repo, rules}: {owner: string; repo: string; rules: BranchRule[]}) {
  const t = useT();
  const save = useSaveBranchProtection(owner, repo);
  const [pattern, setPattern] = useState('');
  const [requirePR, setRequirePR] = useState(true);
  const [approvals, setApprovals] = useState('0');
  const [formError, setFormError] = useState<string | null>(null);
  const [saved, setSaved] = useState<string | null>(null);

  const trimmed = pattern.trim();
  const approvalsNumber = Number(approvals);
  const approvalsValid = Number.isInteger(approvalsNumber) && approvalsNumber >= 0 && approvalsNumber <= 100;

  function submit() {
    setFormError(null);
    setSaved(null);
    const problem = patternError(trimmed);
    if (problem !== null) return setFormError(problem);
    if (!approvalsValid) return setFormError(t('settings.branches.approvalsInvalid'));
    save.mutate(
      {pattern: trimmed, requirePullRequest: requirePR, requiredApprovals: approvalsNumber},
      {
        onSuccess: () => {
          setSaved(t('settings.branches.savedFor', {pattern: trimmed}));
          setPattern('');
        },
        onError: error => setFormError(apiErrorText(error, t('settings.branches.saveFailed'))),
      },
    );
  }

  return (
    <Box sx={{mb: 4, p: 3, border: 1, borderColor: 'border.default', borderRadius: 2}}>
      <Heading as="h3" sx={{fontSize: 1, mb: 2}}>
        {t('settings.branches.formHeading')}
      </Heading>
      {formError !== null ? (
        <Flash variant="danger" sx={{mb: 3}} role="alert">
          {formError}
        </Flash>
      ) : null}
      {saved !== null ? (
        <Flash variant="success" sx={{mb: 3}} role="status">
          {saved}
        </Flash>
      ) : null}
      <FormControl sx={{mb: 3}}>
        <FormControl.Label>{t('settings.branches.pattern')}</FormControl.Label>
        <TextInput
          value={pattern}
          onChange={event => setPattern(event.target.value)}
          placeholder={t('settings.branches.patternPlaceholder')}
          sx={{width: '100%', maxWidth: '360px'}}
        />
        <FormControl.Caption>
          {t('settings.branches.patternCaption', {count: rules.length})}
        </FormControl.Caption>
      </FormControl>
      <FormControl sx={{mb: 3}}>
        <Checkbox checked={requirePR} onChange={event => setRequirePR(event.target.checked)} />
        <FormControl.Label>{t('settings.branches.requirePr')}</FormControl.Label>
      </FormControl>
      <FormControl sx={{mb: 3}}>
        <FormControl.Label>{t('settings.branches.approvals')}</FormControl.Label>
        <TextInput
          type="number"
          value={approvals}
          min={0}
          max={100}
          onChange={event => setApprovals(event.target.value)}
          sx={{width: '120px'}}
        />
        <FormControl.Caption>
          {t('settings.branches.approvalsCaption')}
        </FormControl.Caption>
      </FormControl>
      <Button variant="primary" onClick={submit} disabled={save.isPending} loading={save.isPending}>
        {t('settings.shared.saveRule')}
      </Button>
    </Box>
  );
}

function RuleList({
  owner,
  repo,
  query,
}: {
  owner: string;
  repo: string;
  query: ReturnType<typeof useBranchProtections>;
}) {
  const t = useT();
  const remove = useDeleteBranchProtection(owner, repo);
  const [error, setError] = useState<string | null>(null);

  if (query.isLoading) return <LoadingState label={t('settings.shared.loadingRules')} />;
  if (query.isError) {
    return (
      <ErrorState
        message={t('settings.branches.loadFailed')}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  }
  const rules = query.data ?? [];
  if (rules.length === 0) {
    return <EmptyState title={t('settings.branches.empty')} description={t('settings.branches.emptyDescription')} />;
  }
  return (
    <Box>
      {error !== null ? (
        <Flash variant="danger" sx={{mb: 3}} role="alert">
          {error}
        </Flash>
      ) : null}
      <Box
        as="ul"
        sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
      >
        {rules.map(rule => (
          <Box
            as="li"
            key={rule.pattern}
            sx={{p: 2, display: 'flex', alignItems: 'center', gap: 2, flexWrap: 'wrap', borderBottom: '1px solid var(--borderColor-default)', '&:last-child': {borderBottom: 0}}}
          >
            <Text sx={{fontWeight: '600', fontFamily: 'mono'}}>{rule.pattern}</Text>
            {rule.requirePullRequest ? <Label variant="success" size="small">{t('settings.branches.onlyPr')}</Label> : null}
            {rule.requiredApprovals > 0 ? (
              <Label variant="attention" size="small">{t('settings.branches.needApprovals', {count: rule.requiredApprovals})}</Label>
            ) : null}
            <Box sx={{flexGrow: 1}} />
            <Button
              size="small"
              variant="danger"
              disabled={remove.isPending}
              onClick={() => {
                setError(null);
                remove.mutate(rule.pattern, {
                  onError: err => setError(apiErrorText(err, t('settings.branches.removeFailed'))),
                });
              }}
            >
              {t('settings.branches.remove')}
            </Button>
          </Box>
        ))}
      </Box>
    </Box>
  );
}
