/**
 * Lỗi API theo `error.code` (spec/openapi.yaml, server/src). Cách chọn câu
 * ở `apiError.ts`: bản Việt hiện câu của server, bản Anh hiện câu theo mã.
 */
export const errors = {
  code: {
    network_error: 'Không nối được tới máy chủ. Hãy kiểm tra mạng rồi thử lại.',
    unknown_error: 'Máy chủ trả lỗi không rõ.',
    validation_failed: 'Dữ liệu gửi lên không hợp lệ.',
    conflict: 'Dữ liệu bị trùng hoặc xung đột với dữ liệu đã có.',
    not_found: 'Không tìm thấy.',
    invalid_token: 'Mã không đúng, đã dùng hoặc đã hết hạn.',
    unauthenticated: 'Cần đăng nhập, hoặc thông tin đăng nhập không đúng.',
    forbidden: 'Không đủ quyền cho thao tác này.',
    internal: 'Lỗi máy chủ.',
    internal_error: 'Lỗi máy chủ.',
    bad_object: 'Commit không tồn tại trong kho bản vẽ này.',
    unknown_commit: 'Commit không tồn tại trong kho bản vẽ này.',
    default_branch: 'Không thể xóa nhánh mặc định.',
    email_not_verified: 'Cần xác thực email trước khi thực hiện thao tác này.',
    merge_conflict: 'Pull request có xung đột, hãy pull về giải trong AutoCAD.',
    non_fast_forward: 'Không phải cập nhật tiến thẳng: nhánh đã bị người khác cập nhật.',
    payload_too_large: 'Dữ liệu gửi lên quá lớn.',
    protected_branch: 'Nhánh được bảo vệ: chỉ gộp pull request mới cập nhật được.',
    rate_limited: 'Quá nhiều lần thử. Hãy thử lại sau.',
    ref_exists: 'Tham chiếu đã tồn tại.',
    signup_closed: 'Máy chủ này không mở đăng ký công khai.',
    sole_org_owner: 'Bạn là Owner duy nhất của tổ chức, hãy chuyển quyền hoặc xóa tổ chức trước.',
    bad_request: 'Yêu cầu không hợp lệ.',
    diff_too_large: 'Quá nhiều thay đổi để vẽ trên một bản đồ.',
    too_many_objects: 'Quá nhiều object cho một lần tải.',
    georef_missing: 'Kho bản vẽ chưa khai báo vị trí địa lý.',
  },
  serverStatus: 'Máy chủ trả lỗi {status}.',
  generic: 'Có lỗi không xác định. Hãy thử lại.',
  missingOwner: 'Thiếu chủ sở hữu.',
  unknownCode: 'Máy chủ trả lỗi ({code}).',
  fieldGeneric: 'Giá trị không hợp lệ.',
};
