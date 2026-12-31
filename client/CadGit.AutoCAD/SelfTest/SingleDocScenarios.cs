using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Suite `single`: các kịch bản một bản vẽ thay cho các mục
    /// checklist không cần mắt người. Mỗi kịch bản độc lập: bản vẽ riêng do
    /// script tạo sẵn (`&lt;id&gt;-a.dwg`, `&lt;id&gt;-b.dwg` trong `scenarioDir`),
    /// kho bản vẽ dùng một lần khi cần server; FAIL thì ghi lý do và chạy tiếp.
    /// Thao tác "làm" đi qua đúng hàm mà lệnh thật gọi (`InitCommand.CreateLocalRepo`,
    /// `AddService`, `StatusService`, `CommitCommand.CommitSelected`,
    /// `RevertCommand.RevertIds`, `FetchPushCommands.PushCore`, `CloneCommand`).
    /// </summary>
    internal static class SingleDocScenarios
    {
        private const int DefaultTimeoutSeconds = 300;

        /// <summary>22 lệnh `CG_*` và `CADGIT`.</summary>
        internal static readonly string[] ExpectedCommands =
        {
            "CG_CONFIG", "CG_LOGIN", "CG_LOGOUT",
            "CG_INIT", "CG_CLONE", "CG_ADD", "CG_UNTRACK", "CG_STATUS",
            "CG_COMMIT", "CG_LOG", "CG_DIFF", "CG_REVERT", "CG_BLAME",
            "CG_FETCH", "CG_PULL", "CG_PUSH", "CG_RESOLVE",
            "CG_BRANCH", "CG_SWITCH", "CG_MERGE",
            "CG_CLEANUP", "CG_PANEL",
            "CADGIT",
        };

        private sealed class Definition
        {
            public Definition(string id, string checklist, int timeoutSeconds, Func<Ctx, ScenarioResult, CancellationToken, Task> body)
            {
                Id = id;
                Checklist = checklist;
                TimeoutSeconds = timeoutSeconds;
                Body = body;
            }

            public string Id { get; }
            public string Checklist { get; }
            public int TimeoutSeconds { get; }
            public Func<Ctx, ScenarioResult, CancellationToken, Task> Body { get; }
        }

        private static readonly Definition[] Definitions =
        {
            new Definition("commands", "Danh sách lệnh", 60, CommandsAsync),
            new Definition("entities-roundtrip", "Đọc ghi mọi kiểu", DefaultTimeoutSeconds, EntitiesRoundtripAsync),
            new Definition("clone-equal", "Clone giống gốc", DefaultTimeoutSeconds, CloneEqualAsync),
            new Definition("copy-dup-oid", "COPY trùng oid", DefaultTimeoutSeconds, CopyDupOidAsync),
            new Definition("units-mismatch", "Lệch đơn vị", DefaultTimeoutSeconds, UnitsMismatchAsync),
            new Definition("status-kinds", "Các loại status", DefaultTimeoutSeconds, StatusKindsAsync),
            new Definition("commit-partial", "Commit một phần", DefaultTimeoutSeconds, CommitPartialAsync),
            new Definition("revert", "CG_REVERT", DefaultTimeoutSeconds, RevertAsync),
            new Definition("pline2d-bulge", "Polyline2d cung", DefaultTimeoutSeconds, Pline2dBulgeAsync),
            new Definition("pline2d-fit", "Polyline2d fit", DefaultTimeoutSeconds, Pline2dFitAsync),
            new Definition("mtext-ucs", "MText trong UCS", DefaultTimeoutSeconds, MTextUcsAsync),
            new Definition("text-tilted", "Text nghiêng", DefaultTimeoutSeconds, TextTiltedAsync),
            new Definition("status-10000", "T4", 1200, Status10000Async),
            new Definition("text-aligned-clone", "Text căn lề", DefaultTimeoutSeconds, TextAlignedCloneAsync),
            new Definition("text-mirrored", "Text lật", DefaultTimeoutSeconds, TextMirroredScenario.RunAsync),
            new Definition("update-and-move-layer", "Sửa và đổi layer", DefaultTimeoutSeconds, UpdateAndMoveLayerAsync),
            new Definition("attach-sync", "Gắn lại đồng bộ", DefaultTimeoutSeconds, AttachSyncAsync),
            new Definition("unreadable-entity", "Entity lỗi", DefaultTimeoutSeconds, UnreadableEntityAsync),
            new Definition("merge-keeps-dirty", "Merge giữ việc dở", DefaultTimeoutSeconds, MergeKeepsDirtyAsync),
            new Definition("locked-layer", "Layer khóa", DefaultTimeoutSeconds, RightDocumentScenarios.LockedLayerAsync),
            new Definition("layer-props-back", "Trả thuộc tính layer", DefaultTimeoutSeconds, RightDocumentScenarios.LayerPropsBackAsync),
            new Definition("missing-resource-once", "Thiếu tài nguyên", DefaultTimeoutSeconds, RightDocumentScenarios.MissingResourceOnceAsync),
            new Definition("attach-behind", "Bản vẽ cũ hơn", DefaultTimeoutSeconds, PreSubmitScenarios.AttachBehindAsync),
            new Definition("layer-missing-linetype", "Layer thiếu linetype", DefaultTimeoutSeconds, PreSubmitScenarios.LayerMissingLinetypeAsync),
            new Definition("copy-missing-resource", "COPY thiếu tài nguyên", DefaultTimeoutSeconds, PreSubmitScenarios.CopyMissingResourceAsync),
            new Definition("block-placement", "Vị trí khối", DefaultTimeoutSeconds, BlockScenarios.PlacementAsync),
            new Definition("block-roundtrip", "Đọc ghi khối", DefaultTimeoutSeconds, BlockScenarios.RoundtripAsync),
            new Definition("block-unsupported", "Khối chưa hỗ trợ", DefaultTimeoutSeconds, BlockScenarios.UnsupportedAsync),
            new Definition("large-drawing", "Bản vẽ lớn", 3000, LargeDrawingScenario.RunAsync),
        };

        /// <summary>Id kịch bản theo thứ tự chạy (script đọc để tạo bản vẽ và kho).</summary>
        internal static IEnumerable<string> Ids => Definitions.Select(d => d.Id);

        internal static async Task RunAsync(Document hostDoc, SelfTestConfig cfg)
        {
            var steps = new List<StepResult>();
            var scenarios = new List<ScenarioResult>();
            DateTimeOffset started = DateTimeOffset.Now;
            CommitAuthor author = new CommitAuthor(0, string.Empty);

            bool ok = await SelfTestRunner.StepAsync(steps, "drawing", cfg,
                ct => SelfTestCommand.EnsureExpectedDrawingOpenAsync(hostDoc, cfg.DwgPath)).ConfigureAwait(false);
            if (ok)
                ok = await SelfTestCommand.ConfigAndLoginAsync(steps, cfg, a => author = a).ConfigureAwait(false);

            if (ok)
            {
                foreach (Definition def in Definitions.Where(d => cfg.Runs(d.Id)))
                {
                    var current = def;
                    ScenarioResult result = await SelfTestRunner.ScenarioAsync(
                        current.Id, current.Checklist, current.TimeoutSeconds,
                        async (r, ct) =>
                        {
                            var ctx = new Ctx(cfg, current.Id, author);
                            try
                            {
                                await current.Body(ctx, r, ct).ConfigureAwait(false);
                            }
                            finally
                            {
                                await ctx.CloseAllAsync().ConfigureAwait(false);
                            }
                        }).ConfigureAwait(false);
                    scenarios.Add(result);
                }
            }

            bool all = ok && scenarios.Count == Definitions.Count(d => cfg.Runs(d.Id)) && scenarios.All(s => s.Ok);
            if (!SelfTestRunner.AddDiagnostics(steps)) all = false;
            SelfTestRunner.WriteResult(cfg, steps, scenarios, all, started);
        }

        // ================================================================ kịch bản

        private static async Task CommandsAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            List<string> missing = await UiThread.InvokeAsync(() =>
                ExpectedCommands.Where(name => !Autodesk.AutoCAD.Internal.Utils.IsCommandDefined(name)).ToList())
                .ConfigureAwait(false);
            r.Measurements["checked"] = ExpectedCommands.Length;
            r.Measurements["missing"] = new JArray(missing.Cast<object>().ToArray());
            if (missing.Count > 0)
                throw new ScenarioFailure("thiếu lệnh: " + string.Join(", ", missing));
        }

        private static async Task EntitiesRoundtripAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            int created = (await ctx.AddEntitiesAsync(doc, "SELFTEST", AllTypes).ConfigureAwait(false)).Count;
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);

            StatusResult before = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["created"] = created;
            r.Measurements["statusBefore"] = Ctx.Describe(before);
            RequireNoUnsupported(before, "trước commit");
            if (Count(before, StatusKind.New) != created)
                throw new ScenarioFailure("status trước commit phải " + created + " new, được " + Ctx.Describe(before));

            string hash = await ctx.CommitAllAsync(doc, repo, "selftest: entities-roundtrip").ConfigureAwait(false);
            int inCommit = repo.LoadSnapshot(hash).Objects.Count;
            r.Measurements["objectsInCommit"] = inCommit;
            StatusResult after = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["statusAfter"] = Ctx.Describe(after);
            RequireNoUnsupported(after, "sau commit");
            if (after.Items.Count != 0)
                throw new ScenarioFailure("status sau commit phải sạch, được " + Ctx.Describe(after));
            if (inCommit != created)
                throw new ScenarioFailure("commit phải có " + created + " object, được " + inCommit);
        }

        private static async Task CloneEqualAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            int created = (await ctx.AddEntitiesAsync(a, "SELFTEST", AllTypes).ConfigureAwait(false)).Count;
            LocalRepo repoA = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            string hash = await ctx.CommitAllAsync(a, repoA, "selftest: clone-equal").ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            LocalRepo repoB = await ctx.CloneAsync(b, remote, ct).ConfigureAwait(false);
            StatusResult statusB = await ctx.StatusAsync(b, repoB).ConfigureAwait(false);
            r.Measurements["created"] = created;
            r.Measurements["statusB"] = Ctx.Describe(statusB);
            if (statusB.Items.Count != 0)
            {
                r.Measurements["dirtyB"] = await ctx.DirtyDetailsAsync(b, repoB, statusB).ConfigureAwait(false);
                throw new ScenarioFailure("status bản clone phải sạch, được " + Ctx.Describe(statusB));
            }

            Dictionary<string, string> blobsA = await ctx.BlobsByOidAsync(a, repoA).ConfigureAwait(false);
            Dictionary<string, string> blobsB = await ctx.BlobsByOidAsync(b, repoB).ConfigureAwait(false);
            var head = repoA.LoadSnapshot(hash);
            r.Measurements["objectsA"] = blobsA.Count;
            r.Measurements["objectsB"] = blobsB.Count;
            var diffs = new List<string>();
            foreach (var pair in head.Objects)
            {
                blobsA.TryGetValue(pair.Key, out string? inA);
                blobsB.TryGetValue(pair.Key, out string? inB);
                if (inA != pair.Value.Blob || inB != pair.Value.Blob)
                    diffs.Add(pair.Key.Substring(0, 8) + " A=" + Short(inA) + " B=" + Short(inB) + " HEAD=" + Short(pair.Value.Blob));
            }
            foreach (string oid in blobsB.Keys.Where(k => !head.Objects.ContainsKey(k)))
                diffs.Add(oid.Substring(0, Math.Min(8, oid.Length)) + " chỉ có ở B");
            r.Measurements["mismatches"] = new JArray(diffs.Cast<object>().ToArray());
            if (head.Objects.Count != created)
                throw new ScenarioFailure("commit phải có " + created + " object, được " + head.Objects.Count);
            if (diffs.Count > 0)
                throw new ScenarioFailure("mã băm blob khác nhau giữa hai bản vẽ: " + string.Join("; ", diffs));
        }

        private static async Task CopyDupOidAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            string original = (await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) => new Entity[]
            {
                new Line(new Point3d(0, 0, 0), new Point3d(10, 5, 0)),
            }).ConfigureAwait(false))[0];
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: copy-dup-oid base").ConfigureAwait(false);
            string? oldOid = await ctx.ReadOidAsync(doc, original).ConfigureAwait(false);
            if (oldOid == null) throw new ScenarioFailure("entity gốc chưa có oid sau commit");

            // Như lệnh COPY: deep clone (XData đi theo) rồi dời bản sao.
            string copy = await ctx.OnUi(doc, () =>
            {
                var db = doc.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var id = Ctx.IdOf(db, original);
                    var ids = new ObjectIdCollection();
                    ids.Add(id);
                    var map = new IdMapping();
                    db.DeepCloneObjects(ids, SymbolUtilityServices.GetBlockModelSpaceId(db), map, false);
                    var cloneId = map[id].Value;
                    var clone = (Entity)tr.GetObject(cloneId, OpenMode.ForWrite);
                    clone.TransformBy(Matrix3d.Displacement(new Vector3d(20, 0, 0)));
                    tr.Commit();
                    return clone.Handle.ToString();
                }
            }).ConfigureAwait(false);
            string? copyOidBefore = await ctx.ReadOidAsync(doc, copy).ConfigureAwait(false);
            r.Measurements["copyCarriedOid"] = copyOidBefore == oldOid;

            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["status"] = Ctx.Describe(status);
            if (status.Items.Count != 1 || status.Items[0].Kind != StatusKind.New || status.Items[0].Handle != copy)
                throw new ScenarioFailure("status sau COPY phải đúng 1 new là bản sao " + copy + ", được " + Ctx.Describe(status));

            await ctx.CommitAllAsync(doc, repo, "selftest: copy-dup-oid").ConfigureAwait(false);
            string? originalOid = await ctx.ReadOidAsync(doc, original).ConfigureAwait(false);
            string? copyOid = await ctx.ReadOidAsync(doc, copy).ConfigureAwait(false);
            r.Measurements["originalKeepsOid"] = originalOid == oldOid;
            r.Measurements["copyHasNewOid"] = copyOid != null && copyOid != oldOid;
            if (originalOid != oldOid)
                throw new ScenarioFailure("bản gốc phải giữ oid cũ " + oldOid + ", được " + (originalOid ?? "null"));
            if (copyOid == null || copyOid == oldOid)
                throw new ScenarioFailure("bản sao phải có oid mới, được " + (copyOid ?? "null"));
            StatusResult after = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            if (after.Items.Count != 0)
                throw new ScenarioFailure("status sau commit phải sạch, được " + Ctx.Describe(after));
        }

        /// <summary>
        /// Nhánh kia vừa dời vừa đổi layer một object. Chuyển nhánh phải áp
        /// cả hình lẫn layer (giữ handle), status sạch; quay lại cũng vậy.
        /// </summary>
        private static async Task UpdateAndMoveLayerAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            string h = (await ctx.AddEntitiesAsync(doc, "LAYER_A", (db, tr) => new Entity[] { new Line(new Point3d(0, 0, 0), new Point3d(10, 0, 0)) }).ConfigureAwait(false))[0];
            await ctx.AddEntitiesAsync(doc, "LAYER_B", (db, tr) => new Entity[] { new Line(new Point3d(0, 20, 0), new Point3d(10, 20, 0)) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "LAYER_A", "LAYER_B" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: base").ConfigureAwait(false);
            string baseJson = await ctx.EntityJsonAsync(doc, repo, h).ConfigureAwait(false);
            var service = new SyncService(null!, NullSyncUi.Instance);
            Func<string, Task<string>> switchTo = name =>
                ctx.OnUi(doc, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(doc.Database), name)));
            Func<Task<string>> layerOf = () => ctx.ReadAsync(doc, h, (e, tr) => AcadReader.LayerNameOf(e, tr));

            await ctx.OnUi(doc, () => AsyncRunner.AwaitLocal(service.BranchAsync(repo, "phu"))).ConfigureAwait(false);
            await switchTo("phu").ConfigureAwait(false);
            await ctx.MoveAsync(doc, h, new Vector3d(0, 3, 0)).ConfigureAwait(false);
            await ctx.EditAsync(doc, h, (e, tr) => e.LayerId = Ctx.EnsureLayer(doc.Database, tr, "LAYER_B")).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: vừa dời vừa đổi layer").ConfigureAwait(false);
            string movedJson = await ctx.EntityJsonAsync(doc, repo, h).ConfigureAwait(false);

            var failures = new List<string>();
            foreach (var (branch, layer, json) in new[] { ("main", "LAYER_A", baseJson), ("phu", "LAYER_B", movedJson) })
            {
                await switchTo(branch).ConfigureAwait(false);
                string nowLayer = await layerOf().ConfigureAwait(false);
                StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
                r.Measurements[branch] = nowLayer + " status=" + Ctx.Describe(status);
                if (nowLayer != layer) failures.Add("sang " + branch + ": layer phải là " + layer + ", được " + nowLayer);
                if (await ctx.EntityJsonAsync(doc, repo, h).ConfigureAwait(false) != json) failures.Add("sang " + branch + ": hình không đúng bản của nhánh");
                if (status.Items.Count != 0)
                {
                    failures.Add("sang " + branch + ": status phải sạch, được " + Ctx.Describe(status));
                    break; // switch tiếp theo sẽ bị từ chối vì bẩn.
                }
            }
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        /// <summary>
        /// Mất `.cadgit`, gắn lại bằng CG_CLONE (attach) khi bản vẽ có sửa
        /// chưa commit. Không được báo lệch điểm đồng bộ (đề nghị "Áp lại HEAD" sẽ
        /// ghi đè phần sửa đó); status báo đúng một modified.
        /// </summary>
        private static async Task AttachSyncAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            string remote = ctx.RequireRemote();
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            string h = (await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) => new Entity[] { new Line(new Point3d(0, 0, 0), new Point3d(10, 0, 0)) }).ConfigureAwait(false))[0];
            LocalRepo first = await ctx.InitAsync(doc, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            string pushed = await ctx.CommitAllAsync(doc, first, "selftest: attach base").ConfigureAwait(false);
            await ctx.PushAsync(first, ct).ConfigureAwait(false);
            await ctx.MoveAsync(doc, h, new Vector3d(0, 7, 0)).ConfigureAwait(false);
            string edited = await ctx.EntityJsonAsync(doc, first, h).ConfigureAwait(false);

            string repoDir = CommandHelpers.RepoDirOf(await UiThread.InvokeAsync(() => doc.Name).ConfigureAwait(false));
            Directory.Move(repoDir, repoDir + ".mat");
            var (repo, point) = await PreSubmitScenarios.AttachAsync(ctx, doc, remote, ct).ConfigureAwait(false);
            string head = point.Commit;

            int asked = 0;
            bool guardOk = await ctx.OnUi(doc, () =>
            {
                SyncGuard.AnswerOverride = (d, when) => { asked++; return false; };
                try
                {
                    return SyncGuard.Check(doc, "trước CG_STATUS");
                }
                finally
                {
                    SyncGuard.AnswerOverride = null;
                }
            }).ConfigureAwait(false);
            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["syncJson"] = repo.ReadSync().Commit ?? "null";
            r.Measurements["guardAsked"] = asked;
            r.Measurements["status"] = Ctx.Describe(status);
            if (head != pushed) throw new ScenarioFailure("gắn lại phải lấy HEAD " + pushed.Substring(0, 8) + ", được " + head.Substring(0, 8));
            if (!guardOk || asked != 0)
                throw new ScenarioFailure("ngay sau khi gắn lại đã báo lệch điểm đồng bộ và đề nghị Áp lại HEAD");
            if (status.Items.Count != 1 || status.Items[0].Kind != StatusKind.Modified || status.Items[0].Handle != h)
                throw new ScenarioFailure("status sau khi gắn lại phải có đúng 1 modified, được " + Ctx.Describe(status));
            if (await ctx.EntityJsonAsync(doc, repo, h).ConfigureAwait(false) != edited)
                throw new ScenarioFailure("gắn lại làm mất phần sửa chưa commit");
        }

        /// <summary>
        /// (1) entity đã commit mà nay đọc lỗi (linetype của nó đã bị xóa khỏi
        /// bảng) là unsupported kèm lý do, không phải deleted; commit sau giữ nó trong kho.
        /// (2) polyline quá 100.000 đỉnh, hay có thân blob quá 1 MiB (60.000 đỉnh), là
        /// unsupported kèm lý do, không làm hỏng lệnh.
        /// </summary>
        private static async Task UnreadableEntityAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) =>
            {
                var table = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForWrite);
                var dashed = new LinetypeTableRecord { Name = "SELFTEST_LT", PatternLength = 2.0, NumDashes = 2 };
                dashed.SetDashLengthAt(0, 1.0);
                dashed.SetDashLengthAt(1, -1.0);
                ObjectId ltId = table.Add(dashed);
                tr.AddNewlyCreatedDBObject(dashed, true);
                return new Entity[]
                {
                    new Line(new Point3d(0, 0, 0), new Point3d(10, 0, 0)) { LinetypeId = ltId },
                    new Line(new Point3d(0, 5, 0), new Point3d(10, 5, 0)),
                };
            }).ConfigureAwait(false);
            // `AddEntitiesAsync` đặt lại thuộc tính mặc định: gán linetype sau.
            await ctx.EditAsync(doc, h[0], (e, tr) => e.LinetypeId =
                ((LinetypeTable)tr.GetObject(doc.Database.LinetypeTableId, OpenMode.ForRead))["SELFTEST_LT"]).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            string c1 = await ctx.CommitAllAsync(doc, repo, "selftest: unreadable base").ConfigureAwait(false);
            string oid = (await ctx.ReadOidAsync(doc, h[0]).ConfigureAwait(false))!;

            Func<bool, Task<bool>> eraseLinetype = erase => ctx.OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var line = (Entity)tr.GetObject(Ctx.IdOf(doc.Database, h[0]), OpenMode.ForRead);
                    tr.GetObject(line.LinetypeId, OpenMode.ForWrite, true).Erase(erase);
                    tr.Commit();
                }
                return true;
            });
            var failures = new List<string>();
            await eraseLinetype(true).ConfigureAwait(false);
            try
            {
                await ctx.MoveAsync(doc, h[1], new Vector3d(0, 1, 0)).ConfigureAwait(false);
                StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
                r.Measurements["statusUnreadable"] = Ctx.Describe(status);
                StatusItem? bad = status.Items.FirstOrDefault(i => i.Oid == oid);
                r.Measurements["reason"] = bad?.Reason ?? "null";
                if (status.Items.Any(i => i.Kind == StatusKind.Deleted))
                    failures.Add("entity đọc lỗi (còn trong bản vẽ) bị báo deleted: " + Ctx.Describe(status));
                else if (bad == null || bad.Kind != StatusKind.Unsupported || bad.Handle != h[0] || string.IsNullOrEmpty(bad.Reason))
                    failures.Add("entity đọc lỗi phải là unsupported kèm handle và lý do, được " + Ctx.Describe(status));
                string c2 = await ctx.CommitAllAsync(doc, repo, "selftest: sửa đường kia").ConfigureAwait(false);
                Snapshot before = repo.LoadSnapshot(c1);
                Snapshot after = repo.LoadSnapshot(c2);
                r.Measurements["objectsAfterCommit"] = after.Objects.Count;
                if (!after.Objects.TryGetValue(oid, out SnapshotObject? kept) || kept.Blob != before.Objects[oid].Blob)
                    failures.Add("commit sau xóa entity đọc lỗi khỏi kho");
            }
            finally
            {
                await eraseLinetype(false).ConfigureAwait(false);
            }

            foreach (int vertices in new[] { Entities.MaxVertices + 1, 60000 })
            {
                string big = (await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) =>
                {
                    var poly = new Polyline(vertices);
                    for (int i = 0; i < vertices; i++) poly.AddVertexAt(i, new Point2d(i * 0.01, i % 2), 0, 0, 0);
                    return new Entity[] { poly };
                }).ConfigureAwait(false))[0];
                try
                {
                    StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
                    StatusItem? item = status.Items.FirstOrDefault(i => i.Handle == big);
                    r.Measurements["status" + vertices] = Ctx.Describe(status) + "; " + (item?.Reason ?? "null");
                    if (item == null || item.Kind != StatusKind.Unsupported || string.IsNullOrEmpty(item.Reason))
                        failures.Add("polyline " + vertices + " đỉnh phải là unsupported kèm lý do, được " + Ctx.Describe(status));
                }
                catch (CoreException ex)
                {
                    failures.Add("một polyline " + vertices + " đỉnh làm hỏng cả status: " + ex.Code + " " + ex.Message);
                }
            }
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        /// <summary>
        /// Gộp sạch hai nhánh khi bản vẽ có việc dở. Sửa và xóa ở object
        /// không liên quan phải còn nguyên; sửa trùng object của nhánh kia thì từ chối.
        /// </summary>
        private static async Task MergeKeepsDirtyAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) =>
                Enumerable.Range(0, 4).Select(i => (Entity)new Line(new Point3d(0, i * 5, 0), new Point3d(10, i * 5, 0))).ToArray()).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: merge dirty base").ConfigureAwait(false);
            var service = new SyncService(null!, NullSyncUi.Instance);
            Func<string, Task<string>> switchTo = name =>
                ctx.OnUi(doc, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(doc.Database), name)));
            Func<Task<string>> merge = () => ctx.OnUi(doc, () =>
            {
                try
                {
                    return AsyncRunner.AwaitLocal(service.MergeAsync(repo, new AcadWorkingTree(doc.Database), "phu", ctx.Author)).Outcome.ToString();
                }
                catch (CoreException ex)
                {
                    return ex.Code;
                }
            });
            await ctx.OnUi(doc, () => AsyncRunner.AwaitLocal(service.BranchAsync(repo, "phu"))).ConfigureAwait(false);
            await switchTo("phu").ConfigureAwait(false);
            await ctx.MoveAsync(doc, h[0], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: phu sửa 0").ConfigureAwait(false);
            string theirs = await ctx.EntityJsonAsync(doc, repo, h[0]).ConfigureAwait(false);
            await switchTo("main").ConfigureAwait(false);
            await ctx.MoveAsync(doc, h[1], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            string mainHead = await ctx.CommitAllAsync(doc, repo, "selftest: main sửa 1").ConfigureAwait(false);

            // Việc dở: sửa 0 (trùng nhánh kia), sửa 2, xóa 3.
            await ctx.MoveAsync(doc, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.MoveAsync(doc, h[2], new Vector3d(2, 0, 0)).ConfigureAwait(false);
            await ctx.EraseAsync(doc, h[3]).ConfigureAwait(false);
            string dirty2 = await ctx.EntityJsonAsync(doc, repo, h[2]).ConfigureAwait(false);
            string blocked = await merge().ConfigureAwait(false);
            r.Measurements["overlap"] = blocked;
            if (blocked != CoreErrorCode.DirtyConflict || repo.Refs.ReadHead().Hash != mainHead)
                throw new ScenarioFailure("sửa dở trùng object của nhánh kia phải bị từ chối và HEAD giữ nguyên, được " + blocked);

            await ctx.MoveAsync(doc, h[0], new Vector3d(0, -1, 0)).ConfigureAwait(false);
            string outcome = await merge().ConfigureAwait(false);
            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["merge"] = outcome;
            r.Measurements["status"] = Ctx.Describe(status);
            if (outcome != PullOutcome.Merged.ToString()) throw new ScenarioFailure("việc dở không liên quan mà không gộp được: " + outcome);
            if (await ctx.EntityJsonAsync(doc, repo, h[0]).ConfigureAwait(false) != theirs) throw new ScenarioFailure("sửa của nhánh phu chưa vào bản vẽ");
            if (await ctx.EntityJsonAsync(doc, repo, h[2]).ConfigureAwait(false) != dirty2) throw new ScenarioFailure("gộp làm mất phần sửa chưa commit");
            string kinds = string.Join(",", status.Items.Select(i => i.Kind).OrderBy(k => k, StringComparer.Ordinal));
            if (kinds != "deleted,modified") throw new ScenarioFailure("status sau gộp phải còn 1 modified và 1 deleted, được " + Ctx.Describe(status));
        }

        private static async Task UnitsMismatchAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) => new Entity[]
            {
                new Line(new Point3d(0, 0, 0), new Point3d(10, 0, 0)),
            }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            string head = await ctx.CommitAllAsync(doc, repo, "selftest: units-mismatch base").ConfigureAwait(false);
            string repoDir = CommandHelpers.RepoDirOf(doc.Name);
            string filesBefore = Ctx.Fingerprint(repoDir);
            string? syncBefore = await ctx.OnUi(doc, () => new AcadWorkingTree(doc.Database).ReadSyncCommit()).ConfigureAwait(false);

            await ctx.OnUi(doc, () => { doc.Database.Insunits = UnitsValue.Millimeters; return true; }).ConfigureAwait(false);

            string statusError = await ctx.OnUi(doc, () =>
            {
                try
                {
                    StatusService.Compute(repo, new AcadWorkingTree(doc.Database));
                    return "không ném lỗi";
                }
                catch (CoreException ex) when (ex.Code == CoreErrorCode.UnitsMismatch)
                {
                    return "units_mismatch: " + ex.Message;
                }
            }).ConfigureAwait(false);
            string commitError = await ctx.OnUi(doc, () =>
            {
                try
                {
                    CommitCommand.CommitSelected(doc, repo, new List<string>(), "selftest: phải bị từ chối", ctx.Author);
                    return "không ném lỗi";
                }
                catch (CoreException ex) when (ex.Code == CoreErrorCode.UnitsMismatch)
                {
                    return "units_mismatch: " + ex.Message;
                }
            }).ConfigureAwait(false);
            string? syncAfter = await ctx.OnUi(doc, () => new AcadWorkingTree(doc.Database).ReadSyncCommit()).ConfigureAwait(false);
            string filesAfter = Ctx.Fingerprint(repoDir);
            string? headAfter = LocalRepo.Open(repoDir).Refs.ReadHead().Hash;

            r.Measurements["status"] = statusError;
            r.Measurements["commit"] = commitError;
            r.Measurements["repoUnchanged"] = filesBefore == filesAfter;
            if (!statusError.StartsWith("units_mismatch", StringComparison.Ordinal))
                throw new ScenarioFailure("status khi INSUNITS=mm phải báo units_mismatch, được: " + statusError);
            if (!commitError.StartsWith("units_mismatch", StringComparison.Ordinal))
                throw new ScenarioFailure("commit khi INSUNITS=mm phải bị từ chối units_mismatch, được: " + commitError);
            if (headAfter != head || syncAfter != syncBefore || filesBefore != filesAfter)
                throw new ScenarioFailure("kho hay điểm đồng bộ bị ghi khi đơn vị lệch");
        }

        private static async Task StatusKindsAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> handles = await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) => new Entity[]
            {
                new Line(new Point3d(0, 0, 0), new Point3d(10, 0, 0)),
                new Line(new Point3d(0, 5, 0), new Point3d(10, 5, 0)),
                new Line(new Point3d(0, 10, 0), new Point3d(10, 10, 0)),
            }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: status-kinds base").ConfigureAwait(false);

            await ctx.MoveAsync(doc, handles[0], new Vector3d(1, 1, 0)).ConfigureAwait(false);
            await ctx.EraseAsync(doc, handles[1]).ConfigureAwait(false);
            await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) => new Entity[]
            {
                new Line(new Point3d(0, 20, 0), new Point3d(10, 20, 0)),
            }).ConfigureAwait(false);

            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["status"] = Ctx.Describe(status);
            if (status.Items.Count != 3 || Count(status, StatusKind.Modified) != 1
                || Count(status, StatusKind.Deleted) != 1 || Count(status, StatusKind.New) != 1)
                throw new ScenarioFailure("phải đúng 1 modified, 1 deleted, 1 new; được " + Ctx.Describe(status));
            if (status.Items.First(i => i.Kind == StatusKind.Modified).Handle != handles[0])
                throw new ScenarioFailure("mục modified không phải entity đã dời");
        }

        private static async Task CommitPartialAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> onA = await ctx.AddEntitiesAsync(doc, "LAYER_A", (db, tr) => new Entity[]
            {
                new Line(new Point3d(0, 0, 0), new Point3d(10, 0, 0)),
                new Line(new Point3d(0, 5, 0), new Point3d(10, 5, 0)),
            }).ConfigureAwait(false);
            List<string> onB = await ctx.AddEntitiesAsync(doc, "LAYER_B", (db, tr) => new Entity[]
            {
                new Circle(new Point3d(30, 0, 0), Vector3d.ZAxis, 3.0),
            }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "LAYER_A", "LAYER_B" }, null).ConfigureAwait(false);
            string baseHash = await ctx.CommitAllAsync(doc, repo, "selftest: commit-partial base").ConfigureAwait(false);
            string? deletedOid = await ctx.ReadOidAsync(doc, onB[0]).ConfigureAwait(false);

            // Ba thay đổi trên hai layer: sửa + thêm ở A, xóa ở B (S15).
            await ctx.MoveAsync(doc, onA[0], new Vector3d(2, 0, 0)).ConfigureAwait(false);
            string added = (await ctx.AddEntitiesAsync(doc, "LAYER_A", (db, tr) => new Entity[]
            {
                new Line(new Point3d(0, 10, 0), new Point3d(10, 10, 0)),
            }).ConfigureAwait(false))[0];
            await ctx.EraseAsync(doc, onB[0]).ConfigureAwait(false);

            StatusResult before = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["statusBefore"] = Ctx.Describe(before);
            if (before.Items.Count != 3)
                throw new ScenarioFailure("trước commit phải có 3 thay đổi, được " + Ctx.Describe(before));
            var ticked = before.Items.Where(i => i.Handle == onA[0] || i.Handle == added).Select(i => i.Id).ToList();
            if (ticked.Count != 2)
                throw new ScenarioFailure("không tìm thấy hai mục ở LAYER_A để tick: " + Ctx.Describe(before));

            string hash = await ctx.CommitAsync(doc, repo, ticked, "selftest: commit-partial").ConfigureAwait(false);
            DiffResult diff = Diff.DiffSnapshots(repo.LoadSnapshot(baseHash), repo.LoadSnapshot(hash));
            r.Measurements["commitChanges"] = string.Join(",", diff.Changes.Select(c => c.Kind).OrderBy(k => k, StringComparer.Ordinal));
            StatusResult after = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["statusAfter"] = Ctx.Describe(after);
            if (diff.Changes.Count != 2 || diff.LayerChanges.Count != 0
                || !diff.Changes.Any(c => c.Kind == ChangeKind.Modify) || !diff.Changes.Any(c => c.Kind == ChangeKind.Add)
                || diff.Changes.Any(c => c.Kind == ChangeKind.Delete))
                throw new ScenarioFailure("commit phải chỉ có modify + add ở LAYER_A, được "
                    + string.Join(",", diff.Changes.Select(c => c.Kind + "@" + (c.NewLayer ?? c.OldLayer))));
            if (after.Items.Count != 1 || after.Items[0].Kind != StatusKind.Deleted || after.Items[0].Oid != deletedOid)
                throw new ScenarioFailure("status sau commit phải còn đúng mục xóa ở LAYER_B, được " + Ctx.Describe(after));
        }

        private static async Task RevertAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            string handle = (await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) => new Entity[]
            {
                new Circle(new Point3d(5, 5, 0), Vector3d.ZAxis, 2.5),
            }).ConfigureAwait(false))[0];
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: revert base").ConfigureAwait(false);
            string? oid = await ctx.ReadOidAsync(doc, handle).ConfigureAwait(false);

            await ctx.MoveAsync(doc, handle, new Vector3d(3, -2, 0)).ConfigureAwait(false);
            StatusResult modified = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            if (modified.Items.Count != 1 || modified.Items[0].Kind != StatusKind.Modified)
                throw new ScenarioFailure("sau khi sửa phải đúng 1 modified, được " + Ctx.Describe(modified));

            var ids = modified.Items.Select(i => i.Id).ToList();
            await ctx.OnUi(doc, () => { RevertCommand.RevertIds(doc, repo, ids); return true; }).ConfigureAwait(false);
            StatusResult after = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            string? handleNow = await ctx.FindHandleByOidAsync(doc, oid ?? string.Empty).ConfigureAwait(false);
            r.Measurements["statusAfter"] = Ctx.Describe(after);
            r.Measurements["handleBefore"] = handle;
            r.Measurements["handleAfter"] = handleNow;
            if (after.Items.Count != 0)
                throw new ScenarioFailure("status sau revert phải sạch, được " + Ctx.Describe(after));
            if (handleNow != handle)
                throw new ScenarioFailure("handle đổi sau revert: " + handle + " thành " + (handleNow ?? "không thấy"));
        }

        private static async Task Pline2dBulgeAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[]
            {
                OldStylePolyline(new[] { 0.5, 0.0, -0.75, 0.0 }),
            }).ConfigureAwait(false);
            LocalRepo repoA = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoA, "selftest: pline2d-bulge").ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            LocalRepo repoB = await ctx.CloneAsync(b, remote, ct).ConfigureAwait(false);
            StatusResult statusB = await ctx.StatusAsync(b, repoB).ConfigureAwait(false);
            List<double> bulgesA = await ctx.Polyline2dBulgesAsync(a).ConfigureAwait(false);
            List<double> bulgesB = await ctx.Polyline2dBulgesAsync(b).ConfigureAwait(false);
            r.Measurements["bulgesA"] = new JArray(bulgesA.Cast<object>().ToArray());
            r.Measurements["bulgesB"] = new JArray(bulgesB.Cast<object>().ToArray());
            r.Measurements["statusB"] = Ctx.Describe(statusB);
            if (!bulgesA.Any(v => Math.Abs(v) > 1e-9))
                throw new ScenarioFailure("bản gốc không có cung (bulge = 0): kịch bản dựng sai");
            if (bulgesA.Count != bulgesB.Count || bulgesA.Zip(bulgesB, (x, y) => Math.Abs(x - y)).Any(d => d > 1e-9))
                throw new ScenarioFailure("bulge ở bản clone khác bản gốc: ["
                    + string.Join(", ", bulgesA.Select(Num)) + "] và [" + string.Join(", ", bulgesB.Select(Num)) + "]");
            if (statusB.Items.Count != 0)
                throw new ScenarioFailure("status bản clone phải sạch, được " + Ctx.Describe(statusB));
        }

        private static async Task Pline2dFitAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> handles = await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) => new Entity[]
            {
                OldStylePolyline(new[] { 0.0, 0.0, 0.0, 0.0 }),
                new Line(new Point3d(0, -10, 0), new Point3d(20, -10, 0)),
            }).ConfigureAwait(false);
            string fitHandle = handles[0];
            string polyType = await ctx.OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    // Như PEDIT → Fit.
                    var poly = (Polyline2d)tr.GetObject(Ctx.IdOf(doc.Database, fitHandle), OpenMode.ForWrite);
                    poly.CurveFit();
                    string type = poly.PolyType.ToString();
                    tr.Commit();
                    return type;
                }
            }).ConfigureAwait(false);
            r.Measurements["polyType"] = polyType;
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);

            StatusResult before = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["statusBefore"] = Ctx.Describe(before);
            var unsupported = before.Items.Where(i => i.Kind == StatusKind.Unsupported).ToList();
            if (unsupported.Count != 1 || unsupported[0].Handle != fitHandle)
                throw new ScenarioFailure("polyline fit phải được báo unsupported, được " + Ctx.Describe(before));

            string hash = await ctx.CommitAllAsync(doc, repo, "selftest: pline2d-fit").ConfigureAwait(false);
            int inCommit = repo.LoadSnapshot(hash).Objects.Count;
            string? fitOid = await ctx.ReadOidAsync(doc, fitHandle).ConfigureAwait(false);
            r.Measurements["objectsInCommit"] = inCommit;
            if (inCommit != 1 || fitOid != null)
                throw new ScenarioFailure("polyline fit không được vào commit: commit có " + inCommit
                    + " object, oid của polyline fit " + (fitOid ?? "null"));
        }

        private static async Task MTextUcsAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.SetUcsAsync(doc, Matrix3d.Identity).ConfigureAwait(false);
            try
            {
                string handle = (await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) =>
                {
                    var text = new MText();
                    text.SetDatabaseDefaults(db);
                    text.Location = new Point3d(10, 10, 0);
                    text.TextHeight = 2.5;
                    text.Width = 40;
                    text.Contents = "Dòng một\\PDòng hai";
                    return new Entity[] { text };
                }).ConfigureAwait(false))[0];
                LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);
                await ctx.CommitAllAsync(doc, repo, "selftest: mtext-ucs").ConfigureAwait(false);
                StatusResult world = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
                string jsonBefore = await ctx.EntityJsonAsync(doc, repo, handle).ConfigureAwait(false);
                double rotBefore = await ctx.OnUi(doc, () => ReadMTextRotation(doc, handle)).ConfigureAwait(false);
                if (world.Items.Count != 0)
                    throw new ScenarioFailure("status ở UCS World sau commit phải sạch, được " + Ctx.Describe(world));

                // Như `UCS` → `Z` → `30`, không sửa gì.
                await ctx.SetUcsAsync(doc, Matrix3d.Rotation(Math.PI / 6.0, Vector3d.ZAxis, Point3d.Origin)).ConfigureAwait(false);
                StatusResult rotated = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
                string jsonAfter = await ctx.EntityJsonAsync(doc, repo, handle).ConfigureAwait(false);
                double rotAfter = await ctx.OnUi(doc, () => ReadMTextRotation(doc, handle)).ConfigureAwait(false);
                r.Measurements["statusUcs30"] = Ctx.Describe(rotated);
                r.Measurements["rotationWorld"] = rotBefore;
                r.Measurements["rotationUcs30"] = rotAfter;
                if (rotated.Items.Count != 0)
                {
                    r.Measurements["jsonWorld"] = jsonBefore;
                    r.Measurements["jsonUcs30"] = jsonAfter;
                    throw new ScenarioFailure("MText bị báo thay đổi chỉ vì xoay UCS 30°: " + Ctx.Describe(rotated)
                        + " (MText.Rotation " + Num(rotBefore) + " thành " + Num(rotAfter) + ")");
                }
            }
            finally
            {
                await ctx.SetUcsAsync(doc, Matrix3d.Identity).ConfigureAwait(false);
            }
        }

        private static async Task TextTiltedAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            // Như `UCS` → `X` → `45` rồi `TEXT` → `J` → `MC`: mặt phẳng chữ có
            // pháp tuyến là trục Z của UCS đó, điểm căn (10, 5) trong UCS.
            double s = Math.Sin(Math.PI / 4.0);
            double c = Math.Cos(Math.PI / 4.0);
            var normal = new Vector3d(0, -s, c);
            var align = new Point3d(10, 5 * c, 5 * s);
            await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) =>
            {
                var text = new DBText();
                text.SetDatabaseDefaults(db);
                text.Normal = normal;
                text.Height = 2.5;
                text.TextString = "Nghiêng 45";
                text.HorizontalMode = TextHorizontalMode.TextCenter;
                text.VerticalMode = TextVerticalMode.TextVerticalMid;
                text.AlignmentPoint = align;
                return new Entity[] { text };
            }).ConfigureAwait(false);
            LocalRepo repoA = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoA, "selftest: text-tilted").ConfigureAwait(false);
            StatusResult statusA = await ctx.StatusAsync(a, repoA).ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            LocalRepo repoB = await ctx.CloneAsync(b, remote, ct).ConfigureAwait(false);
            StatusResult statusB = await ctx.StatusAsync(b, repoB).ConfigureAwait(false);
            double[] textA = await ctx.OnUi(a, () => ReadSingleText(a)).ConfigureAwait(false);
            double[] textB = await ctx.OnUi(b, () => ReadSingleText(b)).ConfigureAwait(false);
            r.Measurements["positionA"] = Triple(textA, 0);
            r.Measurements["alignmentA"] = Triple(textA, 3);
            r.Measurements["positionB"] = Triple(textB, 0);
            r.Measurements["alignmentB"] = Triple(textB, 3);
            double maxDiff = textA.Zip(textB, (x, y) => Math.Abs(x - y)).Max();
            r.Measurements["maxDiff"] = maxDiff;
            r.Measurements["statusA"] = Ctx.Describe(statusA);
            r.Measurements["statusB"] = Ctx.Describe(statusB);
            if (statusB.Items.Count != 0)
                r.Measurements["dirtyB"] = await ctx.DirtyDetailsAsync(b, repoB, statusB).ConfigureAwait(false);
            if (maxDiff >= 1e-6)
                throw new ScenarioFailure("điểm chèn/điểm căn lệch " + Num(maxDiff) + " (giới hạn 1e-6): A "
                    + Triple(textA, 0) + " / " + Triple(textA, 3) + ", B " + Triple(textB, 0) + " / " + Triple(textB, 3));
            // Ngoài độ lệch điểm: commit → push → clone xong thì status
            // hai bên phải sạch (một thay đổi giả ngay sau clone là lỗi thật).
            if (statusA.Items.Count != 0 || statusB.Items.Count != 0)
                throw new ScenarioFailure("điểm lệch " + Num(maxDiff) + " (đạt < 1e-6) nhưng status phải sạch ở cả hai bản vẽ: A "
                    + Ctx.Describe(statusA) + ", B " + Ctx.Describe(statusB));
        }

        private static async Task Status10000Async(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            const int count = 10000;
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            var clock = Stopwatch.StartNew();
            List<string> handles = await ctx.AddEntitiesAsync(doc, "T4", (db, tr) =>
                Enumerable.Range(0, count).Select(i =>
                {
                    double x = (i % 100) * 10.0;
                    double y = (i / 100) * 10.0;
                    return (Entity)new Line(new Point3d(x, y, 0), new Point3d(x + 8.0, y + 3.0, 0));
                }).ToList()).ConfigureAwait(false);
            r.Measurements["createMs"] = clock.ElapsedMilliseconds;
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "T4" }, null).ConfigureAwait(false);
            clock.Restart();
            string hash = await ctx.CommitAllAsync(doc, repo, "selftest: status-10000").ConfigureAwait(false);
            r.Measurements["commitMs"] = clock.ElapsedMilliseconds;
            int inCommit = repo.LoadSnapshot(hash).Objects.Count;
            r.Measurements["objectsInCommit"] = inCommit;
            if (inCommit != count)
                throw new ScenarioFailure("commit phải có " + count + " object, được " + inCommit);

            await ctx.MoveAsync(doc, handles[count / 2], new Vector3d(1, 1, 0)).ConfigureAwait(false);
            string repoDir = CommandHelpers.RepoDirOf(doc.Name);
            var runs = new List<long>();
            for (int run = 0; run < 3; run++)
            {
                // Đường mã của CG_STATUS (StatusCommand.Refresh) trừ phần vẽ palette:
                // mở kho, quét bản vẽ, tính status, đọc layer.
                var (ms, described, modified, total) = await ctx.OnUi(doc, () =>
                {
                    var watch = Stopwatch.StartNew();
                    var opened = LocalRepo.Open(repoDir);
                    var tree = new AcadWorkingTree(doc.Database);
                    StatusResult status = StatusService.Compute(opened, tree);
                    tree.ListLayers();
                    watch.Stop();
                    return (watch.ElapsedMilliseconds, Ctx.Describe(status), Count(status, StatusKind.Modified), status.Items.Count);
                }).ConfigureAwait(false);
                runs.Add(ms);
                r.Measurements["run" + (run + 1) + "Ms"] = ms;
                if (modified != 1 || total != 1)
                    throw new ScenarioFailure("status phải đúng 1 modified, lần " + (run + 1) + " được " + described);
            }
            long max = runs.Max();
            r.Measurements["maxMs"] = max;
            if (max >= 3000)
                throw new ScenarioFailure("status 10.000 object chậm: lớn nhất " + max + " ms (giới hạn 3000 ms), ba lần "
                    + string.Join(", ", runs));
        }

        /// <summary>
        /// Sáu kiểu căn (thêm Aligned, Fit với hai điểm nghiêng),
        /// tọa độ nhiều chữ số lẻ; commit, push,
        /// clone thì status hai bản vẽ sạch, điểm căn và điểm chèn lệch dưới 1e-6.
        /// Ghi lại giá trị `TextHorizontalMode` thật của Aligned và Fit.
        /// </summary>
        private static async Task TextAlignedCloneAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            string remote = ctx.RequireRemote();
            r.Measurements["enumTextAlign"] = (int)TextHorizontalMode.TextAlign;
            r.Measurements["enumTextFit"] = (int)TextHorizontalMode.TextFit;
            r.Measurements["enumTextMid"] = (int)TextHorizontalMode.TextMid;
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) =>
            {
                var list = new List<Entity>();
                DBText Make(string contents, TextHorizontalMode h)
                {
                    var text = new DBText();
                    text.SetDatabaseDefaults(db);
                    text.Height = 2.5;
                    text.TextString = contents;
                    text.HorizontalMode = h;
                    return text;
                }
                var left = Make("trai", TextHorizontalMode.TextLeft);
                left.Position = new Point3d(1.23456789012, 2.34567890123, 0);
                list.Add(left);
                var center = Make("giua", TextHorizontalMode.TextCenter);
                center.AlignmentPoint = new Point3d(11.11111111111, 3.33333333333, 0);
                list.Add(center);
                var right = Make("phai", TextHorizontalMode.TextRight);
                right.AlignmentPoint = new Point3d(21.98765432109, 4.44444444444, 0);
                list.Add(right);
                var middle = Make("middle", TextHorizontalMode.TextMid);
                middle.AlignmentPoint = new Point3d(31.31415926535, 5.27182818284, 0);
                list.Add(middle);
                var aligned = Make("aligned", TextHorizontalMode.TextAlign);
                aligned.Position = new Point3d(0.70710678118, 10.14142135623, 0);
                aligned.AlignmentPoint = new Point3d(15.57735026918, 12.73205080756, 0);
                list.Add(aligned);
                var fit = Make("fit", TextHorizontalMode.TextFit);
                fit.Position = new Point3d(20.16180339887, 10.30277563773, 0);
                fit.AlignmentPoint = new Point3d(36.61803398874, 10.30277563773, 0);
                list.Add(fit);
                // Hai điểm nghiêng: AutoCAD suy cả góc từ hai điểm.
                var alignedTilted = Make("aligned-nghieng", TextHorizontalMode.TextAlign);
                alignedTilted.Position = new Point3d(40.12345678901, 1.98765432101, 0);
                alignedTilted.AlignmentPoint = new Point3d(55.55555555555, 9.87654321098, 0);
                list.Add(alignedTilted);
                var fitTilted = Make("fit-nghieng", TextHorizontalMode.TextFit);
                fitTilted.Position = new Point3d(60.10101010101, 2.20202020202, 0);
                fitTilted.AlignmentPoint = new Point3d(72.72727272727, 8.38383838383, 0);
                list.Add(fitTilted);
                return list;
            }).ConfigureAwait(false);
            LocalRepo repoA = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoA, "selftest: text-aligned-clone").ConfigureAwait(false);
            StatusResult statusA = await ctx.StatusAsync(a, repoA).ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            LocalRepo repoB = await ctx.CloneAsync(b, remote, ct).ConfigureAwait(false);
            StatusResult statusB = await ctx.StatusAsync(b, repoB).ConfigureAwait(false);
            Dictionary<string, double[]> textsA = await ctx.OnUi(a, () => ReadTexts(a)).ConfigureAwait(false);
            Dictionary<string, double[]> textsB = await ctx.OnUi(b, () => ReadTexts(b)).ConfigureAwait(false);
            r.Measurements["statusA"] = Ctx.Describe(statusA);
            r.Measurements["statusB"] = Ctx.Describe(statusB);
            if (statusB.Items.Count != 0)
                r.Measurements["dirtyB"] = await ctx.DirtyDetailsAsync(b, repoB, statusB).ConfigureAwait(false);

            var problems = new List<string>();
            string[] names = { "trai", "giua", "phai", "middle", "aligned", "fit", "aligned-nghieng", "fit-nghieng" };
            int[] expectedH = { 0, 1, 2, 4, 3, 5, 3, 5 };
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                if (!textsA.TryGetValue(name, out double[]? ta) || !textsB.TryGetValue(name, out double[]? tb))
                {
                    problems.Add(name + ": thiếu Text ở " + (textsA.ContainsKey(name) ? "B" : "A"));
                    continue;
                }
                double posDiff = Math.Max(Math.Abs(ta[2] - tb[2]), Math.Max(Math.Abs(ta[3] - tb[3]), Math.Abs(ta[4] - tb[4])));
                double alignDiff = Math.Max(Math.Abs(ta[5] - tb[5]), Math.Max(Math.Abs(ta[6] - tb[6]), Math.Abs(ta[7] - tb[7])));
                r.Measurements[name] = new JObject
                {
                    ["hAlignA"] = (int)ta[0], ["vAlignA"] = (int)ta[1],
                    ["hAlignB"] = (int)tb[0], ["vAlignB"] = (int)tb[1],
                    ["positionA"] = Triple(ta, 2), ["alignmentA"] = Triple(ta, 5),
                    ["positionB"] = Triple(tb, 2), ["alignmentB"] = Triple(tb, 5),
                    ["positionDiff"] = posDiff, ["alignDiff"] = alignDiff,
                    ["heightA"] = Num(ta[8]), ["heightB"] = Num(tb[8]),
                    ["rotationA"] = Num(ta[9]), ["rotationB"] = Num(tb[9]),
                    ["widthFactorA"] = Num(ta[10]), ["widthFactorB"] = Num(tb[10]),
                };
                if ((int)ta[0] != expectedH[i] || (int)tb[0] != expectedH[i])
                    problems.Add(name + ": hAlign " + (int)ta[0] + "/" + (int)tb[0] + ", mong đợi " + expectedH[i]);
                if (alignDiff >= 1e-6) problems.Add(name + ": điểm căn lệch " + Num(alignDiff));
                if (posDiff >= 1e-6) problems.Add(name + ": điểm chèn lệch " + Num(posDiff));
            }
            await TextMirroredScenario.RequireGhostsMatchAsync(ctx, r, b, "B", problems).ConfigureAwait(false);
            if (textsA.Count != names.Length || textsB.Count != names.Length)
                problems.Add("số Text A " + textsA.Count + ", B " + textsB.Count + " (phải " + names.Length + ")");
            if (statusA.Items.Count != 0 || statusB.Items.Count != 0)
                problems.Add("status phải sạch ở cả hai bản vẽ: A " + Ctx.Describe(statusA) + ", B " + Ctx.Describe(statusB));
            if (problems.Count > 0)
                throw new ScenarioFailure(string.Join("; ", problems));
        }

        // ================================================================ dựng entity

        /// <summary>Mỗi kiểu entity của format §6: 12 entity.</summary>
        internal static IEnumerable<Entity> AllTypes(Database db, Transaction tr)
        {
            var list = new List<Entity>();
            list.Add(new Line(new Point3d(0, 0, 0), new Point3d(10, 5, 0)));
            list.Add(new DBPoint(new Point3d(3, 7, 0)));
            list.Add(new Circle(new Point3d(20, 0, 0), Vector3d.ZAxis, 4.0));
            list.Add(new Arc(new Point3d(30, 0, 0), 5.0, 0.25, 2.5));
            list.Add(new Ellipse(new Point3d(40, 0, 0), Vector3d.ZAxis, new Vector3d(6, 0, 0), 0.5, 0.0, 2.0 * Math.PI));
            list.Add(new Ellipse(new Point3d(55, 0, 0), Vector3d.ZAxis, new Vector3d(0, 5, 0), 0.4, 0.3, 2.2));

            var lw = new Polyline();
            lw.AddVertexAt(0, new Point2d(0, 20), 0.0, 0.0, 0.0);
            lw.AddVertexAt(1, new Point2d(10, 20), 0.6, 0.0, 0.0);
            lw.AddVertexAt(2, new Point2d(10, 30), 0.0, 0.0, 0.0);
            lw.AddVertexAt(3, new Point2d(0, 30), -0.3, 0.0, 0.0);
            lw.Closed = true;
            list.Add(lw);

            list.Add(OldStylePolyline(new[] { 0.0, 0.0, 0.0, 0.0 }));

            var pts3 = new Point3dCollection();
            pts3.Add(new Point3d(40, 20, 0));
            pts3.Add(new Point3d(45, 25, 3));
            pts3.Add(new Point3d(50, 20, 6));
            list.Add(new Polyline3d(Poly3dType.SimplePoly, pts3, false));

            var left = new DBText();
            left.SetDatabaseDefaults(db);
            left.Position = new Point3d(0, 40, 0);
            left.Height = 2.5;
            left.TextString = "Chữ căn trái";
            list.Add(left);

            var center = new DBText();
            center.SetDatabaseDefaults(db);
            center.Height = 2.5;
            center.TextString = "Chữ căn giữa";
            center.HorizontalMode = TextHorizontalMode.TextCenter;
            center.AlignmentPoint = new Point3d(30, 40, 0);
            list.Add(center);

            var mtext = new MText();
            mtext.SetDatabaseDefaults(db);
            mtext.Location = new Point3d(0, 50, 0);
            mtext.TextHeight = 2.5;
            mtext.Width = 40;
            mtext.Contents = "Dòng một\\PDòng hai\\PDòng ba";
            list.Add(mtext);
            return list;
        }

        /// <summary>Polyline2d kiểu cũ (PLINETYPE 0), 4 đỉnh, bulge theo từng đỉnh.</summary>
        private static Polyline2d OldStylePolyline(double[] bulges)
        {
            var pts = new Point3dCollection();
            pts.Add(new Point3d(0, 60, 0));
            pts.Add(new Point3d(10, 60, 0));
            pts.Add(new Point3d(20, 65, 0));
            pts.Add(new Point3d(30, 60, 0));
            var values = new DoubleCollection(bulges);
            return new Polyline2d(Poly2dType.SimplePoly, pts, 0.0, false, 0.0, 0.0, values);
        }

        private static double ReadMTextRotation(Document doc, string handle)
        {
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var text = (MText)tr.GetObject(Ctx.IdOf(doc.Database, handle), OpenMode.ForRead);
                double value = text.Rotation;
                tr.Commit();
                return value;
            }
        }

        /// <summary>Điểm chèn và điểm căn (WCS) của Text duy nhất trong model space.</summary>
        private static double[] ReadSingleText(Document doc)
        {
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var model = (BlockTableRecord)tr.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                DBText? found = null;
                foreach (ObjectId id in model)
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is DBText text)
                    {
                        if (found != null) throw new ScenarioFailure("có hơn một Text trong " + doc.Name);
                        found = text;
                    }
                }
                if (found == null) throw new ScenarioFailure("không thấy Text trong " + doc.Name);
                var p = found.Position;
                var q = found.AlignmentPoint;
                tr.Commit();
                return new[] { p.X, p.Y, p.Z, q.X, q.Y, q.Z };
            }
        }

        /// <summary>
        /// Mọi Text trong model space theo nội dung: [hAlign, vAlign, điểm chèn
        /// (3), điểm căn (3), chiều cao, góc, hệ số rộng], điểm theo WCS.
        /// </summary>
        private static Dictionary<string, double[]> ReadTexts(Document doc)
        {
            var result = new Dictionary<string, double[]>(StringComparer.Ordinal);
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var model = (BlockTableRecord)tr.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is DBText text)) continue;
                    var p = text.Position;
                    var q = text.AlignmentPoint;
                    result[text.TextString] = new double[]
                    {
                        (int)text.HorizontalMode, (int)text.VerticalMode, p.X, p.Y, p.Z, q.X, q.Y, q.Z,
                        text.Height, text.Rotation, text.WidthFactor,
                    };
                }
                tr.Commit();
            }
            return result;
        }

        // ================================================================ tiện ích

        private static void RequireNoUnsupported(StatusResult status, string when)
        {
            var bad = status.Items.Where(i => i.Kind == StatusKind.Unsupported).ToList();
            if (bad.Count > 0)
                throw new ScenarioFailure("có " + bad.Count + " mục unsupported " + when + ": "
                    + string.Join(", ", bad.Select(i => i.Handle)));
        }

        private static int Count(StatusResult status, string kind) => status.Items.Count(i => i.Kind == kind);

        private static string Short(string? hash) => hash == null ? "null" : hash.Substring(0, Math.Min(8, hash.Length));

        private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        private static string Triple(double[] values, int start) =>
            Num(values[start]) + "," + Num(values[start + 1]) + "," + Num(values[start + 2]);
    }
}
