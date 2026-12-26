using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using CadGit.AutoCAD.Mapping;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.AutoCAD.Ui;
using CadGit.AutoCAD.Ui.Overlay;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Repo;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>
    /// `CG_DIFF`: so working copy với HEAD hoặc hai commit bất kỳ; tô màu
    /// tạm (thêm xanh lá / sửa cam / xóa đỏ / đổi layer xanh dương) + danh
    /// sách nhóm theo layer; bản cũ của entity sửa hiện bóng ma xám.
    /// Hoàn toàn cục bộ (không mạng).
    /// </summary>
    public class DiffCommand
    {
        /// <summary>
        /// Số hình tạm tối đa trên bản vẽ: mỗi hình thêm vào làm AutoCAD chậm
        /// dần, hàng chục nghìn hình thì treo. Danh sách trong palette luôn đủ.
        /// </summary>
        internal const int MaxOverlayShapes = 2000;

        [CommandMethod("CG_DIFF")]
        public void ShowDiff()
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
                SyncGuard.Ensure(doc);
                DiffWorkingWith(doc, repo, repo.Refs.ReadHead().Hash);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_DIFF: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Diff bản làm việc với một commit (dùng cho CG_DIFF + CG_LOG).</summary>
        internal static void DiffWorkingWith(Document doc, LocalRepo repo, string? commitHash)
        {
            if (commitHash == null) return;
            var tree = new AcadWorkingTree(doc.Database);
            ShowStatusDiff(doc, repo, tree, StatusService.Compare(repo, tree, commitHash));
            if (commitHash != repo.Refs.ReadHead().Hash)
                doc.Editor.WriteMessage("\nĐã so bản vẽ với commit " + commitHash.Substring(0, 8) + " (không phải HEAD).\n");
        }

        /// <summary>Diff hai commit (chọn commit thứ hai trong hộp thoại).</summary>
        internal static void DiffTwoCommits(Document doc, LocalRepo repo)
        {
            var head = repo.Refs.ReadHead().Hash;
            if (head == null)
            {
                doc.Editor.WriteMessage("\nChưa có commit nào.\n");
                return;
            }
            var hashes = repo.Log(head, 200);
            using (var dialog = new CommitPickerDialog(hashes, repo))
            {
                if (AcApp.ShowModalDialog(dialog) != DialogResult.OK) return;
                if (dialog.First == null || dialog.Second == null) return;
                Snapshot from = repo.LoadSnapshot(dialog.First);
                Snapshot to = repo.LoadSnapshot(dialog.Second);
                var diff = Diff.DiffSnapshots(from, to);
                ShowChangeDiff(doc, repo, diff, "cadgit - Diff " + dialog.First.Substring(0, 8) + "..." + dialog.Second.Substring(0, 8));
            }
        }

        private static void ShowStatusDiff(Document doc, LocalRepo repo, AcadWorkingTree tree, StatusResult result)
        {
            var layerNames = new Dictionary<string, string>();
            foreach (var pair in tree.ListLayers())
                layerNames[pair.Key] = pair.Value.Name;
            var rows = new List<(string Kind, string? Type, string? Layer, string? OldLayer, string? Oid, string? Handle)>();
            var byHandle = new Dictionary<string, StatusItem>();
            foreach (var item in result.Items)
            {
                rows.Add((ToDiffKind(item.Kind), TypeOf(repo, item), item.Layer, item.OldLayer, item.Oid, item.Handle));
                if (item.Handle != null) byHandle[item.Handle] = item;
            }
            var groups = StatusPresentation.GroupByLayer(rows, layerNames);
            EnsurePalette(doc);
            DocUiRegistry.Get(doc).Diff!.Show(groups);
            if (!DrawMap(doc, repo, result)) WriteTruncated(doc);
            doc.Editor.WriteMessage("\nDiff: " + result.Items.Count + " mục.\n");
        }

        private static void ShowChangeDiff(Document doc, LocalRepo repo, DiffResult diff, string title)
        {
            var rows = new List<(string Kind, string? Type, string? Layer, string? OldLayer, string? Oid, string? Handle)>();
            foreach (var change in diff.Changes)
            {
                string kind = change.Kind == ChangeKind.Add ? StatusKind.New
                    : change.Kind == ChangeKind.Delete ? StatusKind.Deleted
                    : change.Kind == ChangeKind.Move ? StatusKind.Moved : StatusKind.Modified;
                rows.Add((kind, TypeOfBlob(repo, change.NewBlob ?? change.OldBlob), change.NewLayer, change.OldLayer, change.Oid, null));
            }
            var groups = StatusPresentation.GroupByLayer(rows, new Dictionary<string, string>());
            EnsurePalette(doc);
            DocUiRegistry.Get(doc).Diff!.Show(groups);
            if (!DrawChangeMap(doc, repo, diff)) WriteTruncated(doc);
            doc.Editor.WriteMessage("\nDiff: " + diff.Changes.Count + " mục.\n");
        }

        private static void WriteTruncated(Document doc)
        {
            doc.Editor.WriteMessage("\nQuá nhiều thay đổi: bản vẽ chỉ tô " + MaxOverlayShapes
                + " hình đầu tiên, phần còn lại KHÔNG được tô. Danh sách trong palette vẫn đủ mọi mục.\n");
        }

        private static string ToDiffKind(string statusKind)
        {
            // Giữ nguyên loại status (đã có màu + nhãn riêng).
            return statusKind;
        }

        private static void EnsurePalette(Document doc)
        {
            var ui = DocUiRegistry.Get(doc);
            if (ui.DiffOverlay == null) ui.DiffOverlay = new TransientOverlay();
            ui.DiffOverlay.Clear();
            if (ui.Diff == null)
            {
                var palette = new DiffPalette("cadgit - Diff");
                ui.Diff = palette;
                palette.RowActivated += (s, handle) => PaletteAction.Run(doc, "CG_DIFF zoom",
                    () => ZoomHelper.ZoomToHandle(doc, handle));
                palette.Closed += (s, e) =>
                {
                    if (ui.Diff == palette)
                    {
                        ui.Diff = null;
                        DocUiRegistry.ClearWhenShown(doc, ui.DiffOverlay);
                    }
                    // Sự kiện chạy từ chính palette: giải phóng sau.
                    UiThread.Post(palette.Dispose);
                };
            }
        }

        /// <summary>Vẽ bản đồ tạm cho diff working-copy: entity mới/sửa highlight,
        /// bản cũ của sửa + đã xóa vẽ bóng ma (xám/đỏ). False khi còn mục không vẽ vì đã đủ
        /// `MaxOverlayShapes`.</summary>
        private static bool DrawMap(Document doc, LocalRepo repo, StatusResult result)
        {
            var overlay = DocUiRegistry.Get(doc).DiffOverlay;
            bool complete = true;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var layer0 = LayerZeroId(doc.Database, tr);
                foreach (var item in result.Items)
                {
                    bool ghosted = (item.Kind == StatusKind.Modified || item.Kind == StatusKind.Deleted) && item.OldBlob != null;
                    bool lit = (item.Kind == StatusKind.New || item.Kind == StatusKind.Modified || item.Kind == StatusKind.Conflicted) && item.Handle != null;
                    int shapes = (ghosted ? 1 : 0) + (lit ? 1 : 0);
                    if (shapes == 0) continue;
                    if (overlay.Count + shapes > MaxOverlayShapes)
                    {
                        complete = false;
                        break;
                    }
                    try
                    {
                        if (ghosted)
                        {
                            var ghost = GhostFromBlob(repo, item.OldBlob!, doc.Database, tr, layer0,
                                item.Kind == StatusKind.Deleted ? StatusPresentation.TransientAci.DeletedGhost : 8);
                            if (ghost != null) overlay.Ghost(ghost, ghost.ColorIndex);
                        }
                        if (lit)
                        {
                            var id = doc.Database.GetObjectId(false, new Handle(Convert.ToInt64(item.Handle, 16)), 0);
                            var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
                            overlay.Highlight(entity);
                        }
                    }
                    catch (System.Exception ex) when (ex is Autodesk.AutoCAD.Runtime.Exception || ex is MappingException)
                    {
                        CadGitLog.Warn("skipping diff draw: " + ex.Message);
                    }
                }
                tr.Commit();
            }
            return complete;
        }

        private static bool DrawChangeMap(Document doc, LocalRepo repo, DiffResult diff)
        {
            var overlay = DocUiRegistry.Get(doc).DiffOverlay;
            bool complete = true;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var layer0 = LayerZeroId(doc.Database, tr);
                foreach (var change in diff.Changes)
                {
                    if ((change.Kind != ChangeKind.Modify && change.Kind != ChangeKind.Delete) || change.OldBlob == null) continue;
                    if (overlay.Count >= MaxOverlayShapes)
                    {
                        complete = false;
                        break;
                    }
                    try
                    {
                        var ghost = GhostFromBlob(repo, change.OldBlob, doc.Database, tr, layer0, 8);
                        if (ghost != null) overlay.Ghost(ghost, ghost.ColorIndex);
                    }
                    catch (System.Exception ex) when (ex is Autodesk.AutoCAD.Runtime.Exception || ex is MappingException)
                    {
                        CadGitLog.Warn("skipping diff draw: " + ex.Message);
                    }
                }
                tr.Commit();
            }
            return complete;
        }

        private static Entity? GhostFromBlob(LocalRepo repo, string blobHash, Database db, Transaction tr, ObjectId layerId, int aci)
        {
            var stored = repo.Objects.Get(blobHash);
            var wt = EntityConverter.FromBlob(stored.Body);
            var geom = (JObject)wt["geom"]!;
            var props = (JObject)wt["props"]!;
            string type = (string)wt["type"]!;
            var ghost = AcadWriter.Create(type, geom, props, db, tr, layerId);
            ghost.ColorIndex = (short)aci;
            return ghost;
        }

        private static string? TypeOf(LocalRepo repo, StatusItem item)
        {
            string? hash = item.Blob ?? item.OldBlob;
            if (hash == null) return null;
            return TypeOfBlob(repo, hash);
        }

        private static string? TypeOfBlob(LocalRepo repo, string? hash)
        {
            // Object chưa commit thì blob chưa có trong kho: hỏi trước, không ném lỗi cho từng dòng.
            if (hash == null || !repo.Objects.Has(hash)) return null;
            try
            {
                var blob = JObject.Parse(repo.Objects.Get(hash).Body);
                if (blob["type"] is JValue v && v.Type == JTokenType.String)
                    return (string)v.Value!;
            }
            catch (System.Exception)
            {
            }
            return null;
        }

        private static ObjectId LayerZeroId(Database db, Transaction tr)
        {
            var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            return table["0"];
        }

        private sealed class CommitPickerDialog : Form
        {
            private readonly ListBox _firstBox;
            private readonly ListBox _secondBox;

            public string? First { get; private set; }
            public string? Second { get; private set; }

            public CommitPickerDialog(IReadOnlyList<string> hashes, LocalRepo repo)
            {
                Text = "cadgit - Chọn hai commit để so";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new System.Drawing.Size(520, 340);
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                Font = new System.Drawing.Font("Segoe UI", 9f);
                AutoScaleDimensions = new System.Drawing.SizeF(96f, 96f);
                AutoScaleMode = AutoScaleMode.Dpi;

                _firstBox = new ListBox { Location = new System.Drawing.Point(16, 36), Size = new System.Drawing.Size(488, 110) };
                _secondBox = new ListBox { Location = new System.Drawing.Point(16, 182), Size = new System.Drawing.Size(488, 110) };
                foreach (var hash in hashes)
                {
                    string label;
                    try
                    {
                        var commit = repo.ReadCommit(hash);
                        label = hash.Substring(0, 8) + " " + commit.Message;
                    }
                    catch (System.Exception)
                    {
                        label = hash.Substring(0, 8);
                    }
                    _firstBox.Items.Add(label);
                    _secondBox.Items.Add(label);
                }
                if (_firstBox.Items.Count > 0) _firstBox.SelectedIndex = 0;
                if (_secondBox.Items.Count > 0) _secondBox.SelectedIndex = 0;
                var firstLabel = new Label { Text = "Từ commit:", Location = new System.Drawing.Point(16, 12), Size = new System.Drawing.Size(488, 20) };
                var secondLabel = new Label { Text = "Tới commit:", Location = new System.Drawing.Point(16, 158), Size = new System.Drawing.Size(488, 20) };
                var okButton = new Button { Text = "So sánh", DialogResult = DialogResult.OK, Location = new System.Drawing.Point(324, 300), Size = new System.Drawing.Size(96, 28) };
                var cancelButton = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Location = new System.Drawing.Point(428, 300), Size = new System.Drawing.Size(76, 28) };
                okButton.Click += (s, e) =>
                {
                    if (_firstBox.SelectedIndex < 0 || _secondBox.SelectedIndex < 0) return;
                    First = hashes[_firstBox.SelectedIndex];
                    Second = hashes[_secondBox.SelectedIndex];
                };

                Controls.Add(firstLabel);
                Controls.Add(_firstBox);
                Controls.Add(secondLabel);
                Controls.Add(_secondBox);
                Controls.Add(okButton);
                Controls.Add(cancelButton);
                AcceptButton = okButton;
                CancelButton = cancelButton;
            }
        }
    }
}
