import {useState} from 'react';
import {Box, Button, Flash, FormControl, Heading, Text, TextInput} from '@primer/react';
import {PencilIcon, TrashIcon} from '@primer/octicons-react';
import {useParams} from 'react-router-dom';

import {ApiError} from '../../api/client';
import {
  useDeleteImpactRule,
  useImpactRules,
  useSaveImpactRule,
  type ImpactRule,
} from '../../api/impactQueries';
import {useMyPermission, useRepo} from '../../api/queries';
import {RepoHeader} from '../../components/RepoHeader';
import {RepoTabsBar} from '../../components/RepoTabsBar';
import {EmptyState, ErrorState, LoadingState, NoAccessState} from '../../components/states';
import {hasPermissionAtLeast} from '../../lib/permissions';
import {apiErrorText, translate, useT} from '../../i18n';

interface Draft {
  id?: number;
  source: string;
  target: string;
  distance: string;
}

const EMPTY: Draft = {source: '', target: '', distance: ''};

/** Kiểm tra form quy tắc; trả thông báo lỗi tiếng Việt hoặc `null`. */
export function validateRuleDraft(draft: Draft): string | null {
  if (draft.source.trim() === '' || draft.target.trim() === '') {
    return translate('pulls.rules.needPatterns');
  }
  if (draft.source.length > 100 || draft.target.length > 100) return translate('pulls.rules.patternTooLong');
  const distance = Number(draft.distance);
  if (draft.distance.trim() === '' || !Number.isFinite(distance) || distance < 0) {
    return translate('pulls.rules.badDistance');
  }
  return null;
}

/**
 * Quy tắc ảnh hưởng theo không gian: "layer nguồn, layer phụ thuộc,
 * khoảng cách d". Ai có Read thì xem; chỉ Admin thêm, sửa, xóa (server là hàng
 * rào cuối).
 */
