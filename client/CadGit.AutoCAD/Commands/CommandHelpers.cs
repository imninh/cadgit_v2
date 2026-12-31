using System;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>Dùng chung cho các lệnh: đường dẫn kho, QSAVE, zoom.</summary>
    public static class CommandHelpers
    {
        /// <summary>Đường dẫn kho `.cadgit` của bản vẽ (`&lt;dwg&gt;.cadgit`).</summary>
        public static string RepoDirOf(string dwgPath) => dwgPath + ".cadgit";

        /// <summary>
        /// Bản vẽ đã Save As thành .dwg thật trên đĩa chưa. Loại cả file
        /// autosave/recovery (`.sv$`, `.bak`, `.dws`): clone vào bản
        /// nháp phục hồi làm AutoCAD regen/sập.
        /// </summary>
        public static bool IsSaved(Document doc)
        {
            try
            {
                if (string.IsNullOrEmpty(doc.Name) || !File.Exists(doc.Name)) return false;
                return string.Equals(Path.GetExtension(doc.Name), ".dwg", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Đang merge dở thì báo và trả true (lệnh gọi dừng trước khi hỏi gì). `SyncService`
        /// cũng tự từ chối; kiểm ở đây để người dùng không điền xong hộp thoại mới biết.
        /// </summary>
        internal static bool RefuseWhileMerging(Document doc, CadGit.Core.Repo.LocalRepo repo, string command)
        {
            if (repo.ReadMergeHead() == null) return false;
            doc.Editor.WriteMessage("\nĐang có merge dở nên chưa chạy được " + command +
                ". Chạy CG_RESOLVE để giải xung đột rồi tạo commit merge, hoặc bấm Hủy merge ở đó.\n");
            CadGitLog.Info(command + ": từ chối, đang merge dở");
            return true;
        }

        /// <summary>
        /// Đang mở Block Editor (BEDIT) hoặc REFEDIT thì báo và trả true. Lúc đó một phần bản vẽ là bản
        /// tạm của lần sửa khối, ghi vào là hỏng khối hoặc mất khi đóng. Biến hệ thống thuộc bản vẽ đang hiện.
        /// </summary>
        internal static bool RefuseWhileEditingBlock(Document doc, string command)
        {
            bool blockEditor = Convert.ToInt32(Application.GetSystemVariable("BLOCKEDITOR")) != 0;
            bool refedit = !string.IsNullOrEmpty(Application.GetSystemVariable("REFEDITNAME") as string);
            if (!blockEditor && !refedit) return false;
            doc.Editor.WriteMessage("\nĐang " + (blockEditor ? "mở Block Editor" : "sửa khối tại chỗ (REFEDIT)")
                + " nên chưa chạy được " + command + ". Chạy " + (blockEditor ? "BCLOSE" : "REFCLOSE") + " trước rồi thử lại.\n");
            CadGitLog.Info(command + ": từ chối, đang sửa khối");
            return true;
        }

        public static void Qsave(Document doc)
        {
            UiThread.AssertOnUiThread("CommandHelpers.Qsave");
            doc.SendStringToExecute("_.QSAVE ", true, false, false);
        }

        /// <summary>
        /// Ghi lên dòng lệnh từ chỗ báo lỗi: không bao giờ ném. Đang chuyển hay đóng bản vẽ thì AutoCAD
        /// không cho ghi (eNotApplicable), nên nơi gọi phải ghi tệp log trước. `doc` bỏ trống hoặc đã đóng
        /// thì ghi ở bản vẽ đang hiện.
        /// </summary>
        internal static void TryWriteMessage(string message, Document? doc = null)
        {
            try
            {
                Document? target = doc != null && AsyncRunner.IsOpen(doc) ? doc : Application.DocumentManager.MdiActiveDocument;
                target?.Editor.WriteMessage(message);
            }
            catch (System.Exception ex)
            {
                CadGitLog.Warn("cannot write to command line: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Zoom tới khung entity (báo khi lỗi, không làm sập).</summary>
        public static void ZoomToExtents(Document doc, Extents3d extents)
        {
            var ed = doc.Editor;
            try
            {
                Point3d min = extents.MinPoint;
                Point3d max = extents.MaxPoint;
                if (max.X - min.X <= 0.0 || max.Y - min.Y <= 0.0)
                {
                    double pad = 10.0;
                    min = new Point3d(min.X - pad, min.Y - pad, min.Z);
                    max = new Point3d(max.X + pad, max.Y + pad, max.Z);
                }
                using (var view = new ViewTableRecord())
                {
                    view.CenterPoint = new Point2d((min.X + max.X) / 2.0, (min.Y + max.Y) / 2.0);
                    view.Height = (max.Y - min.Y) * 1.2;
                    view.Width = (max.X - min.X) * 1.2;
                    ed.SetCurrentView(view);
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                ed.WriteMessage("\nKhông zoom được: " + ex.Message + "\n");
            }
        }

        public static bool ModelSpaceIsEmpty(Database db)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var modelId = SymbolUtilityServices.GetBlockModelSpaceId(db);
                var model = (BlockTableRecord)tr.GetObject(modelId, OpenMode.ForRead);
                bool empty = true;
                foreach (ObjectId id in model)
                {
                    var obj = tr.GetObject(id, OpenMode.ForRead);
                    if (obj is Entity)
                    {
                        empty = false;
                        break;
                    }
                }
                tr.Commit();
                return empty;
            }
        }
    }
}
