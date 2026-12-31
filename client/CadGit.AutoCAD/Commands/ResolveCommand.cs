using System;
using System.Collections.Generic;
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
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>
    /// `CG_RESOLVE`: palette xung đột (sửa–sửa, xóa–sửa, sửa–xóa, layer–layer,
    /// layer-props); chọn dòng thì làm sáng bản của mình + bóng bản gốc (xám) và bản
    /// của họ (tím) + zoom; giữ/take/keep-both theo loại; hết thì nhắn merge → commit hai cha. Lựa chọn
    /// đã áp được nhớ trong `.cadgit`: mở lại thì điền sẵn, đã giải hết thì hỏi
    /// lời nhắn ngay. "Hủy merge" đưa bản vẽ về HEAD.
    /// </summary>
    public class ResolveCommand
    {
        [CommandMethod("CG_RESOLVE")]
        public void Resolve()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                if (CommandHelpers.RefuseWhileEditingBlock(doc, "CG_RESOLVE")) return;
                string? repoDir = FetchPushCommands.RequireRepo(doc);
                if (repoDir == null) return;
                if (!SyncGuard.Check(doc, "trước CG_RESOLVE")) return;
                var repo = LocalRepo.Open(repoDir);
                var session = MergeSession.Load(repo);
                if (session != null && session.Conflicts.Count == 0)
                {
                    CloseResolvePalette(DocUiRegistry.Get(doc));
                    ed.WriteMessage("\nĐã giải hết xung đột; còn bước tạo commit merge.\n");
                    // Hủy hộp lời nhắn thì mở palette, để đổi lựa chọn hoặc hủy merge được.
                    if (FinishMerge(doc, repo)) return;
                }
                OpenPalette(doc, repo);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_RESOLVE: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Lúc mở bảng đọc chi tiết tối đa bấy nhiêu mili giây; phần chưa xong hiện dần sau đó.</summary>
        private const int DetailNowMs = 100;

        /// <summary>Chỉ cho `CG_SELFTEST`: thời gian mở bảng gần nhất.</summary>
        internal static long LastOpenMsForTest = -1;

        public static void OpenPalette(Document doc, LocalRepo repo)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var session = MergeSession.Load(repo);
            if (session == null)
            {
                doc.Editor.WriteMessage("\nKhông có merge nào đang dở.\n");
                return;
            }
            var ui = DocUiRegistry.Get(doc);
            if (ui.Log != null) { ui.Log.Dispose(); ui.Log = null; }
            // Một palette giải xung đột cho mỗi bản vẽ. Trước đây CG_RESOLVE sau
            // CG_MERGE (hay Áp dụng còn sót) mở thêm palette, palette cũ vẫn hiện danh sách cũ.
            CloseResolvePalette(ui);
            var palette = new ResolvePalette();
            ui.Resolve = palette;
            var source = new ConflictSource(repo, session);
            var rows = source.BuildRows();
            var handles = new HandleSource(doc, repo);
            palette.RowSelected += (s, row) =>
            {
                if (row.Comparison == null) source.ReadDetail(row).ApplyTo(row);
                PaletteAction.Run(doc, "CG_RESOLVE xem trước", () => Preview(doc, source, handles, row.Key));
            };
            palette.PreviewCleared += (s, e) => DocUiRegistry.ClearWhenShown(doc, ui.ResolveOverlay);
            palette.ApplyClicked += (s, e) => PaletteAction.Run(doc, "CG_RESOLVE Áp dụng", () =>
            {
                if (CommandHelpers.RefuseWhileEditingBlock(doc, "CG_RESOLVE")) return;
                // Mở lại kho: cấu hình có thể đã đổi từ lúc palette mở.
                var now = LocalRepo.Open(repo.RepoDir);
                if (now.ReadMergeHead() != null)
                {
                    ResolveChoices(doc, now, ChangedChoices(rows));
                    doc.Editor.WriteMessage("\nĐã áp lựa chọn.\n");
                }
                var remaining = MergeSession.Load(now);
                if (remaining != null && remaining.Conflicts.Count == 0)
                {
                    // Hết xung đột: đóng palette (danh sách đã cũ) rồi hỏi lời nhắn merge.
                    CloseResolvePalette(ui);
                    if (!FinishMerge(doc, now))
                        doc.Editor.WriteMessage("\nMerge còn dở, lựa chọn đã được nhớ. Chạy CG_RESOLVE để làm tiếp.\n");
                }
                else
                {
                    CloseResolvePalette(ui);
                    OpenPalette(doc, now);
                }
            });
            palette.AbortClicked += (s, e) => PaletteAction.Run(doc, "CG_RESOLVE Hủy merge", () =>
            {
                if (CommandHelpers.RefuseWhileEditingBlock(doc, "CG_RESOLVE")) return;
                if (!ConfirmAbort()) return;
                var now = LocalRepo.Open(repo.RepoDir);
                if (now.ReadMergeHead() == null)
                {
                    CloseResolvePalette(ui);
                    doc.Editor.WriteMessage("\nKhông có merge nào đang dở.\n");
                    return;
                }
                if (!SyncGuard.Check(doc, "trước khi hủy merge")) return;
                string head = AbortMergeCore(doc, now);
                doc.Editor.WriteMessage("\nĐã hủy merge, bản vẽ về HEAD " + head.Substring(0, 8) + ".\n");
                CadGitLog.Info("CG_RESOLVE: hủy merge");
                if (PluginSettings.Load().AutoSaveQsave) CommandHelpers.Qsave(doc);
            });
            palette.Closed += (s, e) =>
            {
                // Nút Đóng hoặc X của khung: bỏ hình xem trước; giải phóng sau vì sự kiện
                // chạy từ chính palette.
                if (ui.Resolve == palette)
                {
                    ui.Resolve = null;
                    DocUiRegistry.ClearWhenShown(doc, ui.ResolveOverlay);
                }
                PaletteAction.DisposeLater(palette);
            };
            palette.Show(rows, new ConflictDetailLoader(rows, source.ReadDetail, DetailNowMs));
            LastOpenMsForTest = clock.ElapsedMilliseconds;
            doc.Editor.WriteMessage("\nCòn " + session.Conflicts.Count + " xung đột" +
                (session.Resolutions.Count > 0 ? " (đã giải " + session.Resolutions.Count + ")" : string.Empty) + ". Bôi đen một dòng để xem, tick các dòng cần giải, chọn cách giải rồi Áp dụng.\n");
        }

        /// <summary>Hỏi trước khi hủy merge (chung cho palette và `CG_CLEANUP`); mặc định là Không.</summary>
        internal static bool ConfirmAbort()
        {
            return MessageBox.Show(
                "Hủy merge đang dở? Các lựa chọn đã giải và chỗ sửa tay trên những object mà lần merge chạm vào sẽ mất; " +
                "các object đó trở về HEAD. Thay đổi chưa commit ở object khác được giữ.",
                "cadgit - Hủy merge",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        /// <summary>Phần "làm" của "Hủy merge" sau khi đã xác nhận; đóng palette vì danh sách hết hiệu lực.</summary>
        internal static string AbortMergeCore(Document doc, LocalRepo repo)
        {
            string head;
            using (doc.LockDocument())
            {
                var service = new SyncService(null!, NullSyncUi.Instance);
                head = service.AbortMerge(repo, new AcadWorkingTree(doc.Database));
            }
            CloseResolvePalette(DocUiRegistry.Get(doc));
            return head;
        }

        /// <summary>
        /// Ẩn ngay palette đang có của bản vẽ, giải phóng sau: hàm có thể chạy từ
        /// chính nút Áp dụng của palette đó.
        /// </summary>
        private static void CloseResolvePalette(DocUi ui)
        {
            // Hình xem trước đi cùng palette. Áp dụng (trước hộp lời nhắn merge,
            // nên cả khi hủy hộp), mở lại palette đều qua đây.
            ui.ResolveOverlay.Clear();
            var previous = ui.Resolve;
            if (previous == null) return;
            ui.Resolve = null;
            previous.Hide();
            PaletteAction.DisposeLater(previous);
        }

        /// <summary>
        /// Chỉ các dòng vừa bấm chọn: lựa chọn cũ đã lưu trong `.cadgit`, gửi lại thì
        /// ghi đè chỗ người dùng sửa tay sau khi áp.
        /// </summary>
        private static Dictionary<string, ConflictChoice> ChangedChoices(List<ConflictRow> rows)
        {
            var choices = new Dictionary<string, ConflictChoice>();
            foreach (var row in rows)
            {
                if (row.Changed && row.Choice.HasValue) choices[row.Key] = row.Choice.Value;
            }
            return choices;
        }

        /// <summary>Bản trong bản vẽ được làm sáng; bản gốc là bóng xám, bản của họ là bóng tím.</summary>
        private static void Preview(Document doc, ConflictSource source, HandleSource handles, string key)
        {
            try
            {
                var ui = DocUiRegistry.Get(doc);
                ui.ResolveOverlay.Clear();
                string? handle = handles.HandleOf(key);
                Newtonsoft.Json.Linq.JObject? @base = null;
                Newtonsoft.Json.Linq.JObject? theirs = null;
                try
                {
                    (@base, theirs) = source.Ghosts(key);
                }
                catch (CoreException ex)
                {
                    // Kho thiếu blob thì vẫn xem được bản của mình.
                    doc.Editor.WriteMessage("\nKhông đọc được bản gốc hoặc bản của họ: " + ex.Message + "\n");
                }
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var ghosts = new GhostFactory(doc.Database, tr);
                    var shapes = new List<Entity>();
                    Entity? mine = handle == null ? null
                        : (Entity)tr.GetObject(doc.Database.GetObjectId(false, new Handle(Convert.ToInt64(handle, 16)), 0), OpenMode.ForRead);
                    if (mine != null) shapes.Add(mine);
                    foreach (var (entity, aci) in new[] { (@base, StatusPresentation.TransientAci.OldGhost), (theirs, StatusPresentation.TransientAci.Conflict) })
                    {
                        if (entity == null) continue;
                        var parts = ghosts.CreateAll(entity);
                        ui.ResolveOverlay.GhostAll(parts, aci);
                        shapes.AddRange(parts);
                    }
                    var extents = GhostFactory.Union(shapes);
                    if (extents.HasValue) CommandHelpers.ZoomToExtents(doc, extents.Value);
                    if (mine != null) ui.ResolveOverlay.Highlight(mine);
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                doc.Editor.WriteMessage("\nKhông xem được xung đột: " + ex.Message + "\n");
            }
        }

        /// <summary>
        /// Tìm entity trong bản vẽ theo `oid`: bảng `oid` → handle dựng lúc mở palette,
        /// thay vì quét bản vẽ ở mỗi lần bấm dòng.
        /// </summary>
        private sealed class HandleSource
        {
            private readonly Document _doc;
            private readonly LocalRepo _repo;
            private IReadOnlyDictionary<string, string> _handles;

            public HandleSource(Document doc, LocalRepo repo)
            {
                _doc = doc;
                _repo = repo;
                _handles = Scan();
            }

            private IReadOnlyDictionary<string, string> Scan() =>
                new AcadWorkingTree(_doc.Database).HandlesByOid(_repo.Config.TrackedLayers);

            public string? HandleOf(string key)
            {
                // key là oid (xung đột object) hoặc "layer:KEY" (bỏ qua).
                if (key.StartsWith("layer:", StringComparison.Ordinal)) return null;
                if (_handles.TryGetValue(key, out string? known) && known != null && StillHolds(known, key)) return known;
                // Palette không modal: bản vẽ có thể đã đổi (U, vẽ lại) từ lúc dựng bảng.
                _handles = Scan();
                return _handles.TryGetValue(key, out string? found) ? found : null;
            }

            private bool StillHolds(string handle, string oid)
            {
                foreach (var entity in new AcadWorkingTree(_doc.Database).ReadEntities(new[] { handle }))
                    return entity.Oid == oid && _repo.Config.TrackedLayers.Contains(entity.LayerKey);
                return false;
            }
        }

        /// <summary>
        /// Phần "làm" của nút Áp dụng (tách khỏi palette): giải các xung
        /// đột đã chọn và áp kết quả lên bản vẽ. Dùng chung với `CG_SELFTEST`.
        /// </summary>
        internal static void ResolveChoices(Document doc, LocalRepo repo, IReadOnlyDictionary<string, ConflictChoice> choices)
        {
            // Nút Áp dụng của palette chạy ngoài lệnh: sửa bản vẽ phải giữ khóa tài liệu.
            using (doc.LockDocument())
            {
                var tree = new AcadWorkingTree(doc.Database);
                var service = new SyncService(null!, NullSyncUi.Instance);
                AsyncRunner.AwaitLocal(service.ResolveAsync(repo, tree, choices, null, default(System.Threading.CancellationToken)));
            }
        }

        /// <summary>
        /// Phần "làm" sau hộp lời nhắn merge (tách khỏi hộp thoại): commit
        /// hai cha, xóa `MERGE_HEAD`, ghi điểm đồng bộ. Dùng chung với `CG_SELFTEST`.
        /// </summary>
        internal static string FinishMergeCore(Document doc, LocalRepo repo, string message, CommitAuthor author)
        {
            using (doc.LockDocument())
            {
                var tree = new AcadWorkingTree(doc.Database);
                var service = new SyncService(null!, NullSyncUi.Instance);
                return AsyncRunner.AwaitLocal(service.FinishMergeAsync(
                    repo, tree, message, author, default(System.Threading.CancellationToken)));
            }
        }

        /// <summary>Chỉ cho `CG_SELFTEST`: thời gian `FinishMergeCore` của lần "Tạo commit merge" gần nhất; -1 khi chưa có.</summary>
        internal static long LastFinishMergeMsForTest = -1;

        /// <summary>Hỏi lời nhắn rồi tạo commit merge. False khi người dùng hủy hoặc chưa đăng nhập (merge còn dở).</summary>
        private static bool FinishMerge(Document doc, LocalRepo repo)
        {
            var author = RepoServer.AuthorFor(repo);
            if (author == null)
            {
                doc.Editor.WriteMessage("\nChưa đăng nhập lần nào (chạy CG_LOGIN trước).\n");
                return false;
            }
            using (var dialog = new MergeMessageDialog("Merge branch", RecentMessages.Load()))
            {
                if (AcApp.ShowModalDialog(dialog) != DialogResult.OK) return false;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string hash = FinishMergeCore(doc, repo, dialog.Message, author);
                clock.Stop();
                LastFinishMergeMsForTest = clock.ElapsedMilliseconds;
                RecentMessages.Push(dialog.Message);
                doc.Editor.WriteMessage("\nĐã tạo commit merge " + hash.Substring(0, 8) + ".\n");
                CadGitLog.Info("CG_RESOLVE: merge " + hash.Substring(0, 8) + " (" + clock.ElapsedMilliseconds + " ms)");
                int left = StatusService.Compute(repo, new AcadWorkingTree(doc.Database)).Items.Count;
                if (left > 0)
                    doc.Editor.WriteMessage("\nCòn " + left + " thay đổi chưa nằm trong commit merge (xem CG_STATUS).\n");
                if (PluginSettings.Load().AutoSaveQsave) CommandHelpers.Qsave(doc);
                return true;
            }
        }
    }
}
