using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Ui;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>Lệnh thật với khối chèn: hình tạm của CG_DIFF, CG_RESOLVE và lúc đang sửa khối.</summary>
    internal static class BlockCommandScenarios
    {
        private const string Layer = "SELFTEST";

        // ================================================================ block-overlay

        /// <summary>
        /// CG_DIFF và CG_RESOLVE vẽ từng phần của khối mà không thêm khối, layer, kiểu nét hay kiểu chữ nào vào
        /// bản vẽ; giải xung đột nội dung khối bằng "Lấy của họ" ra đúng nội dung của họ.
        /// </summary>
        internal static async Task OverlayAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, Layer, (db, tr) =>
            {
                ObjectId first = BlockScenarios.Define(db, tr, "CGT_A", Point3d.Origin, new Entity[]
                {
                    new Line(Point3d.Origin, new Point3d(4, 0, 0)), new Circle(new Point3d(2, 2, 0), Vector3d.ZAxis, 1.0),
                    new DBText { Position = new Point3d(0, 4, 0), Height = 1.0, TextString = "A1", ColorIndex = 5 },
                });
                ObjectId second = BlockScenarios.Define(db, tr, "CGT_B", Point3d.Origin, new Entity[]
                {
                    new Line(Point3d.Origin, new Point3d(3, 3, 0)), new Line(new Point3d(3, 0, 0), new Point3d(0, 3, 0)),
                });
                return new Entity[] { BlockScenarios.At(first, 0, 0), BlockScenarios.At(second, 10, 0), BlockScenarios.At(first, 0, 20) };
            }).ConfigureAwait(false);
            await ctx.InitAsync(a, new[] { Layer }, null).ConfigureAwait(false);
            string name = await UiThread.InvokeAsync(() => a.Name).ConfigureAwait(false);
            Func<LocalRepo> repoOf = () => LocalRepo.Open(CommandHelpers.RepoDirOf(name));
            await ctx.CommitAllAsync(a, repoOf(), "cmd: khối gốc").ConfigureAwait(false);
            string origin = repoOf().Refs.ReadHead().Hash!;

            // CG_DIFF: một khối dời chỗ, một khối bị xóa (vẽ bóng từ blob).
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 3, 0)).ConfigureAwait(false);
            await ctx.EraseAsync(a, h[2]).ConfigureAwait(false);
            string before = await BlockScenarios.RecordsAsync(ctx, a).ConfigureAwait(false);
            await CommandDriver.RunAsync(a, "_.CG_DIFF ", "CG_DIFF", new[] { "Diff: 2 mục" }).ConfigureAwait(false);
            r.Measurements["CG_DIFF, số hình"] = (await CommandScenarios.OverlayStateAsync(a).ConfigureAwait(false)).Count;
            r.Measurements["CG_DIFF, màu bóng"] = await UiThread.InvokeAsync(() =>
                string.Join(",", DocUiRegistry.Get(a).DiffOverlay.GhostAcisForTest)).ConfigureAwait(false);
            await ResolveTableScenarios.CaptureDrawingAsync(a, ctx, "block-diff", new Extents3d(new Point3d(-2, -2, 0), new Point3d(16, 28, 0))).ConfigureAwait(false);
            await RequireSameRecordsAsync(ctx, a, before, "CG_DIFF", failures).ConfigureAwait(false);
            await UiThread.InvokeAsync(() => UiAutomation.Click(DocUiRegistry.Get(a).Diff!.ViewForTest, "Đóng")).ConfigureAwait(false);
            await Task.Delay(300).ConfigureAwait(false);
            await CommandScenarios.RequireNoOverlayAsync(a, r, "hình sau khi đóng CG_DIFF", "đóng palette diff", failures).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: khối dời").ConfigureAwait(false);

            // Diff hai commit của CG_LOG: khối dời vẽ bản cũ và mới, khối xóa vẽ bản cũ, mỗi khối ba phần.
            await ctx.OnUi(a, () => { DiffCommand.ShowCommitDiff(a, repoOf(), origin, repoOf().Refs.ReadHead().Hash!); return true; }).ConfigureAwait(false);
            int drawn = (await CommandScenarios.OverlayStateAsync(a).ConfigureAwait(false)).Count;
            r.Measurements["CG_LOG diff hai commit, số hình"] = drawn;
            if (drawn != 9) failures.Add("diff hai commit phải vẽ 9 hình, được " + drawn);
            await RequireSameRecordsAsync(ctx, a, before, "diff hai commit", failures).ConfigureAwait(false);
            await UiThread.InvokeAsync(() => UiAutomation.Click(DocUiRegistry.Get(a).Diff!.ViewForTest, "Đóng")).ConfigureAwait(false);
            await Task.Delay(300).ConfigureAwait(false);
            await CommandScenarios.RequireNoOverlayAsync(a, r, "hình sau khi đóng diff hai commit", "đóng palette diff hai commit", failures).ConfigureAwait(false);

            // Hai nhánh cùng sửa nội dung khối CGT_B.
            var service = new SyncService(null!, NullSyncUi.Instance);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repoOf(), "phu"))).ConfigureAwait(false);
            await CommandScenarios.SwitchByCommandAsync(a, "phu").ConfigureAwait(false);
            await EditUsedAsync(ctx, a, h[1], 1.0).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: phu sửa khối").ConfigureAwait(false);
            string theirs = await ctx.EntityJsonAsync(a, repoOf(), h[1]).ConfigureAwait(false);
            await CommandScenarios.SwitchByCommandAsync(a, "main").ConfigureAwait(false);
            await EditUsedAsync(ctx, a, h[1], 2.0).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: main sửa khối").ConfigureAwait(false);
            await CommandDriver.RunAsync(a, "_.CG_MERGE ", "CG_MERGE", new[] { "Còn 1 xung đột" }, qsave: true, steps: new UiStep[]
            {
                CommandScenarios.PickBranch("cadgit - Chọn nhánh để gộp vào main", "phu"),
            }).ConfigureAwait(false);

            before = await BlockScenarios.RecordsAsync(ctx, a).ConfigureAwait(false);
            ResolvePalette palette = await CommandScenarios.OpenResolveByCommandAsync(a, "Còn 1 xung đột").ConfigureAwait(false);
            await CommandScenarios.PreviewFirstRowAsync(a, palette, r, "CG_RESOLVE, số hình", null).ConfigureAwait(false);
            await RequireSameRecordsAsync(ctx, a, before, "xem trước của CG_RESOLVE", failures).ConfigureAwait(false);
            await CommandScenarios.PreviewFirstRowAsync(a, palette, r, "CG_RESOLVE, số hình bản của họ", "Lấy của họ").ConfigureAwait(false);
            await RequireSameRecordsAsync(ctx, a, before, "xem trước bản của họ", failures).ConfigureAwait(false);
            await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Đã tạo commit merge" }, qsave: true,
                steps: new UiStep[]
                {
                    new DialogStep("cadgit - Lời nhắn merge", form => UiAutomation.Click(form, "Tạo commit merge")),
                },
                uiTrigger: () => UiAutomation.Click(palette.ViewForTest, "Áp dụng")).ConfigureAwait(false);
            if (await ctx.EntityJsonAsync(a, repoOf(), h[1]).ConfigureAwait(false) != theirs) failures.Add("chọn 'Lấy của họ' mà khối không phải bản của nhánh phu");
            await CommandScenarios.RequireNoOverlayAsync(a, r, "hình sau merge", "tạo commit merge", failures).ConfigureAwait(false);
            await CommandScenarios.RequireCleanAsync(ctx, r, a, "sau merge").ConfigureAwait(false);
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        /// <summary>Thêm một vòng tròn vào định nghĩa mà khối chèn `handle` đang dùng (tên có thể mang đuôi).</summary>
        private static Task<bool> EditUsedAsync(Ctx ctx, Document doc, string handle, double radius) =>
            ctx.OnUi(doc, () =>
            {
                var db = doc.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var reference = (BlockReference)tr.GetObject(Ctx.IdOf(db, handle), OpenMode.ForRead);
                    var record = (BlockTableRecord)tr.GetObject(reference.BlockTableRecord, OpenMode.ForWrite);
                    BlockScenarios.Adding(() => new Circle(Point3d.Origin, Vector3d.ZAxis, radius))(db, tr, record);
                    tr.Commit();
                }
                return true;
            });

        private static async Task RequireSameRecordsAsync(Ctx ctx, Document doc, string before, string what, List<string> failures)
        {
            string now = await BlockScenarios.RecordsAsync(ctx, doc).ConfigureAwait(false);
            if (now != before) failures.Add(what + " làm đổi bản vẽ: trước " + before + "; sau " + now);
        }

        // ================================================================ block-editing

        /// <summary>
        /// Đang mở Block Editor hoặc REFEDIT thì các lệnh ghi bản vẽ hay tạo commit phải từ chối;
        /// đóng xong thì lệnh chạy lại được.
        /// </summary>
        internal static async Task EditingAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, Layer, (db, tr) => new Entity[]
            {
                BlockScenarios.At(BlockScenarios.Define(db, tr, "CGT_SUA", Point3d.Origin, new Entity[] { new Line(Point3d.Origin, new Point3d(10, 0, 0)) }), 0, 0),
            }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { Layer }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "cmd: khối").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            string head = repo.Refs.ReadHead().Hash!;

            await CommandDriver.RunAsync(a, "_.-BEDIT CGT_SUA\n", "-BEDIT", null).ConfigureAwait(false);
            await RefusedAsync(a, r, "Block Editor", "BCLOSE", failures).ConfigureAwait(false);
            await CommandDriver.RunAsync(a, "_.BCLOSE ", "BCLOSE", null).ConfigureAwait(false);

            await CommandDriver.RunAsync(a, "_.ZOOM _W -5,-5 15,10 ", "ZOOM", null).ConfigureAwait(false);
            await CommandDriver.RunAsync(a, "_.-REFEDIT _non 5,1 _Ok _All _No ", "-REFEDIT", null).ConfigureAwait(false);
            await RefusedAsync(a, r, "REFEDIT", "REFCLOSE", failures).ConfigureAwait(false);
            // Gọi qua LISP: gõ thẳng thì AutoCAD hỏi lại bằng hộp thoại.
            await CommandDriver.RunAsync(a, "(command \"_.REFCLOSE\" \"_D\") ", "REFCLOSE", null, timeoutSeconds: 30).ConfigureAwait(false);
            r.Measurements["biến sau khi đóng"] = await VariablesAsync().ConfigureAwait(false);

            if (repo.Refs.ReadHead().Hash != head) failures.Add("có commit được tạo trong lúc sửa khối");
            await CommandDriver.RunAsync(a, "_.CG_DIFF ", "CG_DIFF", new[] { "Diff: 1 mục" }).ConfigureAwait(false);
            await CommandScenarios.CommitByCommandAsync(ctx, r, a, "cmd: khối dời", 1).ConfigureAwait(false);
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        private static Task<string> VariablesAsync() =>
            UiThread.InvokeAsync(() => "BLOCKEDITOR=" + AcApp.GetSystemVariable("BLOCKEDITOR") + " REFEDITNAME='" + AcApp.GetSystemVariable("REFEDITNAME") + "'");

        private static async Task RefusedAsync(Document doc, ScenarioResult r, string what, string close, List<string> failures)
        {
            r.Measurements["biến khi " + what] = await VariablesAsync().ConfigureAwait(false);
            foreach (string command in new[] { "CG_COMMIT", "CG_PULL", "CG_SWITCH", "CG_REVERT", "CG_CLEANUP" })
            {
                try
                {
                    CommandRun run = await CommandDriver.RunAsync(doc, "_." + command + " ", command, new[] { "chưa chạy được " + command }, timeoutSeconds: 15).ConfigureAwait(false);
                    if (!run.Has(close)) failures.Add(command + " khi " + what + " không nhắc lệnh " + close);
                }
                catch (ScenarioFailure ex)
                {
                    failures.Add(command + " khi " + what + " phải bị từ chối: " + ex.Message);
                }
            }
        }
    }
}
