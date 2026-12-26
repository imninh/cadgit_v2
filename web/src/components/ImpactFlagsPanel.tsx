import {AlertIcon, CheckIcon, ChevronDownIcon, ChevronRightIcon, LocationIcon} from '@primer/octicons-react';
import {Box, Button, Heading, Link, Select, Text} from '@primer/react';
import {useState, type ReactNode} from 'react';
import {Link as RouterLink} from 'react-router-dom';

import {
  countFlaggedObjects,
  groupImpactFlags,
  useResolveImpactFlag,
  useResolveImpactGroup,
  type ImpactFlag,
  type ImpactGroup,
} from '../api/impactQueries';
import {apiErrorText, useT} from '../i18n';
import {objectHistoryPath} from '../lib/objectHistoryPath';

/** Rút gọn oid để hiện (đủ phân biệt, bấm vào để mở lịch sử đầy đủ). */
export function shortOid(oid: string): string {
  return `${oid.slice(0, 8)}…${oid.slice(-4)}`;
}

/** Số hiển thị gọn của khoảng cách (tối đa 3 chữ số thập phân, bỏ số 0 thừa). */
export function formatDistance(value: number): string {
  return String(Number(value.toFixed(3)));
}

/**
 * Danh sách object "Cần xem lại": mỗi dòng có biểu tượng cảnh báo và chữ
 * (không chỉ màu), link tới object nguồn và commit gây ra, nút "Đã xem" cho
 * người có quyền Write. Lọc theo layer của object phụ thuộc.
 *
 * cờ cùng (object nguồn, commit nguồn) gộp thành một nhóm; nhóm từ hai
 * object trở lên có dòng tóm tắt, nút "Đã xem cả nhóm" và mở ra xem từng dòng.
 * Nhóm một object giữ nguyên dạng một dòng như trước.
 */
