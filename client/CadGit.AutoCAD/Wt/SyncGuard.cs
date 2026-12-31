using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using CadGit.AutoCAD.Ui;
using CadGit.AutoCAD.Wt;
using CadGit.Core.Repo;
using CadGit.Core.Wt;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Wt
{
    /// <summary>
    /// Phát hiện lệch điểm đồng bộ (kịch bản S14): so `syncCommit` trong NOD
    /// với `sync.json` và HEAD khi mở bản vẽ, trước `CG_STATUS`/`CG_COMMIT`, và khi
    /// nghe `CommandEnded` của `U`/`UNDO`/`REDO`. Lệch thì cảnh báo + đề nghị
    /// "Áp lại HEAD" (`ApplyPlanner`), vì `U` chỉ hoàn tác trong bản vẽ còn
    /// `.cadgit` ở ngoài (không tin trạng thái nhớ trong bộ nhớ).
    ///
    /// Đăng ký/hủy đúng lúc theo từng `Document` (không rò khi đóng bản vẽ).
    /// </summary>
    public static class SyncGuard
    {
        // Khóa theo danh tính: `Document` đã đóng đổi GetHashCode (như `DocUiRegistry`).
        private static readonly HashSet<Document> Subscribed = new HashSet<Document>(new DocUiRegistry.IdentityComparer());
        private static readonly HashSet<Document> Checked = new HashSet<Document>(new DocUiRegistry.IdentityComparer());
        private static bool _globalSubscribed;

        /// <summary>
        /// Gọi một lần lúc nạp plugin: nghe U/UNDO/REDO ở mọi bản vẽ đang mở và mọi
        /// bản vẽ mở sau đó, không đợi tới lệnh `CG_*` đầu tiên của bản vẽ.
        /// </summary>
        public static void Initialize()
        {
            if (_globalSubscribed) return;
            _globalSubscribed = true;
            AcApp.DocumentManager.DocumentCreated += OnDocumentCreated;
            AcApp.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            foreach (Document doc in AcApp.DocumentManager) Subscribe(doc);
        }

        public static void Ensure(Document doc)
        {
            Initialize();
            Subscribe(doc);
            if (Checked.Add(doc)) CheckOnOpen(doc);
        }

        private static void Subscribe(Document doc)
        {
            if (Subscribed.Add(doc)) doc.CommandEnded += OnCommandEnded;
        }

        private static void OnDocumentCreated(object sender, DocumentCollectionEventArgs e)
        {
            if (e.Document == null) return;
            Subscribe(e.Document);
            CheckOnOpen(e.Document);
        }

        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            if (e.Document == null) return;
            if (Subscribed.Remove(e.Document)) e.Document.CommandEnded -= OnCommandEnded;
            Checked.Remove(e.Document);
            try
            {
                // Lúc này bản vẽ còn sống; sau sự kiện này thì hình tạm của nó không gỡ được nữa.
                DocUiRegistry.Release(e.Document);
            }
            catch (System.Exception ex)
            {
                CadGitLog.Error("DocUi release: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void OnCommandEnded(object sender, CommandEventArgs e)
        {
            string name = (e.GlobalCommandName ?? string.Empty).ToUpperInvariant();
            if (name != "U" && name != "UNDO" && name != "REDO") return;
            var doc = sender as Document ?? AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Check(doc, "sau UNDO/REDO");
        }

        private static void CheckOnOpen(Document doc)
        {
            try
            {
                if (!Commands.CommandHelpers.IsSaved(doc)) return;
                Check(doc, "khi mở bản vẽ");
            }
            catch (System.Exception ex)
            {
                CadGitLog.Warn("SyncGuard open drawing: " + ex.Message);
            }
        }

        /// <summary>
        /// So NOD với `sync.json` và HEAD; lệch thì hỏi "Áp lại HEAD". Trả false khi
        /// lệch mà người dùng từ chối (caller dừng lại).
        /// </summary>
        public static bool Check(Document doc, string when)
        {
            string repoDir;
            try
            {
                if (!Commands.CommandHelpers.IsSaved(doc)) return true;
                repoDir = Commands.CommandHelpers.RepoDirOf(doc.Name);
                if (!Directory.Exists(repoDir)) return true;
            }
            catch (System.Exception)
            {
                return true;
            }
            string? nodCommit;
            string? fileCommit;
            string? headCommit;
            bool synced;
            try
            {
                var tree = new AcadWorkingTree(doc.Database);
                nodCommit = tree.ReadSyncCommit();
                var repo = LocalRepo.Open(repoDir);
                fileCommit = repo.ReadSync().Commit;
                headCommit = repo.Refs.ReadHead().Hash;
                synced = repo.IsSyncedWith(nodCommit);
            }
            catch (System.Exception ex)
            {
                CadGitLog.Warn("SyncGuard read: " + ex.Message);
                return true;
            }
            if (synced) return true;
            doc.Editor.WriteMessage("\nCảnh báo (" + when + "): điểm đồng bộ trong bản vẽ (" +
                Short(nodCommit) + ") lệch với .cadgit (" + Short(fileCommit) + ", HEAD " + Short(headCommit) + ").\n");
            CadGitLog.Warn("SyncGuard mismatch: nod=" + Short(nodCommit) + " file=" + Short(fileCommit) + " head=" + Short(headCommit));
            return AskReapply(doc, repoDir, when);
        }

        /// <summary>
        /// Chỉ `CG_SELFTEST` đặt: câu trả lời truyền sẵn cho câu hỏi
        /// "Áp lại HEAD" thay cho hộp thoại (bản vẽ, lúc phát hiện → có áp lại
        /// không). Null thì hỏi người dùng như thường.
        /// </summary>
        internal static Func<Document, string, bool>? AnswerOverride;

        private static bool AskReapply(Document doc, string repoDir, string when)
        {
            if (Commands.CommandHelpers.RefuseWhileEditingBlock(doc, "Áp lại HEAD")) return false;
            try
            {
                var repo = LocalRepo.Open(repoDir);
                var head = repo.Refs.ReadHead().Hash;
                if (head == null)
                {
                    doc.Editor.WriteMessage("\nKho chưa có commit nào.\n");
                    return false;
                }
                var tree = new AcadWorkingTree(doc.Database);
                // Tính trước khi hỏi, để hộp hỏi nói đúng số thay đổi sẽ mất.
                var plan = ReapplyPlanner.Build(repo, tree, head);
                var answer = AnswerOverride;
                if (answer != null)
                {
                    if (!answer(doc, when)) return false;
                }
                else
                {
                    using (var dialog = new Ui.SyncMismatchDialog(plan.LostCount))
                    {
                        if (AcApp.ShowModalDialog(dialog) != System.Windows.Forms.DialogResult.Yes) return false;
                    }
                }
                using (doc.LockDocument())
                {
                    ReapplyPlanner.Apply(repo, tree, plan);
                }
                doc.Editor.WriteMessage("\nĐã áp lại HEAD.\n");
                CadGitLog.Info("SyncGuard reapply HEAD: " + plan.Operations.Count + " ops, " + plan.Adopted.Count + " adopted, " + plan.LostCount + " lost");
                return true;
            }
            catch (System.Exception ex)
            {
                doc.Editor.WriteMessage("\nLỗi áp lại HEAD: " + ex.Message + "\n");
                return false;
            }
        }

        private static string Short(string? hash) =>
            hash == null || hash.Length == 0 ? "(trống)" : (hash.Length <= 8 ? hash : hash.Substring(0, 8));
    }
}
