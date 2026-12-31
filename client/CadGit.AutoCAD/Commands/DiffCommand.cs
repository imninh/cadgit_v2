using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// `CG_DIFF`: so working copy với HEAD hoặc hai commit bất kỳ; tô màu tạm +
    /// danh sách nhóm theo layer. Bản làm việc: object đang có được làm sáng, bản cũ
    /// là bóng xám, object đã xóa là bóng đỏ. Hai commit: mọi hình vẽ từ blob, màu
    /// theo `CommitDiffModel.CommitLegend`. Hoàn toàn cục bộ (không mạng).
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

        /// <summary>Diff hai commit chọn trong hộp thoại; `selected` là commit đang chọn trong CG_LOG.</summary>
        internal static void DiffTwoCommits(Document doc, LocalRepo repo, string? selected)
        {
            var head = repo.Refs.ReadHead().Hash;
            if (head == null)
            {
                doc.Editor.WriteMessage("\nChưa có commit nào.\n");
                return;
            }
            using (var dialog = new CommitPickerDialog(repo.Log(head, 200), repo, selected))
            {
                if (AcApp.ShowModalDialog(dialog) != DialogResult.OK) return;
                if (dialog.First == null || dialog.Second == null) return;
                ShowCommitDiff(doc, repo, dialog.First, dialog.Second);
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
            var deleted = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in result.Items)
            {
                if (item.Handle == null && item.Oid != null && item.OldBlob != null) deleted[item.Oid] = item.OldBlob;
            }
            EnsurePalette(doc, row =>
            {
                if (row.Handle != null) ZoomHelper.ZoomToHandle(doc, row.Handle);
                else if (row.Oid != null && deleted.TryGetValue(row.Oid, out string? blob) && blob != null) ZoomToBlobs(doc, repo, new[] { blob });
            }).Show("Bản làm việc", groups, CommitDiffModel.WorkingLegend);
            if (!DrawMap(doc, repo, result)) WriteTruncated(doc);
            doc.Editor.WriteMessage("\nDiff: " + result.Items.Count + " mục.\n");
        }

        /// <summary>Danh sách và hình tạm của diff từ commit `first` tới commit `second`; không đụng bản vẽ.</summary>
        internal static void ShowCommitDiff(Document doc, LocalRepo repo, string first, string second)
        {
            var model = CommitDiffModel.Build(repo.LoadSnapshot(first), repo.LoadSnapshot(second),
                blob => TypeOfBlob(repo, blob), MaxOverlayShapes, blob => PartsOfBlob(repo, blob));
            EnsurePalette(doc, row =>
            {
                if (row.Oid != null) ZoomToBlobs(doc, repo, model.ShapesOf(row.Oid).Select(s => s.Blob));
            }).Show("Từ " + first.Substring(0, 8) + " tới " + second.Substring(0, 8),
                StatusPresentation.Group(model.Rows), CommitDiffModel.CommitLegend);
            int failed = DrawShapes(doc, repo, model.Shapes);
            if (model.Truncated) WriteTruncated(doc);
            if (failed > 0) doc.Editor.WriteMessage("\n" + failed + " hình không vẽ được (chi tiết trong tệp log của cadgit).\n");
            doc.Editor.WriteMessage("\nDiff: " + model.Rows.Count + " mục.\n");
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

        /// <summary>Palette diff của bản vẽ, đã xóa hình của lần trước. `zoom` thay cách zoom của lần trước.</summary>
        private static DiffPalette EnsurePalette(Document doc, Action<StatusRow> zoom)
        {
            var ui = DocUiRegistry.Get(doc);
            if (ui.DiffOverlay == null) ui.DiffOverlay = new TransientOverlay();
            ui.DiffOverlay.Clear();
            ui.DiffZoom = zoom;
            if (ui.Diff != null) return ui.Diff;
            var palette = new DiffPalette("cadgit - Diff");
            ui.Diff = palette;
            palette.RowActivated += (s, row) => PaletteAction.Run(doc, "CG_DIFF zoom", () => ui.DiffZoom?.Invoke(row));
            palette.Closed += (s, e) =>
            {
                if (ui.Diff == palette)
                {
                    ui.Diff = null;
                    ui.DiffZoom = null;
                    DocUiRegistry.ClearWhenShown(doc, ui.DiffOverlay);
                }
                // Sự kiện chạy từ chính palette: giải phóng sau.
                PaletteAction.DisposeLater(palette);
            };
            return palette;
        }

        /// <summary>Zoom tới hình dựng từ blob: dùng được cho object không có trong bản vẽ.</summary>
        private static void ZoomToBlobs(Document doc, LocalRepo repo, IEnumerable<string> blobs)
        {
            var shapes = new List<Entity>();
            try
            {
                Extents3d? extents;
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var ghosts = new GhostFactory(doc.Database, tr);
                    foreach (string blob in blobs) shapes.AddRange(ghosts.CreateAll(ReadEntity(repo, blob)));
                    extents = GhostFactory.Union(shapes);
                    tr.Commit();
                }
                if (extents.HasValue) CommandHelpers.ZoomToExtents(doc, extents.Value);
                else doc.Editor.WriteMessage("\nObject này không có khung để zoom.\n");
            }
            finally
            {
                foreach (var shape in shapes) shape.Dispose();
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
                var ghosts = new GhostFactory(doc.Database, tr);
                foreach (var item in result.Items)
                {
                    bool ghosted = (item.Kind == StatusKind.Modified || item.Kind == StatusKind.Deleted) && item.OldBlob != null;
                    bool lit = (item.Kind == StatusKind.New || item.Kind == StatusKind.Modified || item.Kind == StatusKind.Conflicted) && item.Handle != null;
                    if (!ghosted && !lit) continue;
                    int shapes = (ghosted ? PartsOfBlob(repo, item.OldBlob!) : 0) + (lit ? 1 : 0);
                    if (overlay.Count + shapes > MaxOverlayShapes)
                    {
                        complete = false;
                        break;
                    }
                    try
                    {
                        if (ghosted)
                        {
                            overlay.GhostAll(ghosts.CreateAll(ReadEntity(repo, item.OldBlob!)),
                                item.Kind == StatusKind.Deleted ? StatusPresentation.TransientAci.DeletedGhost : StatusPresentation.TransientAci.OldGhost);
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

        /// <summary>Vẽ các hình của diff hai commit; trả số hình không vẽ được.</summary>
        private static int DrawShapes(Document doc, LocalRepo repo, IReadOnlyList<DiffShape> shapes)
        {
            var overlay = DocUiRegistry.Get(doc).DiffOverlay;
            int failed = 0;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var ghosts = new GhostFactory(doc.Database, tr);
                foreach (var shape in shapes)
                {
                    try
                    {
                        overlay.GhostAll(ghosts.CreateAll(ReadEntity(repo, shape.Blob)), shape.Aci);
                    }
                    catch (System.Exception ex) when (ex is Autodesk.AutoCAD.Runtime.Exception || ex is MappingException || ex is CoreException)
                    {
                        failed++;
                        CadGitLog.Warn("skipping diff draw " + StatusPresentation.OidShort(shape.Oid) + ": " + ex.Message);
                    }
                }
                tr.Commit();
            }
            return failed;
        }

        private static JObject ReadEntity(LocalRepo repo, string blobHash) =>
            EntityConverter.FromBlob(repo.Objects.Get(blobHash).Body);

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

        /// <summary>Số hình tạm phải vẽ cho một blob: số phần của khối chèn, còn lại là 1.</summary>
        private static int PartsOfBlob(LocalRepo repo, string hash) =>
            TypeOfBlob(repo, hash) == Entities.BlockReference
                ? ((JArray)JObject.Parse(repo.Objects.Get(hash).Body)["geom"]!["parts"]!).Count
                : 1;

        private sealed class CommitPickerDialog : Form
        {
            private readonly ListBox _firstBox;
            private readonly ListBox _secondBox;
            private readonly Label _error;
            private readonly CommitPickModel _model;

            public string? First { get; private set; }
            public string? Second { get; private set; }

            public CommitPickerDialog(IReadOnlyList<string> hashes, LocalRepo repo, string? selected)
            {
                Text = "cadgit - Chọn hai commit để so";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new System.Drawing.Size(640, 384);
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                Font = new System.Drawing.Font("Segoe UI", 9f);
                AutoScaleDimensions = new System.Drawing.SizeF(96f, 96f);
                AutoScaleMode = AutoScaleMode.Dpi;

                var read = new Dictionary<string, CommitBody?>(StringComparer.Ordinal);
                CommitBody? Commit(string hash)
                {
                    if (!read.TryGetValue(hash, out CommitBody? body))
                    {
                        try
                        {
                            body = repo.ReadCommit(hash);
                        }
                        catch (CoreException ex)
                        {
                            CadGitLog.Warn("commit picker: " + hash.Substring(0, 8) + ": " + ex.Message);
                        }
                        read[hash] = body;
                    }
                    return body;
                }
                _model = new CommitPickModel(hashes, selected, hash => Commit(hash)?.Parents ?? new string[0]);

                _firstBox = new ListBox { Location = new System.Drawing.Point(16, 36), Size = new System.Drawing.Size(608, 116), IntegralHeight = false, HorizontalScrollbar = true };
                _secondBox = new ListBox { Location = new System.Drawing.Point(16, 188), Size = new System.Drawing.Size(608, 116), IntegralHeight = false, HorizontalScrollbar = true };
                foreach (var hash in _model.Hashes)
                {
                    string label = CommitPickModel.Label(hash, Commit(hash), TimeZoneInfo.Local);
                    _firstBox.Items.Add(label);
                    _secondBox.Items.Add(label);
                }
                _firstBox.SelectedIndex = _model.From;
                _secondBox.SelectedIndex = _model.To;
                var firstLabel = new Label { Text = "Từ commit (bản cũ):", Location = new System.Drawing.Point(16, 12), Size = new System.Drawing.Size(608, 20) };
                var secondLabel = new Label { Text = "Tới commit (bản mới):", Location = new System.Drawing.Point(16, 164), Size = new System.Drawing.Size(608, 20) };
                _error = new Label { Location = new System.Drawing.Point(16, 310), Size = new System.Drawing.Size(608, 22), ForeColor = System.Drawing.Color.FromArgb(207, 34, 46) };
                if (_model.To >= 0 && _model.From < 0) _error.Text = "Commit ở ô Tới là commit đầu tiên, không có commit cha. Hãy tự chọn ô Từ.";
                foreach (var box in new[] { _firstBox, _secondBox }) box.SelectedIndexChanged += (s, e) => _error.Text = string.Empty;
                var okButton = new Button { Text = "So sánh", Location = new System.Drawing.Point(444, 342), Size = new System.Drawing.Size(96, 28) };
                var cancelButton = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Location = new System.Drawing.Point(548, 342), Size = new System.Drawing.Size(76, 28) };
                okButton.Click += (s, e) =>
                {
                    string? problem = CommitPickModel.Validate(_firstBox.SelectedIndex, _secondBox.SelectedIndex);
                    if (problem != null)
                    {
                        _error.Text = problem;
                        return;
                    }
                    First = _model.Hashes[_firstBox.SelectedIndex];
                    Second = _model.Hashes[_secondBox.SelectedIndex];
                    DialogResult = DialogResult.OK;
                };

                Controls.Add(firstLabel);
                Controls.Add(_firstBox);
                Controls.Add(secondLabel);
                Controls.Add(_secondBox);
                Controls.Add(_error);
                Controls.Add(okButton);
                Controls.Add(cancelButton);
                AcceptButton = okButton;
                CancelButton = cancelButton;
            }
        }
    }
}
