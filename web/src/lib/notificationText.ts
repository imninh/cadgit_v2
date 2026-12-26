import type {NotificationItem} from '../api/commentQueries';
import {translate} from '../i18n/LocaleContext';
import {buildRange} from './parseRange';

export interface NotificationView {
  /** Dòng chính (văn bản thuần). */
  title: string;
  /** Dòng phụ: đoạn trích hay lời nhắn commit, nếu có. */
  detail: string | null;
  /** Đường dẫn trong ứng dụng. */
  to: string;
}

function str(value: unknown): string | null {
  return typeof value === 'string' && value !== '' ? value : null;
}

interface LayerCounts {
  layer: string;
  added: number;
  modified: number;
  removed: number;
}

function num(value: unknown): number {
  return typeof value === 'number' ? value : 0;
}

function counts(value: unknown): {added: number; modified: number; removed: number} {
  const record = typeof value === 'object' && value !== null ? (value as Record<string, unknown>) : {};
  return {added: num(record.added), modified: num(record.modified), removed: num(record.removed)};
}

/** Đọc mảng `layers` của dữ liệu thông báo theo layer; phần tử hỏng bị bỏ qua. */
function layerList(value: unknown): LayerCounts[] {
  if (!Array.isArray(value)) return [];
  const out: LayerCounts[] = [];
  for (const entry of value) {
    if (typeof entry !== 'object' || entry === null) continue;
    const record = entry as Record<string, unknown>;
    if (typeof record.layer !== 'string') continue;
    out.push({layer: record.layer, ...counts(record)});
  }
  return out;
}

/** Link diff bản đồ của cả khoảng `from...to`, nếu thông báo có đủ hai đầu. */
function compareTo(repoPath: string, data: Record<string, unknown>): string | null {
  const from = str(data.from);
  const to = str(data.to);
  return from === null || to === null ? null : `${repoPath}/compare/${buildRange(from, to)}`;
}

/**
 * Chữ hiển thị cho một thông báo theo `kind`. Loại chưa biết rơi về một câu chung dẫn tới kho, không lỗi.
 */
export function describeNotification(item: NotificationItem): NotificationView {
  const repoPath = `/${item.repo.owner}/${item.repo.name}`;
  const actor = item.actor?.login ?? item.actor?.name ?? translate('pulls.notificationText.someone');
  const number = typeof item.data.number === 'number' ? item.data.number : null;
  const title = str(item.data.title);
  const pullTo = number === null ? `${repoPath}/pulls` : `${repoPath}/pull/${number}`;
  const pullLabel =
    number === null
      ? translate('pulls.notificationText.pullRequest')
      : translate('pulls.notificationText.pullRequestNumber', {number});

  switch (item.kind) {
    case 'push': {
      const branch = str(item.data.branch) ?? translate('pulls.notificationText.defaultBranch');
      const count = typeof item.data.commitCount === 'number' ? item.data.commitCount : null;
      const capped = item.data.commitCountCapped === true;
      const amount =
        count === null
          ? translate('pulls.notificationText.newCommits')
          : translate(capped ? 'pulls.notificationText.newCommitsCapped' : 'pulls.notificationText.newCommitsCount', {count});
      return {
        title: translate('pulls.notificationText.pushed', {actor, amount, branch}),
        detail: str(item.data.headMessage),
        to: `${repoPath}/commits/${encodeURIComponent(branch)}`,
      };
    }
    case 'pull_open':
      return {title: translate('pulls.notificationText.opened', {actor, pull: pullLabel}), detail: title, to: pullTo};
    case 'pull_merge':
      return {title: translate('pulls.notificationText.merged', {actor, pull: pullLabel}), detail: title, to: pullTo};
    case 'pull_comment':
      return {
        title:
          title === null
            ? translate('pulls.notificationText.commented', {actor, pull: pullLabel})
            : translate('pulls.notificationText.commentedWithTitle', {actor, pull: pullLabel, title}),
        detail: str(item.data.excerpt),
        to: pullTo,
      };
    case 'layer_watch': {
      const layers = layerList(item.data.layers);
      const names = layers.map(entry => entry.layer);
      const totals = counts(item.data.totals);
      return {
        title: translate('pulls.notificationText.layerWatch', {actor, count: names.length, names: names.join(', ')}),
        detail: `${translate('pulls.notificationText.layerWatchTotals', totals)}${
          layers.length > 1 ? ` (${layers.map(entry => `${entry.layer}: ${entry.added}/${entry.modified}/${entry.removed}`).join('; ')})` : ''
        }`,
        to: compareTo(repoPath, item.data) ?? repoPath,
      };
    }
    case 'layer_foreign': {
      const names = layerList(item.data.layers).map(entry => entry.layer);
      const editors = Array.isArray(item.data.editors)
        ? item.data.editors.filter((value): value is string => typeof value === 'string')
        : [];
      return {
        title: translate('pulls.notificationText.layerForeign', {
          editors: editors.length > 0 ? editors.join(', ') : actor,
          names: names.join(', '),
        }),
        detail: null,
        to: compareTo(repoPath, item.data) ?? repoPath,
      };
    }
    case 'impact_review': {
      const count = typeof item.data.count === 'number' ? item.data.count : 0;
      const to = str(item.data.to);
      const names = layerList(item.data.layers).map(entry => entry.layer);
      return {
        title: translate('pulls.notificationText.impactReview', {
          count,
          commit: to === null ? translate('pulls.notificationText.impactNewCommit') : to.slice(0, 7),
        }),
        detail: names.length > 0 ? translate('pulls.notificationText.impactLayers', {names: names.join(', ')}) : null,
        to: `${repoPath}`,
      };
    }
    default:
      return {
        title: translate('pulls.notificationText.generic', {repo: `${item.repo.owner}/${item.repo.name}`}),
        detail: null,
        to: repoPath,
      };
  }
}
