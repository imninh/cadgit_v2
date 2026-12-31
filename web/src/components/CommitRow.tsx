import {CheckIcon, CopyIcon} from '@primer/octicons-react';
import {Box, Button, ButtonGroup, Checkbox, IconButton, Label, Link, Text, Truncate} from '@primer/react';
import {useState} from 'react';
import {Link as RouterLink} from 'react-router-dom';

import type {CommitSummary} from '../api/client';
import {RelativeTime, useT} from '../i18n';
import {copyText} from '../lib/clipboard';
import {Avatar} from './Avatar';
import {ROW_HEIGHT} from './CommitGraph';
import {ForeignLayersLabel} from './ForeignLayersLabel';

/**
 * Một dòng commit kiểu GitHub: avatar tác giả, lời nhắn (liên kết), tác giả
 * (kèm "push bởi …" khi người push khác tác giả), thời gian, số thay đổi
 * (merge ghi "so với cha thứ nhất"), nhóm nút mã ngắn (liên kết) + sao chép
 * + "Xem bản vẽ ở commit này".
 */
export function CommitRow({
  owner,
  repo,
  commit,
  selection,
}: {
  owner: string;
  repo: string;
  commit: CommitSummary;
  /** Ô chọn để so sánh hai commit (chỉ trang Commits). */
  selection?: {checked: boolean; disabled: boolean; onToggle: () => void};
}) {
  const t = useT();
  const [copied, setCopied] = useState(false);
  const isMerge = commit.parents.length === 2;
  const pushedBy = commit.pushedBy?.login ?? commit.pushedBy?.name ?? null;
  const pushedByOther = pushedBy !== null && pushedBy !== (commit.author.login ?? commit.author.name);

  async function copyHash() {
    const ok = await copyText(commit.hash);
    setCopied(ok);
    window.setTimeout(() => {
      setCopied(false);
    }, 2000);
  }

  return (
    <Box sx={{display: 'flex', alignItems: 'center', gap: 2, height: `${ROW_HEIGHT}px`, minWidth: 0}}>
      {selection !== undefined ? (
        <Box sx={{flexShrink: 0, display: 'flex'}}>
          <Checkbox
            checked={selection.checked}
            disabled={selection.disabled}
            onChange={selection.onToggle}
            aria-label={t('history.commits.select.rowLabel', {
              hash: commit.hash.slice(0, 8),
              message: commit.message.split('\n')[0] ?? '',
            })}
          />
        </Box>
      ) : null}
      <Avatar login={commit.author.login ?? commit.author.name} kind="user" size={20} />
      <Box sx={{minWidth: 0, flexGrow: 1}}>
        <Box sx={{display: 'flex', alignItems: 'center', gap: 2, minWidth: 0}}>
          <Truncate title={commit.message} sx={{fontWeight: '600', fontSize: 1, maxWidth: '100%'}}>
            <Link as={RouterLink} to={`/${owner}/${repo}/commit/${commit.hash}`}>
              {commit.message}
            </Link>
          </Truncate>
          {isMerge ? (
            <Label variant="done" size="small">
              {t('history.commitRow.merge')}
            </Label>
          ) : null}
          <ForeignLayersLabel layers={commit.foreignLayers} />
        </Box>
        <Text sx={{color: 'fg.muted', fontSize: 1, display: 'block', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis'}}>
          {commit.author.name}
          {pushedByOther ? t('history.commitRow.pushedBy', {login: pushedBy as string}) : null} ·{' '}
          <RelativeTime datetime={commit.time} />
          {commit.changeCount !== undefined && commit.changeCount !== null
            ? isMerge
              ? t('history.commitRow.changesVsFirst', {count: commit.changeCount})
              : t('history.commitRow.changes', {count: commit.changeCount})
            : null}
        </Text>
      </Box>
      <ButtonGroup sx={{flexShrink: 0}}>
        <Button
          as={RouterLink}
          to={`/${owner}/${repo}/commit/${commit.hash}`}
          size="small"
          variant="invisible"
          className="mono"
          sx={{fontSize: 1}}
        >
          {commit.hash.slice(0, 8)}
        </Button>
        <IconButton
          sx={{display: ['none', 'inline-grid']}}
          size="small"
          variant="invisible"
          icon={copied ? CheckIcon : CopyIcon}
          onClick={() => {
            void copyHash();
          }}
          aria-label={copied ? t('history.commitRow.copied') : t('history.commitRow.copy', {hash: commit.hash.slice(0, 8)})}
        />
        <Button
          as={RouterLink}
          to={`/${owner}/${repo}/tree/${commit.hash}`}
          size="small"
          variant="invisible"
          aria-label={t('history.commitRow.viewDrawingLabel', {hash: commit.hash.slice(0, 8)})}
          sx={{display: ['none', 'inline-flex']}}
        >
          {t('history.commitRow.viewDrawing')}
        </Button>
      </ButtonGroup>
    </Box>
  );
}
