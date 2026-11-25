import {FileDirectoryIcon} from '@primer/octicons-react';
import {Box, Checkbox, Link, RelativeTime, Text, Truncate} from '@primer/react';
import {useEffect, useState} from 'react';

import type {LayerSummary} from '../api/client';
import {layerDisplayColor} from '../lib/layerColor';

const COLLAPSED_LIMIT = 10;

/**
 * Danh sách layer theo mẫu danh sách file (DESIGN_SYSTEM.md §4.4): ô màu
 * theo layer, tên (nút lọc riêng layer đó), commit gần nhất, thời gian tương
 * đối, số object, ô bật/tắt có nhãn truy cập được.
 *
 * P6-13: bản vẽ thật có thể 70 layer, nên mặc định chỉ hiện 10 layer nhiều
 * object nhất (giảm dần, hòa thì theo tên) và có dòng "Xem tất cả N layer".
 * Lọc ở thanh công cụ vẫn lọc trên toàn bộ danh sách trước khi cắt.
 */
export function LayerList({
  layers,
  visible,
  soloKey,
  dark,
  onToggle,
  onSolo,
}: {
  layers: LayerSummary[];
  visible: ReadonlySet<string>;
  soloKey: string | null;
  dark: boolean;
  onToggle: (key: string) => void;
  onSolo: (key: string) => void;
}) {
  const [expanded, setExpanded] = useState(false);
  // Đổi nhánh hoặc lọc thì thu gọn lại để bản đồ vẫn ở màn hình đầu.
  useEffect(() => {
    setExpanded(false);
  }, [layers]);
  const sorted = [...layers].sort(
    (left, right) => right.objectCount - left.objectCount || left.name.localeCompare(right.name),
  );
  const shown = expanded ? sorted : sorted.slice(0, COLLAPSED_LIMIT);
  return (
    <Box>
      <Box
        as="ul"
        sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
      >
        {shown.map(layer => {
          const isShown = soloKey === null ? visible.has(layer.key) : soloKey === layer.key;
          const last = layer.lastCommit ?? null;
          return (
            <Box
              as="li"
              key={layer.key}
              sx={{
                p: 2,
                display: 'flex',
                alignItems: 'center',
                gap: 2,
                borderBottom: '1px solid var(--borderColor-default)',
                '&:last-child': {borderBottom: 0},
                opacity: isShown ? 1 : 0.55,
              }}
            >
              <Checkbox
                checked={isShown}
                onChange={() => {
                  onToggle(layer.key);
                }}
                aria-label={`Hiện layer ${layer.name}`}
              />
              <Box
                aria-hidden="true"
                sx={{
                  width: 12,
                  height: 12,
                  borderRadius: '3px',
                  flexShrink: 0,
                  bg: layerDisplayColor(
                    {key: layer.key, props: (layer.props ?? {}) as {color?: unknown}},
                    {dark},
                  ),
                }}
              />
              <FileDirectoryIcon size={16} aria-hidden="true" />
              <Box sx={{minWidth: 0}}>
                <Box sx={{display: 'flex', alignItems: 'center', gap: 2}}>
                  <Link
                    as="button"
                    type="button"
                    onClick={() => {
                      onSolo(layer.key);
                    }}
                    aria-pressed={soloKey === layer.key}
                    title={
                      soloKey === layer.key ? 'Bỏ lọc, hiện mọi layer' : `Chỉ hiện layer ${layer.name}`
                    }
                    sx={{
                      fontWeight: '600',
                      fontSize: 1,
                      cursor: 'pointer',
                      borderRadius: 2,
                      '&:focus-visible': {outline: '2px solid var(--fgColor-accent)', outlineOffset: '2px'},
                    }}
                  >
                    {layer.name}
                  </Link>
                  <Text sx={{color: 'fg.muted', fontSize: 1, whiteSpace: 'nowrap'}}>
                    {layer.objectCount} object
                  </Text>
                </Box>
                {last !== null ? (
                  <Box sx={{display: 'flex', alignItems: 'baseline', gap: 1, minWidth: 0, mt: '2px'}}>
                    <Box sx={{flexGrow: 1, minWidth: 0}}>
                      <Truncate title={last.message} sx={{color: 'fg.muted', fontSize: 1, maxWidth: '100%'}}>
                        <Text sx={{fontSize: 1}}>{last.message}</Text>
                      </Truncate>
                    </Box>
                    <Text sx={{color: 'fg.muted', fontSize: 1, whiteSpace: 'nowrap', flexShrink: 0}}>
                      <RelativeTime datetime={last.time} />
                    </Text>
                  </Box>
                ) : (
                  <Text sx={{color: 'fg.muted', fontSize: 1}}>Chưa có commit nào đụng tới.</Text>
                )}
              </Box>
            </Box>
          );
        })}
      </Box>
      {sorted.length > COLLAPSED_LIMIT ? (
        <Box sx={{pt: 2}}>
          <Link
            as="button"
            type="button"
            onClick={() => {
              setExpanded(value => !value);
            }}
            aria-expanded={expanded}
            sx={{fontSize: 1, fontWeight: '600', cursor: 'pointer'}}
          >
            {expanded ? 'Thu gọn danh sách layer' : `Xem tất cả ${sorted.length} layer`}
          </Link>
        </Box>
      ) : null}
    </Box>
  );
}
