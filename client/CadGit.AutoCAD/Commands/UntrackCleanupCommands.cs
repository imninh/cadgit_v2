using System;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using CadGit.AutoCAD.Wt;
using CadGit.Core.Repo;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>
    /// `CG_UNTRACK`: bỏ theo dõi layer (object ở lại bản vẽ; commit sau ghi
    /// chúng là `deleted` khỏi repo). `CG_CLEANUP`: gỡ trạng thái
    /// kẹt (hủy merge dở sau khi hỏi, xóa tô màu tạm, kiểm lại sync.json với NOD).
    /// </summary>
    public class UntrackCleanupCommands
    {
        [CommandMethod("CG_UNTRACK")]
        public void Untrack()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                string? repoDir = FetchPushCommands.RequireRepo(doc);
                if (repoDir == null) return;
                var repo = LocalRepo.Open(repoDir);
                if (repo.Config.TrackedLayers.Count == 0)
                {
                    ed.WriteMessage("\nKhông còn layer nào được theo dõi.\n");
                    return;
                }
                var entries = new System.Collections.Generic.List<(string Key, string Name)>();
                var tree = new AcadWorkingTree(doc.Database);
                var layers = tree.ListLayers();
                foreach (var key in repo.Config.TrackedLayers)
                {
                    string name = key;
                    if (layers.TryGetValue(key, out CadGit.Core.LayerInfo? info) && info != null)
                        name = info.Name;
                    entries.Add((key, name));
                }
                using (var dialog = new Ui.LayerPickerDialog(entries, "cadgit - Bỏ theo dõi layer", false))
                {
                    if (AcApp.ShowModalDialog(dialog) != System.Windows.Forms.DialogResult.OK) return;
                    UntrackLayers(repo, dialog.SelectedKeys);
                    ed.WriteMessage("\nĐã bỏ theo dõi " + dialog.SelectedKeys.Count + " layer (commit sau ghi deleted).\n");
                    CadGitLog.Info("CG_UNTRACK: -" + dialog.SelectedKeys.Count);
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_UNTRACK: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        [CommandMethod("CG_CLEANUP")]
        public void Cleanup()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                if (CommandHelpers.RefuseWhileEditingBlock(doc, "CG_CLEANUP")) return;
                string? repoDir = FetchPushCommands.RequireRepo(doc);
                if (repoDir == null) return;
                var repo = LocalRepo.Open(repoDir);
                bool merging = repo.ReadMergeHead() != null;
                bool abort = merging && ResolveCommand.ConfirmAbort();
                bool ok = CleanupCore(doc, repo, abort);
                if (merging && repo.ReadMergeHead() != null)
                    ed.WriteMessage("\nĐã dọn tô màu tạm. Merge dở được giữ nguyên; chạy CG_RESOLVE để làm tiếp.\n");
                else
                    ed.WriteMessage(ok
                        ? "\nĐã dọn: hết merge dở, hết tô màu tạm, sync khớp.\n"
                        : "\nĐã dọn merge dở và tô màu; sync vẫn lệch (đã hỏi áp lại).\n");
                if (abort && PluginSettings.Load().AutoSaveQsave) CommandHelpers.Qsave(doc);
                CadGitLog.Info("CG_CLEANUP");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_CLEANUP: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Phần "làm" của `CG_UNTRACK` sau hộp chọn layer (dùng chung với `CG_SELFTEST`).</summary>
        internal static void UntrackLayers(LocalRepo repo, System.Collections.Generic.IEnumerable<string> keys)
        {
            foreach (string key in keys)
                repo.Config.TrackedLayers.Remove(key);
            repo.SaveConfig();
        }

        /// <summary>
        /// Phần "làm" của `CG_CLEANUP` (dùng chung với `CG_SELFTEST`): xóa tô
        /// màu tạm, kiểm lại điểm đồng bộ, hủy merge dở khi `abortMerge` (người dùng
        /// đã xác nhận). Trả false khi điểm đồng bộ vẫn lệch; khi đó merge dở còn nguyên.
        /// </summary>
        internal static bool CleanupCore(Document doc, LocalRepo repo, bool abortMerge)
        {
            var ui = Ui.DocUiRegistry.Get(doc);
            ui.StatusOverlay.Clear();
            ui.DiffOverlay.Clear();
            ui.LogOverlay.Clear();
            ui.ResolveOverlay.Clear();
            if (!SyncGuard.Check(doc, "khi CG_CLEANUP")) return false;
            if (repo.ReadMergeHead() == null)
                repo.ClearMergeState(); // tệp mồ côi của lần merge bị ngắt giữa chừng
            else if (abortMerge)
                ResolveCommand.AbortMergeCore(doc, repo);
            return true;
        }
    }
}
