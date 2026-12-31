using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadGit.AutoCAD.Wt
{
    /// <summary>
    /// XData `oid` + tên tài nguyên gốc (app `CADGIT`).
    ///
    /// - Mọi ghi XData đều gọi `EnsureRegApp` trước (bẫy: thiếu
    ///   `RegAppTableRecord` thì AutoCAD ném).
    /// - Ghi đè khi gán `oid` mới (quy tắc COPY: entity trùng oid
    ///   không phải gốc sẽ nhận oid mới; tên tài nguyên gốc thì giữ).
    /// - Tên linetype/style gốc lưu cạnh `oid` để commit sau không thành
    ///   `modified` giả khi bản vẽ thiếu tài nguyên.
    /// </summary>
    public static class OidXData
    {
        public const string AppName = "CADGIT";
        private const string LinetypePrefix = "lt:";

        /// <summary>
        /// Mở (hoặc nâng lên) ghi kể cả khi layer của entity đang khóa: layer khóa chặn
        /// `ForWrite` và `UpgradeOpen` thường. Không đụng tới trạng thái khóa của layer.
        /// </summary>
        internal static DBObject OpenForWrite(Transaction tr, ObjectId id) =>
            tr.GetObject(id, OpenMode.ForWrite, false, true);

        public static void EnsureRegApp(Database db, Transaction tr)
        {
            var tableId = db.RegAppTableId;
            var table = (RegAppTable)tr.GetObject(tableId, OpenMode.ForRead);
            if (table.Has(AppName)) return;
            table.UpgradeOpen();
            var record = new RegAppTableRecord { Name = AppName };
            table.Add(record);
            tr.AddNewlyCreatedDBObject(record, true);
        }

        /// <summary>Đọc `oid` (null khi chưa có). Không ném khi thiếu XData.</summary>
        public static string? ReadOid(Entity entity, Transaction tr)
        {
            var values = ReadAppValues(entity);
            if (values == null) return null;
            foreach (var item in values)
            {
                if (item.TypeCode == (int)DxfCode.ExtendedDataAsciiString && item.Value is string s &&
                    IsOid(s))
                    return s;
            }
            return null;
        }

        /// <summary>
        /// Ghi `oid` mới, giữ tên linetype/text style gốc đã lưu: bản COPY của entity đang dùng
        /// tài nguyên thay thế cũng mang tên gốc đó, mất đi thì commit ghi sai tên.
        /// </summary>
        public static void WriteOid(Entity entity, Transaction tr, string oid)
        {
            var (linetype, style) = ReadResourceNames(entity, tr);
            WriteOidWithResources(entity, tr, oid, linetype, style);
        }

        /// <summary>Tên linetype gốc của layer khi bản vẽ thiếu linetype đó (null khi không có).</summary>
        public static string? ReadLayerLinetype(LayerTableRecord layer)
        {
            foreach (string s in LayerStrings(layer))
            {
                if (s.StartsWith(LinetypePrefix, StringComparison.Ordinal)) return s.Substring(LinetypePrefix.Length);
            }
            return null;
        }

        /// <summary>
        /// Lưu (hoặc xóa, khi null) tên linetype gốc của layer; `layer` đang mở ghi. Giữ các chuỗi
        /// khác của app `CADGIT`: layer 0 của tệp DXF mang điểm đồng bộ ở đó.
        /// </summary>
        public static void WriteLayerLinetype(LayerTableRecord layer, Transaction tr, string? linetype)
        {
            if (ReadLayerLinetype(layer) == linetype) return;
            EnsureRegApp(layer.Database, tr);
            var buffer = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName));
            foreach (string s in LayerStrings(layer))
            {
                if (!s.StartsWith(LinetypePrefix, StringComparison.Ordinal))
                    buffer.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, s));
            }
            if (linetype != null)
                buffer.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, LinetypePrefix + linetype));
            layer.XData = buffer;
        }

        private static List<string> LayerStrings(LayerTableRecord layer)
        {
            var result = new List<string>();
            foreach (var item in ReadAppValues(layer) ?? new TypedValue[0])
            {
                if (item.TypeCode == (int)DxfCode.ExtendedDataAsciiString && item.Value is string s) result.Add(s);
            }
            return result;
        }

        public static void ClearOid(Entity entity, Transaction tr)
        {
            EnsureRegApp(entity.Database, tr);
            OpenForWrite(tr, entity.ObjectId);
            entity.XData = null;
        }

        /// <summary>Đọc tên linetype/style gốc đã lưu (null khi không có).</summary>
        public static (string? Linetype, string? Style) ReadResourceNames(Entity entity, Transaction tr)
        {
            string? linetype = null;
            string? style = null;
            var values = ReadAppValues(entity);
            if (values == null) return (null, null);
            foreach (var item in values)
            {
                if (item.TypeCode == (int)DxfCode.ExtendedDataAsciiString && item.Value is string s)
                {
                    if (s.StartsWith(LinetypePrefix, StringComparison.Ordinal)) linetype = s.Substring(LinetypePrefix.Length);
                    else if (s.StartsWith("st:", StringComparison.Ordinal)) style = s.Substring(3);
                }
            }
            return (linetype, style);
        }

        /// <summary>Ghi oid kèm tên gốc (giữ nguyên oid cũ khi trùng).</summary>
        public static void WriteOidWithResources(Entity entity, Transaction tr, string oid, string? linetype, string? style)
        {
            if (!IsOid(oid)) throw new ArgumentException("invalid oid", nameof(oid));
            Write(entity, tr, oid, linetype, style);
        }

        /// <summary>Ghi tên gốc cho một phần trong định nghĩa khối: phần không phải object nên không có oid.</summary>
        internal static void WriteResourceNames(Entity part, Transaction tr, string? linetype, string? style) =>
            Write(part, tr, null, linetype, style);

        private static void Write(Entity entity, Transaction tr, string? oid, string? linetype, string? style)
        {
            EnsureRegApp(entity.Database, tr);
            var buffer = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName));
            if (oid != null) buffer.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, oid));
            if (!string.IsNullOrEmpty(linetype))
                buffer.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, LinetypePrefix + linetype));
            if (!string.IsNullOrEmpty(style))
                buffer.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, "st:" + style));
            OpenForWrite(tr, entity.ObjectId);
            entity.XData = buffer;
        }

        /// <summary>Làm sạch khóa DBDictionary (ký tự cấm của AutoCAD).</summary>
        public static string SanitizeKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return "UNKNOWN";
            char[] bad = { '<', '>', '/', '\\', '"', ':', ';', '?', '*', '|', ',', '=' };
            var chars = key.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(bad, chars[i]) >= 0) chars[i] = '_';
            }
            var result = new string(chars);
            return result.Length == 0 ? "UNKNOWN" : result;
        }

        private static TypedValue[]? ReadAppValues(DBObject owner)
        {
            ResultBuffer buffer;
            try
            {
                buffer = owner.GetXDataForApplication(AppName);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                return null;
            }
            if (buffer == null) return null;
            using (buffer)
            {
                return buffer.AsArray();
            }
        }

        private static bool IsOid(string s)
        {
            if (s.Length != 36) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (i == 8 || i == 13 || i == 18 || i == 23)
                {
                    if (c != '-') return false;
                }
                else if (!hex) return false;
            }
            // UUID v4: ký tự 14 là '4', ký tự 19 thuộc 8/9/a/b.
            return s[14] == '4' && (s[19] == '8' || s[19] == '9' || s[19] == 'a' || s[19] == 'b');
        }
    }
}
