import {CheckIcon, CopyIcon, XIcon} from '@primer/octicons-react';
import {Box, Button, Heading, IconButton, Link, Text} from '@primer/react';
import {useEffect, useRef, useState} from 'react';
import {Link as RouterLink} from 'react-router-dom';

import {useT} from '../i18n';
import {copyText} from '../lib/clipboard';
import {objectHistoryPath} from '../lib/objectHistoryPath';
import type {SelectedObject} from './MapView';

/**
 * Panel thông tin object được bấm: kiểu, layer, oid rút gọn (nút sao chép),
 * thuộc tính. Đóng bằng nút hoặc Escape. Nút "Lịch sử" thuộc P6-04.
 */
export function ObjectPanel({
  info,
  owner,
  repo,
  historyRef,
  onClose,
}: {
  info: SelectedObject;
  owner: string;
  repo: string;
  /** Nhánh hoặc commit của bản vẽ đang xem. */
  historyRef: string;
  onClose: () => void;
}) {
  const t = useT();
  const [copied, setCopied] = useState(false);
  const boxRef = useRef<HTMLDivElement | null>(null);

  // Panel nằm dưới bản đồ: cuộn tối thiểu để thấy khi vừa chọn.
  // Tôn trọng prefers-reduced-motion.
  useEffect(() => {
    const reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    boxRef.current?.scrollIntoView({block: 'nearest', behavior: reduced ? 'auto' : 'smooth'});
  }, [info.oid]);

  async function copyOid() {
    const ok = await copyText(info.oid);
    setCopied(ok);
    window.setTimeout(() => {
      setCopied(false);
    }, 2000);
  }

  return (
    <Box
      ref={boxRef}
      role="dialog"
      aria-label={t('repo.panel.label', {oid: info.oid.slice(0, 8)})}
      sx={{border: 1, borderColor: 'border.default', borderRadius: 2, p: 3, mt: 3, bg: 'canvas.default'}}
    >
      <Box sx={{display: 'flex', alignItems: 'center', gap: 2, mb: 2}}>
        <Heading as="h3" sx={{fontSize: 2}}>
          {info.entityType} · {info.layerName}
        </Heading>
        <Box sx={{flexGrow: 1}} />
        <IconButton icon={XIcon} aria-label={t('repo.panel.close')} variant="invisible" onClick={onClose} />
      </Box>
      <Box sx={{display: 'flex', alignItems: 'center', gap: 2, mb: 2}}>
        <Text className="mono" sx={{fontSize: 1}}>
          {info.oid.slice(0, 8)}…{info.oid.slice(-4)}
        </Text>
        <Button
          size="small"
          leadingVisual={copied ? CheckIcon : CopyIcon}
          onClick={() => {
            void copyOid();
          }}
          aria-live="polite"
        >
          {copied ? t('repo.panel.copied') : t('repo.panel.copyOid')}
        </Button>
        <Link as={RouterLink} to={objectHistoryPath(owner, repo, info.oid, historyRef)} sx={{fontSize: 1, flexShrink: 0}}>
          {t('repo.panel.history')}
        </Link>
      </Box>
      <Box
        as="dl"
        sx={{m: 0, display: 'grid', gridTemplateColumns: 'max-content 1fr', gap: '4px 12px', fontSize: 1}}
      >
        <Text as="dt" sx={{color: 'fg.muted'}}>
          {t('repo.panel.color')}
        </Text>
        <Text as="dd" sx={{m: 0, display: 'flex', alignItems: 'center', gap: 1}}>
          <Box
            aria-hidden="true"
            sx={{width: 12, height: 12, borderRadius: '50%', border: 1, borderColor: 'border.default', bg: info.color}}
          />
          {info.colorRaw === 'bylayer' || info.colorRaw === 'byblock' ? (
            <>
              {info.colorRaw} ({info.color})
            </>
          ) : (
            info.colorRaw
          )}
        </Text>
        <Text as="dt" sx={{color: 'fg.muted'}}>
          {t('repo.panel.linetype')}
        </Text>
        <Text as="dd" sx={{m: 0}}>
          {info.linetypeRaw}
        </Text>
        <Text as="dt" sx={{color: 'fg.muted'}}>
          {t('repo.panel.lineweight')}
        </Text>
        <Text as="dd" sx={{m: 0}}>
          {info.lineweight}
        </Text>
      </Box>
    </Box>
  );
}
