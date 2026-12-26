import type {Locale} from './types';

/**
 * Câu lỗi theo từng trường (`details.fields[].message`) do máy chủ trả bằng
 * tiếng Việt, và bản English tương ứng. Khóa là đúng câu trong mã nguồn
 * máy chủ (xem `server/error-codes.json`); `${...}` là tham số động, giữ lại
 * phần khung. Test `fieldErrors.test.ts` bắt khi máy chủ thêm câu mà bảng này
 * chưa có.
 */
const FIELD_MESSAGES: Record<string, string> = {
  'Bình luận không được để trống.': 'The comment cannot be empty.',
  'Bình luận quá dài.': 'The comment is too long.',
  'Chưa là thành viên của tổ chức.': 'Not a member of the organization.',
  'Chỉ merge được PR đang mở.': 'Only an open pull request can be merged.',
  'Chỉ nhận `model` hoặc `EPSG:4326`.': 'Only `model` or `EPSG:4326` is accepted.',
  'Cần `ids` hoặc `all: true`.': 'Either `ids` or `all: true` is required.',
  'Cần email chính đã xác thực.': 'A verified primary email is required.',
  'Cần email đã xác thực.': 'A verified email is required.',
  'Cần hệ tọa độ phẳng (mét), ví dụ VN-2000 hoặc UTM.': 'A projected coordinate system in meters is required, for example VN-2000 or UTM.',
  'Cần hệ tọa độ phẳng dùng mét, ví dụ VN-2000 hoặc UTM.': 'A projected coordinate system in meters is required, for example VN-2000 or UTM.',
  'Cần ít nhất một chủ.': 'At least one owner is required.',
  'Dấu * chỉ được đứng cuối mẫu, và chỉ một lần.': 'The * can only appear once, at the end of the pattern.',
  'EPSG phải dương.': 'EPSG must be positive.',
  'EPSG phải là số nguyên.': 'EPSG must be an integer.',
  'Góc xoay phải là số hữu hạn.': 'The rotation angle must be a finite number.',
  'Góc xoay phải trong [-360; 360].': 'The rotation angle must be within [-360; 360].',
  'Gốc X phải là số hữu hạn.': 'Origin X must be a finite number.',
  'Gốc Y phải là số hữu hạn.': 'Origin Y must be a finite number.',
  'Hai nhánh phải có nội dung khác nhau.': 'The two branches must have different content.',
  'Hai nhánh phải khác nhau.': 'The two branches must be different.',
  'Hãy đặt mật khẩu trước khi gỡ liên kết này.': 'Set a password before unlinking this connection.',
  'Khoảng cách không được âm.': 'The distance cannot be negative.',
  'Khoảng cách phải là số.': 'The distance must be a number.',
  'Khoảng cách quá lớn.': 'The distance is too large.',
  'Không có người dùng ${owner.login}.': 'There is no user "{1}".',
  'Không có team ${owner.slug} trong tổ chức.': 'There is no team "{1}" in the organization.',
  'Không thuộc lịch sử của ref.': 'Not part of the history of the ref.',
  'Không tạo được slug từ tên này.': 'A slug cannot be created from this name.',
  'Kinh độ phải trong [-180; 180].': 'Longitude must be within [-180; 180].',
  'Mail xác thực đã được gửi tới địa chỉ mới. Email cũ vẫn dùng tới khi xác thực xong.': 'A verification email was sent to the new address. The old email stays in use until it is verified.',
  'Mã EPSG không có trong spatial_ref_sys.': 'The EPSG code is not in spatial_ref_sys.',
  'Mã EPSG không hợp lệ.': 'The EPSG code is invalid.',
  'Mã băm không đúng định dạng.': 'The hash has an invalid format.',
  'Mô tả quá dài.': 'The description is too long.',
  'Mẫu chỉ được có một dấu * và phải ở cuối.': 'The pattern can have only one * and it must be at the end.',
  'Mẫu layer có ký tự không hợp lệ.': 'The label pattern contains invalid characters.',
  'Mẫu layer quá dài.': 'The label pattern is too long.',
  'Mẫu nhánh chứa ký tự không hợp lệ.': 'The branch pattern contains invalid characters.',
  'Mẫu nhánh không hợp lệ.': 'The branch pattern is invalid.',
  'Mẫu nhánh phải dài từ 1 đến 100 ký tự.': 'The branch pattern must be 1 to 100 characters long.',
  'Mật khẩu không quá ${MAX_LENGTH} ký tự.': 'The password cannot be longer than {1} characters.',
  'Mật khẩu không được trùng email.': 'The password cannot be the same as the email.',
  'Mật khẩu không được trùng tên đăng nhập.': 'The password cannot be the same as the username.',
  'Mật khẩu phải có ít nhất ${MIN_LENGTH} ký tự.': 'The password must be at least {1} characters.',
  'Mật khẩu phải có ít nhất ${MIN_PASSWORD_LENGTH} ký tự.': 'The password must be at least {1} characters.',
  'Mật khẩu quá phổ biến, hãy chọn mật khẩu khác.': 'This password is too common. Choose a different one.',
  'Người dùng chưa có tài khoản.': 'This user has no account.',
  'Nhánh không có trong kho bản vẽ.': 'There is no such branch in this repository.',
  'Nếu email tồn tại, mail đặt lại mật khẩu đã được gửi.': 'If the email exists, a password reset email has been sent.',
  'PR đã merge.': 'The pull request is already merged.',
  'Phiên bản điều khoản đã cũ, hãy tải lại trang.': 'The terms version is out of date. Reload the page.',
  'Phiên bản điều khoản đã cũ.': 'The terms version is out of date.',
  'Phải còn ít nhất một site admin.': 'At least one site admin must remain.',
  'Phải có commit.': 'A commit is required.',
  'Phải có dạng `base...head`.': 'Must have the form `base...head`.',
  'Phải có dạng minX,minY,maxX,maxY.': 'Must have the form minX,minY,maxX,maxY.',
  'Phải gồm 4 số.': 'Must be 4 numbers.',
  'Phải trùng owner/repo.': 'Must match owner/repo.',
  'Phải trùng tên tổ chức.': 'Must match the organization name.',
  'Phải trùng tên đăng nhập của bạn.': 'Must match your username.',
  'Phải đồng ý điều khoản sử dụng.': 'You must accept the terms of use.',
  'Quá nhiều chủ.': 'Too many owners.',
  'Quá nhiều layer.': 'Too many labels.',
  'Quá nhiều mã băm trong một lần kiểm tra.': 'Too many hashes in one check.',
  'Team và kho bản vẽ khác tổ chức.': 'The team and the repository belong to different organizations.',
  'Thiếu email.': 'Email is required.',
  'Thiếu mã xác thực.': 'The verification code is required.',
  'Thiếu mã đặt lại.': 'The reset code is required.',
  'Thiếu mẫu layer.': 'The label pattern is required.',
  'Thiếu mật khẩu.': 'Password is required.',
  'Thiếu nhánh nguồn.': 'The source branch is required.',
  'Thiếu nhánh đích.': 'The target branch is required.',
  'Thiếu phiên bản điều khoản.': 'The terms version is required.',
  'Thiếu phiếu đăng ký.': 'The sign-up ticket is required.',
  'Thiếu tiêu đề.': 'A title is required.',
  'Thiếu tên kho bản vẽ.': 'The repository name is required.',
  'Thiếu tên team.': 'The team name is required.',
  'Thiếu tên token.': 'The token name is required.',
  'Thiếu tên tổ chức.': 'The organization name is required.',
  'Thiếu tên đăng nhập xác nhận.': 'Confirm your username.',
  'Thiếu tên đăng nhập.': 'Username is required.',
  'Tiêu đề quá dài.': 'The title is too long.',
  'Tài khoản chưa có email.': 'The account has no email address.',
  'Tài khoản đã được xóa.': 'The account has been deleted.',
  'Tên hiển thị quá dài.': 'The display name is too long.',
  'Tên kho bản vẽ không hợp lệ.': 'The repository name is invalid.',
  'Tên nhánh chứa ký tự không hợp lệ.': 'The branch name contains invalid characters.',
  'Tên nhánh không hợp lệ.': 'The branch name is invalid.',
  'Tên ref không hợp lệ.': 'The ref name is invalid.',
  'Tên team quá dài.': 'The team name is too long.',
  'Tên token quá dài.': 'The token name is too long.',
  'Tên tổ chức không hợp lệ hoặc dành riêng.': 'The organization name is invalid or reserved.',
  'Tên đăng nhập không hợp lệ hoặc dành riêng.': 'The username is invalid or reserved.',
  'Tên đăng nhập không hợp lệ.': 'The username is invalid.',
  'Tỉ lệ phải > 0.': 'The scale must be greater than 0.',
  'Tỉ lệ phải là số hữu hạn.': 'The scale must be a finite number.',
  'Tối đa ${MAX_SUBSCRIPTIONS_PER_REPO} mẫu.': 'At most {1} patterns.',
  'Vĩ độ phải trong [-90; 90].': 'Latitude must be within [-90; 90].',
  '`crs` chỉ nhận `model` hoặc `EPSG:3857`.': '`crs` only accepts `model` or `EPSG:3857`.',
  'minX phải <= maxX và minY phải <= maxY.': 'minX must be <= maxX and minY must be <= maxY.',
  'oid không đúng định dạng.': 'The oid has an invalid format.',
  'x phải là số nguyên.': 'x must be an integer.',
  'x phải trong [${low}; ${limit - 1}].': 'x must be within [{1}; {2}].',
  'y phải là số nguyên.': 'y must be an integer.',
  'y phải trong [${low}; ${limit - 1}].': 'y must be within [{1}; {2}].',
  'z phải là số nguyên không âm.': 'z must be a non-negative integer.',
  'z phải trong [0; 24].': 'z must be within [0; 24].',
  'Đơn vị bản vẽ không hợp lệ.': 'The drawing unit is invalid.',
  'Đơn vị bản vẽ không đổi được.': 'The drawing unit cannot be changed.',
  'Địa chỉ email không hợp lệ.': 'The email address is invalid.',
};

