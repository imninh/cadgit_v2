namespace CadGit.AutoCAD.Mapping
{
    /// <summary>
    /// Lý do một khối chèn không ghi được thành object (spec/format.md §6.1). `CG_STATUS` gộp
    /// các mục có cùng chữ, nên chữ chỉ gồm tên khối và nguyên nhân, không có handle.
    /// </summary>
    public static class BlockUnsupported
    {
        public const string Nested = "có khối lồng bên trong";
        public const string Attributes = "có thuộc tính (attribute)";
        public const string Dynamic = "là khối động";
        public const string Anonymous = "là khối vô danh";
        public const string Xref = "là xref";
        public const string MInsert = "chèn theo lưới (MINSERT)";
        public const string Annotative = "là khối annotative";
        public const string Empty = "định nghĩa khối rỗng";
        public const string ZeroScale = "có tỉ lệ bằng 0";
        public const string BadName = "tên khối không hợp lệ hoặc có đuôi dành riêng $cg";
        public const string Transform = "phép đặt của khối khác công thức vị trí, góc, tỉ lệ";

        public static string Part(string type, string? reason) =>
            reason == null ? "có phần kiểu " + type + " chưa hỗ trợ" : "có phần " + type + " không ghi được: " + reason;

        public static MappingException Of(string blockName, string cause) =>
            new MappingException("khối \"" + blockName + "\": " + cause);
    }
}
