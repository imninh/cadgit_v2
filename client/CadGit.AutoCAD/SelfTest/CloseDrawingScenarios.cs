using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Ui;
using Newtonsoft.Json.Linq;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Kịch bản `close-drawings`: đóng bản vẽ khi hình tạm của nó còn trên màn hình. Ngày 26/12
    /// AutoCAD sập ở lệnh CG_LOG kế tiếp vì plugin gỡ hình của một bản vẽ đã bị hủy.
    /// </summary>
    internal static class CloseDrawingScenarios
    {
        private const int Rounds = 3;

        /// <summary>Các cách để một bản vẽ có hình tạm. CG_LOG tự nó không vẽ: hình đến từ nút Diff của nó.</summary>
        private static readonly (string Name, Func<Document, Task> Draw)[] Kinds =
        {
            ("CG_STATUS", DrawStatusAsync),
            ("CG_DIFF", DrawDiffAsync),
            ("CG_LOG", DrawFromLogAsync),
            ("CG_RESOLVE", DrawResolveAsync),
        };

        internal static async Task CloseDrawingsAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            int abandonedBefore = await UiThread.InvokeAsync(() => DocUiRegistry.AbandonedForTest).ConfigureAwait(false);

            // A có merge dở (đủ thứ cho cả bốn lệnh vẽ) và đã lưu; C là bản sao của A; B là bản vẽ ở lại.
            var (a, _, _, _, _) = await CommandScenarios.StartConflictedMergeAsync(ctx, r).ConfigureAwait(false);
            string pathA = await ctx.CloseDiscardAsync(a).ConfigureAwait(false);
            string pathC = Path.Combine(Path.GetDirectoryName(pathA)!, "close-drawings-c.dwg");
            File.Copy(pathA, pathC, true);
            CopyDirectory(CommandHelpers.RepoDirOf(pathA), CommandHelpers.RepoDirOf(pathC));
            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(b, "SELFTEST", (db, tr) => new Entity[] { new Line(new Point3d(0, 0, 0), new Point3d(10, 0, 0)) }).ConfigureAwait(false);
            var repoB = await ctx.InitAsync(b, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(b, repoB, "cmd: b").ConfigureAwait(false);

            var closed = new JArray();
            r.Measurements["closed"] = closed;
            for (int round = 1; round <= Rounds; round++)
            {
                foreach (var kind in Kinds)
                {
                    foreach (bool active in new[] { true, false })
                    {
                        ct.ThrowIfCancellationRequested();
                        string when = kind.Name + (active ? ", đang hiện" : ", không hiện") + ", lần " + round;
                        Document doc = await ctx.OpenPathAsync(pathA).ConfigureAwait(false);
                        await kind.Draw(doc).ConfigureAwait(false);
                        if (!active) await ctx.ActivateAsync(b).ConfigureAwait(false);
                        await Task.Delay(200).ConfigureAwait(false);
                        Drawn drawn = await SnapshotAsync(doc, when, failures).ConfigureAwait(false);
                        await ctx.CloseDiscardAsync(doc).ConfigureAwait(false);
                        await RequireReleasedAsync(drawn, closed, failures).ConfigureAwait(false);
                        await UseOtherAsync(b).ConfigureAwait(false);
                    }
                }
            }

            // Hai bản vẽ đóng liền nhau trong một lượt, bản vẽ đang hiện trước.
            Document first = await ctx.OpenPathAsync(pathA).ConfigureAwait(false);
            await DrawResolveAsync(first).ConfigureAwait(false);
            Document second = await ctx.OpenPathAsync(pathC).ConfigureAwait(false);
            await DrawDiffAsync(second).ConfigureAwait(false);
            Drawn drawnFirst = await SnapshotAsync(first, "đóng liền nhau, bản vẽ sau", failures).ConfigureAwait(false);
            Drawn drawnSecond = await SnapshotAsync(second, "đóng liền nhau, bản vẽ trước", failures).ConfigureAwait(false);
            await UiThread.InvokeAsync(() =>
            {
                second.CloseAndDiscard();
                first.CloseAndDiscard();
            }).ConfigureAwait(false);
            ctx.Forget(first);
            ctx.Forget(second);
            await RequireReleasedAsync(drawnFirst, closed, failures).ConfigureAwait(false);
            await RequireReleasedAsync(drawnSecond, closed, failures).ConfigureAwait(false);
            await UseOtherAsync(b).ConfigureAwait(false);

            // Palette bị đóng lúc bản vẽ khác đang hiện: việc gỡ hình đang chờ bản vẽ đó hiện lại thì nó bị đóng.
            Document waiting = await ctx.OpenPathAsync(pathA).ConfigureAwait(false);
            await DrawDiffAsync(waiting).ConfigureAwait(false);
            await ctx.ActivateAsync(b).ConfigureAwait(false);
            await Task.Delay(300).ConfigureAwait(false);
            await UiThread.InvokeAsync(() => DocUiRegistry.Get(waiting).Diff!.HideFrameForTest()).ConfigureAwait(false);
            Drawn drawnWaiting = await SnapshotAsync(waiting, "đang chờ gỡ hình", failures).ConfigureAwait(false);
            await ctx.CloseDiscardAsync(waiting).ConfigureAwait(false);
            await RequireReleasedAsync(drawnWaiting, closed, failures).ConfigureAwait(false);
            await UseOtherAsync(b).ConfigureAwait(false);

            await CancelledCloseAsync(ctx, r, pathA, failures).ConfigureAwait(false);
            await UseOtherAsync(b).ConfigureAwait(false);

            var left = await UiThread.InvokeAsync(() => (DocUiRegistry.CountForTest, DocUiRegistry.AbandonedForTest - abandonedBefore)).ConfigureAwait(false);
            r.Measurements["drawingsInRegistry"] = left.Item1;
            r.Measurements["abandonedShapes"] = left.Item2;
            if (left.Item1 != 1) failures.Add("sổ giao diện phải chỉ còn bản vẽ B, đang có " + left.Item1);
            if (left.Item2 != 0) failures.Add(left.Item2 + " hình tạm bị bỏ lại vì bản vẽ bị hủy trước khi gỡ");

            // Để A mở với hình tạm: script gọi Quit khi hình còn trên màn hình (kịch bản này phải là cuối suite).
            Document last = await ctx.OpenPathAsync(pathA).ConfigureAwait(false);
            await DrawDiffAsync(last).ConfigureAwait(false);
            ctx.Forget(last);
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" || ", failures));
        }

        /// <summary>Đóng bị hủy giữa chừng (một plugin khác hay người dùng bấm Cancel): bản vẽ vẫn dùng được, đóng lại vẫn sạch.</summary>
        private static async Task CancelledCloseAsync(Ctx ctx, ScenarioResult r, string path, List<string> failures)
        {
            Document doc = await ctx.OpenPathAsync(path).ConfigureAwait(false);
            await DrawDiffAsync(doc).ConfigureAwait(false);
            string result = await UiThread.InvokeAsync(() =>
            {
                DocumentBeginCloseEventHandler veto = (s, e) => e.Veto();
                doc.BeginDocumentClose += veto;
                string outcome = "không ném lỗi";
                try
                {
                    doc.CloseAndDiscard();
                }
                catch (System.Exception ex)
                {
                    outcome = ex.GetType().Name;
                }
                if (!AsyncRunner.IsOpen(doc)) return outcome + ", bản vẽ vẫn bị đóng";
                doc.BeginDocumentClose -= veto;
                return outcome + ", bản vẽ còn mở, " + DocUiRegistry.Get(doc).TransientCountForTest + " hình";
            }).ConfigureAwait(false);
            r.Measurements["cancelledClose"] = result;
            if (!await UiThread.InvokeAsync(() => AsyncRunner.IsOpen(doc)).ConfigureAwait(false))
            {
                ctx.Forget(doc);
                failures.Add("kịch bản dựng sai: hủy đóng mà bản vẽ vẫn bị đóng");
                return;
            }
            await DrawDiffAsync(doc).ConfigureAwait(false);
            Drawn drawn = await SnapshotAsync(doc, "đóng lại sau khi hủy", failures).ConfigureAwait(false);
            await ctx.CloseDiscardAsync(doc).ConfigureAwait(false);
            await RequireReleasedAsync(drawn, new JArray(), failures).ConfigureAwait(false);
        }

        // ---------------------------------------------------------------- vẽ

        private static async Task DrawStatusAsync(Document doc)
        {
            await CommandDriver.RunAsync(doc, "_.CG_STATUS ", "CG_STATUS", new[] { "Trạng thái: " }).ConfigureAwait(false);
            await UiThread.InvokeAsync(() =>
            {
                DocUi ui = DocUiRegistry.Get(doc);
                var list = (ChangeList)UiAutomation.ListWithHeader(ui.Status!.ViewForTest, "Trạng thái");
                // Dòng của object đã xóa không có gì để làm sáng: lấy dòng đầu tiên có.
                for (int i = 0; i < list.RowCount && ui.StatusOverlay.CountForTest == 0; i++) list.Activate(i);
            }).ConfigureAwait(false);
        }

        private static async Task DrawDiffAsync(Document doc) =>
            await CommandDriver.RunAsync(doc, "_.CG_DIFF ", "CG_DIFF", new[] { "Diff: " }).ConfigureAwait(false);

        private static async Task DrawFromLogAsync(Document doc)
        {
            await CommandDriver.RunAsync(doc, "_.CG_LOG ", "CG_LOG", null).ConfigureAwait(false);
            await CommandDriver.RunAsync(doc, string.Empty, null, new[] { "Diff: " },
                uiTrigger: () => UiAutomation.Click(DocUiRegistry.Get(doc).Log!.ViewForTest, "Diff với bản làm việc")).ConfigureAwait(false);
        }

        private static async Task DrawResolveAsync(Document doc)
        {
            ResolvePalette palette = await CommandScenarios.OpenResolveByCommandAsync(doc, "Còn 2 xung đột").ConfigureAwait(false);
            await UiThread.InvokeAsync(() => UiAutomation.ListWithHeader(palette.ViewForTest, "Xung đột").Items[0].Selected = true).ConfigureAwait(false);
        }

        /// <summary>Lệnh ở bản vẽ khác ngay sau khi đóng: CG_LOG là lệnh đã làm AutoCAD sập.</summary>
        private static async Task UseOtherAsync(Document other)
        {
            await CommandDriver.RunAsync(other, "_.CG_LOG ", "CG_LOG", null).ConfigureAwait(false);
            await CommandDriver.RunAsync(other, "_.CG_STATUS ", "CG_STATUS", new[] { "Trạng thái: 0 mục" }).ConfigureAwait(false);
        }

        // ---------------------------------------------------------------- kiểm

        /// <summary>Giao diện của một bản vẽ ngay trước khi đóng.</summary>
        private sealed class Drawn
        {
            public Drawn(string when, DocUi ui)
            {
                When = when;
                Ui = ui;
                Shapes = ui.TransientCountForTest;
                EraseFailures = ui.EraseFailuresForTest;
                Ghosts = new[] { ui.StatusOverlay, ui.DiffOverlay, ui.LogOverlay, ui.ResolveOverlay }.SelectMany(o => o.GhostsForTest).ToList();
            }

            public string When { get; }

            public DocUi Ui { get; }

            public int Shapes { get; }

            public int EraseFailures { get; }

            public List<Entity> Ghosts { get; }
        }

        private static async Task<Drawn> SnapshotAsync(Document doc, string when, List<string> failures)
        {
            var drawn = await UiThread.InvokeAsync(() => new Drawn(when, DocUiRegistry.Get(doc))).ConfigureAwait(false);
            if (drawn.Shapes == 0) failures.Add(when + ": kịch bản dựng sai, chưa có hình tạm");
            return drawn;
        }

        private static async Task RequireReleasedAsync(Drawn drawn, JArray closed, List<string> failures)
        {
            // Palette được giải phóng ngay sau sự kiện đóng.
            await Task.Delay(200).ConfigureAwait(false);
            await UiThread.InvokeAsync(() =>
            {
                DocUi ui = drawn.Ui;
                int failed = ui.EraseFailuresForTest - drawn.EraseFailures;
                int alive = drawn.Ghosts.Count(g => !g.IsDisposed);
                closed.Add(drawn.When + ": " + drawn.Shapes + " hình (" + drawn.Ghosts.Count + " bóng), còn " + ui.TransientCountForTest
                    + ", không gỡ được " + failed + ", bóng chưa giải phóng " + alive);
                if (ui.TransientCountForTest != 0) failures.Add(drawn.When + ": còn giữ " + ui.TransientCountForTest + " hình tạm");
                if (failed != 0) failures.Add(drawn.When + ": " + failed + " hình không gỡ được");
                if (alive != 0) failures.Add(drawn.When + ": " + alive + " bóng chưa giải phóng");
                if (ui.Status != null || ui.Diff != null || ui.Log != null || ui.Resolve != null) failures.Add(drawn.When + ": palette chưa được bỏ");
            }).ConfigureAwait(false);
        }

        private static void CopyDirectory(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
            foreach (string dir in Directory.GetDirectories(from)) CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
        }
    }
}
