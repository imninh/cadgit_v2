import type {ReactNode} from 'react';
import {AlertIcon, EyeIcon, GitPullRequestIcon} from '@primer/octicons-react';
import {Box, Heading, Label, Link, Text} from '@primer/react';
import {Link as RouterLink} from 'react-router-dom';

import type {Dashboard} from '../../api/client';
import {ErrorState, LoadingState} from '../../components/states';
import {useT} from '../../i18n';

const TONES = {
  danger: {bg: 'danger.subtle', color: 'danger.fg'},
  attention: {bg: 'attention.subtle', color: 'attention.fg'},
  neutral: {bg: 'neutral.muted', color: 'fg.default'},
} as const;

function Row({tone, icon, to, title, children}: {
  tone: keyof typeof TONES;
  icon: ReactNode;
  to: string;
  title: string;
  children: ReactNode;
}) {
  return (
    <Box
      as="li"
      sx={{
        display: 'flex',
        gap: 2,
        px: 3,
        py: '12px',
        borderTop: '1px solid',
        borderColor: 'border.default',
        '&:first-of-type': {borderTop: 0},
      }}
    >
      <Box
        aria-hidden="true"
        sx={{
          ...TONES[tone],
          width: 28,
          height: 28,
          flexShrink: 0,
          borderRadius: '50%',
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'center',
          fontSize: 0,
          fontWeight: 'bold',
        }}
      >
        {icon}
      </Box>
      <Box sx={{minWidth: 0, fontSize: 1, overflowWrap: 'anywhere'}}>
        <Link as={RouterLink} to={to}>
          {title}
        </Link>
        <Box sx={{color: 'fg.muted'}}>{children}</Box>
      </Box>
    </Box>
  );
}

function Rows({attention}: {attention: Dashboard['attention']}) {
  const t = useT();
  const {pulls, openPullCount, reviews, unreadNotifications} = attention;
  if (pulls.length === 0 && reviews.length === 0 && unreadNotifications === 0) {
    return <Text sx={{display: 'block', p: 3, color: 'fg.muted', fontSize: 1}}>{t('account.dashboard.nothingWaiting')}</Text>;
  }
  const hiddenPulls = openPullCount - pulls.length;
  return (
    <Box as="ul" sx={{listStyle: 'none', m: 0, p: 0}}>
      {pulls.map(pull => {
        const conflict = pull.mergeable === false;
        return (
          <Row
            key={`${pull.repo.fullName}#${pull.number}`}
            tone={conflict ? 'danger' : 'neutral'}
            icon={conflict ? <AlertIcon size={16} /> : <GitPullRequestIcon size={16} />}
            to={`/${pull.repo.fullName}/pull/${pull.number}`}
            title={pull.title}
          >
            <Box>
              {pull.repo.fullName} #{pull.number}
            </Box>
            {conflict ? <Label variant="danger">{t('account.dashboard.conflict')}</Label> : null}
          </Row>
        );
      })}
      {hiddenPulls > 0 ? (
        <Box as="li" sx={{px: 3, py: 2, color: 'fg.muted', fontSize: 0, borderTop: '1px solid', borderColor: 'border.default'}}>
          {t('account.dashboard.morePulls', {count: hiddenPulls})}
        </Box>
      ) : null}
      {reviews.map(review => (
        <Row
          key={review.repo.fullName}
          tone="attention"
          icon={<EyeIcon size={16} />}
          to={`/${review.repo.fullName}`}
          title={t('account.dashboard.reviewTitle', {count: review.objectCount})}
        >
          {t('account.dashboard.reviewCause', {repo: review.repo.fullName, count: review.causeCount})}
        </Row>
      ))}
      {unreadNotifications > 0 ? (
        <Row
          tone="neutral"
          icon={unreadNotifications > 99 ? '99+' : unreadNotifications}
          to="/notifications"
          title={t('account.dashboard.unread', {count: unreadNotifications})}
        >
          {t('account.dashboard.unreadSource')}
        </Row>
      ) : null}
    </Box>
  );
}

export function AttentionBox({attention, failed, onRetry}: {
  attention: Dashboard['attention'] | undefined;
  failed: boolean;
  onRetry: () => void;
}) {
  const t = useT();
  return (
    <Box
      as="section"
      aria-labelledby="dashboard-attention"
      sx={{border: '1px solid', borderColor: 'border.default', borderRadius: 2, overflow: 'hidden'}}
    >
      <Box sx={{bg: 'canvas.subtle', px: 3, py: '12px', borderBottom: '1px solid', borderColor: 'border.default'}}>
        <Heading as="h2" id="dashboard-attention" sx={{fontSize: 1}}>
          {t('account.dashboard.attention')}
        </Heading>
      </Box>
      {attention !== undefined ? (
        <Rows attention={attention} />
      ) : failed ? (
        <Box sx={{px: 3}}>
          <ErrorState message={t('account.dashboard.attentionFailed')} onRetry={onRetry} />
        </Box>
      ) : (
        <LoadingState label={t('account.dashboard.loadingAttention')} />
      )}
    </Box>
  );
}
