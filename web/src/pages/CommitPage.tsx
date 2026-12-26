import {useMemo, useState} from 'react';
import {Box, Button, FormControl, Heading, Label, Link, Select, Text} from '@primer/react';
import {CheckIcon, CopyIcon} from '@primer/octicons-react';
import {Link as RouterLink, useParams} from 'react-router-dom';

import {ApiError} from '../api/client';
import {
  sourceKey,
  useCommitDetail,
  useCompareSummary,
  useLayers,
  useRepo,
  type ChangePage,
  type ChangeSource,
} from '../api/queries';
import {Avatar} from '../components/Avatar';
import {LayerChangesSection} from '../components/DiffLegend';
import {DiffView} from '../components/DiffView';
import {ForeignLayersLabel} from '../components/ForeignLayersLabel';
import {RepoHeader} from '../components/RepoHeader';
import {RepoTabsBar} from '../components/RepoTabsBar';
import {ErrorState, LoadingState, NoAccessState} from '../components/states';
import {RelativeTime, useT} from '../i18n';
import {copyText} from '../lib/clipboard';

/**
 * Trang commit: đầu trang (lời nhắn, tác giả, hash, cha, Merge), bản đồ
 * diff + chú giải, danh sách thay đổi nhóm theo layer, thay đổi layer.
 * Commit merge chọn được cha để so sánh (mặc định cha thứ nhất).
 */
export function CommitPage() {
  const t = useT();
  const params = useParams();
  const owner = params.owner ?? '';
  const repo = params.repo ?? '';
  const hash = params.hash !== undefined ? decodeURIComponent(params.hash) : '';

  const repoQuery = useRepo(owner, repo);
  const detailQuery = useCommitDetail(owner, repo, hash, repoQuery.isSuccess);
  const [parentIndex, setParentIndex] = useState(0);
  const [copied, setCopied] = useState(false);
  const layersQuery = useLayers(owner, repo, hash, repoQuery.isSuccess);

  const detail = detailQuery.data;
  const parents = useMemo(() => detail?.parents ?? [], [detail]);
  const useSecondParent = parents.length === 2 && parentIndex === 1;
  const secondRange = `${parents[1] ?? ''}...${hash}`;
  const secondQuery = useCompareSummary(owner, repo, secondRange, useSecondParent);
  const source: ChangeSource = useSecondParent ? {kind: 'compare', range: secondRange} : {kind: 'commit', hash};
  const first: ChangePage | undefined = useSecondParent ? secondQuery.data : detail;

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
  const repoData = repoQuery.data;
  if (repoData === undefined) return <LoadingState label={t('history.repo.loading')} />;

  if (detailQuery.isLoading) return <LoadingState label={t('history.commit.loading')} />;
  if (detailQuery.isError || detail === undefined) {
    const error = detailQuery.error;
    if (error instanceof ApiError && error.status === 404) {
      return <NoAccessState title={t('history.commit.notFound')} />;
    }
    return (
      <ErrorState
        message={t('history.commit.loadFailed')}
        onRetry={() => {
          void detailQuery.refetch();
        }}
      />
    );
  }

  const isMerge = parents.length === 2;
  const detailHash = detail.hash;

  async function copyHash() {
    const ok = await copyText(detailHash);
    setCopied(ok);
    window.setTimeout(() => {
      setCopied(false);
    }, 2000);
  }

  return (
    <Box>
      <RepoHeader repo={repoData} />
      <RepoTabsBar repo={repoData} current="commits" />
      <Box sx={{py: 3}}>
        <Box sx={{mb: 2}}>
          <Heading as="h1" sx={{fontSize: 3}}>
            {detail.message}
          </Heading>
          <Box sx={{display: 'flex', alignItems: 'center', gap: 2, flexWrap: 'wrap', mt: 1}}>
            <Avatar login={detail.author.login ?? detail.author.name} kind="user" size={20} />
            <Text sx={{fontWeight: '600', fontSize: 1}}>{detail.author.name}</Text>
            <RelativeTime datetime={detail.time} />
            {isMerge ? (
              <Label variant="done" size="small">
                {t('history.commitRow.merge')}
              </Label>
            ) : null}
            <ForeignLayersLabel layers={detail.foreignLayers} />
          </Box>
          <Box sx={{display: 'flex', alignItems: 'center', gap: 2, mt: 1, flexWrap: 'wrap'}}>
            <Text className="mono" sx={{fontSize: 1, color: 'fg.muted'}}>
              {detail.hash}
            </Text>
            <Button
              size="small"
              variant="invisible"
              leadingVisual={copied ? CheckIcon : CopyIcon}
              onClick={() => {
                void copyHash();
              }}
              aria-label={copied ? t('history.commit.copied') : t('history.commit.copyFull')}
            />
          </Box>
          <Box sx={{display: 'flex', alignItems: 'center', gap: 2, mt: 1, flexWrap: 'wrap'}}>
            <Text sx={{color: 'fg.muted', fontSize: 1}}>
              {parents.length === 0 ? t('history.commit.noParents') : t('history.commit.parents', {count: parents.length})}
            </Text>
            {parents.map((parent, index) => (
              <Link
                key={parent}
                as={RouterLink}
                to={`/${repoData.owner.login}/${repoData.name}/commit/${parent}`}
                className="mono"
                sx={{fontSize: 1}}
              >
                {parent.slice(0, 8)}
                {index === 0 ? t('history.commit.firstParent') : t('history.commit.secondParent')}
              </Link>
            ))}
            {isMerge ? (
              <FormControl>
                <FormControl.Label visuallyHidden>{t('history.commit.compareParentLabel')}</FormControl.Label>
                <Select
                  aria-label={t('history.commit.compareParentAria')}
                  size="small"
                  value={String(parentIndex)}
                  onChange={e => {
                    setParentIndex(Number(e.target.value));
                  }}
                >
                  <Select.Option value="0">{t('history.commit.vsFirst')}</Select.Option>
                  <Select.Option value="1">{t('history.commit.vsSecond')}</Select.Option>
                </Select>
              </FormControl>
            ) : null}
          </Box>
        </Box>
        {first !== undefined ? (
          <DiffView
            key={sourceKey(source)}
            owner={repoData.owner.login}
            repo={repoData.name}
            source={source}
            first={first}
            layers={layersQuery.data ?? []}
            drawingRef={detail.hash}
          >
            <LayerChangesSection
              items={((useSecondParent ? secondQuery.data?.layerChanges : detail.layerChanges) ?? []).map(item => ({
                layer: String(item.layer ?? ''),
                change: String(item.change ?? ''),
              }))}
            />
          </DiffView>
        ) : secondQuery.isError ? (
          <ErrorState
            message={t('history.commit.diffFailed')}
            onRetry={() => {
              void secondQuery.refetch();
            }}
          />
        ) : (
          <LoadingState label={t('history.commit.diffLoading')} />
        )}
      </Box>
    </Box>
  );
}
