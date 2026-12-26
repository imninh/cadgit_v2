import type {FeedEvent} from '../api/client';
import {translate} from '../i18n/LocaleContext';
import {shortBranchName} from './modelProjection';

/** Một đoạn trong câu sự kiện: chữ trơn hoặc liên kết. */
export interface FeedSegment {
  readonly text: string;
  readonly to?: string;
  /** Tên người làm, đứng đầu câu. */
  readonly actor?: true;
}

function shorten(hash: string): string {
  return hash.length > 8 ? hash.slice(0, 8) : hash;
}

/**
 * Dựng câu sự kiện kiểu GitHub bằng tiếng Việt, dùng chung cho dashboard
 * và trang Activity.
 *
 * - push: "X đã push lên `head` trong `owner/repo`" (+ liên kết so sánh
 *   `cũ...mới` khi có; số commit và lời nhắn do P6-12 bổ sung từ `data`).
 * - tạo/xóa nhánh: "X đã tạo/xóa nhánh `nhánh` trong `owner/repo`".
 * - Mở/gộp pull request: "X đã mở pull request `#2 tên` trong `owner/repo`".
 * - Loại khác: câu chung "X đã <loại> trong `owner/repo`" (không bịa chi tiết).
 */
export function feedSegments(event: {
  readonly type: string;
  readonly actor?: { readonly login?: string | null; readonly name?: string } | null;
  readonly ref?: string | null;
  readonly data?: Record<string, unknown> | null;
  readonly repo: { readonly owner: string; readonly name: string; readonly fullName?: string };
}): FeedSegment[] {
  const who: FeedSegment = {
    text: event.actor?.login ?? event.actor?.name ?? translate('history.feed.system'),
    actor: true,
  };
  const repoTo = `/${event.repo.owner}/${event.repo.name}`;
  const repoName = `${event.repo.owner}/${event.repo.name}`;
  const branch = shortBranchName(event.ref ?? '');

  if (event.type === 'push') {
    const data = event.data ?? {};
    const count = typeof data.commitCount === 'number' ? data.commitCount : null;
    const capped = data.commitCountCapped === true;
    const headMessage = typeof data.headMessage === 'string' && data.headMessage !== '' ? data.headMessage : null;
    const segments: FeedSegment[] = [who, {text: translate('history.feed.pushed')}];
    if (count !== null) {
      segments.push({text: translate('history.feed.commitCount', {count, plus: capped ? '+' : ''})});
    }
    segments.push({text: translate('history.feed.to')});
    segments.push({text: branch === '' ? translate('history.feed.branchFallback') : branch, to: `${repoTo}/commits/${encodeURIComponent(branch)}`});
    segments.push({text: translate('history.feed.in')});
    segments.push({text: repoName, to: repoTo});
    const oldHash = data.old;
    const newHash = data.new;
    if (typeof oldHash === 'string' && typeof newHash === 'string' && oldHash !== '' && newHash !== '' && oldHash !== newHash) {
      segments.push({text: ' ('});
      segments.push({
        text: `${shorten(oldHash)}...${shorten(newHash)}`,
        to: `${repoTo}/compare/${encodeURIComponent(oldHash)}...${encodeURIComponent(newHash)}`,
      });
      segments.push({text: ')'});
    }
    if (headMessage !== null && typeof newHash === 'string' && newHash !== '') {
      segments.push({text: ': '});
      segments.push({text: headMessage, to: `${repoTo}/commit/${encodeURIComponent(newHash)}`});
    }
    return segments;
  }

  if (event.type === 'branch_create' || event.type === 'branch_delete') {
    const lead =
      event.type === 'branch_create'
        ? translate('history.feed.branchCreated')
        : translate('history.feed.branchDeleted');
    return [
      who,
      {text: lead},
      {text: branch, to: `${repoTo}/branches`},
      {text: translate('history.feed.in')},
      {text: repoName, to: repoTo},
    ];
  }

  if (event.type === 'permission_change') {
    const data = event.data ?? {};
    const permission = typeof data.permission === 'string' ? data.permission : null;
    const target = typeof data.target === 'string' ? data.target : null;
    const team = typeof data.team === 'string' ? data.team : null;
    if (permission !== null && (target !== null || team !== null)) {
      return [
        who,
        {text: translate('history.feed.granted')},
        {text: permission},
        {
          text:
            target !== null
              ? translate('history.feed.toUser', {target})
              : translate('history.feed.toTeam', {team: team as string}),
        },
        {text: translate('history.feed.in')},
        {text: repoName, to: repoTo},
      ];
    }
  }

  if (event.type === 'pull_open' || event.type === 'pull_merge') {
    const {number, title} = event.data ?? {};
    if (typeof number === 'number') {
      return [
        who,
        {text: translate(event.type === 'pull_open' ? 'history.feed.pullOpened' : 'history.feed.pullMerged')},
        {text: typeof title === 'string' ? `#${number} ${title}` : `#${number}`, to: `${repoTo}/pull/${number}`},
        {text: translate('history.feed.in')},
        {text: repoName, to: repoTo},
      ];
    }
  }

  if (event.type === 'repo_update') {
    return [who, {text: translate('history.feed.repoUpdated')}, {text: repoName, to: repoTo}];
  }

  return [who, {text: translate('history.feed.generic', {type: event.type})}, {text: repoName, to: repoTo}];
}

/** Câu chữ trơn (để test không cần render). */
export function feedText(event: Parameters<typeof feedSegments>[0]): string {
  return feedSegments(event)
    .map(segment => segment.text)
    .join('');
}

export type FeedEventLike = FeedEvent & {repo: {owner: string; name: string; fullName: string}};
