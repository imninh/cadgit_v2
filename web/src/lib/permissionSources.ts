import {translate, type MessageKey} from '../i18n/LocaleContext';

/** Khóa từ điển cho nguồn quyền (`GET …/permission`). */
const SOURCE_KEYS: Record<string, MessageKey> = {
  owner: 'settings.sources.owner',
  'org-owner': 'settings.sources.orgOwner',
  'site-admin': 'settings.sources.siteAdmin',
  'org-base': 'settings.sources.orgBase',
  team: 'settings.sources.team',
  collaborator: 'settings.sources.collaborator',
  public: 'settings.sources.public',
};

/** Diễn giải danh sách nguồn quyền thành chuỗi đọc được (nguồn lạ giữ nguyên mã). */
export function describeSources(sources: string[]): string {
  if (sources.length === 0) return translate('settings.sources.unknown');
  return sources
    .map(source => {
      const key = SOURCE_KEYS[source];
      return key === undefined ? source : translate(key);
    })
    .join(', ');
}
