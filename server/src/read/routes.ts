/**
 * API đọc: nhánh, lịch sử commit, chi tiết commit, so sánh, lịch sử
 * object.
 *
 * Mọi route cần mức quyền **Read**; repo private mà người gọi không có quyền
 * Read trả `404` (không phải `403`).
 */

import { Router, type Response } from 'express';
import type { Pool } from 'pg';
import { z } from 'zod';

import { authenticate, authenticateOptional, type AuthenticatedRequest, type RouteOptions } from '../auth/middleware.js';
import { anonymousRateLimit } from '../auth/rateLimit.js';
import { ApiError } from '../http/errors.js';
import { parseOrThrow } from '../http/validate.js';
import { repoAccess, type RepoRequest } from '../permissions/middleware.js';
import type { MergeInfoReader } from '../pulls/mergeInfo.js';

import { listBranches } from './branches.js';
import { DEFAULT_CHANGES, MAX_CHANGES, assertDrawableDiff, pageOf, type ChangePageOptions } from './changePage.js';
import { userDashboard } from './dashboard.js';
import { diffGeoJson } from './diffGeo.js';
import { userFeed } from './feed.js';
import { features, parseBBox } from './features.js';
import { parseCrs } from './georef.js';
import { identify, parseIdentifyRequest } from './identify.js';
import { layers } from './layers.js';
import { mapInfo } from './mapInfo.js';
import { RENDERER_VERSION, THUMBNAIL_KEY, type RasterRequest, type RasterService } from './raster/service.js';
import { repoStats } from './stats.js';
import { DEFAULT_LIMIT, MAX_LIMIT, commitChangesForDiff, getCommitDetail, listCommits } from './commits.js';
import { compareRefs } from './compare.js';
import { objectHistory } from './history.js';
import { resolveRef, type ResolvedRef } from './resolveRef.js';
import { TILE_LIST_VERSION, tileObjects } from './tileIndex.js';
import { TILE_VERSION, buildTile, parseTileRequest, requireTileGeoref, tileEtag } from './tiles.js';

const commitsQuerySchema = z.object({
  ref: z.string().optional(),
  before: z.string().optional(),
  limit: z.coerce.number().int().min(1).max(MAX_LIMIT).optional(),
  oid: z.string().optional(),
  layer: z.string().optional(),
});

const historyQuerySchema = z.object({
  ref: z.string().optional(),
});

/** Trang thay đổi của `/commits/{hash}` và `/compare/{range}`. */
const changePageFields = {
  offset: z.coerce.number().int().min(0).default(0),
  limit: z.coerce.number().int().min(1).max(MAX_CHANGES).default(DEFAULT_CHANGES),
  layer: z.string().optional(),
};

const commitQuerySchema = z.object(changePageFields);

const compareQuerySchema = z.object({
  ...changePageFields,
  format: z.enum(['summary', 'geojson']).optional(),
  crs: z.string().optional(),
});

const featuresQuerySchema = z.object({
  ref: z.string().optional(),
  layers: z.string().optional(),
  bbox: z.string().optional(),
  crs: z.string().optional(),
});

const mapInfoQuerySchema = z.object({
  ref: z.string().optional(),
  crs: z.string().optional(),
});

/** `drop` bỏ hình nhỏ hơn một điểm ảnh, `point` đổi nó thành một điểm. */
const smallQuerySchema = z.object({ small: z.enum(['drop', 'point']).default('drop') });

/** Trang danh sách object của một ô ảnh. */
const tileObjectsQuerySchema = z.object({
  offset: z.coerce.number().int().min(0).default(0),
  limit: z.coerce.number().int().min(1).max(5000).default(1000),
});

const rasterQuerySchema = z.object({
  theme: z.enum(['light', 'dark']).default('light'),
});

const thumbnailQuerySchema = rasterQuerySchema.extend({ ref: z.string().optional() });

const diffQuerySchema = z.object({
  crs: z.string().optional(),
});

const feedQuerySchema = z.object({
  before: z.coerce.number().int().positive().optional(),
  limit: z.coerce.number().int().min(1).max(100).optional(),
  repo: z.string().optional(),
});

/**
 * Đặt header cache của một ô. Ref là hash thì nội dung bất biến; ref là nhánh thì
 * nhánh có thể đi tiếp, trình duyệt hỏi lại bằng ETag. Trả `true` khi đã trả 304.
 */
