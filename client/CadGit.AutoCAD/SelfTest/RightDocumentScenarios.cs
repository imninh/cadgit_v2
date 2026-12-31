using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Kịch bản chọn đúng bản vẽ khi mở nhiều cửa sổ, chia vào ba suite
    /// `single`, `multi`, `commands`. Lỗi được gom lại tới cuối kịch bản, để một lần
    /// chạy trên mã cũ cho thấy hết các mục hỏng.
    /// </summary>
    internal static class RightDocumentScenarios
    {
        private static Line L(double x1, double y1, double x2, double y2) =>
            new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));

        private static void ThrowIfAny(List<string> failures)
        {
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        private static string Describe(System.Exception ex) => ex.GetType().Name + ": " + ex.Message;

        private static Task<string> SwitchToAsync(Ctx ctx, Document doc, LocalRepo repo, string branch) =>
            ctx.OnUi(doc, () => AsyncRunner.AwaitLocal(
                new SyncService(null!, NullSyncUi.Instance).SwitchAsync(repo, new AcadWorkingTree(doc.Database), branch)));

        private static Task<string> CreateBranchAsync(Ctx ctx, Document doc, LocalRepo repo, string branch) =>
            ctx.OnUi(doc, () => AsyncRunner.AwaitLocal(new SyncService(null!, NullSyncUi.Instance).BranchAsync(repo, branch)));

        private static Task<bool> EditLayerAsync(Ctx ctx, Document doc, string layer, Action<LayerTableRecord, Transaction> edit) =>
            ctx.OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var table = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                    edit((LayerTableRecord)tr.GetObject(table[layer], OpenMode.ForWrite), tr);
                    tr.Commit();
                }
                return true;
            });

        private static Task<T> ReadLayerAsync<T>(Ctx ctx, Document doc, string layer, Func<LayerTableRecord, Transaction, T> read) =>
            ctx.OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var table = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                    T value = read((LayerTableRecord)tr.GetObject(table[layer], OpenMode.ForRead), tr);
                    tr.Commit();
                    return value;
                }
            });

        private static Task<int> CountEntitiesAsync(Ctx ctx, Document doc) =>
            ctx.OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                    int count = model.Cast<ObjectId>().Count();
                    tr.Commit();
                    return count;
                }
            });

        // ================================================================ single

        /// <summary>
        /// Layer khóa. Commit object mới (ghi oid), rồi chuyển nhánh qua lại với đủ
        /// loại thao tác: sửa (Line, Polyline2d, Polyline3d, Text), xóa, tạo, đổi layer.
        /// </summary>
        internal static async Task LockedLayerAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            const string locked = "KHOA";
            var failures = new List<string>();
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(doc, locked, (db, tr) =>
            {
                var text = new DBText();
                text.SetDatabaseDefaults(db);
                text.Position = new Point3d(0, 40, 0);
                text.Height = 2;
                text.TextString = "khóa";
                return new Entity[]
                {
                    L(0, 0, 10, 0), L(0, 5, 10, 5), L(0, 10, 10, 10),
                    new Polyline2d(Poly2dType.SimplePoly, new Point3dCollection { new Point3d(0, 20, 0), new Point3d(5, 25, 0), new Point3d(10, 20, 0) },
                        0, false, 0, 0, new DoubleCollection { 0, 0, 0 }),
                    new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection { new Point3d(0, 30, 1), new Point3d(5, 35, 2), new Point3d(10, 30, 3) }, false),
                    text,
                };
            }).ConfigureAwait(false);
            await ctx.AddEntitiesAsync(doc, "MO", (db, tr) => new Entity[] { L(0, 50, 10, 50) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(doc, new[] { locked, "MO" }, null).ConfigureAwait(false);
            Task<bool> SetLock(bool on) => EditLayerAsync(ctx, doc, locked, (layer, tr) => layer.IsLocked = on);
            Task<bool> IsLocked() => ReadLayerAsync(ctx, doc, locked, (layer, tr) => layer.IsLocked);

            await SetLock(true).ConfigureAwait(false);
            try
            {
                await ctx.CommitAllAsync(doc, repo, "selftest: commit khi layer khóa").ConfigureAwait(false);
            }
            catch (System.Exception ex) when (!(ex is ScenarioFailure))
            {
                r.Measurements["commitError"] = Describe(ex);
                failures.Add("commit object trên layer khóa lỗi: " + Describe(ex));
                // Commit hỏng giữa chừng: làm lại từ đầu ở kho mới để kiểm tiếp phần chuyển nhánh.
                await SetLock(false).ConfigureAwait(false);
                string dir = CommandHelpers.RepoDirOf(await UiThread.InvokeAsync(() => doc.Name).ConfigureAwait(false));
                Directory.Delete(dir, true);
                repo = await ctx.InitAsync(doc, new[] { locked, "MO" }, null).ConfigureAwait(false);
                await ctx.CommitAllAsync(doc, repo, "selftest: base").ConfigureAwait(false);
            }
            if (failures.Count == 0 && !await IsLocked().ConfigureAwait(false)) failures.Add("commit xong layer không còn khóa");

            await SetLock(false).ConfigureAwait(false);
            Dictionary<string, string> main = await ctx.BlobsByOidAsync(doc, repo).ConfigureAwait(false);
            await CreateBranchAsync(ctx, doc, repo, "phu").ConfigureAwait(false);
            await SwitchToAsync(ctx, doc, repo, "phu").ConfigureAwait(false);
            foreach (int i in new[] { 0, 3, 4, 5 })
                await ctx.MoveAsync(doc, h[i], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.EraseAsync(doc, h[1]).ConfigureAwait(false);
            await ctx.EditAsync(doc, h[2], (e, tr) => e.LayerId = Ctx.EnsureLayer(doc.Database, tr, "MO")).ConfigureAwait(false);
            await ctx.AddEntitiesAsync(doc, locked, (db, tr) => new Entity[] { L(20, 0, 30, 0) }).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: nhánh phụ").ConfigureAwait(false);
            Dictionary<string, string> side = await ctx.BlobsByOidAsync(doc, repo).ConfigureAwait(false);

            await SetLock(true).ConfigureAwait(false);
            foreach (var (branch, expected) in new[] { ("main", main), ("phu", side) })
            {
                try
                {
                    await SwitchToAsync(ctx, doc, repo, branch).ConfigureAwait(false);
                }
                catch (System.Exception ex)
                {
                    failures.Add("chuyển sang " + branch + " khi layer khóa lỗi: " + Describe(ex));
                    break;
                }
                StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
                Dictionary<string, string> now = await ctx.BlobsByOidAsync(doc, repo).ConfigureAwait(false);
                bool stillLocked = await IsLocked().ConfigureAwait(false);
                r.Measurements[branch] = "status=" + Ctx.Describe(status) + " object=" + now.Count + " khóa=" + stillLocked;
                if (status.Items.Count != 0) failures.Add("sang " + branch + ": status phải sạch, được " + Ctx.Describe(status));
                if (now.Count != expected.Count || expected.Any(p => !now.TryGetValue(p.Key, out string? blob) || blob != p.Value))
                    failures.Add("sang " + branch + ": object không đúng bản của nhánh");
                if (!stillLocked) failures.Add("sang " + branch + ": layer không còn khóa");
            }
            ThrowIfAny(failures);
        }

        /// <summary>
        /// Linetype của layer từ nét đứt về `Continuous`, tên layer đổi hoa thường
        /// (bản vẽ a); mô tả layer do CLI hay DXF đưa vào kho (bản vẽ b).
        /// </summary>
        internal static async Task LayerPropsBackAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, "Tuong", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { "TUONG" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: nét liền").ConfigureAwait(false);
            await CreateBranchAsync(ctx, a, repo, "phu").ConfigureAwait(false);
            await SwitchToAsync(ctx, a, repo, "phu").ConfigureAwait(false);
            await ctx.OnUi(a, () => { a.Database.LoadLineTypeFile("DASHED", "acadiso.lin"); return true; }).ConfigureAwait(false);
            await EditLayerAsync(ctx, a, "Tuong", (layer, tr) =>
            {
                var types = (LinetypeTable)tr.GetObject(a.Database.LinetypeTableId, OpenMode.ForRead);
                layer.LinetypeObjectId = types["DASHED"];
                layer.Name = "TUONG";
            }).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: nét đứt, tên hoa").ConfigureAwait(false);
            Task<string> Look() => ReadLayerAsync(ctx, a, "TUONG", (layer, tr) =>
                layer.Name + "/" + ((LinetypeTableRecord)tr.GetObject(layer.LinetypeObjectId, OpenMode.ForRead)).Name);
            string side = await Look().ConfigureAwait(false);
            r.Measurements["phuBefore"] = side;
            if (side != "TUONG/DASHED") throw new ScenarioFailure("kịch bản dựng sai: layer phải là TUONG/DASHED, được " + side);
            foreach (var (branch, expected) in new[] { ("main", "Tuong/Continuous"), ("phu", "TUONG/DASHED") })
            {
                await SwitchToAsync(ctx, a, repo, branch).ConfigureAwait(false);
                string now = await Look().ConfigureAwait(false);
                StatusResult status = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
                r.Measurements[branch] = now + " status=" + Ctx.Describe(status);
                if (now != expected) failures.Add("sang " + branch + ": layer phải là " + expected + ", được " + now);
                if (status.Items.Count != 0)
                {
                    failures.Add("sang " + branch + ": status phải sạch, được " + Ctx.Describe(status));
                    break;
                }
            }

            // Commit có mô tả layer, dựng thẳng trong kho như CLI/DXF tạo ra, rồi áp vào bản vẽ.
            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(b, "NEN", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false);
            LocalRepo repoB = await ctx.InitAsync(b, new[] { "NEN" }, null).ConfigureAwait(false);
            string plain = await ctx.CommitAllAsync(b, repoB, "selftest: không mô tả").ConfigureAwait(false);
            const string description = "Nền nhà tầng 1";
            Snapshot head = repoB.LoadSnapshot(plain);
            var layers = new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance);
            foreach (var pair in head.Layers)
            {
                LayerProps p = pair.Value.Props;
                layers[pair.Key] = new LayerInfo(pair.Value.Name, new LayerProps(p.Color, p.Linetype, p.Lineweight, description));
            }
            var objects = new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance);
            foreach (var pair in head.Objects) objects[pair.Key] = pair.Value;
            repoB.CreateCommit(new Snapshot(layers, objects), new List<string>(), ctx.Author, "selftest: có mô tả",
                DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture), "selftest");
            await ReapplyAsync(ctx, b).ConfigureAwait(false);
            string inDrawing = await ReadLayerAsync(ctx, b, "NEN", (layer, tr) => layer.Description ?? string.Empty).ConfigureAwait(false);
            StatusResult statusB = await ctx.StatusAsync(b, repoB).ConfigureAwait(false);
            r.Measurements["description"] = "'" + inDrawing + "' status=" + Ctx.Describe(statusB);
            if (inDrawing != description) failures.Add("mô tả layer trong bản vẽ phải là '" + description + "', được '" + inDrawing + "'");
            if (statusB.Items.Count != 0) failures.Add("layer có mô tả: status phải sạch, được " + Ctx.Describe(statusB));
            ThrowIfAny(failures);
        }

        /// <summary>`SyncGuard.Check` với câu trả lời "Áp lại HEAD" truyền sẵn.</summary>
        private static async Task<bool> ReapplyAsync(Ctx ctx, Document doc)
        {
            await ctx.ActivateAsync(doc).ConfigureAwait(false);
            return await ctx.OnUi(doc, () =>
            {
                // Suite `multi` đã đặt câu trả lời riêng cho cả lần chạy: trả lại đúng cái đó.
                var before = SyncGuard.AnswerOverride;
                SyncGuard.AnswerOverride = (d, when) => true;
                try
                {
                    return SyncGuard.Check(doc, "trước CG_STATUS");
                }
                finally
                {
                    SyncGuard.AnswerOverride = before;
                }
            }).ConfigureAwait(false);
        }

        /// <summary>Áp 200 object cùng thiếu một linetype và một text style: tra và cảnh báo một lần, không phải 200 lần.</summary>
        internal static async Task MissingResourceOnceAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            const int each = 100;
            const string linetype = "p524-khong-co";
            const string style = "p524-kieu-khong-co";
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) =>
            {
                var text = new DBText();
                text.SetDatabaseDefaults(db);
                text.Position = new Point3d(0, 5, 0);
                text.Height = 2;
                text.TextString = "chữ";
                return new Entity[] { L(0, 0, 10, 0), text };
            }).ConfigureAwait(false);
            long offset = MultiDocScenarios.LogLength();
            long ms = await ctx.OnUi(doc, () =>
            {
                var tree = new AcadWorkingTree(doc.Database);
                var ops = new List<WtOperation>();
                foreach (WtEntity sample in tree.ListEntities(new[] { "SELFTEST" }))
                {
                    var geom = (JObject)sample.Geom!.DeepClone();
                    var props = (JObject)sample.Props!.DeepClone();
                    if (sample.Type == "Text") geom["style"] = style;
                    else props["linetype"] = linetype;
                    for (int i = 0; i < each; i++)
                        ops.Add(WtOperation.Create(Guid.NewGuid().ToString(), "SELFTEST", sample.Type, (JObject)geom.DeepClone(), (JObject)props.DeepClone()));
                }
                var clock = Stopwatch.StartNew();
                tree.ApplyOperations(ops);
                return clock.ElapsedMilliseconds;
            }).ConfigureAwait(false);
            string[] log = MultiDocScenarios.ReadLogFrom(offset).Split('\n');
            int linetypeWarnings = log.Count(l => l.Contains("missing linetype " + linetype));
            int styleWarnings = log.Count(l => l.Contains("missing text style " + style));
            int entities = await CountEntitiesAsync(ctx, doc).ConfigureAwait(false);
            r.Measurements["applyMs"] = ms;
            r.Measurements["linetypeWarnings"] = linetypeWarnings;
            r.Measurements["styleWarnings"] = styleWarnings;
            r.Measurements["entities"] = entities;
            if (entities != 2 + 2 * each) throw new ScenarioFailure("phải có " + (2 + 2 * each) + " entity, được " + entities);
            if (linetypeWarnings != 1 || styleWarnings != 1)
                throw new ScenarioFailure("mỗi tài nguyên thiếu phải tra và cảnh báo đúng 1 lần, được linetype " + linetypeWarnings + ", text style " + styleWarnings);
        }

        // ================================================================ multi

        /// <summary>
        /// Gõ `command` ở `doc`; ngay khi lệnh trả về (việc nền còn chạy) thì làm `leave`
        /// (chuyển hay đóng bản vẽ). Chờ một dòng log chứa một trong `until`, trả log mới.
        /// </summary>
        private static async Task<string> RunAndLeaveAsync(Document doc, string command, Action leave, string[] until, IList<UiStep>? steps = null)
        {
            long offset = MultiDocScenarios.LogLength();
            bool left = false;
            string? leaveError = null;
            CommandEventHandler handler = (s, e) =>
            {
                if (left || !string.Equals((e.GlobalCommandName ?? string.Empty).Trim(), command, StringComparison.OrdinalIgnoreCase)) return;
                left = true;
                UiThread.Post(() =>
                {
                    try
                    {
                        leave();
                    }
                    catch (System.Exception ex)
                    {
                        leaveError = Describe(ex);
                    }
                });
            };
            await UiThread.InvokeAsync(() =>
            {
                if (AcApp.DocumentManager.MdiActiveDocument != doc) AcApp.DocumentManager.MdiActiveDocument = doc;
                doc.CommandEnded += handler;
            }).ConfigureAwait(false);
            try
            {
                if (steps != null)
                    await CommandDriver.RunAsync(doc, "_." + command + " ", command, null, steps: steps).ConfigureAwait(false);
                else
                    await UiThread.InvokeAsync(() => doc.SendStringToExecute("_." + command + " ", true, false, false)).ConfigureAwait(false);
                var clock = Stopwatch.StartNew();
                string log = string.Empty;
                while (!until.Any(u => log.Contains(u)))
                {
                    if (clock.Elapsed.TotalSeconds > 60) throw new ScenarioFailure(command + ": quá 60 giây không thấy kết quả; log: " + log);
                    await Task.Delay(200).ConfigureAwait(false);
                    log = MultiDocScenarios.ReadLogFrom(offset);
                }
                // Chờ QSAVE (nếu lệnh gửi) và các việc UI còn lại.
                await Task.Delay(2000).ConfigureAwait(false);
                if (!left || leaveError != null)
                    throw new ScenarioFailure("kịch bản dựng sai: không rời được bản vẽ sau " + command + ": " + (leaveError ?? "không thấy CommandEnded"));
                return MultiDocScenarios.ReadLogFrom(offset);
            }
            finally
            {
                await UiThread.InvokeAsync(() =>
                {
                    try
                    {
                        if (!doc.IsDisposed) doc.CommandEnded -= handler;
                    }
                    catch (System.Exception)
                    {
                    }
                }).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Bản vẽ C là bản chép của A (file `.dwg` chép tay, không có kho). Nó mang cùng
        /// điểm đồng bộ nên không hàng rào nào chặn khi lệnh của A áp nhầm vào nó.
        /// </summary>
        private static async Task<Document> OpenCopyAsync(Ctx ctx, Document a)
        {
            await ctx.QsaveAsync(a).ConfigureAwait(false);
            string path = await UiThread.InvokeAsync(() => a.Name).ConfigureAwait(false);
            string copy = path.Substring(0, path.Length - "a.dwg".Length) + "c.dwg";
            File.Copy(path, copy, true);
            return await ctx.OpenPathAsync(copy).ConfigureAwait(false);
        }

        /// <summary>Hình và điểm đồng bộ của bản vẽ, để so trước và sau.</summary>
        private static Task<string> ContentAsync(Ctx ctx, Document doc) =>
            ctx.OnUi(doc, () =>
            {
                var tree = new AcadWorkingTree(doc.Database);
                return string.Join("; ", tree.ListEntities(new[] { "SELFTEST" }).Select(e => e.ToWorkingTreeObject().ToString(Newtonsoft.Json.Formatting.None)))
                    + " sync " + (tree.ReadSyncCommit() ?? "null");
            });

        private static Action Activate(Document doc) => () => AcApp.DocumentManager.MdiActiveDocument = doc;

        private static Task<string> SyncOfAsync(Ctx ctx, Document doc) =>
            ctx.OnUi(doc, () => new AcadWorkingTree(doc.Database).ReadSyncCommit() ?? "null");

        private static async Task<string> StatusTextAsync(Ctx ctx, Document doc, LocalRepo repo)
        {
            try
            {
                return Ctx.Describe(await ctx.StatusAsync(doc, repo).ConfigureAwait(false));
            }
            catch (CoreException ex)
            {
                return ex.Code.ToString();
            }
        }

        private static async Task<string> PushFromBAsync(Ctx ctx, MultiDocScenarios.Shared s, string lineB, CancellationToken ct)
        {
            await ctx.MoveAsync(s.B, lineB, new Vector3d(0, 3, 0)).ConfigureAwait(false);
            string hash = await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B dời đường", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);
            return hash;
        }

        /// <summary>CG_PULL, CG_COMMIT, CG_FETCH gọi ở A, người dùng sang bản vẽ C khi việc nền chưa xong. Kết quả phải vào A, C nguyên vẹn.</summary>
        internal static async Task OtherWindowAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            // Lệnh thật dùng token đã lưu của máy chủ này, không dùng token của `Ctx`.
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            var s = await MultiDocScenarios.SetupSharedAsync(ctx, ct, new[]
            {
                MultiDocScenarios.Part("SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }),
            }).ConfigureAwait(false);
            string lineB = await ctx.SameObjectAsync(s.A, s.HandlesA[0], s.B).ConfigureAwait(false);
            Document c = await OpenCopyAsync(ctx, s.A).ConfigureAwait(false);
            string original = await ContentAsync(ctx, c).ConfigureAwait(false);
            async Task RequireUntouchedC(string after)
            {
                bool same = await ContentAsync(ctx, c).ConfigureAwait(false) == original;
                r.Measurements["cUntouchedAfter" + after] = same;
                if (!same) failures.Add(after + " gọi ở A mà ghi vào bản vẽ C");
            }

            // CG_PULL.
            string pushed = await PushFromBAsync(ctx, s, lineB, ct).ConfigureAwait(false);
            string pullLog = await RunAndLeaveAsync(s.A, "CG_PULL", Activate(c),
                new[] { "CG_PULL: ", "gộp: error", "Exception: " }).ConfigureAwait(false);
            r.Measurements["pullLog"] = Lines(pullLog, "gộp", "CG_PULL");
            string status = await StatusTextAsync(ctx, s.A, s.RepoA).ConfigureAwait(false);
            r.Measurements["statusAAfterPull"] = status;
            if (await SyncOfAsync(ctx, s.A).ConfigureAwait(false) != pushed || status != "sạch")
                failures.Add("CG_PULL gọi ở A mà A không nhận commit (status " + status + ")");
            else if (await ctx.EntityJsonAsync(s.A, s.RepoA, s.HandlesA[0]).ConfigureAwait(false) != await ctx.EntityJsonAsync(s.B, s.RepoB, lineB).ConfigureAwait(false))
                failures.Add("CG_PULL xong mà đường ở A khác bản đã push");
            await RequireUntouchedC("CG_PULL").ConfigureAwait(false);
            // Mã cũ để A lệch: áp lại để phần sau vẫn kiểm được độc lập.
            if (failures.Count > 0) await ReapplyAsync(ctx, s.A).ConfigureAwait(false);

            // CG_COMMIT: hỏi chủ layer qua mạng rồi mới commit.
            string before = LocalRepo.Open(s.RepoA.RepoDir).Refs.ReadHead().Hash!;
            await ctx.MoveAsync(s.A, s.HandlesA[0], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            string commitLog = await RunAndLeaveAsync(s.A, "CG_COMMIT", Activate(c),
                new[] { "CG_COMMIT: ", "Exception: ", "layer: error" },
                new UiStep[]
                {
                    new DialogStep("cadgit - Commit", form =>
                    {
                        UiAutomation.Find<ComboBox>(form).Text = "selftest: commit rồi đổi cửa sổ";
                        UiAutomation.Click(form, "Commit");
                    }),
                }).ConfigureAwait(false);
            r.Measurements["commitLog"] = Lines(commitLog, "layer:", "CG_COMMIT");
            string after = LocalRepo.Open(s.RepoA.RepoDir).Refs.ReadHead().Hash!;
            string statusCommit = await StatusTextAsync(ctx, s.A, s.RepoA).ConfigureAwait(false);
            r.Measurements["statusAAfterCommit"] = statusCommit;
            if (after == before || statusCommit != "sạch")
                failures.Add("CG_COMMIT gọi ở A không thành (HEAD " + (after == before ? "không đổi" : "đã đổi") + ", status " + statusCommit + ")");
            await RequireUntouchedC("CG_COMMIT").ConfigureAwait(false);

            // CG_FETCH: không áp gì, nhưng dòng kết quả phải nằm ở dòng lệnh của A.
            string fetchLog = await RunAndLeaveAsync(s.A, "CG_FETCH", Activate(c), new[] { "Fetch: done", "Fetch: error" }).ConfigureAwait(false);
            r.Measurements["fetchLog"] = Lines(fetchLog, "Fetch");
            await RequireUntouchedC("CG_FETCH").ConfigureAwait(false);
            ThrowIfAny(failures);
        }

        /// <summary>Đóng bản vẽ A khi CG_PULL còn chạy nền. Không áp vào bản vẽ khác, kho của A không dời HEAD.</summary>
        internal static async Task ClosedWindowAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            // Lệnh thật dùng token đã lưu của máy chủ này, không dùng token của `Ctx`.
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            var s = await MultiDocScenarios.SetupSharedAsync(ctx, ct, new[]
            {
                MultiDocScenarios.Part("SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }),
            }).ConfigureAwait(false);
            await ctx.QsaveAsync(s.A).ConfigureAwait(false);
            string lineB = await ctx.SameObjectAsync(s.A, s.HandlesA[0], s.B).ConfigureAwait(false);
            await PushFromBAsync(ctx, s, lineB, ct).ConfigureAwait(false);
            Document c = await OpenCopyAsync(ctx, s.A).ConfigureAwait(false);
            string original = await ContentAsync(ctx, c).ConfigureAwait(false);
            string head = s.RepoA.Refs.ReadHead().Hash!;

            string path = await UiThread.InvokeAsync(() => s.A.Name).ConfigureAwait(false);
            string log = await RunAndLeaveAsync(s.A, "CG_PULL", () =>
                {
                    AcApp.DocumentManager.MdiActiveDocument = c;
                    s.A.CloseAndDiscard();
                    ctx.Forget(s.A);
                },
                new[] { "CG_PULL: ", "gộp: error", "Exception: ", "gộp: drawing closed" }).ConfigureAwait(false);
            r.Measurements["log"] = Lines(log, "gộp", "CG_PULL");
            string headAfter = LocalRepo.Open(s.RepoA.RepoDir).Refs.ReadHead().Hash!;
            bool untouched = await ContentAsync(ctx, c).ConfigureAwait(false) == original;
            r.Measurements["cUntouched"] = untouched;
            r.Measurements["headMoved"] = headAfter != head;
            if (!untouched) failures.Add("đóng A khi CG_PULL đang chạy mà kết quả bị ghi vào bản vẽ C");
            if (headAfter != head) failures.Add("bản vẽ A đã đóng mà kho của A vẫn dời HEAD");
            if (!log.Contains("drawing closed")) failures.Add("không báo rằng bản vẽ đã đóng");

            // Mở lại: A vẫn ở commit cũ, chạy lại CG_PULL được.
            Document reopened = await ctx.OpenPathAsync(path).ConfigureAwait(false);
            string status = await StatusTextAsync(ctx, reopened, LocalRepo.Open(s.RepoA.RepoDir)).ConfigureAwait(false);
            r.Measurements["reopened"] = status;
            if (status != "sạch") failures.Add("mở lại A phải sạch, được " + status);
            ThrowIfAny(failures);
        }

        private static string Lines(string log, params string[] fragments) =>
            string.Join(" | ", log.Split('\n').Select(l => l.Trim()).Where(l => !l.Contains("SELFTEST") && fragments.Any(f => l.Contains(f))));

        // ================================================================ commands

        /// <summary>
        /// Hoàn tác một commit bằng U (mất oid vừa ghi) rồi sửa tiếp. Hộp "Lệch điểm
        /// đồng bộ" phải nói sẽ mất 1 thay đổi; áp lại không được vẽ trùng object.
        /// </summary>
        internal static async Task ReapplyHeadAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "cmd: base").ConfigureAwait(false);
            // Hai đường giống hệt nhau: ghép theo nội dung vẫn phải ra hai oid khác nhau.
            await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 9, 10, 9), L(0, 9, 10, 9) }).ConfigureAwait(false);
            StatusResult pending = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            var ids = pending.Items.Select(i => i.Id).ToList();
            await ctx.RunAsCommandAsync(a, () => CommitCommand.CommitSelected(a, repo, ids, "cmd: thêm hai đường", ctx.Author)).ConfigureAwait(false);
            // Bản vẽ mở sau khi nạp plugin và chưa chạy lệnh CG_* nào vẫn được nghe U.
            bool askedAfterU = false;
            var later = new DialogStep("cadgit - Lệch điểm đồng bộ", form =>
            {
                askedAfterU = true;
                UiAutomation.Click(form, "Để sau");
            });
            try
            {
                CommandRun undo = await CommandDriver.RunAsync(a, "_.U ", "U", null, steps: new UiStep[] { later }, timeoutSeconds: 15).ConfigureAwait(false);
                r.Measurements["afterU"] = undo.Tail(2);
            }
            catch (ScenarioFailure ex)
            {
                r.Measurements["afterU"] = ex.Message;
            }
            if (!askedAfterU) failures.Add("U ở bản vẽ mở sau không hiện ngay hộp lệch điểm đồng bộ");
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);

            string asked = string.Empty;
            CommandRun run = await CommandDriver.RunAsync(a, "_.CG_STATUS ", "CG_STATUS", new[] { "Trạng thái: " }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Lệch điểm đồng bộ", form =>
                {
                    asked = string.Join(" ", UiAutomation.LabelTexts(form));
                    UiAutomation.Click(form, "Áp lại HEAD");
                }),
            }).ConfigureAwait(false);
            int entities = await CountEntitiesAsync(ctx, a).ConfigureAwait(false);
            StatusResult status = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["asked"] = asked;
            r.Measurements["run"] = run.Tail(3);
            r.Measurements["entities"] = entities;
            r.Measurements["status"] = Ctx.Describe(status);
            if (!asked.Contains("1 thay đổi chưa commit")) failures.Add("hộp hỏi không nêu 1 thay đổi chưa commit sẽ mất: " + asked);
            if (entities != 4) failures.Add("áp lại HEAD phải còn 4 entity, được " + entities);
            if (status.Items.Count != 0) failures.Add("áp lại HEAD xong status phải sạch, được " + Ctx.Describe(status));
            ThrowIfAny(failures);
        }

        /// <summary>
        /// CG_CLONE kho trống không để lại thư mục kho cạnh bản vẽ. Hủy khi đang
        /// gọi mạng và Hủy ngay sau khi việc nền xong đều báo "Đã hủy", không áp gì.
        /// </summary>
        internal static async Task CloneUnfinishedAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            string fullName = ctx.RemoteOwner + "/" + ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            string path = await UiThread.InvokeAsync(() => a.Name).ConfigureAwait(false);
            void RequireNothingLeft(string label)
            {
                string[] left = Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".cadgit*");
                r.Measurements["left" + label] = new JArray(left.Select(p => (object)Path.GetFileName(p)).ToArray());
                if (left.Length > 0) failures.Add(label + ": còn lại " + string.Join(", ", left.Select(Path.GetFileName)));
                foreach (string dir in left) Directory.Delete(dir, true);
            }
            var pick = new DialogStep("cadgit - Chọn kho bản vẽ cho CG_CLONE", form =>
            {
                UiAutomation.Find<TextBox>(form).Text = fullName;
                UiAutomation.Click(form, "Chọn");
            });

            CommandRun empty = await CommandDriver.RunAsync(a, "_.CG_CLONE ", "CG_CLONE", new[] { "Lỗi", "Đã clone" }, steps: new UiStep[] { pick }, allowError: true).ConfigureAwait(false);
            r.Measurements["empty"] = empty.Tail(1);
            if (!empty.Has("Lỗi")) failures.Add("clone kho trống phải báo lỗi, in: " + empty.Tail(2));
            RequireNothingLeft("EmptyRepo");

            // Hủy rồi mới tới lời gọi mạng: `CadGitClient` thật báo hủy. (Không bấm trong CG_CLONE được một
            // cách chắc chắn: hộp chọn kho là modal nên nút Hủy tắt, sau đó lời gọi chỉ mất vài mili giây.)
            bool networkApplied = false;
            CommandRun cancelled = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Lỗi", "Đã hủy", "việc nền xong" }, allowError: true, uiTrigger: () =>
                AsyncRunner.RunWithToken<bool>(a, "cadgit - Thử hủy", ctx.ServerUrl, ctx.Token,
                    async (client, token, progress) =>
                    {
                        await UiThread.InvokeAsync(() => ClickCancel("cadgit - Thử hủy")).ConfigureAwait(false);
                        await client.GetMeAsync(token).ConfigureAwait(false);
                        return true;
                    },
                    _ => "việc nền xong",
                    (d, v) => networkApplied = true,
                    clearTokenOn401: false)).ConfigureAwait(false);
            r.Measurements["cancelled"] = cancelled.Tail(1);
            if (!cancelled.Has("Đã hủy") || cancelled.Has("Lỗi") || networkApplied)
                failures.Add("hủy khi đang gọi mạng phải báo 'Đã hủy', in: " + cancelled.Tail(2));

            // Hủy ở khoảnh khắc việc nền vừa xong mà chưa áp.
            bool applied = false;
            CommandRun late = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Đã hủy", "việc nền xong" }, uiTrigger: () =>
                AsyncRunner.RunWithToken<bool>(a, "cadgit - Thử hủy muộn", ctx.ServerUrl, ctx.Token,
                    async (client, token, progress) =>
                    {
                        await UiThread.InvokeAsync(() => ClickCancel("cadgit - Thử hủy muộn")).ConfigureAwait(false);
                        return true;
                    },
                    _ => "việc nền xong",
                    (d, v) => applied = true,
                    clearTokenOn401: false)).ConfigureAwait(false);
            await Task.Delay(500).ConfigureAwait(false);
            r.Measurements["late"] = late.Tail(1);
            r.Measurements["lateApplied"] = applied;
            if (applied || !late.Has("Đã hủy")) failures.Add("bấm Hủy sau khi tải xong mà kết quả vẫn được áp");
            ThrowIfAny(failures);
        }

        private static void ClickCancel(string title)
        {
            ProgressWindow? window = System.Windows.Forms.Application.OpenForms.OfType<ProgressWindow>().FirstOrDefault(f => f.Text == title);
            if (window == null) throw new ScenarioFailure("không thấy hộp tiến trình '" + title + "'");
            UiAutomation.Click(window, "Hủy");
        }
    }
}
