using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using CadGit.AutoCAD.Ui;
using CadGit.AutoCAD.Wt;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>
    /// `CG_CLONE`: tải repo về bản vẽ trống đã Save As (đặt INSUNITS theo
    /// repo, áp cây, QSAVE). Chế độ gắn lại (`attach`, khi kho `.cadgit` đã
    /// mất nhưng entity còn `oid`): chỉ tải lịch sử, khớp theo `oid`, không
    /// vẽ lại hình học; HEAD đặt đúng commit mà bản vẽ đang phản ánh (lưu trong
    /// bản vẽ), không phải commit mới nhất trên máy chủ.
    ///
    /// MỘT hộp tiến trình cho cả quá trình. Bước chọn repo được hỏi trên
    /// luồng chính qua `AsyncRunner.AskOnUiThread` (không lồng thêm
    /// `AsyncRunner`, không giữ document lock); cách cũ làm
    /// hộp "Đọc thông tin repo" treo và không có log kết thúc.
    /// Phần mạng/file kho chạy nền; phần áp vào bản vẽ chạy trong `apply`
    /// trên luồng chính + `LockDocument`.
    /// </summary>
    public class CloneCommand
    {
        [CommandMethod("CG_CLONE")]
        public void Clone()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                if (CommandHelpers.RefuseWhileEditingBlock(doc, "CG_CLONE")) return;
                if (!CommandHelpers.IsSaved(doc))
                {
                    ed.WriteMessage("\nHãy Save As bản vẽ (.dwg) trước — không clone vào bản nháp/autosave.\n");
                    return;
                }
                string repoDir = CommandHelpers.RepoDirOf(doc.Name);
                if (Directory.Exists(repoDir))
                {
                    ed.WriteMessage("\nBản vẽ đã có kho: " + repoDir + "\n");
                    return;
                }
                bool empty = CommandHelpers.ModelSpaceIsEmpty(doc.Database);
                var drawing = DrawingPoint(doc);
                var settings = PluginSettings.Load();
                var ui = new CollectingSyncUi();
                AsyncRunner.RunWithToken<CloneStep>(
                    doc,
                    "cadgit - Clone",
                    settings.ServerUrl,
                    RepoServer.TokenFor(settings.ServerUrl),
                    async (client, ct, progress) =>
                    {
                        ui.Progress = progress;
                        var repos = await client.ListMyReposAsync(ct, progress).ConfigureAwait(false);
                        var choice = await AsyncRunner.AskOnUiThread(
                            doc, () => ChooseRepo(doc, repos, empty)).ConfigureAwait(false);
                        if (choice == null) throw new OperationCanceledException();

                        var info = await client.GetRepoAsync(choice.Owner, choice.Repo, ct, progress).ConfigureAwait(false);
                        CadGitLog.Info("CG_CLONE: repo fetched, units=" + info.Units);
                        var staged = StagedRepo.Create(repoDir, new RepoConfig
                        {
                            Remote = null,
                            TrackedLayers = new List<string>(),
                            Units = info.Units,
                            AutoSave = true,
                            Format = 1,
                        });
                        try
                        {
                            string head;
                            AttachPoint? point = null;
                            if (choice.Attach)
                            {
                                var service = new SyncService(client, ui);
                                point = await service.AttachFetchAsync(
                                    staged.Repo, choice.Owner, choice.Repo, info, drawing.Commit, drawing.Branch, ct).ConfigureAwait(false);
                                CadGitLog.Info("CG_CLONE: attach, drawing at " + (drawing.Commit ?? "null") + ", found=" + point.Found + ", branch " + point.Branch);
                                if (!point.Found && !await AsyncRunner.AskOnUiThread(
                                        doc, () => ConfirmAttachLatest(point, drawing.Commit)).ConfigureAwait(false))
                                    throw new OperationCanceledException();
                                service.CompleteAttach(staged.Repo, point);
                                head = point.Commit;
                            }
                            else
                            {
                                head = await FetchCloneAsync(client, staged.Repo, choice.Owner, choice.Repo, info, ct, ui).ConfigureAwait(false);
                            }
                            CadGitLog.Info("CG_CLONE: fetch done, HEAD " + head);
                            return new CloneStep(info, staged, head, choice.Owner, choice.Repo, point);
                        }
                        catch
                        {
                            staged.Dispose();
                            throw;
                        }
                    },
                    step => (step.Attach ? "Đã gắn lại, HEAD " : "Đã clone, HEAD ") + step.Head.Substring(0, 8) + ".",
                    (active, step) => FinishClone(active, step, ui),
                    clearTokenOn401: true,
                    lockApply: false,
                    discard: step => step.Staged.Dispose());
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_CLONE: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Hỏi repo trên luồng chính; trả null nếu người dùng hủy.</summary>
        private static CloneChoice? ChooseRepo(Document doc, IReadOnlyList<RepoListItem> repos, bool empty)
        {
            string owner;
            string repo;
            using (var dialog = new RepoPickerDialog(repos, "cadgit - Chọn kho bản vẽ cho CG_CLONE"))
            {
                dialog.ListTitle = "Kho bản vẽ đọc được:";
                if (AcApp.ShowModalDialog(dialog) != DialogResult.OK) return null;
                if (dialog.Choice == null) return null;
                owner = dialog.Choice.Owner;
                repo = dialog.Choice.Repo;
            }

            bool attach = false;
            if (!empty)
            {
                var answer = MessageBox.Show(
                    "Bản vẽ không trống. Gắn lại kho (attach, giữ hình hiện có, khớp theo oid)?\nChọn No để dừng lại.",
                    "cadgit - CG_CLONE",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                {
                    doc.Editor.WriteMessage("\nĐã dừng (bản vẽ phải trống, hoặc chọn Yes để attach).\n");
                    return null;
                }
                attach = true;
            }
            return new CloneChoice(owner, repo, attach);
        }

        /// <summary>
        /// Nửa mạng của `CG_CLONE` (tách khỏi phần hỏi repo): tải kho
        /// `.cadgit`, không chạm bản vẽ. Chạy được trên luồng nền.
        /// </summary>
        internal static async Task<string> FetchCloneAsync(
            CadGitClient client, LocalRepo local, string owner, string repoName,
            RepoInfo info, CancellationToken ct, ISyncUi ui)
        {
            return await new SyncService(client, ui)
                .CloneFetchAsync(local, owner, repoName, info, ct)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Nửa áp của `CG_CLONE` (tách khỏi hộp thoại): `AcadWorkingTree`
        /// chỉ được dùng ở đây, trên luồng chính, trong `LockDocument`.
        /// </summary>
        internal static void ApplyCloneToDrawing(
            Document doc, LocalRepo repo, string head, string owner, string repoName,
            string defaultBranch, bool attach)
        {
            using (doc.LockDocument())
            {
                var tree = new AcadWorkingTree(doc.Database);
                if (!attach)
                {
                    // Đặt INSUNITS theo repo trước khi áp (chú thích đầu lớp).
                    // Bản vẽ mới hay có INSUNITS mặc định (0/1), status sẽ báo
                    // units_mismatch nếu không đặt.
                    doc.Database.Insunits = UnitsMap.ToUnitsValue(repo.Config.Units);
                    var service = new SyncService(null!, NullSyncUi.Instance);
                    service.ApplyClone(repo, tree, head);
                }
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    SyncPointStore.Write(doc.Database, tr,
                        owner + "/" + repoName,
                        head,
                        repo.Refs.ReadHead().Branch ?? defaultBranch);
                    tr.Commit();
                }
            }
            // QSAVE ngoài document lock; SendStringToExecute chạy sau lệnh hiện tại.
            CadGitLog.Info("CG_CLONE: sent QSAVE");
            CommandHelpers.Qsave(doc);
        }

        /// <summary>
        /// Áp lên bản vẽ trên luồng chính. `AcadWorkingTree` chỉ được dùng ở
        /// đây (không bao giờ trên luồng nền).
        /// </summary>
        private static void FinishClone(Document doc, CloneStep step, CollectingSyncUi ui)
        {
            var ed = doc.Editor;
            CadGitLog.Info("CG_CLONE: applying to drawing, HEAD " + step.Head.Substring(0, 8));
            using (step.Staged)
            {
                if (CommandHelpers.RefuseWhileEditingBlock(doc, "CG_CLONE")) return;
                // Đường dẫn lấy lúc áp: bản vẽ có thể đã được Save As trong lúc tải.
                LocalRepo repo = step.Staged.Publish(CommandHelpers.RepoDirOf(doc.Name));
                ApplyCloneToDrawing(doc, repo, step.Head, step.Owner, step.RepoName,
                    step.Info.DefaultBranch, step.Attach);
                step.Staged.Complete();
            }
            if (step.Point != null && step.Point.Commit != step.Point.RemoteHead)
                ed.WriteMessage("\nBản vẽ đang ở commit " + ShortHash(step.Head) + " của nhánh " + step.Point.Branch
                    + ", máy chủ đã có commit mới hơn (" + ShortHash(step.Point.RemoteHead) + "). Chạy CG_PULL để lấy về.\n");
            foreach (var warning in ui.Warnings)
                ed.WriteMessage("\nCảnh báo: " + warning + "\n");
            CadGitLog.Info("CG_CLONE: applied " + step.Owner + "/" + step.RepoName
                + (step.Attach ? " (attach)" : string.Empty) + " HEAD " + step.Head.Substring(0, 8));
        }

        /// <summary>Điểm đồng bộ và nhánh lưu trong bản vẽ (luồng chính).</summary>
        internal static (string? Commit, string? Branch) DrawingPoint(Document doc)
        {
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var saved = SyncPointStore.Read(doc.Database, tr);
                tr.Commit();
                return (saved?.SyncCommit, saved?.Branch);
            }
        }

        /// <summary>
        /// Không biết bản vẽ ứng với commit nào. Mặc định là không gắn: gắn vào commit mới nhất thì
        /// phần bản vẽ còn cũ thành "thay đổi của tôi", commit rồi push sẽ hoàn tác việc của người khác.
        /// </summary>
        private static bool ConfirmAttachLatest(AttachPoint point, string? drawingCommit)
        {
            string why = drawingCommit == null
                ? "Bản vẽ không lưu commit nào đã đồng bộ."
                : "Không tìm thấy commit " + ShortHash(drawingCommit) + " của bản vẽ trong lịch sử kho bản vẽ "
                    + point.Owner + "/" + point.RepoName + " (chọn nhầm kho bản vẽ, hoặc commit đó chưa từng được push).";
            return MessageBox.Show(
                why + "\n\nVẫn gắn vào commit mới nhất " + ShortHash(point.Commit) + " của nhánh " + point.Branch + "?\n"
                    + "Khi đó mọi chỗ bản vẽ khác commit này đều thành thay đổi của bạn: nếu bản vẽ đang cũ hơn, commit rồi push sẽ hoàn tác việc của người khác.\n\n"
                    + "Chọn No để không gắn (nên clone vào một bản vẽ trống).",
                "cadgit - CG_CLONE",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private static string ShortHash(string hash) => hash.Length <= 8 ? hash : hash.Substring(0, 8);

        private sealed class CloneChoice
        {
            public CloneChoice(string owner, string repo, bool attach)
            {
                Owner = owner;
                Repo = repo;
                Attach = attach;
            }

            public string Owner { get; }
            public string Repo { get; }
            public bool Attach { get; }
        }

        private sealed class CloneStep
        {
            public CloneStep(RepoInfo info, StagedRepo staged, string head, string owner, string repoName, AttachPoint? point)
            {
                Info = info;
                Staged = staged;
                Head = head;
                Owner = owner;
                RepoName = repoName;
                Point = point;
            }

            public RepoInfo Info { get; }
            public StagedRepo Staged { get; }
            public string Head { get; }
            public string Owner { get; }
            public string RepoName { get; }

            /// <summary>Chỗ gắn lại; null khi clone vào bản vẽ trống.</summary>
            public AttachPoint? Point { get; }
            public bool Attach => Point != null;
        }

        internal sealed class CollectingSyncUi : ISyncUi
        {
            public List<string> Warnings { get; } = new List<string>();
            public IProgress<SyncProgress> Progress { get; set; } = new Progress<SyncProgress>(_ => { });
            public void Warn(string message) => Warnings.Add(message);
        }
    }
}
