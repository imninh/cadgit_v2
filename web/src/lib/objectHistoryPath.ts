/** Đường dẫn trang lịch sử object, tính từ `ref` (nhánh hay commit); không có `ref` thì là nhánh mặc định. */
export function objectHistoryPath(owner: string, repo: string, oid: string, ref: string | undefined): string {
  return `/${owner}/${repo}/object/${oid}${ref === undefined ? '' : `?ref=${encodeURIComponent(ref)}`}`;
}
