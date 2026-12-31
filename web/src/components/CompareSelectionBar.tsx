import {Box, Button, Text} from '@primer/react';

import {useT} from '../i18n';
import type {PickedCommit} from '../lib/compareRange';

/**
 * Thanh của hai ô chọn ở trang Commits. Dính ở đáy và nằm sau danh sách nên
 * hiện ra không đẩy lệch dòng commit hay đồ thị nhánh.
 */
export function CompareSelectionBar({
  picked,
  onCompare,
  onClear,
}: {
  picked: PickedCommit[];
  onCompare: () => void;
  onClear: () => void;
}) {
  const t = useT();
  if (picked.length === 0) return null;
  return (
    <Box
      as="section"
      aria-label={t('history.commits.select.barLabel')}
      sx={{
        position: 'sticky',
        bottom: 0,
        zIndex: 1,
        mt: 3,
        display: 'flex',
        alignItems: 'center',
        flexWrap: 'wrap',
        gap: 2,
        borderWidth: 1,
        borderStyle: 'solid',
        borderColor: 'border.default',
        borderRadius: 2,
        bg: 'canvas.subtle',
        px: 3,
        py: 2,
      }}
    >
      <Box sx={{flexGrow: 1, fontSize: 1}} role="status">
        {picked.length === 2 ? t('history.commits.select.two') : t('history.commits.select.one')}{' '}
        <Text className="mono" sx={{color: 'fg.muted'}}>
          {picked.map(p => p.hash.slice(0, 8)).join(', ')}
        </Text>
      </Box>
      {picked.length === 2 ? (
        <Button variant="primary" onClick={onCompare}>
          {t('history.commits.select.compare')}
        </Button>
      ) : null}
      <Button onClick={onClear}>{t('history.commits.select.clear')}</Button>
    </Box>
  );
}
