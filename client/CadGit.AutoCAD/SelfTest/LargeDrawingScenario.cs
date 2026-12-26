using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.AutoCAD.Ui;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// đo các lệnh thường dùng trên bản vẽ lớn. Fixture tự dựng (không phải dữ
    /// liệu thật): 50.000 object gồm Line, Circle, LWPolyline, Text trên 10 layer.
    /// Chỉ dùng kho cục bộ: commit của "người khác" được ghi thẳng vào kho và vào
    /// `origin/main`, như trạng thái sau khi đã tải về, nên không gửi gì lên server.
    /// Kiểm kết quả đúng; thời gian chỉ ghi lại, không đặt ngưỡng (máy có thể đang tải).
    /// </summary>
    internal static class LargeDrawingScenario
    {
        private const int Count = 50000;
        private const int LayerCount = 10;
        private const int CommandTimeoutSeconds = 900;

        internal static async Task RunAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            r.Measurements["objects"] = Count;
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            var layers = Enumerable.Range(0, LayerCount).Select(i => "LON_" + i).ToList();
            var handles = new List<string>(Count);
            foreach (string layer in layers)
            {
                int offset = handles.Count;
                handles.AddRange(await ctx.AddEntitiesAsync(doc, layer, (db, tr) =>
                    Enumerable.Range(offset, Count / LayerCount).Select(i => Make(db, i)).ToList()).ConfigureAwait(false));
            }
            LocalRepo repo = await ctx.InitAsync(doc, layers, null).ConfigureAwait(false);

            // Mọi object đều mới: bảng 50.000 dòng, blob chưa có trong kho.
            await StatusCommandAsync(doc, r, "statusAllNewMs", Count + LayerCount).ConfigureAwait(false);
            await CommitDialogAsync(doc, r).ConfigureAwait(false);

            string first = await CommitAsync(ctx, doc, repo, r, "commitFirstMs", Count + LayerCount).ConfigureAwait(false);
            if (repo.LoadSnapshot(first).Objects.Count != Count)
                throw new ScenarioFailure("commit đầu phải có " + Count + " object, được " + repo.LoadSnapshot(first).Objects.Count);
            await StatusCommandAsync(doc, r, "statusCleanMs", 0).ConfigureAwait(false);

            for (int i = 0; i < 10; i++)
                await ctx.MoveAsync(doc, handles[i * (Count / 10) + 4], new Vector3d(1, 1, 0)).ConfigureAwait(false);
            await StatusCommandAsync(doc, r, "statusTenEditsMs", 10).ConfigureAwait(false);
            string second = await CommitAsync(ctx, doc, repo, r, "commitTenEditsMs", 10).ConfigureAwait(false);

            string target = handles[Count / 2];
            string oid = (await ctx.ReadOidAsync(doc, target).ConfigureAwait(false))!;
            var (theirs, blob) = CommitOfOther(repo, ctx.Author, second, oid);
            var clock = Stopwatch.StartNew();
            PullResult pulled = await ctx.ApplyPullAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["pullOneMs"] = clock.ElapsedMilliseconds;
            if (pulled.Outcome != PullOutcome.FastForward || pulled.Head != theirs)
                throw new ScenarioFailure("pull phải cập nhật nhanh tới commit của người khác, được " + pulled.Outcome);
            if (await ctx.ReadOidAsync(doc, target).ConfigureAwait(false) != oid)
                throw new ScenarioFailure("pull phải sửa tại chỗ (giữ handle " + target + ")");
            var blobs = await ctx.BlobsByOidAsync(doc, repo).ConfigureAwait(false);
            if (blobs[oid] != blob) throw new ScenarioFailure("object được pull không mang nội dung của người khác");

            // index.json phải đúng với bản vẽ sau pull dù chỉ đọc lại object đã đổi.
            Dictionary<string, IndexEntry> index = repo.ReadIndex();
            int wrong = index.Count(p => !blobs.TryGetValue(p.Key, out string? b) || b != p.Value.Blob);
            if (index.Count != Count || wrong > 0)
                throw new ScenarioFailure("index.json sau pull: " + index.Count + " mục, " + wrong + " mục khác bản vẽ");

            clock.Restart();
            await ctx.MoveAsync(doc, target, new Vector3d(3, 0, 0)).ConfigureAwait(false);
            clock.Restart();
            await UiThread.InvokeAsync(() => RevertCommand.RevertIds(doc, repo, new[] { "handle:" + target })).ConfigureAwait(false);
            r.Measurements["revertOneMs"] = clock.ElapsedMilliseconds;
            await StatusCommandAsync(doc, r, "statusAfterMs", 0).ConfigureAwait(false);
            await PreviewLookupAsync(doc, r, layers, target, oid).ConfigureAwait(false);
            await MultiSelectAsync(r).ConfigureAwait(false);

            await MoveAllAsync(doc, handles).ConfigureAwait(false);
            await CommandAsync(doc, r, "diffAllEditedMs", "CG_DIFF", "Diff: " + Count + " mục").ConfigureAwait(false);
            int shapes = await UiThread.InvokeAsync(() => DocUiRegistry.Get(doc).DiffOverlay.CountForTest).ConfigureAwait(false);
            r.Measurements["diffShapes"] = shapes;
            if (shapes == 0 || shapes > DiffCommand.MaxOverlayShapes)
                throw new ScenarioFailure("CG_DIFF phải vẽ từ 1 tới " + DiffCommand.MaxOverlayShapes + " hình, vẽ " + shapes);
            await CommandAsync(doc, r, "cleanupMs", "CG_CLEANUP", null).ConfigureAwait(false);
            r.Measurements["workingSetMb"] = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        }

        /// <summary>Gõ CG_COMMIT, đợi hộp Commit hiện đủ dòng, bỏ chọn, chọn lại, rồi Hủy.</summary>
        private static async Task CommitDialogAsync(Document doc, ScenarioResult r)
        {
            int rows = 0;
            bool isVirtual = false;
            CommandRun run = await CommandDriver.RunAsync(doc, "_.CG_COMMIT ", "CG_COMMIT", null,
                steps: new UiStep[]
                {
                    new DialogStep("cadgit - Commit", form =>
                    {
                        var list = UiAutomation.Find<ListView>(form);
                        isVirtual = list.VirtualMode;
                        rows = isVirtual ? list.VirtualListSize : list.Items.Count;
                        UiAutomation.Click(form, "Bỏ chọn");
                        UiAutomation.Click(form, "Chọn tất cả");
                        UiAutomation.Click(form, "Hủy");
                    }),
                }, timeoutSeconds: CommandTimeoutSeconds).ConfigureAwait(false);
            r.Measurements["commitDialogMs"] = run.Ms;
            // Danh sách ảo có thêm mỗi layer một dòng tiêu đề.
            int expected = Count + LayerCount + (isVirtual ? LayerCount : 0);
            if (rows != expected) throw new ScenarioFailure("hộp Commit phải có " + expected + " dòng, được " + rows);
        }

        /// <summary>Tìm entity để xem trước xung đột: bảng `oid` → handle và đọc một entity, so với quét cả bản vẽ.</summary>
        private static Task PreviewLookupAsync(Document doc, ScenarioResult r, IReadOnlyCollection<string> layers, string handle, string oid) =>
            UiThread.InvokeAsync(() =>
            {
                var tree = new AcadWorkingTree(doc.Database);
                var clock = Stopwatch.StartNew();
                int all = tree.ListEntities(layers).Count;
                r.Measurements["fullScanMs"] = clock.ElapsedMilliseconds;
                clock.Restart();
                var table = tree.HandlesByOid(layers);
                r.Measurements["oidTableMs"] = clock.ElapsedMilliseconds;
                clock.Restart();
                var one = tree.ReadEntities(new[] { handle });
                r.Measurements["readOneMs"] = clock.ElapsedMilliseconds;
                if (table.Count != all || table[oid] != handle || one.Count != 1 || one[0].Oid != oid)
                    throw new ScenarioFailure("bảng oid → handle phải có " + all + " mục và trỏ đúng entity, có " + table.Count);
            });

        /// <summary>Palette giải xung đột: chọn nhiều dòng rồi đặt chung một lựa chọn (dữ liệu dựng tại chỗ).</summary>
        private static async Task MultiSelectAsync(ScenarioResult r)
        {
            var all = ConflictModel.ValidChoices(ConflictKind.EditEdit);
            var layerOnly = ConflictModel.ValidChoices(ConflictKind.LayerProps);
            var rows = Enumerable.Range(0, 500).Select(i => new ConflictRow("k" + i, "Sửa - sửa", "object " + i, all)).ToList();
            rows.Add(new ConflictRow("layer:X", "Thuộc tính layer", "layer X", layerOnly));
            int previews = 0;
            ResolvePalette palette = await UiThread.InvokeAsync(() =>
            {
                var created = new ResolvePalette();
                created.RowSelected += (s, key) => previews++;
                created.Show(rows);
                return created;
            }).ConfigureAwait(false);
            try
            {
                await UiThread.InvokeAsync(() =>
                {
                    var list = UiAutomation.ListWithHeader(palette.ViewForTest, "Xung đột");
                    for (int i = 0; i < 500; i++) list.Items[i].Selected = true;
                }).ConfigureAwait(false);
                await Task.Delay(200).ConfigureAwait(false);
                await UiThread.InvokeAsync(() => UiAutomation.Click(palette.ViewForTest, "Lấy của họ")).ConfigureAwait(false);
                int chosen = rows.Count(c => c.Changed && c.Choice == ConflictChoice.TakeTheirs);
                r.Measurements["multiSelectChosen"] = chosen;
                if (chosen != 500 || rows[500].Changed) throw new ScenarioFailure("chọn 500 dòng rồi 'Lấy của họ' chỉ đặt được " + chosen + " dòng");
                if (previews != 1) throw new ScenarioFailure("chọn nhiều dòng phải chỉ xem trước dòng đầu, xem trước " + previews + " lần");
                await UiThread.InvokeAsync(() =>
                    UiAutomation.ListWithHeader(palette.ViewForTest, "Xung đột").Items[500].Selected = true).ConfigureAwait(false);
                await Task.Delay(200).ConfigureAwait(false);
                bool both = await UiThread.InvokeAsync(() =>
                    UiAutomation.Find<Button>(palette.ViewForTest, b => b.Text == "Giữ cả hai").Enabled).ConfigureAwait(false);
                if (both) throw new ScenarioFailure("'Giữ cả hai' phải tắt khi có dòng layer-props trong các dòng đã chọn");
            }
            finally
            {
                await UiThread.InvokeAsync(() => palette.Dispose()).ConfigureAwait(false);
            }
        }

        private static Task MoveAllAsync(Document doc, List<string> handles) =>
            UiThread.InvokeAsync(() =>
            {
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var shift = Matrix3d.Displacement(new Vector3d(0, 2, 0));
                    foreach (string handle in handles)
                    {
                        var id = doc.Database.GetObjectId(false, new Handle(Convert.ToInt64(handle, 16)), 0);
                        ((Entity)tr.GetObject(id, OpenMode.ForWrite)).TransformBy(shift);
                    }
                    tr.Commit();
                }
            });

        private static Entity Make(Database db, int i)
        {
            double x = (i % 250) * 10.0;
            double y = (i / 250) * 10.0;
            switch (i % 5)
            {
                case 0:
                case 4:
                    return new Line(new Point3d(x, y, 0), new Point3d(x + 8.0, y + 3.0, 0));
                case 1:
                    return new Circle(new Point3d(x, y, 0), Vector3d.ZAxis, 2.5);
                case 2:
                    var polyline = new Polyline();
                    for (int k = 0; k < 8; k++)
                        polyline.AddVertexAt(k, new Point2d(x + k, y + (k % 2) * 2.0), 0, 0, 0);
                    return polyline;
                default:
                    var text = new DBText();
                    text.SetDatabaseDefaults(db);
                    text.Position = new Point3d(x, y, 0);
                    text.Height = 1.5;
                    text.TextString = "T" + i;
                    return text;
            }
        }

        /// <summary>Commit con của `head`, sửa đúng một object, đặt vào `origin/main`.</summary>
        private static (string Commit, string Blob) CommitOfOther(LocalRepo repo, CommitAuthor author, string head, string oid)
        {
            Snapshot before = repo.LoadSnapshot(head);
            var state = before.Objects[oid];
            var (body, blob) = EntityConverter.ToBlob(new JObject
            {
                ["type"] = "Line",
                ["geom"] = new JObject { ["start"] = new JArray(1.0, 2.0, 0.0), ["end"] = new JArray(3.0, 4.0, 0.0) },
                ["props"] = new JObject { ["color"] = "bylayer", ["linetype"] = "bylayer", ["lineweight"] = "bylayer" },
            });
            repo.Objects.Put(ObjectKind.Blob, body);
            var objects = new Dictionary<string, SnapshotObject>();
            foreach (var pair in before.Objects) objects[pair.Key] = pair.Value;
            objects[oid] = new SnapshotObject(state.Layer, blob);
            string commit = repo.WriteCommitObject(new Snapshot(before.Layers, objects), new List<string>(), author,
                "selftest: người khác sửa 1 object", Reflog.NowUtc());
            repo.Refs.WriteRemote("main", commit);
            return (commit, blob);
        }

        /// <summary>Như CG_COMMIT: tính status, rồi commit mọi mục đã tick (không có hộp thoại).</summary>
        private static async Task<string> CommitAsync(Ctx ctx, Document doc, LocalRepo repo, ScenarioResult r, string label, int expected)
        {
            var clock = Stopwatch.StartNew();
            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            var ids = status.Items.Where(i => CommitModel.IsCommittable(i.Kind)).Select(i => i.Id).ToList();
            if (ids.Count != expected)
                throw new ScenarioFailure(label + ": phải có " + expected + " mục, được " + ids.Count);
            string hash = await ctx.CommitAsync(doc, repo, ids, "selftest: " + label).ConfigureAwait(false);
            r.Measurements[label] = clock.ElapsedMilliseconds;
            return hash;
        }

        private static Task StatusCommandAsync(Document doc, ScenarioResult r, string label, int expected) =>
            CommandAsync(doc, r, label, "CG_STATUS", "Trạng thái: " + expected + " mục");

        /// <summary>Gõ lệnh thật, đo tới khi lệnh xong và giao diện nhận việc trở lại.</summary>
        private static async Task CommandAsync(Document doc, ScenarioResult r, string label, string command, string? line)
        {
            CommandRun run = await CommandDriver.RunAsync(doc, "_." + command + " ", command,
                line == null ? null : new[] { line }, timeoutSeconds: CommandTimeoutSeconds).ConfigureAwait(false);
            r.Measurements[label] = run.Ms;
            CadGitLog.Info("SELFTEST large-drawing: " + label + " " + run.Ms + " ms");
        }
    }
}