export function ImpactFlagsPanel({
  owner,
  repo,
  units,
  flags,
  layerNames,
  layerFilter,
  onLayerFilter,
  canWrite,
  onShowOnMap,
}: {
  owner: string;
  repo: string;
  units: string;
  flags: readonly ImpactFlag[];
  /** Tên hiển thị theo KEY layer (nếu có). */
  layerNames: ReadonlyMap<string, string>;
  layerFilter: string;
  onLayerFilter: (key: string) => void;
  canWrite: boolean;
  onShowOnMap: (oid: string) => void;
}) {
  const t = useT();
  const resolve = useResolveImpactFlag(owner, repo);
  const resolveGroup = useResolveImpactGroup(owner, repo);
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const [pendingGroup, setPendingGroup] = useState<string | null>(null);
  const layerKeys = [...new Set(flags.map(flag => flag.targetLayer ?? ''))].sort();
  const matches = (flag: ImpactFlag): boolean => layerFilter === '' || (flag.targetLayer ?? '') === layerFilter;
  // Nhóm tính trên mọi cờ (số object của nhóm không đổi theo bộ lọc); dòng con thì lọc.
  const shown = groupImpactFlags(flags).filter(group => group.flags.some(matches));
  const error = resolve.error ?? resolveGroup.error;
  const errorFallback = resolveGroup.error !== null && resolve.error === null ? 'pulls.impact.groupFailed' : 'pulls.impact.resolveFailed';
  const nameOf = (key: string | null): string => (key === null ? t('pulls.impact.unknownLayer') : (layerNames.get(key) ?? key));

  // Tính từ commit gây ra cờ: nhánh đang xem có thể chưa có object nguồn.
  const sourceLink = (oid: string, commit: string): ReactNode => (
    <Link as={RouterLink} to={objectHistoryPath(owner, repo, oid, commit)} className="mono">
      {shortOid(oid)}
    </Link>
  );
  const commitLink = (commit: string): ReactNode => (
    <Link as={RouterLink} to={`/${owner}/${repo}/commit/${commit}`} className="mono">
      {commit.slice(0, 8)}
    </Link>
  );

  function renderRow(flag: ImpactFlag, nested: boolean): ReactNode {
    return (
      <Box
        as="li"
        key={flag.id}
        sx={{
          display: 'flex',
          alignItems: 'center',
          gap: 2,
          p: 2,
          borderBottom: 1,
          borderColor: 'border.muted',
          flexWrap: 'wrap',
          fontSize: 1,
          '&:last-child': {borderBottom: 0},
        }}
      >
        <Button
          size="small"
          variant="invisible"
          leadingVisual={LocationIcon}
          aria-label={t('pulls.impact.showOnMap', {oid: flag.targetOid.slice(0, 8)})}
          onClick={() => {
            onShowOnMap(flag.targetOid);
          }}
        >
          <span className="mono">{shortOid(flag.targetOid)}</span>
        </Button>
        <Text sx={{color: 'fg.muted'}}>{nameOf(flag.targetLayer)}</Text>
        <Text>
          {nested
            ? t('pulls.impact.distanceOnly', {distance: formatDistance(flag.distance), units})
            : t.rich('pulls.impact.causedBy', {
                source: sourceLink(flag.sourceOid, flag.sourceCommit),
                layer: nameOf(flag.sourceLayer),
                commit: commitLink(flag.sourceCommit),
                distance: formatDistance(flag.distance),
                units,
              })}
        </Text>
        <Box sx={{flexGrow: 1}} />
        {canWrite ? (
          <Button
            size="small"
            leadingVisual={CheckIcon}
            disabled={resolve.isPending}
            onClick={() => {
              resolve.mutate(flag.id);
            }}
          >
            {t('pulls.impact.resolved')}
          </Button>
        ) : null}
      </Box>
    );
  }

  return (
    <Box
      as="section"
      aria-label={t('pulls.impact.panelLabel')}
      sx={{borderWidth: 1, borderStyle: 'solid', borderColor: 'attention.muted', borderRadius: 2, mb: 3}}
    >
      <Box
        sx={{
          display: 'flex',
          alignItems: 'center',
          gap: 2,
          p: 2,
          bg: 'attention.subtle',
          borderBottom: 1,
          borderColor: 'border.default',
          flexWrap: 'wrap',
        }}
      >
        <Box sx={{color: 'attention.fg', display: 'flex'}}>
          <AlertIcon aria-hidden="true" />
        </Box>
        <Heading as="h2" sx={{fontSize: 1}}>
          {t('pulls.impact.panelHeading', {count: countFlaggedObjects(flags)})}
        </Heading>
        <Text sx={{color: 'fg.muted', fontSize: 1}}>
          {t('pulls.impact.panelHint', {units})}
        </Text>
        <Box sx={{flexGrow: 1}} />
        {layerKeys.length > 1 ? (
          <Select
            aria-label={t('pulls.impact.layerFilter')}
            value={layerFilter}
            onChange={event => {
              onLayerFilter(event.target.value);
            }}
          >
            <Select.Option value="">{t('pulls.impact.allLayers')}</Select.Option>
            {layerKeys.map(key => (
              <Select.Option key={key} value={key}>
                {nameOf(key === '' ? null : key)}
              </Select.Option>
            ))}
          </Select>
        ) : null}
      </Box>
      {error !== null ? (
        <Box role="alert" sx={{p: 2, color: 'danger.fg', fontSize: 1}}>
          {apiErrorText(error, t(errorFallback))}
        </Box>
      ) : null}
      {shown.length === 0 ? (
        <Box sx={{p: 3, color: 'fg.muted', fontSize: 1}}>{t('pulls.impact.noneInLayer')}</Box>
      ) : (
        <Box as="ul" sx={{listStyle: 'none', m: 0, p: 0, maxHeight: '480px', overflowY: 'auto'}}>
          {shown.map(group =>
            group.flags.length === 1 ? (
              renderRow(group.flags[0] as ImpactFlag, false)
            ) : (
              <Box
                as="li"
                key={group.key}
                sx={{borderBottom: 1, borderColor: 'border.muted', fontSize: 1, '&:last-child': {borderBottom: 0}}}
              >
                <Box sx={{display: 'flex', alignItems: 'center', gap: 2, p: 2, flexWrap: 'wrap', bg: 'canvas.subtle'}}>
                  <Button
                    size="small"
                    variant="invisible"
                    leadingVisual={open.has(group.key) ? ChevronDownIcon : ChevronRightIcon}
                    aria-expanded={open.has(group.key)}
                    onClick={() => {
                      setOpen(previous => {
                        const next = new Set(previous);
                        if (next.has(group.key)) next.delete(group.key);
                        else next.add(group.key);
                        return next;
                      });
                    }}
                  >
                    {open.has(group.key) ? t('pulls.impact.groupCollapse') : t('pulls.impact.groupExpand')}
                  </Button>
                  <Text sx={{flex: '1 1 0', minWidth: '240px'}}>
                    {t.rich('pulls.impact.groupSummary', {
                      source: sourceLink(group.sourceOid, group.sourceCommit),
                      layer: nameOf(group.sourceLayer),
                      commit: commitLink(group.sourceCommit),
                      count: group.flags.length,
                      distance: formatDistance(group.nearest),
                      units,
                    })}
                  </Text>
                  {canWrite ? (
                    <Button
                      size="small"
                      leadingVisual={CheckIcon}
                      disabled={resolveGroup.isPending}
                      aria-label={t('pulls.impact.groupResolveAria', {oid: group.sourceOid.slice(0, 8)})}
                      onClick={() => {
                        setPendingGroup(group.key);
                        resolveGroup.mutate(
                          {sourceOid: group.sourceOid, sourceCommit: group.sourceCommit},
                          {onSettled: () => setPendingGroup(null)},
                        );
                      }}
                    >
                      {resolveGroup.isPending && pendingGroup === group.key
                        ? t('pulls.impact.groupPending')
                        : t('pulls.impact.groupResolve')}
                    </Button>
                  ) : null}
                </Box>
                {open.has(group.key) ? (
                  <Box as="ul" sx={{listStyle: 'none', m: 0, p: 0, pl: 3}}>
                    {group.flags.filter(matches).map(flag => renderRow(flag, true))}
                  </Box>
                ) : null}
              </Box>
            ),
          )}
        </Box>
      )}
    </Box>
  );
}
