import {useState} from 'react';
import {Box, Button, Flash, FormControl, Heading, Text, TextInput} from '@primer/react';
import {useParams} from 'react-router-dom';

import {ApiError} from '../../api/client';
import {apiErrorText, useT} from '../../i18n';
import {
  useDeleteLayerOwners,
  useLayerOwners,
  useSetLayerOwners,
  type LayerOwnerInput,
  type LayerOwnerRule,
} from '../../api/layerOwnerQueries';
import {useMyPermission, useRepo} from '../../api/queries';
import {RepoHeader} from '../../components/RepoHeader';
import {RepoTabsBar} from '../../components/RepoTabsBar';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../../components/states';
import {hasPermissionAtLeast} from '../../lib/permissions';

/** "an, team:doi-thiet-ke" thành danh sách chủ; mục `team:` là slug team của tổ chức. */
export function parseOwners(text: string): LayerOwnerInput[] {
  const out: LayerOwnerInput[] = [];
  for (const part of text.split(/[,;\s]+/)) {
    const item = part.trim();
    if (item === '') continue;
    if (item.toLowerCase().startsWith('team:')) {
      const slug = item.slice(5).trim();
      if (slug !== '') out.push({kind: 'team', slug});
    } else {
      out.push({kind: 'user', login: item.replace(/^@/, '')});
    }
  }
  return out;
}

function ownersText(rule: LayerOwnerRule): string {
  return rule.owners.map(o => (o.kind === 'team' ? `team:${o.name}` : o.name)).join(', ');
}

/**
 * Cài đặt chủ sở hữu layer (cần Admin). Gán layer hoặc mẫu `TIỀN_TỐ_*` cho
 * người hoặc team. Chỉ để cảnh báo: không bao giờ chặn push hay merge.
 */
export function LayerOwnersPage() {
  const params = useParams();
  const owner = params.owner ?? '';
  const repo = params.repo ?? '';
  const t = useT();

  const repoQuery = useRepo(owner, repo);
  const permissionQuery = useMyPermission(owner, repo, repoQuery.isSuccess);
  const setMutation = useSetLayerOwners(owner, repo);
  const deleteMutation = useDeleteLayerOwners(owner, repo);
  const [pattern, setPattern] = useState('');
  const [owners, setOwners] = useState('');
  const [message, setMessage] = useState<{kind: 'danger' | 'success'; text: string} | null>(null);

  const permission = permissionQuery.data?.permission ?? repoQuery.data?.myPermission ?? null;
  const isAdmin = hasPermissionAtLeast(permission, 'admin');
  const rulesQuery = useLayerOwners(owner, repo, repoQuery.isSuccess && isAdmin);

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
            hint={<>{t('settings.layerOwners.noPermissionHint', {permission: permission ?? t('settings.shared.none')})}</>}
          />
        </Box>
      </Box>
    );
  }

  const rules = rulesQuery.data ?? [];

  async function save() {
    setMessage(null);
    const parsed = parseOwners(owners);
    if (pattern.trim() === '') {
      setMessage({kind: 'danger', text: t('settings.layerOwners.patternEmpty')});
      return;
    }
    if (parsed.length === 0) {
      setMessage({kind: 'danger', text: t('settings.layerOwners.ownersEmpty')});
      return;
    }
    try {
      await setMutation.mutateAsync({pattern: pattern.trim(), owners: parsed});
      setMessage({kind: 'success', text: t('settings.layerOwners.saved')});
      setPattern('');
      setOwners('');
    } catch (error) {
      setMessage({kind: 'danger', text: apiErrorText(error, t('settings.shared.saveFailed'))});
    }
  }

  return (
    <Box>
      <RepoHeader repo={data} />
      <RepoTabsBar repo={data} current="settings" />
      <Box sx={{py: 3}}>
        <Heading as="h2" sx={{fontSize: 2, mb: 1}}>
          {t('settings.layerOwners.heading')}
        </Heading>
        <Text sx={{color: 'fg.muted', fontSize: 1, display: 'block', mb: 3}}>
          {t('settings.layerOwners.intro')}
        </Text>
        {message !== null ? (
          <Flash variant={message.kind} sx={{mb: 3}} role={message.kind === 'danger' ? 'alert' : 'status'}>
            {message.text}
          </Flash>
        ) : null}

        <Box sx={{display: 'flex', gap: 3, flexWrap: 'wrap', alignItems: 'flex-end', mb: 4}}>
          <FormControl>
            <FormControl.Label>{t('settings.layerOwners.pattern')}</FormControl.Label>
            <TextInput
              value={pattern}
              onChange={event => {
                setPattern(event.target.value);
              }}
              placeholder="HIEN_TRANG_*"
              className="mono"
            />
          </FormControl>
          <FormControl>
            <FormControl.Label>{t('settings.layerOwners.owners')}</FormControl.Label>
            <TextInput
              value={owners}
              onChange={event => {
                setOwners(event.target.value);
              }}
              placeholder="an, team:doi-thiet-ke"
              sx={{minWidth: '280px'}}
            />
            <FormControl.Caption>
              {t('settings.layerOwners.ownersCaption')}
            </FormControl.Caption>
          </FormControl>
          <Button
            variant="primary"
            disabled={setMutation.isPending}
            onClick={() => {
              void save();
            }}
          >
            {t('settings.shared.saveRule')}
          </Button>
        </Box>

        {rulesQuery.isLoading ? (
          <LoadingState label={t('settings.shared.loadingRules')} />
        ) : rulesQuery.isError ? (
          <ErrorState
            message={t('settings.layerOwners.loadFailed')}
            onRetry={() => {
              void rulesQuery.refetch();
            }}
          />
        ) : rules.length === 0 ? (
          <EmptyState title={t('settings.layerOwners.empty')} />
        ) : (
          <Box
            as="ul"
            sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
          >
            {rules.map(rule => (
              <Box
                as="li"
                key={rule.pattern}
                sx={{
                  p: 2,
                  display: 'flex',
                  alignItems: 'center',
                  gap: 3,
                  flexWrap: 'wrap',
                  borderBottom: '1px solid var(--borderColor-default)',
                  '&:last-child': {borderBottom: 0},
                }}
              >
                <Text className="mono" sx={{fontWeight: '600'}}>
                  {rule.pattern}
                </Text>
                <Text sx={{color: 'fg.muted', fontSize: 1}}>{ownersText(rule)}</Text>
                <Box sx={{flexGrow: 1}} />
                <Button
                  size="small"
                  aria-label={t('settings.layerOwners.editLabel', {pattern: rule.pattern})}
                  onClick={() => {
                    setPattern(rule.pattern);
                    setOwners(ownersText(rule));
                  }}
                >
                  {t('settings.layerOwners.edit')}
                </Button>
                <Button
                  size="small"
                  variant="danger"
                  disabled={deleteMutation.isPending}
                  aria-label={t('settings.layerOwners.removeLabel', {pattern: rule.pattern})}
                  onClick={() => {
                    setMessage(null);
                    deleteMutation.mutate(rule.pattern, {
                      onError: error =>
                        setMessage({kind: 'danger', text: apiErrorText(error, t('settings.shared.removeFailed'))}),
                    });
                  }}
                >
                  {t('settings.layerOwners.remove')}
                </Button>
              </Box>
            ))}
          </Box>
        )}
      </Box>
    </Box>
  );
}
