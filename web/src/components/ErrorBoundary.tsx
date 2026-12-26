import {Component, type ErrorInfo, type ReactNode} from 'react';
import {AlertIcon} from '@primer/octicons-react';
import {Box, Button, Heading, Text} from '@primer/react';

import {useT} from '../i18n';

function CrashState() {
  const t = useT();
  return (
    <Box
      role="alert"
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
      <Heading as="h1" sx={{fontSize: 3}}>
        {t('common.crash.title')}
      </Heading>
      <Text sx={{color: 'fg.muted'}}>{t('common.crash.description')}</Text>
      <Button
        variant="primary"
        onClick={() => {
          window.location.reload();
        }}
      >
        {t('common.crash.reload')}
      </Button>
    </Box>
  );
}

interface Props {
  /** Đổi giá trị (sang trang khác) thì thử vẽ lại nội dung. */
  resetKey: string;
  children: ReactNode;
}

/** Lỗi khi vẽ nội dung trang: hiện thông báo thay nội dung, đầu trang vẫn dùng được. */
export class ErrorBoundary extends Component<Props, {failed: boolean}> {
  override state = {failed: false};

  static getDerivedStateFromError() {
    return {failed: true};
  }

  override componentDidCatch(error: unknown, info: ErrorInfo) {
    console.error('Trang lỗi khi vẽ', error, info.componentStack);
  }

  override componentDidUpdate(previous: Props) {
    if (this.state.failed && previous.resetKey !== this.props.resetKey) this.setState({failed: false});
  }

  override render() {
    return this.state.failed ? <CrashState /> : this.props.children;
  }
}
