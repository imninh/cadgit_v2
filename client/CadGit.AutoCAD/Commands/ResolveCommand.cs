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
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>
    /// `CG_RESOLVE`: palette xung đột (sửa–sửa, xóa–sửa, sửa–xóa, layer–layer,
    /// layer-props); chọn dòng tô sáng bản mình (tím) + bóng bản họ + zoom;
    /// giữ/take/keep-both theo loại; hết thì nhắn merge → commit hai cha. Lựa chọn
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

        public static void OpenPalette(Document doc, LocalRepo repo)
        {
            var session = MergeSession.Load(repo);
            if (session == null)
            {
                doc.Editor.WriteMessage("\nKhông có merge nào đang dở.\n");
                return;
            }
            var ui = DocUiRegistry.Get(doc);
            if (ui.Log != null) { ui.Log.Dispose(); ui.Log = null; }
            // một palette giải xung đột cho mỗi bản vẽ. Trước đây CG_RESOLVE sau
            // CG_MERGE (hay Áp dụng còn sót) mở thêm palette, palette cũ vẫn hiện danh sách cũ.
            CloseResolvePalette(ui);
            var palette = new ResolvePalette();
            ui.Resolve = palette;
            var rows = BuildRows(session);
            var source = new PreviewSource(doc, repo, session);
            palette.RowSelected += (s, key) => Preview(doc, source, key);
            palette.PreviewCleared += (s, e) => ui.ResolveOverlay.Clear();
            palette.ApplyClicked += (s, e) => FromPalette(doc, "Áp dụng", () =>
            {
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
            palette.AbortClicked += (s, e) => FromPalette(doc, "Hủy merge", () =>
            {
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
                    ui.ResolveOverlay.Clear();
                }
                UiThread.Post(palette.Dispose);
            };
            palette.Show(rows);
            doc.Editor.WriteMessage("\nCòn " + session.Conflicts.Count + " xung đột" +
                (session.Resolutions.Count > 0 ? " (đã giải " + session.Resolutions.Count + ")" : string.Empty) + ". Chọn dòng để xem, chọn cách giải rồi Áp dụng.\n");
        }

        /// <summary>
        /// Chạy phần xử lý nút của palette: ngoài lệnh AutoCAD nên lỗi phải bắt ở đây,
        /// không để thoát ra luồng giao diện.
        /// </summary>
        private static void FromPalette(Document doc, string button, Action action)
        {
            try
            {
                action();
            }
            catch (System.Exception ex)
            {
                doc.Editor.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_RESOLVE " + button + ": " + ex.GetType().Name + ": " + ex.Message);
            }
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
            // hình xem trước đi cùng palette. Áp dụng (trước hộp lời nhắn merge,
            // nên cả khi hủy hộp), mở lại palette đều qua đây.
            ui.ResolveOverlay.Clear();
            var previous = ui.Resolve;
            if (previous == null) return;
            ui.Resolve = null;
            previous.Hide();
            UiThread.Post(previous.Dispose);
        }

        private static List<ConflictRow> BuildRows(MergeSession session)
        {
            var rows = new List<ConflictRow>();
            foreach (var conflict in session.Conflicts)
            {
                rows.Add(new ConflictRow(
                    ConflictModel.ChoiceKey(conflict.Oid, conflict.Layer),
                    ConflictModel.KindText(conflict.Kind),
                    ConflictModel.Describe(conflict.Oid, conflict.Layer, conflict.Kind),
                    ConflictModel.ValidChoices(conflict.Kind)));
            }
            var pending = new HashSet<string>();
            foreach (var row in rows) pending.Add(row.Key);
            foreach (var done in session.Resolutions)
            {
                if (pending.Contains(done.Key)) continue;
                bool isLayer = done.Key.StartsWith("layer:", StringComparison.Ordinal);
                rows.Add(new ConflictRow(
                    done.Key,
                    ConflictModel.KindText(done.Kind),
                    ConflictModel.Describe(isLayer ? null : done.Key, isLayer ? done.Key.Substring(6) : null, done.Kind),
                    ConflictModel.ValidChoices(done.Kind),
                    done.Choice));
            }
            return rows;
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

        private static void Preview(Document doc, PreviewSource source, string key)
        {
            try
            {
                var ui = DocUiRegistry.Get(doc);
                ui.ResolveOverlay.Clear();
                // Bản của mình trong bản vẽ (tím) + bóng bản của họ.
                string? handle = source.HandleOf(key);
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    if (handle != null)
                    {
                        var id = doc.Database.GetObjectId(false, new Handle(Convert.ToInt64(handle, 16)), 0);
                        var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
                        CommandHelpers.ZoomToExtents(doc, entity.GeometricExtents);
                        ui.ResolveOverlay.Highlight(entity);
                    }
                    var theirs = source.TheirsOf(key);
                    if (theirs != null)
                    {
                        var layerTable = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                        var ghost = AcadWriter.Create(
                            (string)theirs["type"]!, (JObject)theirs["geom"]!, (JObject)theirs["props"]!,
                            doc.Database, tr, layerTable["0"]);
                        ui.ResolveOverlay.Ghost(ghost, StatusPresentation.TransientAci.Conflict);
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                doc.Editor.WriteMessage("\nKhông xem được xung đột: " + ex.Message + "\n");
            }
        }

        /// <summary>
        /// Dữ liệu xem trước của một palette: bảng `oid` → handle dựng lúc mở và cây
        /// của họ đọc một lần, thay vì quét bản vẽ và đọc cây ở mỗi lần bấm dòng.
        /// </summary>
        private sealed class PreviewSource
        {
            private readonly Document _doc;
            private readonly LocalRepo _repo;
            private readonly MergeSession _session;
            private IReadOnlyDictionary<string, string> _handles;
            private Snapshot? _theirs;

            public PreviewSource(Document doc, LocalRepo repo, MergeSession session)
            {
                _doc = doc;
                _repo = repo;
                _session = session;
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

            /// <summary>Bản của họ, null khi họ đã xóa hoặc kho thiếu dữ liệu.</summary>
            public JObject? TheirsOf(string key)
            {
                if (key.StartsWith("layer:", StringComparison.Ordinal)) return null;
                try
                {
                    _theirs ??= _repo.LoadSnapshot(_session.Theirs);
                    if (!_theirs.Objects.TryGetValue(key, out SnapshotObject? state) || state == null) return null;
                    return EntityConverter.FromBlob(_repo.Objects.Get(state.Blob).Body);
                }
                catch (System.Exception)
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Phần "làm" của nút Áp dụng (P5-14 tách khỏi palette): giải các xung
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
        /// Phần "làm" sau hộp lời nhắn merge (P5-14 tách khỏi hộp thoại): commit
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
