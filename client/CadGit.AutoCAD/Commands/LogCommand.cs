using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.AutoCAD.Ui;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Repo;
using CadGit.Core.Wt;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using CommitGraphPresentation = CadGit.AutoCAD.Mapping.Presentation.CommitGraph;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>
    /// `CG_LOG`: palette lịch sử commit (đồ thị làn đơn giản, hash 8 ký tự,
    /// tác giả, thời gian, lời nhắn); chọn commit hiện thay đổi; menu Diff
    /// với bản làm việc / với commit khác / Revert mục đã chọn về HEAD.
    /// Hoàn toàn cục bộ (không mạng).
    /// </summary>
    public class LogCommand
    {
        [CommandMethod("CG_LOG")]
        public void Log()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                if (!CommandHelpers.IsSaved(doc))
                {
                    ed.WriteMessage("\nHãy Save As bản vẽ trước.\n");
                    return;
                }
                string repoDir = CommandHelpers.RepoDirOf(doc.Name);
                if (!Directory.Exists(repoDir))
                {
                    ed.WriteMessage("\nBản vẽ chưa có kho. Chạy CG_INIT hoặc CG_CLONE trước.\n");
                    return;
                }
                var repo = LocalRepo.Open(repoDir);
                var head = repo.Refs.ReadHead().Hash;
                if (head == null)
                {
                    ed.WriteMessage("\nChưa có commit nào.\n");
                    return;
                }
                var hashes = repo.Log(head, 200);
                var commits = new List<(string Hash, CommitBody Body)>();
                foreach (var hash in hashes)
                    commits.Add((hash, repo.ReadCommit(hash)));
                var inputs = new List<(string Hash, string[] Parents)>();
                foreach (var commit in commits)
                    inputs.Add((commit.Hash, commit.Body.Parents.ToArray()));
                var lanes = CommitGraphPresentation.AssignLanes(inputs);
                var entries = new List<LogEntry>();
                foreach (var commit in commits)
                {
                    entries.Add(new LogEntry(
                        commit.Hash, commit.Body.Message, commit.Body.AuthorName, commit.Body.Time,
                        commit.Body.Parents.ToArray(),
                        lanes.TryGetValue(commit.Hash, out int lane) ? lane : 0));
                }
                var ui = DocUiRegistry.Get(doc);
                if (ui.Log != null)
                {
                    ui.Log.Dispose();
                    ui.Log = null;
                }
                var palette = new LogPalette();
                ui.Log = palette;
                // Mở lại kho ở từng nút: HEAD và cấu hình có thể đã đổi từ lúc palette mở.
                palette.EntrySelected += (s, entry) => PaletteAction.Run(doc, "CG_LOG chọn commit",
                    () => ShowChanges(palette, LocalRepo.Open(repoDir), entry));
                palette.DiffWorkingClicked += (s, e) => PaletteAction.Run(doc, "CG_LOG Diff với bản làm việc", () =>
                {
                    var now = LocalRepo.Open(repoDir);
                    DiffCommand.DiffWorkingWith(doc, now, palette.Selected?.Hash ?? now.Refs.ReadHead().Hash);
                });
                palette.DiffOtherClicked += (s, e) => PaletteAction.Run(doc, "CG_LOG So với commit khác",
                    () => DiffCommand.DiffTwoCommits(doc, LocalRepo.Open(repoDir), palette.Selected?.Hash));
                palette.RevertClicked += (s, ids) => PaletteAction.Run(doc, "CG_LOG Revert mục đã chọn",
                    () => RevertObjects(doc, LocalRepo.Open(repoDir), ids));
                palette.Closed += (s, e) =>
                {
                    if (ui.Log == palette)
                    {
                        ui.Log = null;
                        DocUiRegistry.ClearWhenShown(doc, ui.LogOverlay);
                    }
                    // Sự kiện chạy từ chính palette: giải phóng sau.
                    PaletteAction.DisposeLater(palette);
                };
                palette.Show(entries);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_LOG: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private const string OidPrefix = "oid:";

        /// <summary>
        /// "Revert mục đã chọn": danh sách của commit chỉ biết `oid`; tìm mục status ứng với nó
        /// rồi bỏ thay đổi chưa commit của object đó.
        /// </summary>
        private static void RevertObjects(Document doc, LocalRepo repo, IReadOnlyList<string> rowIds)
        {
            var ed = doc.Editor;
            if (rowIds.Count == 0)
            {
                ed.WriteMessage("\nKhông có mục nào được chọn.\n");
                return;
            }
            var status = StatusService.Compute(repo, new AcadWorkingTree(doc.Database));
            var picked = ObjectSelection.FromOids(status, rowIds.Select(id => id.Substring(OidPrefix.Length)));
            if (picked.Unchanged > 0)
                ed.WriteMessage("\n" + picked.Unchanged + " object đã chọn không có thay đổi chưa commit, không có gì để bỏ.\n");
            if (picked.Blocked > 0)
                ed.WriteMessage("\n" + picked.Blocked + " object đã chọn đang xung đột hoặc thuộc kiểu chưa hỗ trợ, bỏ qua.\n");
            if (picked.Ids.Count > 0) RevertCommand.RevertIds(doc, repo, picked.Ids);
        }

        private static void ShowChanges(LogPalette palette, LocalRepo repo, LogEntry entry)
        {
            var body = repo.ReadCommit(entry.Hash);
            Snapshot from = body.Parents.Count == 0
                ? EmptySnapshot()
                : repo.LoadSnapshot(body.Parents[0]);
            Snapshot to = repo.LoadSnapshot(entry.Hash);
            var diff = Diff.DiffSnapshots(from, to);
            var rows = new List<CommitRow>();
            var layerNames = new Dictionary<string, string>();
            foreach (var pair in from.Layers)
                layerNames[pair.Key] = pair.Value.Name;
            foreach (var pair in to.Layers)
                layerNames[pair.Key] = pair.Value.Name;
            string? NameOf(string? layer) =>
                layer != null && layerNames.TryGetValue(layer, out string? found) && found != null ? found : layer;
            foreach (var change in diff.Changes)
            {
                string key = change.NewLayer != null ? change.NewLayer : (change.OldLayer != null ? change.OldLayer : "?");
                string name = NameOf(key)!;
                string kind = CommitDiffModel.StatusKindOf(change.Kind);
                rows.Add(new CommitRow(
                    OidPrefix + change.Oid, kind,
                    Mapping.StatusPresentation.KindText(kind), name,
                    Mapping.StatusPresentation.OidShort(change.Oid),
                    Mapping.StatusPresentation.Describe(kind, null, NameOf(change.NewLayer), NameOf(change.OldLayer)),
                    null, false, false));
            }
            palette.ShowChanges(rows);
        }

        private static Snapshot EmptySnapshot() =>
            new Snapshot(
                new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance),
                new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance));
    }
}
