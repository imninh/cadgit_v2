import {translate, type MessageKey} from '../i18n/LocaleContext';

/**
 * Mức quyền repo kiểu GitHub (thấp lên cao): Read < Triage < Write <
 * Maintain < Admin. Tên mức giữ nguyên ở cả hai ngôn ngữ; giải thích ngắn
 * lấy từ từ điển (getter, nên đọc lúc render là đúng ngôn ngữ đang chọn).
 */
export const PERMISSION_ORDER = ['read', 'triage', 'write', 'maintain', 'admin'] as const;

export type RepoPermission = (typeof PERMISSION_ORDER)[number];

interface Info {
  readonly label: string;
  readonly description: string;
}

function info(label: string, descriptionKey: MessageKey): Info {
  return {
    label,
    get description() {
      return translate(descriptionKey);
    },
  };
}

export const PERMISSION_INFO: Record<RepoPermission, Info> = {
  read: info('Read', 'settings.permissions.read'),
  triage: info('Triage', 'settings.permissions.triage'),
  write: info('Write', 'settings.permissions.write'),
  maintain: info('Maintain', 'settings.permissions.maintain'),
  admin: info('Admin', 'settings.permissions.admin'),
};

export type BasePermission = 'none' | 'read' | 'write' | 'admin';

export const BASE_PERMISSION_INFO: Record<BasePermission, Info> = {
  none: {
    get label() {
      return translate('settings.permissions.baseNoneLabel');
    },
    get description() {
      return translate('settings.permissions.baseNone');
    },
  },
  read: info('Read', 'settings.permissions.baseRead'),
  write: info('Write', 'settings.permissions.baseWrite'),
  admin: info('Admin', 'settings.permissions.baseAdmin'),
};

export type OrgRole = 'owner' | 'member';

export const ORG_ROLE_INFO: Record<OrgRole, Info> = {
  owner: info('Owner', 'settings.permissions.owner'),
  member: info('Member', 'settings.permissions.member'),
};

/** `have` có đạt ít nhất `need` không (không biết thì false). */
export function hasPermissionAtLeast(have: string | null | undefined, need: RepoPermission): boolean {
  if (have === null || have === undefined) return false;
  const haveIndex = (PERMISSION_ORDER as readonly string[]).indexOf(have.toLowerCase());
  const needIndex = (PERMISSION_ORDER as readonly string[]).indexOf(need);
  if (haveIndex < 0 || needIndex < 0) return false;
  return haveIndex >= needIndex;
}

/** Vai trò tổ chức có phải Owner không. */
export function isOrgOwner(role: string | null | undefined): boolean {
  return role === 'owner';
}
