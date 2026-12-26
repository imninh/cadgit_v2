import type {SameShape} from './types';
import type {vi} from './vi';
import {common} from './en/common';
import {errors} from './en/errors';
import {header} from './en/header';
import {repo} from './en/repo';
import {history} from './en/history';
import {pulls} from './en/pulls';
import {settings} from './en/settings';
import {org} from './en/org';
import {account} from './en/account';

/** Từ điển tiếng Anh: cùng tập khóa với vi (typecheck bắt khóa thiếu hay thừa). */
export const en: SameShape<typeof vi> = {common, errors, header, repo, history, pulls, settings, org, account};
