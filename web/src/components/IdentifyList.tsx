import {ActionList, Box, IconButton, Text} from '@primer/react';
import {XIcon} from '@primer/octicons-react';

import {useT} from '../i18n';
import type {SelectedObject} from './MapView';

const WIDTH = 260;
const MAX_HEIGHT = 232;

/** Các object ở chỗ vừa bấm trên ảnh, gần nhất trước. */
export function IdentifyList({
  items,
  selectedOid,
  x,
  y,
  containerWidth,
  containerHeight,
  onPick,
  onClose,
}: {
  items: readonly SelectedObject[];
  selectedOid: string | null;
  x: number;
  y: number;
  containerWidth: number;
  containerHeight: number;
  onPick: (info: SelectedObject) => void;
  onClose: () => void;
}) {
  const t = useT();
  return (
    <Box
      role="group"
      aria-label={t('repo.raster.listLabel')}
      onKeyDown={(event: React.KeyboardEvent) => {
        if (event.key === 'Escape') onClose();
      }}
      sx={{
        position: 'absolute',
        left: Math.max(4, Math.min(x + 12, containerWidth - WIDTH - 4)),
        top: Math.max(4, Math.min(y + 12, containerHeight - MAX_HEIGHT - 4)),
        width: WIDTH,
        maxHeight: MAX_HEIGHT,
        overflowY: 'auto',
        zIndex: 20,
        border: 1,
        borderColor: 'border.default',
        borderRadius: 2,
        bg: 'canvas.overlay',
        boxShadow: 'shadow.medium',
        '[role="option"], [role="option"] *:not(.mono)': {fontFamily: 'inherit'},
      }}
    >
      <Box sx={{display: 'flex', alignItems: 'center', pl: 3, pr: 1, pt: 1}}>
        <Text sx={{fontSize: 1, fontWeight: '600', flexGrow: 1}}>{t('repo.raster.listTitle', {count: items.length})}</Text>
        <IconButton
          icon={XIcon}
          size="small"
          variant="invisible"
          aria-label={t('repo.raster.listClose')}
          onClick={onClose}
        />
      </Box>
      <ActionList role="listbox" selectionVariant="single" aria-label={t('repo.raster.listLabel')}>
        {items.map(item => (
          <ActionList.Item
            key={item.oid}
            selected={item.oid === selectedOid}
            onSelect={() => {
              onPick(item);
            }}
          >
            {item.entityType} · {item.layerName}
            <ActionList.Description variant="block">
              <span className="mono">{item.oid.slice(0, 8)}</span>
            </ActionList.Description>
          </ActionList.Item>
        ))}
      </ActionList>
    </Box>
  );
}