export function ImpactRulesPage() {
  const t = useT();
  const params = useParams();
  const owner = params.owner ?? '';
  const repo = params.repo ?? '';
  const repoQuery = useRepo(owner, repo);
  const permissionQuery = useMyPermission(owner, repo, repoQuery.isSuccess);
  const rulesQuery = useImpactRules(owner, repo, repoQuery.isSuccess);
  const save = useSaveImpactRule(owner, repo);
  const remove = useDeleteImpactRule(owner, repo);
  const [draft, setDraft] = useState<Draft>(EMPTY);
  const [formError, setFormError] = useState<string | null>(null);

  const permission = permissionQuery.data?.permission ?? repoQuery.data?.myPermission ?? null;
  const isAdmin = hasPermissionAtLeast(permission, 'admin');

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
  const units = data.units;
  const rules = rulesQuery.data ?? [];

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    const problem = validateRuleDraft(draft);
    if (problem !== null) {
      setFormError(problem);
      return;
    }
    setFormError(null);
    try {
      await save.mutateAsync({
        ...(draft.id === undefined ? {} : {id: draft.id}),
        sourcePattern: draft.source.trim(),
        targetPattern: draft.target.trim(),
        distance: Number(draft.distance),
      });
      setDraft(EMPTY);
    } catch (error) {
      setFormError(apiErrorText(error, t('pulls.rules.saveFailed')));
    }
  }

  async function drop(rule: ImpactRule) {
    setFormError(null);
    try {
      await remove.mutateAsync(rule.id);
      if (draft.id === rule.id) setDraft(EMPTY);
    } catch (error) {
      setFormError(apiErrorText(error, t('pulls.rules.deleteFailed')));
    }
  }

  return (
    <Box>
      <RepoHeader repo={data} />
      <RepoTabsBar repo={data} current="settings" />
      <Box sx={{py: 3}}>
        <Heading as="h2" sx={{fontSize: 2, mb: 1}}>
          {t('pulls.rules.heading')}
        </Heading>
        <Text sx={{color: 'fg.muted', fontSize: 1, display: 'block', mb: 3, maxWidth: '720px'}}>
          {t.rich('pulls.rules.intro', {units: <strong>{units}</strong>, star: <code>*</code>})}
        </Text>
        {formError !== null ? (
          <Flash variant="danger" sx={{mb: 3}} role="alert">
            {formError}
          </Flash>
        ) : null}
        {rulesQuery.isLoading ? (
          <LoadingState label={t('pulls.rules.loading')} />
        ) : rulesQuery.isError ? (
          <ErrorState
            message={t('pulls.rules.loadFailed')}
            onRetry={() => {
              void rulesQuery.refetch();
            }}
          />
        ) : rules.length === 0 ? (
          <EmptyState
            title={t('pulls.rules.emptyTitle')}
            description={
              isAdmin
                ? t('pulls.rules.emptyAdmin')
                : t('pulls.rules.emptyReader')
            }
          />
        ) : (
          <Box as="table" sx={{width: '100%', borderCollapse: 'collapse', fontSize: 1, mb: 3}}>
            <Box as="thead">
              <Box as="tr" sx={{textAlign: 'left', borderBottom: 1, borderColor: 'border.default'}}>
                <Box as="th" sx={{py: 2, pr: 2}}>{t('pulls.rules.source')}</Box>
                <Box as="th" sx={{py: 2, pr: 2}}>{t('pulls.rules.target')}</Box>
                <Box as="th" sx={{py: 2, pr: 2}}>{t('pulls.rules.distance', {units})}</Box>
                {isAdmin ? <Box as="th" sx={{py: 2}}><span className="sr-only">{t('pulls.rules.actions')}</span></Box> : null}
              </Box>
            </Box>
            <Box as="tbody">
              {rules.map(rule => (
                <Box as="tr" key={rule.id} sx={{borderBottom: 1, borderColor: 'border.muted'}}>
                  <Box as="td" sx={{py: 2, pr: 2}}><span className="mono">{rule.sourcePattern}</span></Box>
                  <Box as="td" sx={{py: 2, pr: 2}}><span className="mono">{rule.targetPattern}</span></Box>
                  <Box as="td" sx={{py: 2, pr: 2}}>{rule.distance}</Box>
                  {isAdmin ? (
                    <Box as="td" sx={{py: 2, whiteSpace: 'nowrap'}}>
                      <Button
                        size="small"
                        variant="invisible"
                        leadingVisual={PencilIcon}
                        aria-label={t('pulls.rules.editRule', {source: rule.sourcePattern, target: rule.targetPattern})}
                        onClick={() => {
                          setFormError(null);
                          setDraft({
                            id: rule.id,
                            source: rule.sourcePattern,
                            target: rule.targetPattern,
                            distance: String(rule.distance),
                          });
                        }}
                      >
                        {t('common.actions.edit')}
                      </Button>
                      <Button
                        size="small"
                        variant="danger"
                        leadingVisual={TrashIcon}
                        aria-label={t('pulls.rules.deleteRule', {source: rule.sourcePattern, target: rule.targetPattern})}
                        disabled={remove.isPending}
                        onClick={() => {
                          void drop(rule);
                        }}
                      >
                        {t('common.actions.delete')}
                      </Button>
                    </Box>
                  ) : null}
                </Box>
              ))}
            </Box>
          </Box>
        )}
        {isAdmin ? (
          <Box
            as="form"
            onSubmit={(event: React.FormEvent) => {
              void submit(event);
            }}
            aria-label={draft.id === undefined ? t('pulls.rules.addRule') : t('pulls.rules.editForm')}
            sx={{display: 'flex', gap: 3, flexWrap: 'wrap', alignItems: 'flex-end'}}
          >
            <FormControl>
              <FormControl.Label>{t('pulls.rules.source')}</FormControl.Label>
              <TextInput
                value={draft.source}
                placeholder="HIEN_TRANG_*"
                onChange={event => {
                  setDraft({...draft, source: event.target.value});
                }}
              />
            </FormControl>
            <FormControl>
              <FormControl.Label>{t('pulls.rules.target')}</FormControl.Label>
              <TextInput
                value={draft.target}
                placeholder="THIET_KE_*"
                onChange={event => {
                  setDraft({...draft, target: event.target.value});
                }}
              />
            </FormControl>
            <FormControl>
              <FormControl.Label>{t('pulls.rules.distance', {units})}</FormControl.Label>
              <TextInput
                inputMode="decimal"
                value={draft.distance}
                placeholder="2"
                onChange={event => {
                  setDraft({...draft, distance: event.target.value});
                }}
              />
            </FormControl>
            <Button type="submit" variant="primary" disabled={save.isPending}>
              {draft.id === undefined ? t('pulls.rules.addRule') : t('pulls.rules.saveRule')}
            </Button>
            {draft.id !== undefined ? (
              <Button
                type="button"
                onClick={() => {
                  setDraft(EMPTY);
                  setFormError(null);
                }}
              >
                {t('pulls.rules.cancelEdit')}
              </Button>
            ) : null}
          </Box>
        ) : (
          <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('pulls.rules.adminOnly')}</Text>
        )}
      </Box>
    </Box>
  );
}
