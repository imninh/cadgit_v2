using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Ui;
using CadGit.AutoCAD.Wt;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcColor = Autodesk.AutoCAD.Colors.Color;
using AcColorMethod = Autodesk.AutoCAD.Colors.ColorMethod;
using Presentation = CadGit.AutoCAD.Mapping.StatusPresentation;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Kịch bản của suite `commands`: bảng xung đột có ô tick, bộ lọc, so ba bản;
    /// 2.000 xung đột có đo thời gian; diff hai commit vẽ đủ bốn loại mà không đổi DWG.
    /// Ảnh palette và bản vẽ được lưu vào thư mục của lần chạy.
    /// </summary>
    internal static class ResolveTableScenarios
    {
        private const string House = "Selftest-Nha";
        private const string Road = "Selftest-Duong";
        private const string River = "Selftest-Song";
        private const string Pending = "(chưa chọn)";
        private const int ManyConflicts = 2000;
        private const int ManyLayers = 20;

        /// <summary>Chỉ số cột của bảng xung đột.</summary>
        private const int KindCell = 0, EntityCell = 1, LayerCell = 2, DetailCell = 3, ChoiceCell = 4;

        // ================================================================ resolve-table

        /// <summary>
        /// Tám xung đột đủ loại: chi tiết và so ba bản đúng, câu layer–layer nêu hai tên layer; tick rồi lọc
        /// thì nút không đổi dòng tick đang ẩn; "Áp cho mục còn lại" bỏ qua dòng không cho; phím cách; tới commit merge.
        /// </summary>
        internal static async Task ResolveTableAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, House, (db, tr) => new Entity[]
            {
                new Circle(new Point3d(5, 5, 0), Vector3d.ZAxis, 3.0), L(0, 12, 10, 12), L(0, 16, 10, 16), L(0, 20, 10, 20),
            }).ConfigureAwait(false);
            h.AddRange(await ctx.AddEntitiesAsync(a, Road, (db, tr) =>
            {
                var text = new DBText();
                text.SetDatabaseDefaults(db);
                text.Position = new Point3d(20, 5, 0);
                text.Height = 1.5;
                text.TextString = "Duong so 1";
                var poly = new Polyline();
                poly.AddVertexAt(0, new Point2d(20, 10), 0, 0, 0);
                poly.AddVertexAt(1, new Point2d(30, 10), 0, 0, 0);
                poly.AddVertexAt(2, new Point2d(30, 14), 0, 0, 0);
                return new Entity[] { text, poly, L(20, 20, 30, 20) };
            }).ConfigureAwait(false));
            h.AddRange(await ctx.AddEntitiesAsync(a, River, (db, tr) => new Entity[] { L(0, 30, 30, 30) }).ConfigureAwait(false));
            await ctx.InitAsync(a, new[] { House, Road, River }, null).ConfigureAwait(false);
            Func<LocalRepo> repoOf = await RepoOfAsync(a).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: gốc").ConfigureAwait(false);
            var oids = new List<string>();
            foreach (string handle in h) oids.Add((await ctx.ReadOidAsync(a, handle).ConfigureAwait(false))!);

            var service = new SyncService(null!, NullSyncUi.Instance);
            await BranchAndSwitchAsync(ctx, a, repoOf, service, "phu").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 4, 0)).ConfigureAwait(false);
            await ctx.EditAsync(a, h[1], (e, tr) => { ((Line)e).EndPoint = new Point3d(14, 12, 0); e.LineWeight = LineWeight.LineWeight030; }).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[2], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await SetLayerAsync(ctx, a, h[3], River).ConfigureAwait(false);
            await ctx.EditAsync(a, h[4], (e, tr) => ((DBText)e).TextString = "Duong Hoa Lu").ConfigureAwait(false);
            await ctx.EditAsync(a, h[5], (e, tr) => ((Polyline)e).AddVertexAt(3, new Point2d(26, 14), 0, 0, 0)).ConfigureAwait(false);
            await ctx.EraseAsync(a, h[6]).ConfigureAwait(false);
            await SetLayerColorAsync(ctx, a, River, 3).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: phu").ConfigureAwait(false);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repoOf(), new AcadWorkingTree(a.Database), "main"))).ConfigureAwait(false);
            // Handle của object bị nhánh kia xóa đổi sau khi chuyển nhánh: tìm lại theo oid.
            for (int i = 0; i < h.Count; i++) h[i] = (await ctx.FindHandleByOidAsync(a, oids[i]).ConfigureAwait(false))!;
            await ctx.MoveAsync(a, h[0], new Vector3d(4, 0, 0)).ConfigureAwait(false);
            await ctx.EditAsync(a, h[1], (e, tr) => { ((Line)e).EndPoint = new Point3d(18, 12, 0); e.ColorIndex = 1; }).ConfigureAwait(false);
            await ctx.EraseAsync(a, h[2]).ConfigureAwait(false);
            await SetLayerAsync(ctx, a, h[3], Road).ConfigureAwait(false);
            await ctx.EditAsync(a, h[4], (e, tr) => ((DBText)e).TextString = "Duong Trang Tien").ConfigureAwait(false);
            await ctx.EditAsync(a, h[5], (e, tr) => ((Polyline)e).SetPointAt(2, new Point2d(30, 18))).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[6], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await SetLayerColorAsync(ctx, a, River, 1).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: main").ConfigureAwait(false);
            await MergeAsync(ctx, a, repoOf, service, "phu", 8).ConfigureAwait(false);

            var palette = await CommandScenarios.OpenResolveByCommandAsync(a, "Còn 8 xung đột").ConfigureAwait(false);
            await WaitDetailsAsync(palette).ConfigureAwait(false);
            var failures = new List<string>();
            List<string[]> rows = await RowsAsync(palette).ConfigureAwait(false);
            r.Measurements["rows"] = new JArray(rows.Select(x => (object)string.Join(" | ", x)).ToArray());
            string[] Of(List<string[]> from, int i) => from.FirstOrDefault(x => x[EntityCell].EndsWith(Presentation.OidShort(oids[i]), StringComparison.Ordinal))
                ?? new[] { "(ẩn)", "(ẩn)", "(ẩn)", "(ẩn)", "(ẩn)" };
            void Expect(string what, string actual, string expected)
            {
                if (actual != expected) failures.Add(what + " phải là '" + expected + "', được '" + actual + "'");
            }

            // Chi tiết từng loại, tên layer thay cho khóa.
            Expect("kiểu của đường tròn", Of(rows, 0)[EntityCell], "Circle " + Presentation.OidShort(oids[0]));
            Expect("layer của đường tròn", Of(rows, 0)[LayerCell], House);
            Expect("chi tiết sửa–sửa", Of(rows, 1)[DetailCell], "hình dạng, màu, độ dày");
            Expect("chi tiết xóa–sửa", Of(rows, 2)[DetailCell], "của tôi: đã xóa; của họ: đổi hình dạng");
            Expect("câu layer–layer", Of(rows, 3)[DetailCell],
                "object được chuyển sang hai layer khác nhau: của tôi " + Road + ", của họ " + River);
            Expect("layer của dòng layer–layer", Of(rows, 3)[LayerCell], Road + " / " + River);
            Expect("chi tiết sửa–xóa", Of(rows, 6)[DetailCell], "của tôi: đổi hình dạng; của họ: đã xóa");
            Expect("dòng thuộc tính layer", string.Join("|", rows.Single(x => x[EntityCell] == "Layer")), "Thuộc tính layer|Layer|" + River + "|màu|" + Pending);

            // Bôi đen đúng một dòng: bảng ba bản, in đậm phần khác gốc, bóng xám và bóng tím.
            await HighlightAsync(palette, oids[1]).ConfigureAwait(false);
            var compare = await CompareAsync(palette).ConfigureAwait(false);
            r.Measurements["compare"] = new JArray(compare.Select(x => (object)string.Join(" | ", x)).ToArray());
            Expect("so hình dạng", string.Join("|", compare.Single(x => x[0] == "Hình dạng")),
                "Hình dạng|(0; 12) → (10; 12)|(0; 12) → (18; 12) [đậm]|(0; 12) → (14; 12) [đậm]");
            Expect("so màu", string.Join("|", compare.Single(x => x[0] == "Màu")), "Màu|ByLayer|ACI 1 [đậm]|ByLayer");
            Expect("so độ dày", string.Join("|", compare.Single(x => x[0] == "Độ dày")), "Độ dày|ByLayer|ByLayer|0.3 mm [đậm]");
            Expect("so layer", string.Join("|", compare.Single(x => x[0] == "Layer")), "Layer|" + House + "|" + House + "|" + House);
            var shown = await UiThread.InvokeAsync(() =>
            {
                var overlay = DocUiRegistry.Get(a).ResolveOverlay;
                return (overlay.CountForTest, string.Join(",", overlay.GhostAcisForTest));
            }).ConfigureAwait(false);
            r.Measurements["previewShapes"] = shown.Item1 + " hình, bóng ACI " + shown.Item2;
            Expect("màu bóng xem trước (gốc, của họ)", shown.Item2, "8,200");
            if (shown.Item1 != 3) failures.Add("xem trước phải có 3 hình (của tôi, gốc, của họ), có " + shown.Item1);

            // "Chọn tất cả đang hiện": tick hết; "Giữ cả hai" phải tắt vì có loại không cho.
            await ClickTickAllAsync(palette).ConfigureAwait(false);
            string all = await StateAsync(palette).ConfigureAwait(false);
            Expect("sau khi tick hết", all, "Checked; Đã chọn 0/8; 8 dòng đang tick; nút: ours, theirs");
            await ClickTickAllAsync(palette).ConfigureAwait(false);
            Expect("sau khi bỏ tick hết", (await StateAsync(palette).ConfigureAwait(false)).Substring(0, 9), "Unchecked");

            // Dòng bôi đen đi theo dòng chứ không theo vị trí: lọc xong vẫn đúng dòng đó, bị ẩn thì nút tắt.
            await HighlightAsync(palette, oids[5]).ConfigureAwait(false);
            await SelectFilterAsync(palette, Road).ConfigureAwait(false);
            Expect("dòng bôi đen sau khi lọc", await HighlightedAsync(palette).ConfigureAwait(false), Presentation.OidShort(oids[5]));
            await SelectFilterAsync(palette, House).ConfigureAwait(false);
            Expect("dòng bôi đen bị lọc ẩn", await HighlightedAsync(palette).ConfigureAwait(false), string.Empty);
            Expect("nút khi dòng bôi đen bị ẩn", (await StateAsync(palette).ConfigureAwait(false)).Split(';').Last(), " nút: ");
            await SelectFilterAsync(palette, "Mọi layer").ConfigureAwait(false);

            // Tick hai dòng khác layer, lọc một layer: nút chỉ đổi dòng đang hiện.
            await TickAsync(palette, oids[0]).ConfigureAwait(false);
            await TickAsync(palette, oids[5]).ConfigureAwait(false);
            await SelectFilterAsync(palette, House).ConfigureAwait(false);
            string filtered = await StateAsync(palette).ConfigureAwait(false);
            r.Measurements["filtered"] = filtered;
            if (!filtered.Contains("2 dòng đang tick (1 dòng tick đang bị lọc ẩn")) failures.Add("bảng phải nói có 1 dòng tick bị ẩn, nói: " + filtered);
            Expect("số dòng khi lọc layer", (await RowsAsync(palette).ConfigureAwait(false)).Count.ToString(), "3");
            await HighlightAsync(palette, oids[0]).ConfigureAwait(false);
            await CapturePaletteAsync(ctx, palette.ViewForTest, "resolve-filter").ConfigureAwait(false);
            await CaptureDrawingAsync(a, ctx, "resolve-drawing", new Extents3d(new Point3d(-6, 0, 0), new Point3d(24, 14, 0))).ConfigureAwait(false);
            await ClickAsync(palette, "Lấy của họ").ConfigureAwait(false);
            await SelectFilterAsync(palette, "Mọi layer").ConfigureAwait(false);
            rows = await RowsAsync(palette).ConfigureAwait(false);
            Expect("dòng tick đang hiện", Of(rows, 0)[ChoiceCell], "Lấy của họ");
            Expect("dòng tick bị ẩn", Of(rows, 5)[ChoiceCell], Pending);
            Expect("tick sau khi bỏ lọc", (await TickedCountAsync(palette).ConfigureAwait(false)).ToString(), "2");

            // Lọc "Chưa chọn" rồi áp cho phần còn lại: bốn dòng không cho "Giữ cả hai" bị bỏ qua và được đếm.
            await SelectFilterAsync(palette, "Chưa chọn").ConfigureAwait(false);
            await UiThread.InvokeAsync(() => Combo(palette, "Giữ cả hai").SelectedItem = "Giữ cả hai").ConfigureAwait(false);
            await ClickAsync(palette, "Áp cho mục còn lại").ConfigureAwait(false);
            string rest = string.Join(" ", await UiThread.InvokeAsync(() => UiAutomation.LabelTexts(palette.ViewForTest)).ConfigureAwait(false));
            r.Measurements["rest"] = rest;
            if (!rest.Contains("cho 3 dòng còn lại; bỏ qua 4 dòng không cho cách này")) failures.Add("'Áp cho mục còn lại' phải báo đặt 3, bỏ qua 4: " + rest);
            Expect("số dòng còn chưa chọn", (await RowsAsync(palette).ConfigureAwait(false)).Count.ToString(), "4");

            // Phím cách tick mọi dòng đang bôi đen; bấm nút thì các dòng đó rời bộ lọc "Chưa chọn".
            await UiThread.InvokeAsync(() =>
            {
                ListView list = List(palette);
                for (int i = 0; i < list.Items.Count; i++) list.Items[i].Selected = true;
                SendMessage(list.Handle, WmKeyDown, new IntPtr((int)Keys.Space), IntPtr.Zero);
            }).ConfigureAwait(false);
            await Task.Delay(200).ConfigureAwait(false);
            Expect("số dòng tick sau phím cách", (await TickedCountAsync(palette).ConfigureAwait(false)).ToString(), "4");
            await ClickAsync(palette, "Lấy của họ").ConfigureAwait(false);
            Expect("số dòng còn chưa chọn sau cùng", (await RowsAsync(palette).ConfigureAwait(false)).Count.ToString(), "0");
            await SelectFilterAsync(palette, "Tất cả").ConfigureAwait(false);
            string done = await StateAsync(palette).ConfigureAwait(false);
            if (!done.Contains("Đã chọn 8/8")) failures.Add("phải chọn đủ 8/8: " + done);
            await HighlightAsync(palette, oids[1]).ConfigureAwait(false);
            await CapturePaletteAsync(ctx, palette.ViewForTest, "resolve-table").ConfigureAwait(false);
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" || ", failures));

            CommandRun finish = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Đã tạo commit merge" }, qsave: true,
                steps: new UiStep[]
                {
                    new DialogStep("cadgit - Lời nhắn merge", form =>
                    {
                        UiAutomation.Find<ComboBox>(form).Text = "Merge phu";
                        UiAutomation.Click(form, "Tạo commit merge");
                    }),
                },
                uiTrigger: () => UiAutomation.Click(palette.ViewForTest, "Áp dụng")).ConfigureAwait(false);
            r.Measurements["finish"] = finish.Tail(2);
            LocalRepo repo = repoOf();
            string head = repo.Refs.ReadHead().Hash!;
            if (repo.ReadCommit(head).Parents.Count != 2) throw new ScenarioFailure("phải có commit merge hai cha");
            var merged = repo.LoadSnapshot(head);
            // Ba object "Giữ cả hai" thành sáu; object 2 lấy của họ (còn), object 6 lấy của họ (xóa).
            r.Measurements["objectsAfterMerge"] = merged.Objects.Count;
            if (merged.Objects.Count != 10) throw new ScenarioFailure("sau merge phải có 10 object, có " + merged.Objects.Count);
            Expect("layer của object layer–layer", merged.Layers[merged.Objects[oids[3]].Layer].Name, River);
            Expect("màu layer lấy của họ", merged.Layers[merged.Objects[oids[7]].Layer].Props.Color, "aci:3");
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" || ", failures));
            await CommandScenarios.RequireCleanAsync(ctx, r, a, "AfterMerge").ConfigureAwait(false);
        }

        // ================================================================ resolve-2000

        /// <summary>2.000 xung đột thật: mở bảng, tick hết, đổi bộ lọc, áp lựa chọn, mỗi việc dưới 1 giây.</summary>
        internal static async Task ResolveManyAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            var handles = new List<string>();
            var layers = Enumerable.Range(1, ManyLayers).Select(i => "Selftest-" + i.ToString("00")).ToArray();
            for (int l = 0; l < ManyLayers; l++)
            {
                int layer = l;
                handles.AddRange(await ctx.AddEntitiesAsync(a, layers[l], (db, tr) =>
                    Enumerable.Range(0, ManyConflicts / ManyLayers).Select(i => (Entity)L(layer * 20, i * 2, layer * 20 + 10, i * 2)).ToList()).ConfigureAwait(false));
            }
            await ctx.InitAsync(a, layers, null).ConfigureAwait(false);
            Func<LocalRepo> repoOf = await RepoOfAsync(a).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: gốc").ConfigureAwait(false);
            var service = new SyncService(null!, NullSyncUi.Instance);
            await BranchAndSwitchAsync(ctx, a, repoOf, service, "phu").ConfigureAwait(false);
            await MoveAllAsync(ctx, a, handles, new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: phu").ConfigureAwait(false);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repoOf(), new AcadWorkingTree(a.Database), "main"))).ConfigureAwait(false);
            await MoveAllAsync(ctx, a, handles, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: main").ConfigureAwait(false);
            await MergeAsync(ctx, a, repoOf, service, "phu", ManyConflicts).ConfigureAwait(false);

            var sinceOpen = Stopwatch.StartNew();
            var palette = await CommandScenarios.OpenResolveByCommandAsync(a, "Còn " + ManyConflicts + " xung đột").ConfigureAwait(false);
            var times = new Dictionary<string, long> { ["openMs"] = await UiThread.InvokeAsync(() => ResolveCommand.LastOpenMsForTest).ConfigureAwait(false) };
            // Đo khi phần chi tiết còn đang đọc nền: lúc máy bận nhất.
            times["tickAllMs"] = await TimeAsync(palette, () => ClickTickAll(palette)).ConfigureAwait(false);
            times["filterLayerMs"] = await TimeAsync(palette, () => SelectFilter(palette, layers[6])).ConfigureAwait(false);
            int oneLayer = (await RowsAsync(palette).ConfigureAwait(false)).Count;
            times["clearFilterMs"] = await TimeAsync(palette, () => SelectFilter(palette, "Mọi layer")).ConfigureAwait(false);
            times["applyMs"] = await TimeAsync(palette, () => UiAutomation.Click(palette.ViewForTest, "Lấy của họ")).ConfigureAwait(false);
            await WaitDetailsAsync(palette).ConfigureAwait(false);
            r.Measurements["detailsDoneMs"] = sinceOpen.ElapsedMilliseconds;
            times["applyUnderFilterMs"] = await TimeAsync(palette, () =>
            {
                SelectFilter(palette, "Đã chọn");
                UiAutomation.Click(palette.ViewForTest, "Giữ của tôi");
            }).ConfigureAwait(false);
            foreach (var time in times) r.Measurements[time.Key] = time.Value;
            string state = await StateAsync(palette).ConfigureAwait(false);
            r.Measurements["state"] = state;
            List<string[]> rows = await RowsAsync(palette).ConfigureAwait(false);
            if (oneLayer != ManyConflicts / ManyLayers) throw new ScenarioFailure("lọc một layer phải còn " + ManyConflicts / ManyLayers + " dòng, còn " + oneLayer);
            if (rows.Count != ManyConflicts || rows.Any(x => x[ChoiceCell] != "Giữ của tôi" || x[DetailCell] != "hình dạng"))
                throw new ScenarioFailure("mọi dòng phải có chi tiết 'hình dạng' và lựa chọn 'Giữ của tôi'; " + state);
            var slow = times.Where(t => t.Value < 0 || t.Value >= 1000).Select(t => t.Key + "=" + t.Value).ToList();
            if (slow.Count > 0) throw new ScenarioFailure("thao tác phải dưới 1 giây: " + string.Join(", ", slow));
            await UiThread.InvokeAsync(() => UiAutomation.Click(palette.ViewForTest, "Đóng")).ConfigureAwait(false);
        }

        // ================================================================ commit-diff

        /// <summary>
        /// Diff hai commit có thêm, sửa, xóa, chuyển layer và đổi màu layer: đúng số hình, đúng màu,
        /// danh sách ghi tên layer, bấm dòng của object đã xóa vẫn zoom tới; DWG không đổi; đóng thì hết hình.
        /// </summary>
        internal static async Task CommitDiffAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            // Có sẵn trong acadiso.lin: dựng bóng mà tra kiểu nét như lúc áp thật thì nó bị nạp lại vào bản vẽ.
            const string Dashes = "DASHED";
            List<string> h = await ctx.AddEntitiesAsync(a, House, (db, tr) =>
            {
                db.LoadLineTypeFile(Dashes, "acadiso.lin");
                var dashed = L(0, 10, 20, 10);
                dashed.LinetypeId = ((LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead))[Dashes];
                return new Entity[] { L(0, 0, 20, 0), new Circle(new Point3d(30, 15, 0), Vector3d.ZAxis, 4.0), L(0, 5, 20, 5), dashed };
            }).ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, Road, (db, tr) => new Entity[] { L(0, 20, 20, 20) }).ConfigureAwait(false);
            await ctx.InitAsync(a, new[] { House, Road }, null).ConfigureAwait(false);
            Func<LocalRepo> repoOf = await RepoOfAsync(a).ConfigureAwait(false);
            string c1 = await ctx.CommitAllAsync(a, repoOf(), "cmd: diff gốc").ConfigureAwait(false);
            string erased = (await ctx.ReadOidAsync(a, h[1]).ConfigureAwait(false))!;
            await ctx.EditAsync(a, h[0], (e, tr) => ((Line)e).EndPoint = new Point3d(20, 3, 0)).ConfigureAwait(false);
            await ctx.EraseAsync(a, h[1]).ConfigureAwait(false);
            await SetLayerAsync(ctx, a, h[2], Road).ConfigureAwait(false);
            // Kiểu nét của bản cũ không còn trong bản vẽ: vẽ bóng không được nạp nó lại vào DWG.
            await ctx.EditAsync(a, h[3], (e, tr) =>
            {
                e.LinetypeId = e.Database.ByLayerLinetype;
                ((LinetypeTableRecord)tr.GetObject(((LinetypeTable)tr.GetObject(e.Database.LinetypeTableId, OpenMode.ForRead))[Dashes], OpenMode.ForWrite)).Erase();
            }).ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, House, (db, tr) => new Entity[] { new Circle(new Point3d(30, 5, 0), Vector3d.ZAxis, 4.0) }).ConfigureAwait(false);
            await SetLayerColorAsync(ctx, a, Road, 9).ConfigureAwait(false);
            string c2 = await ctx.CommitAllAsync(a, repoOf(), "cmd: diff đủ loại").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: diff về sau").ConfigureAwait(false);
            await ctx.QsaveAsync(a).ConfigureAwait(false);
            string before = await DrawingFingerprintAsync(ctx, a).ConfigureAwait(false);
            var failures = new List<string>();

            // Chọn commit 2 trong CG_LOG, bấm "So với commit khác…": Từ là cha, Tới là commit 2.
            await CommandDriver.RunAsync(a, "_.CG_LOG ", "CG_LOG", null).ConfigureAwait(false);
            await UiThread.InvokeAsync(() =>
                UiAutomation.ListWithHeader(DocUiRegistry.Get(a).Log!.ViewForTest, "Nhánh").Items[1].Selected = true).ConfigureAwait(false);
            CommandRun run = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Diff: " }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Chọn hai commit để so", form =>
                {
                    var boxes = UiAutomation.All(form).OfType<ListBox>().OrderBy(x => x.Top).ToList();
                    string from = (string)boxes[0].SelectedItem, to = (string)boxes[1].SelectedItem;
                    r.Measurements["pickerDefault"] = from + " → " + to;
                    if (!from.StartsWith(c1.Substring(0, 8), StringComparison.Ordinal)) failures.Add("mặc định 'Từ' phải là commit cha, là " + from);
                    if (!to.StartsWith(c2.Substring(0, 8), StringComparison.Ordinal)) failures.Add("mặc định 'Tới' phải là commit đang chọn, là " + to);
                    if (!to.Contains(DateTime.Now.ToString("dd/MM/yyyy")) || !to.Contains(ctx.Author.Name)) failures.Add("mục phải có ngày và tác giả: " + to);
                    // Cùng một commit: báo và hộp vẫn mở.
                    boxes[0].SelectedIndex = boxes[1].SelectedIndex;
                    var labels = UiAutomation.LabelTexts(form);
                    UiAutomation.Click(form, "So sánh");
                    string error = UiAutomation.NewLabelText(labels, form);
                    r.Measurements["sameCommit"] = error;
                    if (form.DialogResult != DialogResult.None || !error.Contains("cùng một commit")) failures.Add("chọn cùng commit phải báo, báo: '" + error + "'");
                    UiAutomation.SelectListBoxItem(boxes[0], t => t == from);
                    Save(ctx, "commit-picker", bitmap => form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size)), form.Size);
                    UiAutomation.Click(form, "So sánh");
                }),
            }, uiTrigger: () => UiAutomation.Click(DocUiRegistry.Get(a).Log!.ViewForTest, "So với commit khác…")).ConfigureAwait(false);
            r.Measurements["diff"] = run.Tail(1);

            List<string[]> rows = await CommandScenarios.DiffRowsAsync(a).ConfigureAwait(false);
            r.Measurements["rows"] = new JArray(rows.Select(x => (object)string.Join(" | ", x)).ToArray());
            foreach (string expected in new[] { "Line từ " + House + " → " + Road, "Circle đã xóa", "layer " + Road + ": màu ACI 7 → ACI 9" })
            {
                if (!rows.Any(x => x[2] == expected)) failures.Add("danh sách thiếu dòng '" + expected + "'");
            }
            string kinds = string.Join(",", rows.Select(x => x[0]).OrderBy(k => k, StringComparer.Ordinal));
            if (kinds != string.Join(",", new[] { "Thêm", "Sửa", "Sửa", "Xóa", "Đổi layer", "Đổi thuộc tính layer" }.OrderBy(k => k, StringComparer.Ordinal)))
                failures.Add("danh sách phải có thêm, hai sửa, xóa, đổi layer, đổi thuộc tính layer; có " + kinds);

            string colors = await UiThread.InvokeAsync(() =>
            {
                var overlay = DocUiRegistry.Get(a).DiffOverlay;
                return overlay.CountForTest + ": " + string.Join(",", overlay.GhostAcisForTest.OrderBy(c => c));
            }).ConfigureAwait(false);
            r.Measurements["overlay"] = colors;
            if (colors != "7: 1,3,8,8,30,30,150") failures.Add("phải vẽ 7 hình màu ACI 1,3,8,8,30,30,150; vẽ " + colors);
            var legend = await UiThread.InvokeAsync(() => UiAutomation.LabelTexts(DocUiRegistry.Get(a).Diff!.ViewForTest)).ConfigureAwait(false);
            r.Measurements["legend"] = string.Join(" · ", legend);
            foreach (string text in new[] { "Thêm", "Sửa, bản cũ", "Sửa, bản mới", "Xóa", "Đổi layer" })
            {
                if (!legend.Contains(text)) failures.Add("chú thích màu thiếu '" + text + "'");
            }

            // Đang nhìn chỗ khác, bấm một lần vào dòng của object đã xóa: zoom tới chỗ cũ của nó.
            await CommandDriver.RunAsync(a, "_.ZOOM _W 8000,8000 8100,8100 ", "ZOOM", null).ConfigureAwait(false);
            Point3d centre = await UiThread.InvokeAsync(() =>
            {
                ListView list = UiAutomation.ListWithHeader(DocUiRegistry.Get(a).Diff!.ViewForTest, "Thay đổi");
                list.Items.Cast<ListViewItem>().Single(i => i.SubItems[1].Text == Presentation.OidShort(erased)).Selected = true;
                return (Point3d)AcApp.GetSystemVariable("VIEWCTR");
            }).ConfigureAwait(false);
            r.Measurements["centreOfErased"] = centre.X.ToString("F0") + "," + centre.Y.ToString("F0");
            if (Math.Abs(centre.X - 30) > 5 || Math.Abs(centre.Y - 15) > 5) failures.Add("bấm dòng object đã xóa không zoom tới nó, tâm " + centre);

            await CaptureDrawingAsync(a, ctx, "commit-diff-drawing", new Extents3d(new Point3d(-3, -2, 0), new Point3d(37, 22, 0))).ConfigureAwait(false);
            await UiThread.InvokeAsync(() => CapturePalette(ctx, DocUiRegistry.Get(a).Diff!.ViewForTest, "commit-diff-palette")).ConfigureAwait(false);

            await UiThread.InvokeAsync(() => UiAutomation.Click(DocUiRegistry.Get(a).Diff!.ViewForTest, "Đóng")).ConfigureAwait(false);
            await Task.Delay(300).ConfigureAwait(false);
            await CommandScenarios.RequireNoOverlayAsync(a, r, "overlayAfterClose", "đóng palette diff", failures).ConfigureAwait(false);
            string after = await DrawingFingerprintAsync(ctx, a).ConfigureAwait(false);
            r.Measurements["drawing"] = after;
            if (after != before) failures.Add("diff làm đổi bản vẽ: trước " + before + ", sau " + after);
            if (after.Contains(Dashes)) failures.Add("kịch bản dựng sai: kiểu nét " + Dashes + " vẫn còn trong bản vẽ");
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" || ", failures));
            await CommandScenarios.RequireCleanAsync(ctx, r, a, "AfterDiff").ConfigureAwait(false);
        }

        // ================================================================ resolve-other-drawing

        /// <summary>
        /// Palette của bản vẽ A được bấm khi bản vẽ B đang hiện: xem trước và Áp dụng phải đưa A ra trước, hình
        /// tạm của A gỡ được khi A hiện lại; A đã đóng thì bấm palette còn sót không ném lỗi, hình được giải phóng.
        /// </summary>
        internal static async Task OtherDrawingAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            var (a, _, _, _, repoOf) = await CommandScenarios.StartConflictedMergeAsync(ctx, r).ConfigureAwait(false);
            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            async Task ShowBAsync()
            {
                await ctx.ActivateAsync(b).ConfigureAwait(false);
                await Task.Delay(300).ConfigureAwait(false);
            }
            async Task ExpectPreviewAsync(ResolvePalette from, string when)
            {
                await UiThread.InvokeAsync(() =>
                {
                    List(from).SelectedIndices.Clear();
                    List(from).Items[0].Selected = true;
                }).ConfigureAwait(false);
                await Task.Delay(500).ConfigureAwait(false);
                var state = await UiThread.InvokeAsync(() =>
                    (AcApp.DocumentManager.MdiActiveDocument == a, DocUiRegistry.Get(a).ResolveOverlay.CountForTest)).ConfigureAwait(false);
                r.Measurements["preview, " + when] = (state.Item1 ? "A" : "B") + " đang hiện, " + state.Item2 + " hình";
                if (!state.Item1) failures.Add(when + ": hình xem trước của A vẽ khi B đang hiện");
                if (state.Item2 != 3) failures.Add(when + ": xem trước phải có 3 hình, có " + state.Item2);
            }
            async Task ExpectClearedAsync(string when)
            {
                await ctx.ActivateAsync(a).ConfigureAwait(false);
                await Task.Delay(500).ConfigureAwait(false);
                await CommandScenarios.RequireNoOverlayAsync(a, r, "cleared, " + when, when, failures).ConfigureAwait(false);
            }

            ResolvePalette palette = await CommandScenarios.OpenResolveByCommandAsync(a, "Còn 2 xung đột").ConfigureAwait(false);
            await ShowBAsync().ConfigureAwait(false);
            await ExpectPreviewAsync(palette, "bấm dòng").ConfigureAwait(false);

            // Lọc làm dòng đang xem biến mất: bỏ hình của A trong lúc B đang hiện.
            await ShowBAsync().ConfigureAwait(false);
            await SelectFilterAsync(palette, "Đã chọn").ConfigureAwait(false);
            await SelectFilterAsync(palette, "Tất cả").ConfigureAwait(false);
            await ExpectPreviewAsync(palette, "bấm lại dòng sau khi lọc").ConfigureAwait(false);
            await ShowBAsync().ConfigureAwait(false);
            await SelectFilterAsync(palette, "Đã chọn").ConfigureAwait(false);
            await ExpectClearedAsync("lọc ẩn dòng đang xem").ConfigureAwait(false);

            await SelectFilterAsync(palette, "Tất cả").ConfigureAwait(false);
            await ExpectPreviewAsync(palette, "trước khi áp dụng").ConfigureAwait(false);
            await ClickAsync(palette, "Giữ của tôi").ConfigureAwait(false);
            await ShowBAsync().ConfigureAwait(false);
            await ClickAsync(palette, "Áp dụng").ConfigureAwait(false);
            await Task.Delay(500).ConfigureAwait(false);
            if (!await UiThread.InvokeAsync(() => AcApp.DocumentManager.MdiActiveDocument == a).ConfigureAwait(false))
                failures.Add("Áp dụng không đưa bản vẽ của palette ra trước");
            int left = MergeSession.Load(repoOf())!.Conflicts.Count;
            if (left != 1) failures.Add("Áp dụng một dòng phải còn 1 xung đột, còn " + left);
            await ExpectClearedAsync("Áp dụng").ConfigureAwait(false);

            palette = (await UiThread.InvokeAsync(() => DocUiRegistry.Get(a).Resolve).ConfigureAwait(false))!;
            await ExpectPreviewAsync(palette, "sau khi mở lại").ConfigureAwait(false);
            await ShowBAsync().ConfigureAwait(false);
            await UiThread.InvokeAsync(() => palette.HideFrameForTest()).ConfigureAwait(false);
            await ExpectClearedAsync("đóng palette bằng X").ConfigureAwait(false);

            // Đóng A mà palette của nó còn trên màn hình.
            palette = await CommandScenarios.OpenResolveByCommandAsync(a, "Còn 1 xung đột").ConfigureAwait(false);
            await ExpectPreviewAsync(palette, "trước khi đóng bản vẽ").ConfigureAwait(false);
            var overlay = await UiThread.InvokeAsync(() => DocUiRegistry.Get(a).ResolveOverlay).ConfigureAwait(false);
            await ShowBAsync().ConfigureAwait(false);
            try
            {
                await UiThread.InvokeAsync(() =>
                {
                    a.CloseAndDiscard();
                    // Palette được bỏ ngay sau sự kiện đóng; người dùng có thể đã kịp bấm nó.
                    r.Measurements["paletteAfterClose"] = palette.ShownForTest ? "còn hiện, bấm thử" : "đã bỏ";
                    if (!palette.ShownForTest) return;
                    List(palette).SelectedIndices.Clear();
                    List(palette).Items[1].Selected = true;
                    UiAutomation.Click(palette.ViewForTest, "Áp dụng");
                }).ConfigureAwait(false);
            }
            catch (System.Exception ex)
            {
                failures.Add("bấm palette của bản vẽ đã đóng ném " + ex.GetType().Name + ": " + ex.Message);
            }
            ctx.Forget(a);
            await Task.Delay(500).ConfigureAwait(false);
            if (await UiThread.InvokeAsync(() => palette.ShownForTest).ConfigureAwait(false)) failures.Add("đóng bản vẽ mà palette của nó còn hiện");
            int kept = await UiThread.InvokeAsync(() => overlay.CountForTest).ConfigureAwait(false);
            r.Measurements["shapesKeptAfterClose"] = kept;
            if (kept != 0) failures.Add("đóng bản vẽ mà còn giữ " + kept + " hình tạm");
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" || ", failures));
        }

        // ================================================================ dựng sẵn

        private static Line L(double x1, double y1, double x2, double y2) => new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));

        private static async Task<Func<LocalRepo>> RepoOfAsync(Document doc)
        {
            string dir = CommandHelpers.RepoDirOf(await UiThread.InvokeAsync(() => doc.Name).ConfigureAwait(false));
            return () => LocalRepo.Open(dir);
        }

        private static async Task BranchAndSwitchAsync(Ctx ctx, Document doc, Func<LocalRepo> repoOf, SyncService service, string branch)
        {
            await ctx.OnUi(doc, () => AsyncRunner.AwaitLocal(service.BranchAsync(repoOf(), branch))).ConfigureAwait(false);
            await ctx.OnUi(doc, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repoOf(), new AcadWorkingTree(doc.Database), branch))).ConfigureAwait(false);
        }

        private static async Task MergeAsync(Ctx ctx, Document doc, Func<LocalRepo> repoOf, SyncService service, string branch, int expected)
        {
            PullResult merged = await ctx.OnUi(doc, () => AsyncRunner.AwaitLocal(
                service.MergeAsync(repoOf(), new AcadWorkingTree(doc.Database), branch, ctx.Author))).ConfigureAwait(false);
            int count = MergeSession.Load(repoOf())?.Conflicts.Count ?? 0;
            if (merged.Outcome != PullOutcome.Conflicts || count != expected)
                throw new ScenarioFailure("kịch bản dựng sai: phải có " + expected + " xung đột, có " + count + " (" + merged.Outcome + ")");
        }

        private static Task SetLayerAsync(Ctx ctx, Document doc, string handle, string layer) =>
            ctx.EditAsync(doc, handle, (e, tr) => e.LayerId = Ctx.EnsureLayer(e.Database, tr, layer));

        private static Task SetLayerColorAsync(Ctx ctx, Document doc, string layer, short aci) =>
            ctx.OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var record = (LayerTableRecord)tr.GetObject(Ctx.EnsureLayer(doc.Database, tr, layer), OpenMode.ForWrite);
                    record.Color = AcColor.FromColorIndex(AcColorMethod.ByAci, aci);
                    tr.Commit();
                }
                return true;
            });

        private static Task MoveAllAsync(Ctx ctx, Document doc, List<string> handles, Vector3d offset) =>
            ctx.OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (string handle in handles)
                        ((Entity)tr.GetObject(Ctx.IdOf(doc.Database, handle), OpenMode.ForWrite)).TransformBy(Matrix3d.Displacement(offset));
                    tr.Commit();
                }
                return true;
            });

        /// <summary>Thứ mà vẽ hình tạm không được đổi: cờ "đã sửa cơ sở dữ liệu", số entity, bảng layer, bảng kiểu nét.</summary>
        private static Task<string> DrawingFingerprintAsync(Ctx ctx, Document doc) =>
            ctx.OnUiRead(doc, () =>
            {
                var db = doc.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    int entities = ((BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead)).Cast<ObjectId>().Count();
                    string Names(ObjectId table) => string.Join(",", ((SymbolTable)tr.GetObject(table, OpenMode.ForRead)).Cast<ObjectId>()
                        .Select(id => ((SymbolTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name));
                    string text = "sửa=" + (Convert.ToInt32(AcApp.GetSystemVariable("DBMOD")) & 1) + " entity=" + entities
                        + " layer=" + Names(db.LayerTableId) + " nét=" + Names(db.LinetypeTableId);
                    tr.Commit();
                    return text;
                }
            });

        // ================================================================ thao tác trên bảng

        private static ListView List(ResolvePalette palette) => UiAutomation.ListWithHeader(palette.ViewForTest, "Xung đột");

        internal static Task<List<string[]>> RowsAsync(ResolvePalette palette) => UiThread.InvokeAsync(() => UiAutomation.Rows(List(palette)));

        private static int IndexOf(ResolvePalette palette, string oid)
        {
            int index = UiAutomation.Rows(List(palette)).FindIndex(x => x[EntityCell].EndsWith(Presentation.OidShort(oid), StringComparison.Ordinal));
            return index >= 0 ? index : throw new ScenarioFailure("bảng xung đột không có dòng của " + oid);
        }

        internal static Task HighlightAsync(ResolvePalette palette, string oid) =>
            UiThread.InvokeAsync(() =>
            {
                List(palette).SelectedIndices.Clear();
                List(palette).Items[IndexOf(palette, oid)].Selected = true;
            });

        /// <summary>`oid` rút gọn của các dòng đang bôi đen.</summary>
        private static Task<string> HighlightedAsync(ResolvePalette palette) =>
            UiThread.InvokeAsync(() => string.Join(",", List(palette).SelectedIndices.Cast<int>()
                .Select(i => List(palette).Items[i].SubItems[EntityCell].Text.Split(' ').Last())));

        /// <summary>Bấm chuột vào ô tick của dòng (gửi thông điệp chuột tới bảng, không đụng con trỏ thật).</summary>
        private static async Task TickAsync(ResolvePalette palette, string oid)
        {
            await UiThread.InvokeAsync(() =>
            {
                ListView list = List(palette);
                Rectangle row = list.GetItemRect(IndexOf(palette, oid));
                Point at = Enumerable.Range(row.Left, 40).Select(x => new Point(x, row.Top + row.Height / 2))
                    .Where(p => list.HitTest(p).Location == ListViewHitTestLocations.StateImage).DefaultIfEmpty(Point.Empty).First();
                if (at.IsEmpty) throw new ScenarioFailure("không thấy ô tick của dòng " + oid);
                var position = new IntPtr((at.Y << 16) | at.X);
                PostMessage(list.Handle, WmLeftDown, new IntPtr(1), position);
                PostMessage(list.Handle, WmLeftUp, IntPtr.Zero, position);
            }).ConfigureAwait(false);
            await Task.Delay(300).ConfigureAwait(false);
        }

        private static Task<int> TickedCountAsync(ResolvePalette palette) =>
            UiThread.InvokeAsync(() =>
            {
                ListView list = List(palette);
                return Enumerable.Range(0, list.Items.Count).Count(i => list.Items[i].StateImageIndex == 1);
            });

        internal static Task ClickAsync(ResolvePalette palette, string button) => UiThread.InvokeAsync(() => UiAutomation.Click(palette.ViewForTest, button));

        private static CheckBox TickAll(ResolvePalette palette) => UiAutomation.Find<CheckBox>(palette.ViewForTest, c => c.Text == "Chọn tất cả đang hiện");

        private static void ClickTickAll(ResolvePalette palette) => SendMessage(TickAll(palette).Handle, BmClick, IntPtr.Zero, IntPtr.Zero);

        private static Task ClickTickAllAsync(ResolvePalette palette) => UiThread.InvokeAsync(() => ClickTickAll(palette));

        private static ComboBox Combo(ResolvePalette palette, string item) =>
            UiAutomation.Find<ComboBox>(palette.ViewForTest, c => c.Items.Contains(item));

        private static void SelectFilter(ResolvePalette palette, string item) => Combo(palette, item).SelectedItem = item;

        private static Task SelectFilterAsync(ResolvePalette palette, string item) => UiThread.InvokeAsync(() => SelectFilter(palette, item));

        /// <summary>Ô "Chọn tất cả", dòng tổng, các nút đang bật.</summary>
        private static Task<string> StateAsync(ResolvePalette palette) =>
            UiThread.InvokeAsync(() =>
            {
                var on = new[] { ("Giữ của tôi", "ours"), ("Lấy của họ", "theirs"), ("Giữ cả hai", "both") }
                    .Where(b => UiAutomation.Find<Button>(palette.ViewForTest, x => x.Text == b.Item1).Enabled).Select(b => b.Item2);
                return TickAll(palette).CheckState + "; " + UiAutomation.LabelTexts(palette.ViewForTest).Single(t => t.StartsWith("Đã chọn ", StringComparison.Ordinal))
                    + "; nút: " + string.Join(", ", on);
            });

        /// <summary>Bảng so ba bản; ô in đậm có thêm "[đậm]".</summary>
        internal static Task<List<string[]>> CompareAsync(ResolvePalette palette) =>
            UiThread.InvokeAsync(() => UiAutomation.Find<DataGridView>(palette.ViewForTest).Rows.Cast<DataGridViewRow>()
                .Select(row => row.Cells.Cast<DataGridViewCell>()
                    .Select(c => c.Value + (c.InheritedStyle.Font.Bold ? " [đậm]" : string.Empty)).ToArray()).ToList());

        /// <summary>Chờ phần chi tiết đọc nền hiện hết: khi đó mọi dòng object có kiểu entity.</summary>
        internal static async Task WaitDetailsAsync(ResolvePalette palette)
        {
            var clock = Stopwatch.StartNew();
            while ((await RowsAsync(palette).ConfigureAwait(false)).Any(x => x[EntityCell].StartsWith("object ", StringComparison.Ordinal)))
            {
                if (clock.Elapsed.TotalSeconds > 60) throw new ScenarioFailure("quá 60 giây mà cột Chi tiết chưa đủ");
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        /// <summary>Thời gian của một thao tác, tính cả lúc bảng vẽ lại xong.</summary>
        private static Task<long> TimeAsync(ResolvePalette palette, Action action) =>
            UiThread.InvokeAsync(() =>
            {
                var clock = Stopwatch.StartNew();
                action();
                palette.ViewForTest.Refresh();
                return clock.ElapsedMilliseconds;
            });

        // ================================================================ ảnh chụp

        private static Task CapturePaletteAsync(Ctx ctx, Control view, string name) => UiThread.InvokeAsync(() => CapturePalette(ctx, view, name));

        private static void CapturePalette(Ctx ctx, Control view, string name) =>
            Save(ctx, name, bitmap => view.DrawToBitmap(bitmap, new Rectangle(Point.Empty, view.Size)), view.Size);

        /// <summary>
        /// Chỉ chụp cửa sổ của bản vẽ (`PrintWindow`), không chụp màn hình: màn hình có thể có việc riêng của
        /// người dùng máy. Cửa sổ AutoCAD quá nhỏ (phiên tự động) thì phóng to tạm ở phía sau mọi cửa sổ khác,
        /// không lấy focus, chụp xong trả lại cỡ cũ.
        /// </summary>
        internal static async Task CaptureDrawingAsync(Document doc, Ctx ctx, string name, Extents3d area)
        {
            IntPtr main = await UiThread.InvokeAsync(() => AcApp.MainWindow.Handle).ConfigureAwait(false);
            NativeRect frame = await UiThread.InvokeAsync(() =>
            {
                GetWindowRect(main, out NativeRect rect);
                return rect;
            }).ConfigureAwait(false);
            bool small = frame.Right - frame.Left < 600 || frame.Bottom - frame.Top < 400;
            if (small) await UiThread.InvokeAsync(() => SetWindowPos(main, HwndBottom, 0, 0, 1280, 860, NoActivate)).ConfigureAwait(false);
            await UiThread.InvokeAsync(() => doc.Window.WindowState = Autodesk.AutoCAD.Windows.Window.State.Maximized).ConfigureAwait(false);
            // Khung bản vẽ nhận cỡ mới xong thì zoom mới tính đúng tỉ lệ.
            await Task.Delay(1000).ConfigureAwait(false);
            await UiThread.InvokeAsync(() =>
            {
                // Lưới và biểu tượng UCS đè lên hình cần xem.
                AcApp.SetSystemVariable("GRIDMODE", 0);
                AcApp.SetSystemVariable("UCSICON", 0);
                CommandHelpers.ZoomToExtents(doc, area);
                doc.Editor.UpdateScreen();
            }).ConfigureAwait(false);
            try
            {
                await Task.Delay(1500).ConfigureAwait(false);
                await UiThread.InvokeAsync(() =>
                {
                    IntPtr hwnd = doc.Window.Handle;
                    GetClientRect(hwnd, out NativeRect rect);
                    CadGitLog.Info("SELFTEST screenshot " + name + ": " + rect.Right + "x" + rect.Bottom);
                    Save(ctx, name, bitmap =>
                    {
                        using (Graphics graphics = Graphics.FromImage(bitmap))
                        {
                            IntPtr hdc = graphics.GetHdc();
                            PrintWindow(hwnd, hdc, PrintClientOnly | PrintFullContent);
                            graphics.ReleaseHdc(hdc);
                        }
                    }, new Size(rect.Right, rect.Bottom));
                }).ConfigureAwait(false);
            }
            finally
            {
                if (small)
                {
                    await UiThread.InvokeAsync(() => SetWindowPos(main, HwndBottom, frame.Left, frame.Top,
                        frame.Right - frame.Left, frame.Bottom - frame.Top, NoActivate)).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Ảnh chỉ để người xem: không chụp được thì ghi log, không làm hỏng kịch bản.</summary>
        private static void Save(Ctx ctx, string name, Action<Bitmap> draw, Size size)
        {
            string path = Path.Combine(ctx.WorkDir, name + ".png");
            try
            {
                using (var bitmap = new Bitmap(size.Width, size.Height))
                {
                    draw(bitmap);
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch (System.Exception ex) when (ex is ArgumentException || ex is ExternalException)
            {
                CadGitLog.Warn("SELFTEST screenshot " + name + ": " + ex.Message);
            }
        }

        private const uint WmKeyDown = 0x0100;
        private const uint BmClick = 0x00F5;
        private const uint WmLeftDown = 0x0201;
        private const uint WmLeftUp = 0x0202;
        private const uint NoActivate = 0x0010;
        private static readonly IntPtr HwndBottom = new IntPtr(1);
        private const uint PrintClientOnly = 1;
        private const uint PrintFullContent = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    }
}
