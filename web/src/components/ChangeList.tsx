import {useMemo} from 'react';
import {Box, Button, FormControl, Heading, Link, Select, Text} from '@primer/react';
import {Link as RouterLink} from 'react-router-dom';

import type {Change, LayerSummary} from '../api/client';
import {useT} from '../i18n';
import {changePresentation} from '../lib/diffStyle';
import {objectHistoryPath} from '../lib/objectHistoryPath';

export type ChangeSelection = {kind: 'change'; oid: string} | null;

export function layerNameOf(layers: LayerSummary[], key: string): string {
  return layers.find(layer => layer.key === key)?.name ?? key;
}

/**
 * Danh sách thay đổi nhóm theo layer: biểu tượng + nhãn chữ (Thêm / Sửa /
 * Xóa / Đổi layer), kiểu entity, oid rút gọn. Dòng là nút (Enter chọn),
 * dòng đang chọn có `aria-current`.
 */
export function ChangeList({
  changes,
  layers,
  owner,
  repo,
  selection,
  onSelect,
  hasMore = false,
  historyRef,
}: {
  changes: Change[];
  /** Danh sách chưa tải hết: nhóm cuối có thể còn dòng, nên số của nó ghi kèm dấu cộng. */
  hasMore?: boolean;
  /** Commit để xem lịch sử object: object có thể chưa có ở nhánh mặc định. Không đặt thì là nhánh mặc định. */
  historyRef?: string | undefined;
  layers: LayerSummary[];
  owner: string;
  repo: string;
  selection: ChangeSelection;
  onSelect: (selection: ChangeSelection) => void;
}) {
  const t = useT();
  const grouped = useMemo(() => {
    const map = new Map<string, Change[]>();
    for (const change of changes) {
      const key = change.newLayer ?? change.oldLayer ?? '';
      const list = map.get(key);
      if (list === undefined) map.set(key, [change]);
      else list.push(change);
    }
    return [...map.entries()];
  }, [changes]);

  if (changes.length === 0) {
    return <Box sx={{color: 'fg.muted', fontSize: 1}}>{t('history.changeList.empty')}</Box>;
  }

  return (
    <Box>
      {grouped.map(([key, items], index) => (
        <Box key={key} sx={{mb: 3}}>
          <Heading as="h3" sx={{fontSize: 1, mb: 1}}>
            {layerNameOf(layers, key)}{' '}
            {t(hasMore && index === grouped.length - 1 ? 'history.changeList.countPartial' : 'history.changeList.count', {
              count: items.length,
            })}
          </Heading>
          <Box
            as="ul"
            sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
          >
            {items.map(change => {
              const presented = changePresentation(change.change);
              const Icon = presented.icon;
              const selected = selection?.kind === 'change' && selection.oid === change.oid;
              return (
                <Box
                  as="li"
                  key={change.oid}
                  sx={{
                    borderBottom: '1px solid var(--borderColor-default)',
                    '&:last-child': {borderBottom: 0},
                    bg: selected ? 'accent.subtle' : undefined,
                    p: 2,
                    display: 'flex',
                    alignItems: 'center',
                    gap: 2,
                  }}
                >
                  <Box
                    as="button"
                    type="button"
                    onClick={() => {
                      onSelect(selected ? null : {kind: 'change', oid: change.oid});
                    }}
                    aria-current={selected ? 'true' : undefined}
                    sx={{
                      display: 'flex',
                      alignItems: 'center',
                      gap: 2,
                      flexGrow: 1,
                      minWidth: 0,
                      textAlign: 'left',
                      bg: 'transparent',
                      border: 0,
                      color: 'fg.default',
                      font: 'inherit',
                      cursor: 'pointer',
                      p: 0,
                      borderRadius: 2,
                      '&:focus-visible': {outline: '2px solid var(--fgColor-accent)', outlineOffset: '2px'},
                    }}
                  >
                    <Icon size={16} aria-hidden="true" />
                    <Text sx={{fontWeight: '600', flexShrink: 0}}>{presented.label}</Text>
                    <Text sx={{color: 'fg.muted', flexShrink: 0}}>{change.type}</Text>
                    <Text className="mono" sx={{color: 'fg.muted'}}>
                      {change.oid.slice(0, 8)}
                    </Text>
                  </Box>
                  <Link
                    as={RouterLink}
                    to={objectHistoryPath(owner, repo, change.oid, historyRef)}
                    sx={{fontSize: 1, flexShrink: 0}}
                  >
                    {t('history.changeList.history')}
                  </Link>
                </Box>
              );
            })}
          </Box>
        </Box>
      ))}
    </Box>
  );
}

export function LayerFilter({
  layers,
  value,
  onChange,
}: {
  layers: LayerSummary[];
  value: string;
  onChange: (key: string) => void;
}) {
  const t = useT();
  return (
    <Box sx={{display: 'flex', alignItems: 'center', gap: 2}}>
      <FormControl>
        <FormControl.Label visuallyHidden>{t('history.changeList.filterLabel')}</FormControl.Label>
        <Select
          aria-label={t('history.changeList.filterAria')}
          value={value}
          onChange={e => {
            onChange(e.target.value);
          }}
        >
          <Select.Option value="">{t('history.changeList.allLayers')}</Select.Option>
          {layers.map(layer => (
            <Select.Option key={layer.key} value={layer.key}>
              {layer.name} ({layer.objectCount})
            </Select.Option>
          ))}
        </Select>
      </FormControl>
      <Button
        variant="invisible"
        size="small"
        onClick={() => {
          onChange('');
        }}
        disabled={value === ''}
      >
        {t('history.changeList.clear')}
      </Button>
    </Box>
  );
}
