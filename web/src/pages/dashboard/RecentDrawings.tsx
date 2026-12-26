import {useLayoutEffect, useRef, useState} from 'react';
import {ImageIcon} from '@primer/octicons-react';
import {Box, Heading, Label, Link, Spinner, Text} from '@primer/react';
import {Link as RouterLink} from 'react-router-dom';

import type {Dashboard} from '../../api/client';
import {RelativeTime, formatDateTime, useT} from '../../i18n';
import {useColorMode} from '../../theme/ColorMode';

type RecentDrawing = Dashboard['recent'][number];

/** Ảnh vuông của máy chủ, cắt quanh tâm; bản vẽ không có hình (204) hay lỗi thì hiện hình thay thế. */
function Thumbnail({src}: {src: string}) {
  const t = useT();
  const [state, setState] = useState<'loading' | 'ready' | 'none'>('loading');
  return (
    <Box
      sx={{
        position: 'relative',
        aspectRatio: '16 / 10',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        overflow: 'hidden',
        bg: 'canvas.subtle',
        color: 'fg.muted',
        borderBottom: '1px solid',
        borderColor: 'border.default',
      }}
    >
      {state === 'loading' ? <Spinner size="small" aria-label={t('account.dashboard.loadingImage')} /> : null}
      {state === 'none' ? (
        <Box sx={{display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 1, fontSize: 0}}>
          <ImageIcon size={24} aria-hidden="true" />
          {t('account.dashboard.noImage')}
        </Box>
      ) : (
        <Box
          as="img"
          src={src}
          alt=""
          onLoad={() => {
            setState('ready');
          }}
          onError={() => {
            setState('none');
          }}
          sx={{
            position: 'absolute',
            inset: 0,
            width: '100%',
            height: '100%',
            objectFit: 'cover',
            opacity: state === 'ready' ? 1 : 0,
          }}
        />
      )}
    </Box>
  );
}

function DrawingCard({drawing, thumbnailKey}: {drawing: RecentDrawing; thumbnailKey: string}) {
  const t = useT();
  const {dark} = useColorMode();
  const {owner, name, fullName} = drawing.repo;
  const query = new URLSearchParams({ref: drawing.commit, theme: dark ? 'dark' : 'light', k: thumbnailKey});
  const src = `/api/v1/repos/${encodeURIComponent(owner)}/${encodeURIComponent(name)}/thumbnail?${query.toString()}`;
  return (
    <Box
      as="li"
      sx={{
        position: 'relative',
        minWidth: 0,
        border: '1px solid',
        borderColor: 'border.default',
        borderRadius: 2,
        overflow: 'hidden',
        '&:hover': {borderColor: 'accent.fg'},
      }}
    >
      <Thumbnail key={src} src={src} />
      <Box sx={{p: 2, px: '12px', display: 'flex', flexDirection: 'column', alignItems: 'flex-start', fontSize: 0, color: 'fg.muted'}}>
        <Link
          as={RouterLink}
          to={`/${fullName}`}
          sx={{
            fontWeight: 'bold',
            fontSize: 1,
            maxWidth: '100%',
            overflowWrap: 'anywhere',
            // Cả thẻ bấm được mà trình đọc màn hình chỉ gặp một liên kết.
            '&::after': {content: '""', position: 'absolute', inset: 0},
          }}
        >
          {fullName}
        </Link>
        <Text>{t('account.dashboard.objectCount', {count: drawing.objectCount})}</Text>
        <Text title={formatDateTime(drawing.updatedAt, t.locale)}>
          {drawing.updatedBy.login ?? drawing.updatedBy.name}, <RelativeTime datetime={drawing.updatedAt} />
        </Text>
        {drawing.openReviewCount > 0 ? (
          <Label variant="attention" sx={{mt: 1}}>
            {t('account.dashboard.reviewBadge', {count: drawing.openReviewCount})}
          </Label>
        ) : null}
      </Box>
    </Box>
  );
}

const CARD_GAP = 16;
/** Thẻ hẹp hơn thì tên kho và ảnh khó đọc; khổ điện thoại chấp nhận hẹp hơn để còn hai thẻ. */
const MIN_CARD_WIDTH = 210;

/** Số thẻ đủ một hàng ở bề rộng này: 4, 3 hoặc 2. */
export function cardsPerRow(width: number): number {
  const fit = Math.floor((width + CARD_GAP) / (MIN_CARD_WIDTH + CARD_GAP));
  return Math.min(4, Math.max(2, fit));
}

/** Đúng một hàng: thẻ không vừa thì không dựng, ảnh của nó cũng không tải. */
export function RecentDrawings({dashboard}: {dashboard: Dashboard}) {
  const t = useT();
  const listRef = useRef<HTMLUListElement>(null);
  const [count, setCount] = useState(2);
  const empty = dashboard.recent.length === 0;
  useLayoutEffect(() => {
    const list = listRef.current;
    if (list === null) return;
    const measure = () => {
      setCount(cardsPerRow(list.clientWidth));
    };
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(list);
    return () => {
      observer.disconnect();
    };
  }, [empty]);
  if (empty) {
    return <Text sx={{color: 'fg.muted', fontSize: 1}}>{t('account.dashboard.noDrawings')}</Text>;
  }
  return (
    <Box
      as="ul"
      ref={listRef}
      aria-label={t('account.dashboard.drawings')}
      sx={{
        listStyle: 'none',
        m: 0,
        p: 0,
        display: 'grid',
        gridTemplateColumns: `repeat(${count}, minmax(0, 1fr))`,
        gap: `${CARD_GAP}px`,
      }}
    >
      {dashboard.recent.slice(0, count).map(drawing => (
        <DrawingCard key={drawing.repo.fullName} drawing={drawing} thumbnailKey={dashboard.thumbnailKey} />
      ))}
    </Box>
  );
}

export function DrawingsHeading() {
  const t = useT();
  return (
    <Heading as="h1" sx={{fontSize: 4, fontWeight: 'bold', mb: 2}}>
      {t('account.dashboard.drawings')}
    </Heading>
  );
}
