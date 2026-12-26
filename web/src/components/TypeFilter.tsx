import {Box, Button, Checkbox, Text} from '@primer/react';

import {useT} from '../i18n';
import {customizedLayerCount, hasCustomization, type DisplaySettings, type TypeCount} from '../lib/displaySettings';

/**
 * Lọc theo kiểu hình: mỗi kiểu object có trong bản vẽ một ô chọn kèm
 * số lượng; kèm nút đặt lại mặc định cho cả kho.
 */
export function TypeFilter({
  types,
  display,
  onToggle,
  onResetAll,
}: {
  types: readonly TypeCount[];
  display: DisplaySettings;
  onToggle: (type: string, hidden: boolean) => void;
  onResetAll: () => void;
}) {
  const t = useT();
  const hidden = display.hiddenTypes.filter(type => types.some(item => item.type === type)).length;
  return (
    <Box
      as="section"
      aria-label={t('repo.display.typesHeading')}
      sx={{mb: 2, pb: 2, borderBottom: 1, borderColor: 'border.default'}}
    >
      <Box sx={{display: 'flex', alignItems: 'center', gap: 2, flexWrap: 'wrap', mb: 1}}>
        <Text sx={{fontSize: 1, fontWeight: '600'}}>{t('repo.display.typesHeading')}</Text>
        {hidden > 0 ? (
          <Text sx={{fontSize: 1, color: 'attention.fg'}}>{t('repo.display.typesHidden', {count: hidden})}</Text>
        ) : null}
        <Box sx={{flexGrow: 1}} />
        <Button size="small" variant="invisible" disabled={!hasCustomization(display)} onClick={onResetAll}>
          {t('repo.display.resetAll')}
          {customizedLayerCount(display) > 0 ? ` (${String(customizedLayerCount(display))})` : ''}
        </Button>
      </Box>
      <Text sx={{display: 'block', fontSize: 0, color: 'fg.muted', mb: 1}}>{t('repo.display.typesHelp')}</Text>
      {types.length === 0 ? (
        <Text sx={{fontSize: 1, color: 'fg.muted'}}>{t('repo.display.noTypes')}</Text>
      ) : (
        <Box as="ul" sx={{listStyle: 'none', m: 0, p: 0, display: 'flex', flexWrap: 'wrap', gap: 3}}>
          {types.map(item => {
            const shown = !display.hiddenTypes.includes(item.type);
            return (
              <Box as="li" key={item.type}>
                <Box as="label" sx={{display: 'flex', alignItems: 'center', gap: 1, fontSize: 1, cursor: 'pointer'}}>
                  <Checkbox
                    checked={shown}
                    aria-label={t('repo.display.typeToggle', {type: item.type})}
                    onChange={event => {
                      onToggle(item.type, !event.target.checked);
                    }}
                  />
                  <Text sx={{fontWeight: '600'}}>{item.type}</Text>
                  <Text sx={{color: 'fg.muted'}}>{t('repo.layers.objectCount', {count: item.count})}</Text>
                </Box>
              </Box>
            );
          })}
        </Box>
      )}
    </Box>
  );
}
