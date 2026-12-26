/**
 * Đăng nhập bằng Google/GitHub.
 *
 * Luồng trình duyệt: `GET /auth/oauth/:provider/start` (302 tới nhà cung cấp
 * kèm PKCE) → `GET .../callback` (đổi code, liên kết hoặc tạo phiếu) →
 * người mới: `POST /auth/oauth/complete` (201 + cookie).
 */

import { Router, type Request, type Response } from 'express';
import { z } from 'zod';

import { createOAuthUser, findUserByEmail, findUserById } from '../accounts/repository.js';
import type { Config } from '../config.js';
import { ApiError } from '../http/errors.js';
import { parseOrThrow } from '../http/validate.js';
import { isValidLogin } from '../accounts/reserved.js';
import { createIdentity, findIdentity, listIdentities, parseProvider, removeIdentity } from './identities.js';
import {
  authorizeUrl,
  consumeOAuthState,
  consumeSignupTicket,
  createOAuthState,
  createSignupTicket,
  exchangeCode,
  fetchProviderProfile,
  OAUTH_STATE_TTL_MS,
  providerCredentials,
  sanitizeRedirect,
} from './oauth.js';

import { authenticate, readCookie, type AuthenticatedRequest } from './middleware.js';
import { createSession } from './sessions.js';
import { sessionCookie, toAccount } from './routes.js';

const completeBodySchema = z.object({
  ticket: z.string().min(1, 'Thiếu phiếu đăng ký.'),
  login: z.string().min(1, 'Thiếu tên đăng nhập.'),
  acceptTerms: z.boolean(),
  termsVersion: z.string().min(1, 'Thiếu phiên bản điều khoản.'),
});

/** Giữ `state` ở trình duyệt đã bấm đăng nhập, để không ai đưa được liên kết callback của mình cho người khác mở. */
const STATE_COOKIE = 'cadgit_oauth_state';

function stateCookie(state: string, secure: boolean): string {
  const maxAge = state === '' ? 0 : OAUTH_STATE_TTL_MS / 1000;
  const parts = [`${STATE_COOKIE}=${state}`, 'Path=/api/v1/auth/oauth', 'HttpOnly', 'SameSite=Lax', `Max-Age=${maxAge}`];
  if (secure) parts.push('Secure');
  return parts.join('; ');
}