/**
 * Chữ của máy chủ (chỉ trả tiếng Việt) còn lẫn vài từ tiếng Anh; ở bản Việt
 * của web thì đổi sang cách gọi chốt ở D54. Không đụng vào đoạn trong dấu
 * huyền (`...`) và dạng `team:`/`owner/repo`.
 */
const VI_WORDING: Array<[RegExp, string]> = [
  [/\bsite admin\b/g, 'quản trị trang'],
  [/\bPR\b/g, 'pull request'],
  [/\bmerge\b/g, 'gộp'],
  [/\bMerge\b/g, 'Gộp'],
  [/\bteam\b(?!:)/g, 'nhóm'],
  [/\bTeam\b(?!:)/g, 'Nhóm'],
  [/\bref\b/g, 'tham chiếu'],
  [/\bslug\b/g, 'mã rút gọn'],
  [/\bmail\b/g, 'email'],
  [/\bMail\b/g, 'Email'],
  [/\bhash\b/g, 'mã băm'],
  [/\bbranch\b/g, 'nhánh'],
  [/\blayer\b/g, 'label'],
  [/\bLayer\b/g, 'Label'],
];

export function viWording(message: string): string {
  return message
    .split(/(`[^`]*`)/)
    .map(part => (part.startsWith('`') ? part : VI_WORDING.reduce((text, [pattern, to]) => text.replace(pattern, to), part)))
    .join('');
}

/** Có ký tự Latin mở rộng (chữ có dấu): coi là câu tiếng Việt. */
export function hasDiacritics(text: string): boolean {
  return /[\u00C0-\u1EF9]/.test(text);
}

interface Template {
  pattern: RegExp;
  english: string;
}

function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

const TEMPLATES: Template[] = Object.keys(FIELD_MESSAGES)
  .filter(key => key.includes('${'))
  .map(key => ({
    pattern: new RegExp(`^${key.split(/\$\{[^}]*\}/).map(escapeRegExp).join('(.+?)')}$`),
    english: FIELD_MESSAGES[key] as string,
  }));

/** Mọi khóa của bảng, để test so với `server/error-codes.json`. */
export const FIELD_MESSAGE_KEYS: readonly string[] = Object.keys(FIELD_MESSAGES);

/**
 * Câu lỗi theo trường để hiện cho người dùng. Bản Việt giữ câu của máy chủ.
 * Bản English: tra bảng (có phần khung + tham số); câu không có dấu (câu mặc
 * định của zod, đã là tiếng Anh) giữ nguyên; còn lại dùng `generic`, không bao
 * giờ hiện chữ Việt.
 */
export function fieldErrorText(message: string, generic: string, locale: Locale): string {
  if (locale === 'vi') return viWording(message);
  const exact = FIELD_MESSAGES[message];
  if (exact !== undefined) return exact;
  for (const template of TEMPLATES) {
    const match = template.pattern.exec(message);
    if (match !== null) {
      return template.english.replace(/\{(\d+)\}/g, (_, index: string) => match[Number(index)] ?? '');
    }
  }
  return hasDiacritics(message) ? generic : message;
}
