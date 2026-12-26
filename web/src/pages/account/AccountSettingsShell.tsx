import {Box, Heading} from '@primer/react';
import {Link, Outlet, useLocation} from 'react-router-dom';

import {Breadcrumb} from '../../components/Breadcrumb';
import {useT, type MessageKey} from '../../i18n';

const TABS: {to: string; label: MessageKey; match: string}[] = [
  {to: '/settings/profile', label: 'account.settings.tabs.profile', match: '/settings/profile'},
  {to: '/settings/emails', label: 'account.settings.tabs.emails', match: '/settings/emails'},
  {to: '/settings/security', label: 'account.settings.tabs.security', match: '/settings/security'},
  {to: '/settings/connections', label: 'account.settings.tabs.connections', match: '/settings/connections'},
  {to: '/settings/tokens', label: 'account.settings.tabs.tokens', match: '/settings/tokens'},
];

/**
 * Khung cài đặt tài khoản (kiểu sidebar của github.com, rút gọn thành hàng
 * tab trên di động): hồ sơ, email, mật khẩu, liên kết ngoài, tokens.
 */
export function AccountSettingsShell() {
  const location = useLocation();
  const t = useT();
  return (
    <Box>
      <Breadcrumb items={[{label: t('account.home'), to: '/'}, {label: t('account.settings.breadcrumb')}]} />
      <Heading as="h1" sx={{fontSize: 4, fontWeight: '600', mb: 3}}>
        {t('account.settings.title')}
      </Heading>
      <Box
        sx={{
          display: 'flex',
          flexDirection: ['column', 'column', 'row'],
          gap: 3,
          alignItems: 'flex-start',
        }}
      >
        <Box
          as="nav"
          aria-label={t('account.settings.title')}
          sx={{width: ['100%', '100%', '220px'], flexShrink: 0}}
        >
          <Box
            as="ul"
            sx={{listStyle: 'none', m: 0, p: 0, border: 1, borderColor: 'border.default', borderRadius: 2}}
          >
            {TABS.map(tab => {
              const current = location.pathname === tab.match;
              return (
                <Box
                  as="li"
                  key={tab.to}
                  sx={{
                    borderBottom: '1px solid var(--borderColor-default)',
                    '&:last-child': {borderBottom: 0},
                    bg: current ? 'accent.subtle' : undefined,
                  }}
                >
                  <Link
                    to={tab.to}
                    aria-current={current ? 'page' : undefined}
                    style={{
                      display: 'block',
                      padding: '8px 12px',
                      fontWeight: current ? 600 : 400,
                      textDecoration: 'none',
                    }}
                  >
                    {t(tab.label)}
                  </Link>
                </Box>
              );
            })}
          </Box>
        </Box>
        <Box sx={{flexGrow: 1, minWidth: 0, width: ['100%', '100%', 'auto']}}>
          <Outlet />
        </Box>
      </Box>
    </Box>
  );
}
