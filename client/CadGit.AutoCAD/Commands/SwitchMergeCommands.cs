using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>
    /// `CG_SWITCH` / `CG_MERGE`: chuyển nhánh và gộp nhánh bằng `SyncService`
    /// (mẫu 3 pha như pull: tính trước, hỏi khi bẩn/xung đột, rồi áp).
    /// `CG_MERGE` xung đột thì dùng lại palette `CG_RESOLVE`.
    /// </summary>
    public class SwitchMergeCommands
    {
        [CommandMethod("CG_SWITCH")]
        public void Switch()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                if (CommandHelpers.RefuseWhileEditingBlock(doc, "CG_SWITCH")) return;
                string? repoDir = FetchPushCommands.RequireRepo(doc);
                if (repoDir == null) return;
                var repo = LocalRepo.Open(repoDir);
                if (CommandHelpers.RefuseWhileMerging(doc, repo, "CG_SWITCH")) return;
                string current = repo.Refs.ReadHead().Branch ?? string.Empty;
                using (var dialog = new BranchPickerDialog(repo, "cadgit - Chọn nhánh để chuyển", current))
                {
                    if (AcApp.ShowModalDialog(dialog) != DialogResult.OK) return;
                    if (dialog.Selected == null) return;
                    string target = dialog.Selected;
                    var tree = new AcadWorkingTree(doc.Database);
                    var service = new SyncService(null!, NullSyncUi.Instance);
                    // SwitchAsync cục bộ (AwaitLocal như CG_COMMIT).
                    bool remoteOnly = repo.Refs.ReadBranch(target) == null;
                    string head = AsyncRunner.AwaitLocal(service.SwitchAsync(repo, tree, target, default(System.Threading.CancellationToken)));
                    tree.WriteBranch(target);
                    if (remoteOnly) ed.WriteMessage("\nĐã tạo nhánh cục bộ " + target + " từ origin/" + target + ".\n");
                    ed.WriteMessage("\nĐã chuyển sang " + target + " (" + head.Substring(0, 8) + ").\n");
                    CadGitLog.Info("CG_SWITCH: " + target);
                    if (PluginSettings.Load().AutoSaveQsave) CommandHelpers.Qsave(doc);
                }
            }
            catch (CoreException ex) when (ex.Code == CoreErrorCode.DirtyConflict)
            {
                ed.WriteMessage("\nKhông chuyển được: " + ex.Message + "\nHãy CG_COMMIT hoặc CG_REVERT các object dưới đây rồi thử lại.\n");
                CadGitLog.Warn("CG_SWITCH dirty: " + ex.Message);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_SWITCH: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        [CommandMethod("CG_MERGE")]
        public void Merge()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                if (CommandHelpers.RefuseWhileEditingBlock(doc, "CG_MERGE")) return;
                string? repoDir = FetchPushCommands.RequireRepo(doc);
                if (repoDir == null) return;
                var repo = LocalRepo.Open(repoDir);
                if (CommandHelpers.RefuseWhileMerging(doc, repo, "CG_MERGE")) return;
                string current = repo.Refs.ReadHead().Branch ?? string.Empty;
                using (var dialog = new BranchPickerDialog(repo, "cadgit - Chọn nhánh để gộp vào " + current, current))
                {
                    if (AcApp.ShowModalDialog(dialog) != DialogResult.OK) return;
                    if (dialog.Selected == null || dialog.Selected == current)
                    {
                        ed.WriteMessage("\nHãy chọn nhánh khác nhánh hiện tại.\n");
                        return;
                    }
                    string branch = dialog.Selected;
                    var tree = new AcadWorkingTree(doc.Database);
                    var author = RepoServer.AuthorFor(repo);
                    if (author == null)
                    {
                        ed.WriteMessage("\nChưa đăng nhập lần nào (chạy CG_LOGIN trước).\n");
                        return;
                    }
                    var service = new SyncService(null!, NullSyncUi.Instance);
                    bool remoteOnly = repo.Refs.ReadBranch(branch) == null;
                    PullResult result = AsyncRunner.AwaitLocal(service.MergeAsync(repo, tree, branch, author, null, default(System.Threading.CancellationToken)));
                    if (remoteOnly) ed.WriteMessage("\nĐã tạo nhánh cục bộ " + branch + " từ origin/" + branch + ".\n");
                    if (result.Outcome == PullOutcome.UpToDate)
                        ed.WriteMessage("\nĐã mới nhất, không cần gộp.\n");
                    else if (result.Outcome == PullOutcome.FastForward)
                        ed.WriteMessage("\nĐã cập nhật nhanh tới " + result.Head.Substring(0, 8) + ".\n");
                    else if (result.Outcome == PullOutcome.Merged)
                        ed.WriteMessage("\nĐã gộp sạch, HEAD " + result.Head.Substring(0, 8) + ".\n");
                    else
                    {
                        ed.WriteMessage("\nCó xung đột — mở CG_RESOLVE để giải.\n");
                        ResolveCommand.OpenPalette(doc, repo);
                    }
                    CadGitLog.Info("CG_MERGE " + branch + ": " + result.Outcome);
                    if (PluginSettings.Load().AutoSaveQsave) CommandHelpers.Qsave(doc);
                }
            }
            catch (CoreException ex) when (ex.Code == CoreErrorCode.DirtyConflict)
            {
                ed.WriteMessage("\nKhông gộp được: " + ex.Message + "\n");
                CadGitLog.Warn("CG_MERGE dirty: " + ex.Message);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_MERGE: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private sealed class BranchPickerDialog : Form
        {
            private readonly ListBox _listBox;
            public string? Selected { get; private set; }

            public BranchPickerDialog(LocalRepo repo, string title, string current)
            {
                Text = title;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(380, 300);
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                Font = new Font("Segoe UI", 9f);
                AutoScaleDimensions = new SizeF(96f, 96f);
                AutoScaleMode = AutoScaleMode.Dpi;

                _listBox = new ListBox { Location = new Point(16, 16), Size = new Size(348, 200) };
                var names = repo.Refs.ListBranches();
                foreach (var name in names)
                    _listBox.Items.Add(name + (name == current ? " (hiện tại)" : string.Empty));
                foreach (var name in SyncService.RemoteOnlyBranches(repo))
                {
                    names.Add(name);
                    _listBox.Items.Add(name + " (origin, chưa có ở máy này)");
                }
                if (_listBox.Items.Count > 0) _listBox.SelectedIndex = 0;
                var okButton = new Button { Text = "Chọn", DialogResult = DialogResult.OK, Location = new Point(188, 232), Size = new Size(96, 28) };
                var cancelButton = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Location = new Point(292, 232), Size = new Size(72, 28) };
                okButton.Click += (s, e) =>
                {
                    if (_listBox.SelectedIndex < 0) { DialogResult = DialogResult.None; return; }
                    Selected = names[_listBox.SelectedIndex];
                };

                Controls.Add(_listBox);
                Controls.Add(okButton);
                Controls.Add(cancelButton);
                AcceptButton = okButton;
                CancelButton = cancelButton;
            }
        }
    }
}
