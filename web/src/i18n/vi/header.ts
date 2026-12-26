/** Khung trang: đầu trang, chân trang, băng báo, trang pháp lý, 404. */
export const header = {
  documentTitle: 'cadgit — quản lý phiên bản cho bản vẽ AutoCAD',
  home: 'cadgit (trang chủ)',
  search: {
    label: 'Đi tới kho bản vẽ',
    placeholder: 'Đi tới kho bản vẽ…',
    open: 'Tìm kho bản vẽ',
    loading: 'Đang tìm…',
    failed: 'Không tìm được lúc này.',
    none: 'Không tìm thấy kho bản vẽ nào khớp “{query}”.',
  },
  signIn: 'Đăng nhập',
  signUp: 'Đăng ký',
  create: 'Tạo mới',
  newRepo: 'Kho bản vẽ mới',
  newOrg: 'Tổ chức mới',
  userMenu: 'Tài khoản của {login}',
  tokens: 'Token',
  siteAdmin: 'Quản trị trang',
  signOut: 'Đăng xuất',
  colorMode: {
    label: 'Chế độ màu: {current}. Bấm để chuyển sang {next}.',
    auto: 'theo hệ thống',
    day: 'sáng',
    night: 'tối',
  },
  language: {
    label: 'Ngôn ngữ: {current}. Đổi ngôn ngữ',
    menuTitle: 'Ngôn ngữ',
  },
  notifications: {
    label: 'Thông báo',
    unread: 'Thông báo: {count} chưa đọc',
  },
  breadcrumb: 'Đường dẫn',
  footer: {
    terms: 'Điều khoản dịch vụ',
    privacy: 'Chính sách quyền riêng tư',
  },
  unverified: {
    title: 'Email chưa xác thực:',
    body: 'Bạn chưa tạo kho bản vẽ/tổ chức và chưa đẩy commit được.',
    sent: 'Đã gửi email — hãy kiểm tra hộp thư.',
    sending: 'Đang gửi…',
    resend: 'Gửi lại email',
  },
  checkingSession: 'Đang kiểm tra phiên đăng nhập…',
  notFound: {
    title: 'Không tìm thấy trang',
    hint: 'Đường dẫn này không tồn tại trên cadgit.',
  },
};
