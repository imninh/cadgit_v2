using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>Kịch bản của P5-27 cho suite `single` (mục 1, 4, 5); mục 9 và 10 nằm ở suite `commands`.</summary>
    internal static class PreSubmitScenarios
    {
        private static Line L(double x1, double y1, double x2, double y2) =>
            new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));

        private static void ThrowIfAny(List<string> failures)
        {
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        /// <summary>
        /// Nửa mạng rồi nửa áp của `CG_CLONE` chế độ gắn lại, đọc điểm đồng bộ trong bản vẽ như lệnh thật.
        /// Không tìm thấy commit của bản vẽ thì ném (lệnh thật hỏi người dùng).
        /// </summary>
        internal static async Task<(LocalRepo Repo, AttachPoint Point)> AttachAsync(Ctx ctx, Document doc, string remote, CancellationToken ct)
        {
            string repoDir = CommandHelpers.RepoDirOf(await UiThread.InvokeAsync(() => doc.Name).ConfigureAwait(false));
            var drawing = await ctx.OnUi(doc, () => CloneCommand.DrawingPoint(doc)).ConfigureAwait(false);
            using (var client = new CadGitClient(ctx.ServerUrl, ctx.Token))
            {
                RepoInfo info = await client.GetRepoAsync(ctx.RemoteOwner, remote, ct).ConfigureAwait(false);
                LocalRepo repo = LocalRepo.Init(repoDir, new RepoConfig
                {
                    Remote = null, TrackedLayers = new List<string>(), Units = info.Units, AutoSave = true, Format = 1,
                });
                var service = new SyncService(client, new CloneCommand.CollectingSyncUi());
                AttachPoint point = await service.AttachFetchAsync(
                    repo, ctx.RemoteOwner, remote, info, drawing.Commit, drawing.Branch, ct).ConfigureAwait(false);
                if (!point.Found) throw new ScenarioFailure("không tìm thấy commit của bản vẽ (" + (drawing.Commit ?? "null") + ") trong kho");
                service.CompleteAttach(repo, point);
                await ctx.ActivateAsync(doc).ConfigureAwait(false);
                await SelfTestRunner.RunOnUiAndWaitCommandAsync(doc, "QSAVE", ctx.StepTimeoutSeconds, () =>
                    CloneCommand.ApplyCloneToDrawing(doc, repo, point.Commit, ctx.RemoteOwner, remote, info.DefaultBranch, true)).ConfigureAwait(false);
                return (repo, point);
            }
        }

        /// <summary>
        /// Mục 1: bản vẽ B mất `.cadgit` khi máy chủ đã hơn hai commit. Gắn lại phải đứng ở commit của bản
        /// vẽ: status không có thay đổi giả, pull lấy đủ hai commit.
        /// </summary>
        internal static async Task AttachBehindAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5) }).ConfigureAwait(false);
            LocalRepo repoA = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            string first = await ctx.CommitAllAsync(a, repoA, "selftest: gốc").ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            await ctx.CloneAsync(b, remote, ct).ConfigureAwait(false);

            await ctx.MoveAsync(a, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoA, "selftest: đồng nghiệp 1").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 9, 10, 9) }).ConfigureAwait(false);
            string latest = await ctx.CommitAllAsync(a, repoA, "selftest: đồng nghiệp 2").ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            string repoDir = CommandHelpers.RepoDirOf(await UiThread.InvokeAsync(() => b.Name).ConfigureAwait(false));
            Directory.Move(repoDir, repoDir + ".mat");
            var (repoB, point) = await AttachAsync(ctx, b, remote, ct).ConfigureAwait(false);
            StatusResult status = await ctx.StatusAsync(b, repoB).ConfigureAwait(false);
            r.Measurements["attached"] = point.Commit;
            r.Measurements["statusAfterAttach"] = Ctx.Describe(status);
            var failures = new List<string>();
            if (point.Commit != first || repoB.Refs.ReadHead().Hash != first || repoB.ReadSync().Commit != first)
                failures.Add("HEAD và sync.json phải ở commit của bản vẽ " + first.Substring(0, 8) + ", được " + point.Commit.Substring(0, 8));
            if (point.RemoteHead != latest || repoB.Refs.ReadRemote("main") != latest)
                failures.Add("origin/main phải ở commit mới nhất " + latest.Substring(0, 8));
            if (status.Items.Count != 0) failures.Add("gắn lại xong status phải sạch, được " + Ctx.Describe(status));
            ThrowIfAny(failures);

            await ctx.PreviewPullAsync(repoB, ct).ConfigureAwait(false);
            PullResult pulled = await ctx.ApplyPullAsync(b, repoB).ConfigureAwait(false);
            StatusResult after = await ctx.StatusAsync(b, repoB).ConfigureAwait(false);
            r.Measurements["pull"] = pulled.Outcome + " status=" + Ctx.Describe(after);
            if (pulled.Head != latest) failures.Add("pull phải tới " + latest.Substring(0, 8) + ", được " + pulled.Head.Substring(0, 8));
            if (after.Items.Count != 0) failures.Add("sau pull status phải sạch, được " + Ctx.Describe(after));
            var wanted = await ctx.BlobsByOidAsync(a, repoA).ConfigureAwait(false);
            var got = await ctx.BlobsByOidAsync(b, repoB).ConfigureAwait(false);
            if (got.Count != 3 || wanted.Count != 3 || wanted.Any(p => !got.TryGetValue(p.Key, out string? blob) || blob != p.Value))
                failures.Add("sau pull hai bản vẽ phải giống nhau (3 object), được " + got.Count);
            ThrowIfAny(failures);
        }

        /// <summary>
        /// Mục 4: áp một layer dùng linetype mà bản vẽ thiếu. Layer hiện Continuous nhưng status sạch và
        /// commit sau vẫn ghi tên gốc; người dùng đổi sang linetype khác thì tên mới thắng.
        /// </summary>
        internal static async Task LayerMissingLinetypeAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            const string missing = "p527-khong-co";
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            string h = (await ctx.AddEntitiesAsync(doc, "NEN", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false))[0];
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "NEN" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: nét liền").ConfigureAwait(false);

            // Nhánh `phu` do máy khác tạo: cùng object, layer dùng linetype mà bản vẽ này không có.
            await ctx.OnUi(doc, () =>
            {
                var service = new SyncService(null!, NullSyncUi.Instance);
                AsyncRunner.AwaitLocal(service.BranchAsync(repo, "phu"));
                Snapshot head = repo.LoadSnapshot(repo.Refs.ReadHead().Hash!);
                LayerProps p = head.Layers["NEN"].Props;
                var layers = new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance)
                {
                    ["NEN"] = new LayerInfo(head.Layers["NEN"].Name, new LayerProps(p.Color, missing, p.Lineweight, p.Description)),
                };
                var objects = new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance);
                foreach (var pair in head.Objects) objects[pair.Key] = pair.Value;
                string main = repo.Refs.ReadHead().Hash!;
                string other = repo.CreateCommit(new Snapshot(layers, objects), new List<string>(), ctx.Author, "selftest: nét lạ",
                    DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), "selftest");
                repo.Refs.WriteBranch("phu", other, "selftest");
                repo.Refs.WriteBranch("main", main, "selftest");
                AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(doc.Database), "phu"));
                return true;
            }).ConfigureAwait(false);

            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["statusAfterApply"] = Ctx.Describe(status);
            var failures = new List<string>();
            if (status.Items.Count != 0) failures.Add("layer thiếu linetype: status phải sạch, được " + Ctx.Describe(status));

            await ctx.MoveAsync(doc, h, new Vector3d(0, 3, 0)).ConfigureAwait(false);
            string next = await ctx.CommitAllAsync(doc, repo, "selftest: dời").ConfigureAwait(false);
            string committed = repo.LoadSnapshot(next).Layers["NEN"].Props.Linetype;
            r.Measurements["committedLinetype"] = committed;
            if (committed != missing) failures.Add("commit sau phải giữ linetype gốc '" + missing + "' của layer, được '" + committed + "'");

            await ctx.OnUi(doc, () =>
            {
                doc.Database.LoadLineTypeFile("DASHED", "acadiso.lin");
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var types = (LinetypeTable)tr.GetObject(doc.Database.LinetypeTableId, OpenMode.ForRead);
                    var table = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                    ((LayerTableRecord)tr.GetObject(table["NEN"], OpenMode.ForWrite)).LinetypeObjectId = types["DASHED"];
                    tr.Commit();
                }
                return true;
            }).ConfigureAwait(false);
            string chosen = await ctx.OnUi(doc, () => new AcadWorkingTree(doc.Database).ListLayers()["NEN"].Props.Linetype).ConfigureAwait(false);
            r.Measurements["userChoice"] = chosen;
            if (chosen != "dashed") failures.Add("người dùng đổi linetype của layer thì phải đọc 'dashed', được '" + chosen + "'");
            ThrowIfAny(failures);
        }

        /// <summary>
        /// Mục 5: COPY một line và một chữ đang dùng linetype, text style thay thế. Bản sao nhận oid mới
        /// nhưng blob phải giữ tên gốc như bản được chép.
        /// </summary>
        internal static async Task CopyMissingResourceAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            const string linetype = "p527-khong-co";
            const string style = "p527-kieu-khong-co";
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
            LocalRepo repo = await ctx.InitAsync(doc, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.OnUi(doc, () =>
            {
                var tree = new AcadWorkingTree(doc.Database);
                var ops = new List<WtOperation>();
                foreach (WtEntity sample in tree.ListEntities(new[] { "SELFTEST" }))
                {
                    var geom = (JObject)sample.Geom!.DeepClone();
                    var props = (JObject)sample.Props!.DeepClone();
                    if (sample.Type == "Text") geom["style"] = style;
                    else props["linetype"] = linetype;
                    ops.Add(WtOperation.Create(Guid.NewGuid().ToString(), "SELFTEST", sample.Type, geom, props));
                }
                tree.ApplyOperations(ops);
                return true;
            }).ConfigureAwait(false);
            await ctx.CommitAllAsync(doc, repo, "selftest: nguồn").ConfigureAwait(false);

            int copied = await ctx.OnUi(doc, () =>
            {
                var db = doc.Database;
                var ids = new ObjectIdCollection();
                foreach (WtEntity entity in new AcadWorkingTree(db).ListEntities(new[] { "SELFTEST" }))
                {
                    if ((string?)entity.Props!["linetype"] == linetype || (string?)entity.Geom!["style"] == style)
                        ids.Add(Ctx.IdOf(db, entity.Handle));
                }
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var map = new IdMapping();
                    db.DeepCloneObjects(ids, SymbolUtilityServices.GetBlockModelSpaceId(db), map, false);
                    foreach (ObjectId id in ids)
                        ((Entity)tr.GetObject(map[id].Value, OpenMode.ForWrite)).TransformBy(Matrix3d.Displacement(new Vector3d(20, 0, 0)));
                    tr.Commit();
                }
                return ids.Count;
            }).ConfigureAwait(false);
            if (copied != 2) throw new ScenarioFailure("kịch bản dựng sai: phải COPY 2 entity, được " + copied);
            string head = await ctx.CommitAllAsync(doc, repo, "selftest: bản sao").ConfigureAwait(false);

            int lines = 0;
            int texts = 0;
            Snapshot snapshot = repo.LoadSnapshot(head);
            foreach (SnapshotObject item in snapshot.Objects.Values)
            {
                string body = repo.Objects.Get(item.Blob).Body;
                if (body.Contains(linetype)) lines++;
                if (body.Contains(style)) texts++;
            }
            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["withLinetype"] = lines;
            r.Measurements["withStyle"] = texts;
            r.Measurements["status"] = Ctx.Describe(status);
            var failures = new List<string>();
            if (snapshot.Objects.Count != 6) failures.Add("commit phải có 6 object, được " + snapshot.Objects.Count);
            if (lines != 2 || texts != 2)
                failures.Add("bản sao phải giữ tên gốc: linetype ở " + lines + "/2 line, text style ở " + texts + "/2 chữ");
            if (status.Items.Count != 0) failures.Add("sau commit status phải sạch, được " + Ctx.Describe(status));
            ThrowIfAny(failures);
        }
    }
}
