import {CheckIcon} from '@primer/octicons-react';
import {Box, Button, Checkbox, Text} from '@primer/react';

import {useT} from '../i18n';
import {DEFAULT_OPACITY, DISPLAY_PALETTE, type LayerDisplay} from '../lib/displaySettings';

function Swatch({
  color,
  label,
  selected,
  onPick,
}: {
  color: string;
  label: string;
  selected: boolean;
  onPick: () => void;
}) {
  return (
    <Box
      as="button"
      type="button"
      aria-label={label}
      title={label}
      aria-pressed={selected}
      onClick={onPick}
      sx={{
        width: 24,
        height: 24,
        p: 0,
        borderRadius: 2,
        border: selected ? '2px solid var(--fgColor-default)' : '1px solid var(--borderColor-default)',
        bg: color,
        color: 'fg.onEmphasis',
        display: 'inline-flex',
        alignItems: 'center',
        justifyContent: 'center',
        cursor: 'pointer',
        '&:focus-visible': {outline: '2px solid var(--fgColor-accent)', outlineOffset: '2px'},
      }}
    >
      {selected ? <CheckIcon size={14} aria-hidden="true" /> : null}
    </Box>
  );
}

/**
 * Bảng tùy chỉnh hiển thị một layer: màu, độ đục, chữ. Mọi thay đổi
 * gọi `onChange` ngay (bản đồ đổi tức thì); không có nút "Lưu".
 */
export function LayerDisplayPopover({
  layerKey,
  layerName,
  defaultColor,
  value,
  onChange,
  onReset,
}: {
  layerKey: string;
  layerName: string;
  /** Màu AutoCAD của layer (đã chỉnh tương phản), hiện ở ô "mặc định". */
  defaultColor: string;
  value: LayerDisplay;
  onChange: (patch: {color?: string | null; opacity?: number; hideText?: boolean}) => void;
  onReset: () => void;
}) {
  const t = useT();
  const opacity = value.opacity ?? DEFAULT_OPACITY;
  const customized = Object.keys(value).length > 0;
  const idBase = `display-${layerKey}`;
  return (
    <Box
      role="group"
      aria-label={t('repo.display.panelLabel', {name: layerName})}
      sx={{
        mt: 2,
        p: 3,
        bg: 'canvas.subtle',
        border: 1,
        borderColor: 'border.default',
        borderRadius: 2,
        display: 'flex',
        flexDirection: 'column',
        gap: 3,
        width: '100%',
      }}
    >
      <Box>
        <Text id={`${idBase}-color`} sx={{display: 'block', fontSize: 1, fontWeight: '600', mb: 1}}>
          {t('repo.display.color')}
        </Text>
        <Box role="group" aria-labelledby={`${idBase}-color`} sx={{display: 'flex', flexWrap: 'wrap', gap: 1}}>
          <Swatch
            color={defaultColor}
            label={t('repo.display.colorDefault')}
            selected={value.color === undefined}
            onPick={() => {
              onChange({color: null});
            }}
          />
          {DISPLAY_PALETTE.map(color => (
            <Swatch
              key={color}
              color={color}
              label={t('repo.display.colorOption', {color})}
              selected={value.color === color}
              onPick={() => {
                onChange({color});
              }}
            />
          ))}
        </Box>
      </Box>
      <Box>
        <Box as="label" htmlFor={`${idBase}-opacity`} sx={{display: 'block', fontSize: 1, fontWeight: '600', mb: 1}}>
          {t('repo.display.opacity', {value: opacity})}
        </Box>
        <input
          id={`${idBase}-opacity`}
          type="range"
          min={0}
          max={100}
          step={5}
          value={opacity}
          onChange={event => {
            onChange({opacity: Number(event.target.value)});
          }}
          style={{width: '100%', maxWidth: 280}}
        />
      </Box>
      <Box as="label" sx={{display: 'flex', alignItems: 'center', gap: 2, fontSize: 1, cursor: 'pointer'}}>
        <Checkbox
          checked={value.hideText !== true}
          onChange={event => {
            onChange({hideText: !event.target.checked});
          }}
        />
        {t('repo.display.showText')}
      </Box>
      <Box sx={{display: 'flex', alignItems: 'center', gap: 2, flexWrap: 'wrap'}}>
        <Button size="small" onClick={onReset} disabled={!customized}>
          {t('repo.display.reset')}
        </Button>
        <Text sx={{fontSize: 0, color: 'fg.muted'}}>{t('repo.display.note')}</Text>
      </Box>
    </Box>
  );
}
