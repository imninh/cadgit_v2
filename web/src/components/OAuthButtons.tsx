import {MarkGithubIcon} from '@primer/octicons-react';
import {Box, Button, Link} from '@primer/react';
import {Link as RouterLink} from 'react-router-dom';

import {useT} from '../i18n';

/**
 * Nút đăng nhập OAuth (chỉ hiện nhà cung cấp có trong `/auth/config`).
 * Dùng biểu tượng + câu chữ chuẩn của từng nhà cung cấp cho nút đăng nhập
 * (cho phép theo Bẫy P6-08; không dùng trang trí chỗ khác).
 */
export function OAuthButtons({providers}: {providers: string[]}) {
  const t = useT();
  if (providers.length === 0) return null;
  return (
    <Box>
      {providers.includes('google') ? (
        <Button
          as="a"
          href="/api/v1/auth/oauth/google/start"
          leadingVisual={() => (
            <Box
              as="span"
              aria-hidden="true"
              sx={{fontWeight: 'bold', fontSize: 2, lineHeight: 1}}
            >
              G
            </Box>
          )}
          block
          sx={{mb: 2}}
        >
          {t('account.oauth.google')}
        </Button>
      ) : null}
      {providers.includes('github') ? (
        <Button
          as="a"
          href="/api/v1/auth/oauth/github/start"
          leadingVisual={MarkGithubIcon}
          block
          sx={{mb: 2}}
        >
          {t('account.oauth.github')}
        </Button>
      ) : null}
    </Box>
  );
}

/** Liên kết điều khoản (văn bản thật từ P8-04). */
export function TermsLinks() {
  const t = useT();
  return (
    <>
      <Link as={RouterLink} to="/terms">
        {t('account.terms.terms')}
      </Link>
      {t('account.terms.and')}
      <Link as={RouterLink} to="/privacy">
        {t('account.terms.privacy')}
      </Link>
    </>
  );
}
