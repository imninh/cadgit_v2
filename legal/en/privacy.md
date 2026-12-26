# cadgit Privacy Policy

> Reference translation only. The Vietnamese version (`legal/privacy.md`) is the legally binding one.

> Written in the spirit of Decree 13/2023/ND-CP on personal data
> protection: we collect only the data needed to run the service, and say
> clearly where it is stored, how long it is kept and how it is deleted.
> Data controller: `<ten-phap-nhan>` · Contact: `<email-lien-he>`.

## 1. Data collected and purpose

| Data | Purpose | Table/column in the DB |
|---|---|---|
| Username, display name | Identification, commit authorship | `accounts.login`, `accounts.display_name` |
| Email (+ verification status) | Sign-in, sending verification/reset emails | `users.email`, `users.email_verified_at` |
| Password, **hashed** (scrypt) | Checking sign-in (the plain password is never stored) | `users.password_hash` |
| Sign-in session (**hash**) | Keeping you signed in | `sessions.token_hash` |
| Access token (**hash** + first few characters) | Plugin/CLI calling the API | `access_tokens.token_hash`, `.prefix`, `.name` |
| Verification/reset code (**hash**) | Email verification, forgotten password (single use, expires) | `email_tokens.token_hash`, `.email`, `.expires_at` |
| Google/GitHub link | Sign-in with an external account | `identities.provider`, `.subject`, `.email` |
| Terms version accepted | Proof of consent | `users.terms_version`, `.terms_accepted_at` |
| Site admin role, account lock, repository quota | Operation | `users.is_site_admin`, `.disabled_at`, `.repo_limit` |
| Repository content, commits, events | Version control functionality | `repos`, `commits`, `objects`, `events`, `ref_log` |
| IP address | Preventing failed sign-in and mass sign-up (rate limiting) | **Only in the server process memory, not stored in the DB**, lost on restart |

We do not collect location, contacts, or any data outside the list above.
The server log records only the request ID and technical errors, never
passwords or tokens.

## 2. Where it is stored

- The PostgreSQL/PostGIS database of the deploying party (public demo:
  `<mo-ta-ha-tang>`; self-hosted: your own machine).
- Verification/reset emails are sent through the configured SMTP service
  (development uses a local Mailpit; production: `<dich-vu-mail>`).
- The AutoCAD plugin stores the token encrypted with Windows DPAPI on your
  machine (`%APPDATA%\cadgit\credentials.dat`); the CLI stores the
  encrypted token in `~/.cadgit/config.json`.

## 3. Retention

- Active accounts: kept until you delete them.
- Self-deleting an account: sessions/tokens become invalid immediately;
  personal repositories are deleted; the username is released; old commits
  keep a tombstone (`deleted-<id>`) so that the history of shared
  repositories keeps its authors.
- One-time codes: expire after 24 hours (verification) / 1 hour (reset).

## 4. Your rights

View/edit your email, display name, password and external links in the
account settings (`/settings/*`); export data by clone/API; delete your
account as described in section 3. For complaints or data deletion
requests, write to `<email-lien-he>`.

## 5. Cookies

Only one sign-in session cookie (`HttpOnly`, `SameSite`). No advertising
cookies and no embedded third-party tracking.