/** Tạo router OAuth. */
export function oauthRoutes(pool: Parameters<typeof createSession>[0], config: Config, secureCookie: boolean): Router {
  const router = Router();

  router.get('/auth/oauth/:provider/start', (req: Request, res: Response) => {
    const provider = parseProvider(req.params.provider);
    if (provider === undefined) {
      throw new ApiError(404, 'not_found', 'Không hỗ trợ nhà cung cấp này.');
    }
    const credentials = providerCredentials(provider);
    if (credentials === undefined) {
      throw new ApiError(404, 'not_found', 'Nhà cung cấp chưa được cấu hình.');
    }
    const redirect = sanitizeRedirect(req.query.redirect);
    const { state, challenge } = createOAuthState(provider, redirect);
    const redirectUri = `${config.publicUrl.replace(/\/$/, '')}/api/v1/auth/oauth/${provider}/callback`;
    const scope = provider === 'google' ? 'openid email profile' : 'read:user user:email';
    res.setHeader('Set-Cookie', stateCookie(state, secureCookie));
    res.redirect(302, authorizeUrl(provider, credentials, redirectUri, scope, state, challenge));
  });

  router.get('/auth/oauth/:provider/callback', async (req: Request, res: Response) => {
    const provider = parseProvider(req.params.provider);
    if (provider === undefined) {
      throw new ApiError(404, 'not_found', 'Không hỗ trợ nhà cung cấp này.');
    }
    const credentials = providerCredentials(provider);
    if (credentials === undefined) {
      throw new ApiError(404, 'not_found', 'Nhà cung cấp chưa được cấu hình.');
    }
    const state = typeof req.query.state === 'string' ? req.query.state : '';
    // So cookie trước khi dùng `state`: người mở nhầm liên kết không làm hỏng phiên của người bấm đăng nhập.
    const stored = state !== '' && readCookie(req, STATE_COOKIE) === state ? consumeOAuthState(state) : undefined;
    if (stored === undefined || stored.provider !== provider) {
      throw new ApiError(400, 'invalid_token', 'Phiên đăng nhập không đúng, đã dùng hoặc hết hạn.');
    }
    const code = typeof req.query.code === 'string' ? req.query.code : '';
    if (code.length === 0) {
      throw new ApiError(400, 'invalid_token', 'Thiếu mã xác thực.');
    }
    const redirectUri = `${config.publicUrl.replace(/\/$/, '')}/api/v1/auth/oauth/${provider}/callback`;
    const accessToken = await exchangeCode(provider, credentials, redirectUri, code, stored.codeVerifier);
    const profile = await fetchProviderProfile(provider, accessToken);

    const linked = await findIdentity(pool, provider, profile.subject);
    if (linked !== undefined) {
      const session = await createSession(pool, linked.accountId);
      res
        .status(302)
        .setHeader('Set-Cookie', [
          sessionCookie(session.token, 7 * 24 * 60 * 60, secureCookie),
          stateCookie('', secureCookie),
        ])
        .setHeader('Location', stored.redirect)
        .end();
      return;
    }

    const existing = await findUserByEmail(pool, profile.email);
    if (existing !== undefined && existing.emailVerified) {
      await createIdentity(pool, { accountId: existing.id, provider, subject: profile.subject, email: profile.email });
      const session = await createSession(pool, existing.id);
      res
        .status(302)
        .setHeader('Set-Cookie', [
          sessionCookie(session.token, 7 * 24 * 60 * 60, secureCookie),
          stateCookie('', secureCookie),
        ])
        .setHeader('Location', stored.redirect)
        .end();
      return;
    }

    if (config.signupMode === 'closed') {
      throw new ApiError(403, 'signup_closed', 'Máy chủ không mở đăng ký công khai.');
    }
    res.setHeader('Set-Cookie', stateCookie('', secureCookie));
    const ticket = createSignupTicket({ provider, subject: profile.subject, email: profile.email, name: profile.name });
    res.redirect(302, `${config.publicUrl.replace(/\/$/, '')}/signup/oauth?ticket=${encodeURIComponent(ticket)}`);
  });

  router.post('/auth/oauth/complete', async (req: Request, res: Response) => {
    const body = parseOrThrow(completeBodySchema, req.body);
    const ticket = consumeSignupTicket(body.ticket);
    if (ticket === undefined) {
      throw new ApiError(400, 'invalid_token', 'Phiếu đăng ký không đúng, đã dùng hoặc hết hạn.');
    }
    if (config.signupMode === 'closed') {
      throw new ApiError(403, 'signup_closed', 'Máy chủ không mở đăng ký công khai.');
    }
    const login = body.login.trim();
    if (!isValidLogin(login)) {
      throw new ApiError(422, 'validation_failed', 'Tên đăng nhập không hợp lệ hoặc dành riêng.', {
        fields: [{ path: 'login', message: 'Tên đăng nhập không hợp lệ hoặc dành riêng.' }],
      });
    }
    if (body.acceptTerms !== true) {
      throw new ApiError(422, 'validation_failed', 'Phải đồng ý điều khoản sử dụng.', {
        fields: [{ path: 'acceptTerms', message: 'Phải đồng ý điều khoản sử dụng.' }],
      });
    }
    if (body.termsVersion !== config.termsVersion) {
      throw new ApiError(422, 'validation_failed', 'Phiên bản điều khoản đã cũ, hãy tải lại.', {
        fields: [{ path: 'termsVersion', message: 'Phiên bản điều khoản đã cũ.' }],
      });
    }
    const created = await createOAuthUser(pool, {
      login,
      email: ticket.email,
      termsVersion: config.termsVersion,
      provider: ticket.provider,
      subject: ticket.subject,
    });
    if ('taken' in created) {
      const message = {
        login: 'Tên đăng nhập đã tồn tại.',
        email: 'Email đã được dùng.',
        ticket: 'Tài khoản ngoài đã được liên kết.',
      }[created.taken];
      throw new ApiError(409, 'conflict', message, { field: created.taken });
    }
    const account = await findUserById(pool, created.id);
    if (account === undefined) throw new Error('khong doc duoc tai khoan vua tao');
    const session = await createSession(pool, created.id);
    res
      .status(201)
      .setHeader('Set-Cookie', sessionCookie(session.token, 7 * 24 * 60 * 60, secureCookie))
      .json(toAccount(account, false, true));
  });

  router.get('/me/identities', authenticate(pool), async (req: AuthenticatedRequest, res: Response) => {
    const user = req.user;
    if (user === undefined) throw new ApiError(401, 'unauthenticated', 'Cần đăng nhập.');
    const identities = await listIdentities(pool, user.accountId);
    res.json(
      identities.map((identity) => ({
        provider: identity.provider,
        email: identity.email,
        createdAt: identity.createdAt.toISOString(),
      })),
    );
  });

  router.delete('/me/identities/:provider', authenticate(pool), async (req: AuthenticatedRequest, res: Response) => {
    const user = req.user;
    if (user === undefined) throw new ApiError(401, 'unauthenticated', 'Cần đăng nhập.');
    const provider = parseProvider(req.params.provider);
    if (provider === undefined) throw new ApiError(404, 'not_found', 'Không hỗ trợ nhà cung cấp này.');
    const account = await findUserById(pool, user.accountId);
    if (account === undefined) throw new ApiError(401, 'unauthenticated', 'Cần đăng nhập.');
    const identities = await listIdentities(pool, user.accountId);
    const hasPassword = account.passwordHash !== null && account.passwordHash.length > 0;
    if (identities.length <= 1 && !hasPassword && identities.some((identity) => identity.provider === provider)) {
      throw new ApiError(422, 'validation_failed', 'Không thể gỡ cách đăng nhập duy nhất khi tài khoản chưa có mật khẩu.', {
        fields: [{ path: 'provider', message: 'Hãy đặt mật khẩu trước khi gỡ liên kết này.' }],
      });
    }
    const removed = await removeIdentity(pool, user.accountId, provider);
    if (!removed) throw new ApiError(404, 'not_found', 'Chưa liên kết nhà cung cấp này.');
    res.status(204).end();
  });

  return router;
}
