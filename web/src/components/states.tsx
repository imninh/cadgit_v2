import {AlertIcon, SearchIcon} from '@primer/octicons-react';
import {Box, Button, Flash, Heading, Link, Spinner, Text} from '@primer/react';
import type {ReactNode} from 'react';

import {useT} from '../i18n';

/** Trạng thái đang tải: spinner + nhãn, giữ gần nội dung. */
export function LoadingState({label}: {label: string}) {
  return (
    <Box sx={{display: 'flex', alignItems: 'center', gap: 2, py: 4, justifyContent: 'center'}}>
      <Spinner size="medium" aria-label={label} />
      <Text sx={{color: 'fg.muted'}}>{label}</Text>
    </Box>
  );
}

export type EmptyAction = {label: string} & ({href: string} | {onClick: () => void});

/** Trạng thái rỗng: tiêu đề + mô tả + hành động chính nếu có (không nút giả). */
export function EmptyState({
  title,
  description,
  action,
}: {
  title: string;
  description?: string;
  action?: EmptyAction;
}) {
  return (
    <Box
      sx={{
        border: 1,
        borderColor: 'border.default',
        borderRadius: 2,
        bg: 'canvas.subtle',
        p: 5,
        display: 'flex',
        flexDirection: 'column',
        alignItems: 'center',
        textAlign: 'center',
        gap: 2,
      }}
    >
      <SearchIcon size="medium" aria-hidden="true" />
      <Heading as="h2" sx={{fontSize: 3}}>
        {title}
      </Heading>
      {description !== undefined ? <Text sx={{color: 'fg.muted'}}>{description}</Text> : null}
      {action === undefined ? null : 'href' in action ? (
        <Button as="a" href={action.href} variant="primary">
          {action.label}
        </Button>
      ) : (
        <Button onClick={action.onClick} variant="primary">
          {action.label}
        </Button>
      )}
    </Box>
  );
}

export function NoResultsState({query}: {query: string}) {
  const t = useT();
  return (
    <EmptyState
      title={t('common.states.noResultsTitle')}
      description={t('common.states.noResultsDescription', {query})}
    />
  );
}

/** Trạng thái lỗi: Flash + nút Thử lại. */
export function ErrorState({message, onRetry}: {message: string; onRetry?: () => void}) {
  const t = useT();
  return (
    <Box sx={{py: 3}}>
      <Flash variant="danger">
        <AlertIcon aria-hidden="true" /> {message}
      </Flash>
      {onRetry !== undefined ? (
        <Box sx={{mt: 2}}>
          <Button onClick={onRetry}>{t('common.actions.retry')}</Button>
        </Box>
      ) : null}
    </Box>
  );
}

/** Không có quyền / không tồn tại: repo private trả 404 (không phải 403). */
export function NoAccessState({title, hint}: {title: string; hint?: ReactNode}) {
  const t = useT();
  return (
    <Box
      sx={{
        border: 1,
        borderColor: 'border.default',
        borderRadius: 2,
        bg: 'canvas.subtle',
        p: 5,
        display: 'flex',
        flexDirection: 'column',
        alignItems: 'center',
        textAlign: 'center',
        gap: 2,
      }}
    >
      <AlertIcon size="medium" aria-hidden="true" />
      <Heading as="h2" sx={{fontSize: 3}}>
        {title}
      </Heading>
      <Text sx={{color: 'fg.muted'}}>
        {hint ?? (
          <>
            {t('common.states.noAccessHint')}{' '}
            <Link href="/login">{t('common.states.noAccessLogin')}</Link> {t('common.states.noAccessAfterLogin')}
          </>
        )}
      </Text>
    </Box>
  );
}

export function PageHeading({title, description}: {title: string; description?: string}) {
  return (
    <Box sx={{mb: 3}}>
      <Heading as="h1" sx={{fontSize: 4, fontWeight: '600'}}>
        {title}
      </Heading>
      {description !== undefined ? (
        <Text sx={{color: 'fg.muted'}}>{description}</Text>
      ) : null}
    </Box>
  );
}