function sentNotModified(req: RepoRequest, res: Response, resolved: ResolvedRef, etag: string, maxAge: number): boolean {
  res.setHeader(
    'Cache-Control',
    resolved.refName === null ? `private, max-age=${maxAge}, immutable` : 'private, no-cache',
  );
  res.setHeader('ETag', etag);
  res.setHeader('Vary', 'Cookie, Authorization');
  const ifNoneMatch = req.headers['if-none-match'];
  if (typeof ifNoneMatch !== 'string' || !ifNoneMatch.split(',').map((tag) => tag.trim()).includes(etag)) return false;
  res.status(304).end();
  return true;
}

function sendPng(res: Response, image: Uint8Array | null): void {
  if (image === null) {
    res.status(204).end();
    return;
  }
  res.status(200).type('image/png').send(Buffer.from(image.buffer, image.byteOffset, image.byteLength));
}

/** Tạo router API đọc. */
export function readRoutes(
  pool: Pool,
  options: RouteOptions,
  raster: RasterService,
  mergeInfo: MergeInfoReader,
): Router {
  const router = Router();

  router.get(
    '/me/events',
    authenticate(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    async (req: AuthenticatedRequest, res: Response) => {
      const user = req.user;
      if (user === undefined) throw new ApiError(401, 'unauthenticated', 'Cần đăng nhập.');
      const query = parseOrThrow(feedQuerySchema, req.query);
      const items = await userFeed(pool, user.accountId, query.before, query.limit ?? 30, query.repo);
      res.json(items);
    },
  );

  router.get(
    '/me/dashboard',
    authenticate(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    async (req: AuthenticatedRequest, res: Response) => {
      const user = req.user;
      if (user === undefined) throw new ApiError(401, 'unauthenticated', 'Cần đăng nhập.');
      res.json(await userDashboard(pool, user.accountId, mergeInfo));
    },
  );

  router.get(
    '/repos/:owner/:repo/branches',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const branches = await listBranches(pool, repo.id, repo.defaultBranch);
      res.json(branches);
    },
  );

  router.get(
    '/repos/:owner/:repo/commits',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const query = parseOrThrow(commitsQuerySchema, req.query);
      const result = await listCommits(pool, repo.id, repo.defaultBranch, {
        ref: query.ref,
        before: query.before,
        limit: query.limit ?? DEFAULT_LIMIT,
        oid: query.oid,
        layer: query.layer,
      });
      res.json(result);
    },
  );

  router.get(
    '/repos/:owner/:repo/commits/:hash',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const hash = String(req.params.hash ?? '');
      const page: ChangePageOptions = parseOrThrow(commitQuerySchema, req.query);
      res.json(await getCommitDetail(pool, repo.id, hash, page));
    },
  );

  router.get(
    '/repos/:owner/:repo/compare/:range',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const query = parseOrThrow(compareQuerySchema, req.query);
      const range = String(req.params.range ?? '');
      const parts = range.split('...');
      if (parts.length !== 2 || parts[0] === undefined || parts[1] === undefined) {
        throw new ApiError(422, 'validation_failed', 'Khoảng phải có dạng `base...head`.', {
          fields: [{ path: 'range', message: 'Phải có dạng `base...head`.' }],
        });
      }
      const result = await compareRefs(pool, repo.id, repo.defaultBranch, parts[0], parts[1]);
      if (query.format === 'geojson') {
        const crs = parseCrs(query.crs);
        assertDrawableDiff(result.changes.length);
        const geo = await diffGeoJson(pool, repo.id, result.changes, {
          crs,
          georef: repo.georef,
        });
        res.json(geo);
        return;
      }
      res.json({ ...result, ...pageOf(result.changes, query) });
    },
  );

  router.get(
    '/repos/:owner/:repo/objects/:oid/history',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const query = parseOrThrow(historyQuerySchema, req.query);
      const oid = String(req.params.oid ?? '');
      const entries = await objectHistory(pool, repo.id, repo.defaultBranch, oid, query.ref);
      res.json(entries);
    },
  );


  router.get(
    '/repos/:owner/:repo/features',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const query = parseOrThrow(featuresQuerySchema, req.query);
      const crs = parseCrs(query.crs);
      const collection = await features(pool, repo.id, repo.defaultBranch, {
        ref: query.ref,
        layers:
          query.layers === undefined || query.layers.trim() === ''
            ? undefined
            : query.layers.split(',').map((key) => key.trim()).filter((key) => key !== ''),
        bbox: parseBBox(query.bbox),
        crs,
        georef: repo.georef,
      });
      res.json(collection);
    },
  );

  router.get(
    '/repos/:owner/:repo/tiles/:z/:x/:y',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const tileRequest = parseTileRequest(req.params, req.query);
      const smallAsPoint = parseOrThrow(smallQuerySchema, req.query).small === 'point';
      requireTileGeoref(repo.georef, tileRequest.crs);
      const resolved = await resolveRef(pool, repo.id, tileRequest.ref, repo.defaultBranch);
      const variant = smallAsPoint ? ['mvt', TILE_VERSION, 'small'] : ['mvt', TILE_VERSION];
      const etag = tileEtag(resolved.commit, tileRequest, repo.georef, variant);
      if (sentNotModified(req, res, resolved, etag, 86_400)) return;
      const tile = await buildTile(pool, repo.id, resolved, tileRequest, repo.georef, smallAsPoint);
      if (tile.body === null) {
        res.status(204).end();
        return;
      }
      res.status(200).type('application/vnd.mapbox-vector-tile').send(tile.body);
    },
  );

  router.get(
    '/repos/:owner/:repo/map-info',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const query = parseOrThrow(mapInfoQuerySchema, req.query);
      const crs = parseCrs(query.crs);
      const resolved = await resolveRef(pool, repo.id, query.ref, repo.defaultBranch);
      res.json(await mapInfo(pool, repo.id, resolved, crs, repo.georef));
    },
  );

  router.get(
    '/repos/:owner/:repo/raster/:z/:x/:y',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const request: RasterRequest = {
        ...parseTileRequest(req.params, req.query),
        theme: parseOrThrow(rasterQuerySchema, req.query).theme,
      };
      requireTileGeoref(repo.georef, request.crs);
      const resolved = await resolveRef(pool, repo.id, request.ref, repo.defaultBranch);
      const etag = tileEtag(resolved.commit, request, repo.georef, ['png', RENDERER_VERSION, request.theme]);
      if (sentNotModified(req, res, resolved, etag, 31_536_000)) return;
      const tile = await raster.tile(repo.id, resolved, request, repo.georef);
      res.setHeader('Cadgit-Object-Count', String(tile.objectCount));
      sendPng(res, tile.image);
    },
  );

  router.get(
    '/repos/:owner/:repo/raster/:z/:x/:y/objects',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const request = parseTileRequest(req.params, req.query);
      const { offset, limit } = parseOrThrow(tileObjectsQuerySchema, req.query);
      requireTileGeoref(repo.georef, request.crs);
      const resolved = await resolveRef(pool, repo.id, request.ref, repo.defaultBranch);
      const etag = tileEtag(resolved.commit, request, repo.georef, ['objects', TILE_LIST_VERSION, offset, limit]);
      if (sentNotModified(req, res, resolved, etag, 86_400)) return;
      res.json(await tileObjects(pool, repo.id, resolved, request, { offset, limit }, repo.georef));
    },
  );

  router.get(
    '/repos/:owner/:repo/thumbnail',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const { ref, theme } = parseOrThrow(thumbnailQuerySchema, req.query);
      const resolved = await resolveRef(pool, repo.id, ref, repo.defaultBranch);
      const etag = `"${resolved.commit}-thumbnail-${THUMBNAIL_KEY}-${theme}"`;
      if (sentNotModified(req, res, resolved, etag, 31_536_000)) return;
      sendPng(res, await raster.thumbnail(repo.id, resolved, theme));
    },
  );

  router.get(
    '/repos/:owner/:repo/identify',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const request = parseIdentifyRequest(req.query);
      const resolved = await resolveRef(pool, repo.id, request.ref, repo.defaultBranch);
      res.json(await identify(pool, repo.id, resolved, request, repo.georef));
    },
  );

  router.get(
    '/repos/:owner/:repo/layers',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const query = parseOrThrow(z.object({ ref: z.string().optional() }), req.query);
      const result = await layers(pool, repo.id, repo.defaultBranch, query.ref);
      res.json(result);
    },
  );

  router.get(
    '/repos/:owner/:repo/stats',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const query = parseOrThrow(z.object({ ref: z.string().optional() }), req.query);
      const result = await repoStats(pool, repo.id, repo.defaultBranch, query.ref);
      res.json(result);
    },
  );

  router.get(
    '/repos/:owner/:repo/commits/:hash/diff',
    authenticateOptional(pool),
    anonymousRateLimit(options.anonRateLimitPerMinute),
    repoAccess(pool, 'read'),
    async (req: RepoRequest, res: Response) => {
      const repo = req.repo;
      if (repo === undefined) throw new ApiError(404, 'not_found', 'Không tìm thấy kho bản vẽ.');
      const hash = String(req.params.hash ?? '');
      const query = parseOrThrow(diffQuerySchema, req.query);
      const crs = parseCrs(query.crs);
      const changes = await commitChangesForDiff(pool, repo.id, hash);
      const result = await diffGeoJson(pool, repo.id, changes, {
        crs,
        georef: repo.georef,
      });
      res.json(result);
    },
  );

  return router;
}
