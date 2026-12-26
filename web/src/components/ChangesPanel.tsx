import {useEffect, useMemo, useState} from 'react';
import {Box, Button, FormControl, Heading, Select, Text} from '@primer/react';

import type {Change, LayerSummary} from '../api/client';
import {pageTotal, useChangePages, type ChangePage, type ChangeSource} from '../api/queries';
import {useT} from '../i18n';
import {ChangeList, layerNameOf, type ChangeSelection} from './ChangeList';
import {ErrorState, LoadingState} from './states';

/**
 * Cột danh sách thay đổi dùng chung cho commit, so sánh, pull request:
 * tổng số thật, lọc theo label ở máy chủ, "Xem thêm" từng trang. Object chọn trên
 * bản đồ mà dòng của nó chưa tải (hoặc bị lọc ra) thì hiện riêng ở đầu danh sách.
 */
export function ChangesPanel({
  owner,
  repo,
  source,
  first,
  layers,
  selection,
  onSelect,
  selectedChange,
  historyRef,
}: {
  owner: string;
  repo: string;
  source: ChangeSource;
  first: ChangePage;
  layers: LayerSummary[];
  selection: ChangeSelection;
  onSelect: (selection: ChangeSelection) => void;
  /** Thông tin của object đang chọn, đọc từ hình trên bản đồ. */
  selectedChange: Change | null;
  historyRef?: string | undefined;
}) {
  const t = useT();
  const [layer, setLayer] = useState('');
  const pages = useChangePages(owner, repo, source, layer, first);
  const changes = useMemo(() => (pages.data?.pages ?? []).flatMap(page => page.changes ?? []), [pages.data]);
  const lastPage = pages.data?.pages[pages.data.pages.length - 1];
  const total = lastPage === undefined ? 0 : pageTotal(lastPage);

  // Label đã bị xóa hẳn không còn trong `layers`, nên gom thêm từ các dòng đã thấy.
  const [seenKeys, setSeenKeys] = useState<ReadonlySet<string>>(new Set());
  useEffect(() => {
    setSeenKeys(previous => {
      const next = new Set(previous);
      for (const change of changes) {
        for (const key of [change.oldLayer, change.newLayer]) if (key !== null && key !== undefined) next.add(key);
      }
      return next.size === previous.size ? previous : next;
    });
  }, [changes]);
  const options = useMemo(
    () =>
      [...new Set([...layers.map(item => item.key), ...seenKeys])]
        .map(key => ({key, name: layerNameOf(layers, key)}))
        .sort((left, right) => left.name.localeCompare(right.name)),
    [layers, seenKeys],
  );

  const listed = selection !== null && changes.some(change => change.oid === selection.oid);
  const missing = selection !== null && !listed ? selectedChange : null;

  return (
    <Box>
      <Heading as="h2" sx={{fontSize: 1, mb: 2}}>
        {t('history.changePanel.title', {count: pageTotal(first)})}
      </Heading>
      {options.length > 1 ? (
        <FormControl sx={{mb: 2}}>
          <FormControl.Label visuallyHidden>{t('history.changeList.filterLabel')}</FormControl.Label>
          <Select
            block
            aria-label={t('history.changePanel.filterAria')}
            value={layer}
            onChange={event => {
              setLayer(event.target.value);
            }}
          >
            <Select.Option value="">{t('history.changeList.allLayers')}</Select.Option>
            {options.map(option => (
              <Select.Option key={option.key} value={option.key}>
                {option.name}
              </Select.Option>
            ))}
          </Select>
        </FormControl>
      ) : null}
      {missing !== null ? (
        <Box role="status" sx={{mb: 3}}>
          <Text sx={{display: 'block', fontSize: 1, color: 'fg.muted', mb: 1}}>{t('history.changePanel.selected')}</Text>
          <ChangeList
            changes={[missing]}
            layers={layers}
            owner={owner}
            repo={repo}
            selection={selection}
            onSelect={onSelect}
            historyRef={historyRef}
          />
        </Box>
      ) : null}
      {pages.isLoading ? (
        <LoadingState label={t('history.changePanel.loading')} />
      ) : pages.isLoadingError ? (
        <ErrorState
          message={t('history.changePanel.loadFailed')}
          onRetry={() => {
            void pages.refetch();
          }}
        />
      ) : layer !== '' && total === 0 ? (
        <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('history.changePanel.noneInLayer')}</Text>
      ) : (
        <>
          <ChangeList
            changes={changes}
            layers={layers}
            owner={owner}
            repo={repo}
            selection={selection}
            onSelect={onSelect}
            hasMore={pages.hasNextPage}
            historyRef={historyRef}
          />
          {total > 0 && (pages.hasNextPage || layer !== '') ? (
            <Text role="status" sx={{display: 'block', color: 'fg.muted', fontSize: 1}}>
              {t('history.changePanel.shown', {shown: changes.length, total})}
            </Text>
          ) : null}
          {pages.isFetchNextPageError ? (
            <Text role="alert" sx={{display: 'block', color: 'danger.fg', fontSize: 1, mt: 1}}>
              {t('history.changePanel.loadFailed')}
            </Text>
          ) : null}
          {pages.hasNextPage ? (
            <Button
              block
              sx={{mt: 2}}
              disabled={pages.isFetchingNextPage}
              onClick={() => {
                void pages.fetchNextPage();
              }}
            >
              {pages.isFetchingNextPage ? t('history.changePanel.loadingMore') : t('history.changePanel.loadMore')}
            </Button>
          ) : null}
        </>
      )}
    </Box>
  );
}
