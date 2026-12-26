import type {SameShape} from '../types';
import type {header as viHeader} from '../vi/header';

export const header: SameShape<typeof viHeader> = {
  documentTitle: 'cadgit — version control for AutoCAD drawings',
  home: 'cadgit (home)',
  search: {
    label: 'Jump to a repository',
    placeholder: 'Jump to a repository…',
    open: 'Search repositories',
    loading: 'Searching…',
    failed: 'Search is unavailable right now.',
    none: 'No repositories match “{query}”.',
  },
  signIn: 'Sign in',
  signUp: 'Sign up',
  create: 'Create new',
  newRepo: 'New repository',
  newOrg: 'New organization',
  userMenu: 'Menu for {login}',
  tokens: 'Tokens',
  siteAdmin: 'Site admin',
  signOut: 'Sign out',
  colorMode: {
    label: 'Color mode: {current}. Click to switch to {next}.',
    auto: 'system',
    day: 'light',
    night: 'dark',
  },
  language: {
    label: 'Language: {current}. Change language',
    menuTitle: 'Language',
  },
  notifications: {
    label: 'Notifications',
    unread: 'Notifications: {count} unread',
  },
  breadcrumb: 'Breadcrumb',
  footer: {
    terms: 'Terms of Service',
    privacy: 'Privacy Policy',
  },
  unverified: {
    title: 'Email not verified:',
    body: 'You cannot create repositories or organizations, or push commits, yet.',
    sent: 'Email sent — check your inbox.',
    sending: 'Sending…',
    resend: 'Resend email',
  },
  checkingSession: 'Checking your session…',
  notFound: {
    title: 'Page not found',
    hint: 'This path does not exist on cadgit.',
  },
};
