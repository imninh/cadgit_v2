import {useMemo, useState, type ReactNode} from 'react';
import {Box, Heading, Link, Text} from '@primer/react';
import {Link as RouterLink} from 'react-router-dom';

import type {LayerSummary} from '../api/client';
import {
  MAX_DIFF_CHANGES,
  isDiffTooLarge,
  pageTotal,
  useDiff,
  type ChangePage,
  type ChangeSource,
} from '../api/queries';
import {useT} from '../i18n';
import {changeInDiff, changePresentation, diffKindsOf, type ChangeKind} from '../lib/diffStyle';
import type {ChangeSelection} from './ChangeList';
import {ChangesPanel} from './ChangesPanel';
import {DiffLegend} from './DiffLegend';
import {DiffMap} from './DiffMap';
import {ErrorState, LoadingState} from './states';

const KIND_ORDER: readonly ChangeKind[] = ['add', 'modify', 'delete', 'move'];

/** Thay cho bản đồ khi có quá nhiều thay đổi: nói rõ vì sao, và số lượng theo loại. */
function DiffTooLarge({page, drawingPath}: {page: ChangePage; drawingPath: string}) {
  const t = useT();
  const kinds = page.changeKinds;
  return (
    <Box
      role="note"
      sx={{border: 1, borderStyle: 'solid', borderColor: 'border.default', borderRadius: 2, bg: 'canvas.subtle', p: 4}}
    >
      <Heading as="h2" sx={{fontSize: 2, mb: 2}}>
        {t('history.diff.tooLargeTitle')}
      </Heading>
      <Text as="p" sx={{m: 0, color: 'fg.muted'}}>
        {t('history.diff.tooLargeBody', {count: pageTotal(page), max: MAX_DIFF_CHANGES})}
      </Text>
      {kinds !== undefined ? (
        <Box as="ul" sx={{listStyle: 'none', p: 0, my: 3, display: 'flex', flexWrap: 'wrap', gap: 3}}>
          {KIND_ORDER.filter(kind => kinds[kind] > 0).map(kind => {
            const {icon: Icon, label} = changePresentation(kind);
            return (
              <Box as="li" key={kind} sx={{display: 'flex', alignItems: 'center', gap: 1}}>
                <Icon size={16} aria-hidden="true" />
                <Text>{t('history.diff.kindCount', {label, count: kinds[kind]})}</Text>
              </Box>
            );
          })}
        </Box>
      ) : null}
      <Link as={RouterLink} to={drawingPath} sx={{display: 'inline-block', mt: kinds === undefined ? 3 : 0}}>
        {t('history.diff.viewDrawing')}
      </Link>
    </Box>
  );
}

/**
 * Bản đồ thay đổi và danh sách thay đổi, chọn hai chiều. Bản đồ lỗi hay quá lớn
 * thì danh sách vẫn dùng được. Đặt `key` theo `source` để đổi phép so thì bỏ
 * lựa chọn và bộ lọc cũ.
 */
export function DiffView({
  owner,
  repo,
  source,
  first,
  layers,
  drawingRef,
  children,
}: {
  owner: string;
  repo: string;
  source: ChangeSource;
  /** Trang đầu, không lọc. */
  first: ChangePage;
  layers: LayerSummary[];
  /** Commit có bản vẽ sau khi thay đổi. */
  drawingRef: string;
  children?: ReactNode;
}) {
  const t = useT();
  const [selection, setSelection] = useState<ChangeSelection>(null);
  const total = pageTotal(first);
  const diffQuery = useDiff(owner, repo, source, total > 0 && total <= MAX_DIFF_CHANGES);
  const diff = diffQuery.data;
  const selectedChange = useMemo(
    () => (selection === null || diff === undefined ? null : changeInDiff(diff, selection.oid)),
    [diff, selection],
  );

  return (
    <Box>
      {diff !== undefined ? <DiffLegend present={diffKindsOf(diff)} /> : null}
      <Box
        sx={{
          display: 'flex',
          flexDirection: ['column', 'column', 'row'],
          gap: 3,
          alignItems: 'flex-start',
        }}
      >
        <Box sx={{flexGrow: 1, minWidth: 0, width: ['100%', '100%', 'auto']}}>
          {total > MAX_DIFF_CHANGES || isDiffTooLarge(diffQuery.error) ? (
            <DiffTooLarge page={first} drawingPath={`/${owner}/${repo}/tree/${encodeURIComponent(drawingRef)}`} />
          ) : diffQuery.isError ? (
            <ErrorState
              message={t('history.diff.mapFailed')}
              onRetry={() => {
                void diffQuery.refetch();
              }}
            />
          ) : diff !== undefined ? (
            <DiffMap diff={diff} source={source} layers={layers} selection={selection} onSelectChange={setSelection} />
          ) : diffQuery.isLoading ? (
            <LoadingState label={t('history.diff.mapLoading')} />
          ) : null}
        </Box>
        <Box sx={{width: ['100%', '100%', '360px'], flexShrink: 0}}>
          <ChangesPanel
            owner={owner}
            repo={repo}
            source={source}
            first={first}
            layers={layers}
            selection={selection}
            onSelect={setSelection}
            selectedChange={selectedChange}
            historyRef={drawingRef}
          />
          {children}
        </Box>
      </Box>
    </Box>
  );
}
