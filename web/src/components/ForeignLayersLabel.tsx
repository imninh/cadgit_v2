import {AlertIcon} from '@primer/octicons-react';
import {Box, Label} from '@primer/react';

import {useT} from '../i18n';

/**
 * Cảnh báo "sửa layer của đội khác": chỉ cảnh báo, không chặn.
 * Có chữ và biểu tượng, không chỉ dựa vào màu. Không có layer thì không hiện gì.
 */
export function ForeignLayersLabel({layers}: {layers: readonly string[] | undefined}) {
  const t = useT();
  if (layers === undefined || layers.length === 0) return null;
  return (
    <Label
      variant="attention"
      size="small"
      title={t('repo.foreign.labelTitle')}
      sx={{display: 'inline-flex', alignItems: 'center', gap: 1}}
    >
      <AlertIcon size={12} aria-hidden="true" />
      <span>{t('repo.foreign.label', {layers: layers.join(', ')})}</span>
    </Label>
  );
}

/** Khối cảnh báo cho PR: gộp layer của mọi commit, đặt ngay trên khối merge. */
export function ForeignLayersNotice({layers}: {layers: readonly string[]}) {
  const t = useT();
  if (layers.length === 0) return null;
  return (
    <Box
      role="note"
      sx={{
        borderWidth: 1,
        borderStyle: 'solid',
        borderColor: 'attention.muted',
        bg: 'attention.subtle',
        borderRadius: 2,
        p: 3,
        mb: 3,
        fontSize: 1,
        display: 'flex',
        gap: 2,
        alignItems: 'flex-start',
      }}
    >
      <AlertIcon aria-hidden="true" />
      <Box>
        <strong>{t('repo.foreign.noticeTitle')}</strong> {t('repo.foreign.noticeBody', {layers: layers.join(', ')})}
      </Box>
    </Box>
  );
}

/** Gộp, bỏ trùng và sắp các layer của một danh sách commit. */
export function unionForeignLayers(commits: ReadonlyArray<{foreignLayers?: readonly string[] | undefined}>): string[] {
  const set = new Set<string>();
  for (const commit of commits) for (const layer of commit.foreignLayers ?? []) set.add(layer);
  return [...set].sort();
}
