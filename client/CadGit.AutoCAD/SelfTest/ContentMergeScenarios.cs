using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Mapping;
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
    /// Kịch bản của suite `multi`: `CG_PULL` gộp riêng hình dạng và thuộc tính (protocol §6.9, §6.10)
    /// cùng bảng `CG_RESOLVE` mới. Hai tài khoản; A pull, B là "họ". Kết quả đọc thẳng từ entity của bản vẽ
    /// (handle, oid, hình, màu, độ dày, layer) và từ dòng của bảng, không lấy từ kho.
    /// </summary>
    internal static class ContentMergeScenarios
    {
        private const string House = "Selftest-Nha";
        private const string Road = "Selftest-Duong";
        private const string AbortTitle = "cadgit - Hủy merge";

        private const int ByLayerColor = 256;
        private const int ByLayerWeight = (int)LineWeight.ByLayer;

        /// <summary>Thứ tự object trong kịch bản: đường, polyline, đường tròn (xung đột), đường không ai sửa.</summary>
        private const int ConflictIndex = 2;

        private const string BaseLine = "Line (0;0) (10;0)";
        private const string BasePolyline = "Polyline (0;10) (10;10) (10;14)";
        private const string BaseRoad = "Line (0;30) (30;30)";
        private const string TheirLine = "Line (0;0) (10;4)";
        private const string TheirPolyline = "Polyline (0;10) (10;10) (10;18)";
        private const string TheirCircle = "Circle (25;5) r5";
        private const string MyCircle = "Circle (29;5) r3";

        /// <summary>Hai bản vẽ sau khi A gõ `CG_PULL` và nhận đúng một xung đột.</summary>
        private sealed class Pulled
        {
            public Document A = null!;
            public Document B = null!;
            public string DirA = string.Empty;
            public string DirB = string.Empty;
            public string Remote = string.Empty;
            public string CommitA = string.Empty;
            public string CommitB = string.Empty;
            public List<string> HandlesA = new List<string>();
            public List<string> HandlesB = new List<string>();
            public List<string> Oids = new List<string>();

            /// <summary>Bản vẽ A ngay trước khi pull.</summary>
            public string DrawingBefore = string.Empty;
            public string TreeBefore = string.Empty;

            public LocalRepo RepoA() => LocalRepo.Open(DirA);
            public LocalRepo RepoB() => LocalRepo.Open(DirB);
        }

        // ================================================================ content-merge

        /// <summary>
        /// Giải xung đột duy nhất bằng "Lấy của họ": hình của họ, layer mới của mình; commit merge hai cha;
        /// `CG_STATUS` sạch; `CG_PUSH` được; B gõ `CG_PULL` và có cùng mã cây. Rồi một lần pull gộp sạch.
        /// </summary>
        internal static async Task ContentMergeAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Pulled p = await PullWithOneConflictAsync(ctx, r, ct).ConfigureAwait(false);
            ResolvePalette palette = await CommandScenarios.OpenResolveByCommandAsync(p.A, "Còn 1 xung đột").ConfigureAwait(false);
            await RequireOnlyConflictAsync(r, palette, p, "CG_RESOLVE").ConfigureAwait(false);
            string oid = p.Oids[ConflictIndex];
            await ResolveTableScenarios.HighlightAsync(palette, oid).ConfigureAwait(false);
            string[] layer = (await ResolveTableScenarios.CompareAsync(palette).ConfigureAwait(false)).Single(x => x[0] == "Layer");
            Expect("dòng Layer của bảng so ba bản", string.Join("|", layer), "Layer|" + House + "|" + Road + " [đậm]|" + House);
            await ResolveTableScenarios.ClickAsync(palette, "Lấy của họ").ConfigureAwait(false);
            string choice = (await ResolveTableScenarios.RowsAsync(palette).ConfigureAwait(false)).Single().Last();
            Expect("cột Lựa chọn", choice, "Lấy của họ");

            CommandRun finish = await CommandDriver.RunAsync(p.A, string.Empty, null, new[] { "Đã tạo commit merge" }, qsave: true,
                steps: new UiStep[]
                {
                    new DialogStep("cadgit - Lời nhắn merge", form =>
                    {
                        UiAutomation.Find<ComboBox>(form).Text = "selftest: gộp, lấy hình của họ";
                        UiAutomation.Click(form, "Tạo commit merge");
                    }),
                },
                uiTrigger: () => UiAutomation.Click(palette.ViewForTest, "Áp dụng")).ConfigureAwait(false);
            r.Measurements["finish"] = finish.Tail(2);

            string merged = Drawing(p.Oids, p.HandlesA, TheirCircle);
            string drawing = await DrawingAsync(ctx, p.A).ConfigureAwait(false);
            r.Measurements["drawingAfterResolve"] = drawing;
            Expect("bản vẽ A sau khi giải", drawing, merged);

            LocalRepo repo = p.RepoA();
            string merge = repo.Refs.ReadHead().Hash!;
            CommitBody body = repo.ReadCommit(merge);
            Expect("hai cha của commit merge", string.Join(",", body.Parents), p.CommitA + "," + p.CommitB);
            if (MergeSession.Load(repo) != null || repo.ReadMergeHead() != null) throw new ScenarioFailure("còn merge dở sau commit merge");
            await RequireNoOverlayAsync(r, p.A, "tạo commit merge").ConfigureAwait(false);
            await RequireCleanStatusAsync(ctx, r, p.A, "AfterMerge").ConfigureAwait(false);
            await CommandScenarios.PushByCommandAsync(ctx, r, p.A, p.Remote, merge, ct, "push").ConfigureAwait(false);

            // B gõ CG_PULL bằng tài khoản của mình; xong thì trả lại đăng nhập của A.
            CommandRun pull;
            await CommandScenarios.EnsureLoggedInAsync(ctx, r, ctx.TokenB, ctx.AuthorB).ConfigureAwait(false);
            try
            {
                pull = await CommandDriver.RunAsync(p.B, "_.CG_PULL ", "CG_PULL", new[] { "Đã cập nhật nhanh tới" }, qsave: true).ConfigureAwait(false);
            }
            finally
            {
                await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            }
            r.Measurements["pullB"] = pull.Tail(1);
            Expect("HEAD của B", p.RepoB().Refs.ReadHead().Hash, merge);
            drawing = await DrawingAsync(ctx, p.B).ConfigureAwait(false);
            r.Measurements["drawingB"] = drawing;
            Expect("bản vẽ B sau khi pull", drawing, Drawing(p.Oids, p.HandlesB, TheirCircle));
            await RequireCleanStatusAsync(ctx, r, p.B, "B").ConfigureAwait(false);

            string treeA = await TreeOfDrawingAsync(ctx, p.A, p.RepoA()).ConfigureAwait(false);
            string treeB = await TreeOfDrawingAsync(ctx, p.B, p.RepoB()).ConfigureAwait(false);
            r.Measurements["trees"] = "A " + treeA + ", B " + treeB + ", commit " + body.Tree;
            Expect("mã cây dựng từ bản vẽ A", treeA, body.Tree);
            Expect("mã cây dựng từ bản vẽ B", treeB, body.Tree);
            await PullCleanlyAsync(ctx, r, p, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Lượt hai, không còn xung đột nào: B đổi hình, A đổi màu cùng một đường. `CG_PULL` không được hỏi gì
        /// (hộp thoại ngoài kịch bản làm FAIL) và tự tạo commit merge.
        /// </summary>
        private static async Task PullCleanlyAsync(Ctx ctx, ScenarioResult r, Pulled p, CancellationToken ct)
        {
            await ctx.EditAsync(p.B, p.HandlesB[3], (e, tr) => ((Line)e).EndPoint = new Point3d(30, 34, 0)).ConfigureAwait(false);
            string theirs = await ctx.CommitAllAsync(p.B, p.RepoB(), "selftest: họ đổi hình", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(p.RepoB(), ct, ctx.TokenB).ConfigureAwait(false);
            await ctx.EditAsync(p.A, p.HandlesA[3], (e, tr) => e.ColorIndex = 2).ConfigureAwait(false);
            string mine = await ctx.CommitAllAsync(p.A, p.RepoA(), "selftest: mình đổi màu").ConfigureAwait(false);

            CommandRun pull = await CommandDriver.RunAsync(p.A, "_.CG_PULL ", "CG_PULL", new[] { "Đã gộp sạch" }, qsave: true).ConfigureAwait(false);
            r.Measurements["pullClean"] = pull.Tail(1);
            string drawing = await DrawingAsync(ctx, p.A).ConfigureAwait(false);
            r.Measurements["drawingAfterCleanPull"] = drawing;
            Expect("bản vẽ A sau lần pull gộp sạch", drawing, Drawing(p.Oids, p.HandlesA, TheirCircle, road: "Line (0;30) (30;34)", roadColor: 2));
            LocalRepo repo = p.RepoA();
            string merge = repo.Refs.ReadHead().Hash!;
            Expect("hai cha của commit gộp sạch", string.Join(",", repo.ReadCommit(merge).Parents), mine + "," + theirs);
            await RequireCleanStatusAsync(ctx, r, p.A, "AfterCleanPull").ConfigureAwait(false);
            await CommandScenarios.PushByCommandAsync(ctx, r, p.A, p.Remote, merge, ct, "pushClean").ConfigureAwait(false);
        }

        // ================================================================ content-merge-abort

        /// <summary>Cùng lần pull rồi "Hủy merge" trong bảng: phần đã tự gộp cũng phải trở về như trước khi pull.</summary>
        internal static async Task ContentMergeAbortAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Pulled p = await PullWithOneConflictAsync(ctx, r, ct).ConfigureAwait(false);
            ResolvePalette palette = await CommandScenarios.OpenResolveByCommandAsync(p.A, "Còn 1 xung đột").ConfigureAwait(false);
            await RequireOnlyConflictAsync(r, palette, p, "CG_RESOLVE").ConfigureAwait(false);
            var confirm = new MessageBoxStep(AbortTitle, true);
            CommandRun abort = await CommandDriver.RunAsync(p.A, string.Empty, null, new[] { "Đã hủy merge" }, qsave: true,
                steps: new UiStep[] { confirm },
                uiTrigger: () => UiAutomation.Click(palette.ViewForTest, "Hủy merge")).ConfigureAwait(false);
            r.Measurements["abort"] = abort.Tail(1);

            string drawing = await DrawingAsync(ctx, p.A).ConfigureAwait(false);
            r.Measurements["drawingAfterAbort"] = drawing;
            Expect("bản vẽ A sau khi hủy merge", drawing, p.DrawingBefore);
            Expect("mã cây dựng từ bản vẽ sau khi hủy", await TreeOfDrawingAsync(ctx, p.A, p.RepoA()).ConfigureAwait(false), p.TreeBefore);
            LocalRepo repo = p.RepoA();
            Expect("HEAD sau khi hủy", repo.Refs.ReadHead().Hash, p.CommitA);
            Expect("điểm đồng bộ của bản vẽ sau khi hủy",
                await ctx.OnUi(p.A, () => new AcadWorkingTree(p.A.Database).ReadSyncCommit()).ConfigureAwait(false), p.CommitA);
            if (MergeSession.Load(repo) != null || repo.ReadMergeHead() != null || repo.ReadMergeProgress() != null)
                throw new ScenarioFailure("hủy merge xong mà kho còn trạng thái merge");
            if (await UiThread.InvokeAsync(() => palette.ShownForTest).ConfigureAwait(false))
                throw new ScenarioFailure("hủy merge xong mà bảng xung đột vẫn hiện");
            await RequireNoOverlayAsync(r, p.A, "hủy merge").ConfigureAwait(false);
            await RequireCleanStatusAsync(ctx, r, p.A, "AfterAbort").ConfigureAwait(false);
        }

        // ================================================================ dựng chung

        /// <summary>
        /// B đổi hình của ba object rồi push. A đổi màu object 0, đổi độ dày và layer object 1, dời và đổi layer
        /// object 2, commit, gõ `CG_PULL` và chọn Có. Kiểm: hộp hỏi nói 1 xung đột, bảng mở sẵn có đúng một dòng,
        /// object 0 và 1 mang cả hai thay đổi trên cùng entity, object 2 còn bản của A.
        /// </summary>
        private static async Task<Pulled> PullWithOneConflictAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            // Lệnh thật dùng token đã lưu của máy chủ này, không dùng token của `Ctx`.
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            var s = await MultiDocScenarios.SetupSharedAsync(ctx, ct, new[]
            {
                MultiDocScenarios.Part(House, (db, tr) =>
                {
                    var poly = new Polyline();
                    poly.AddVertexAt(0, new Point2d(0, 10), 0, 0, 0);
                    poly.AddVertexAt(1, new Point2d(10, 10), 0, 0, 0);
                    poly.AddVertexAt(2, new Point2d(10, 14), 0, 0, 0);
                    return new Entity[]
                    {
                        new Line(new Point3d(0, 0, 0), new Point3d(10, 0, 0)), poly, new Circle(new Point3d(25, 5, 0), Vector3d.ZAxis, 3.0),
                    };
                }),
                MultiDocScenarios.Part(Road, (db, tr) => new Entity[] { new Line(new Point3d(0, 30, 0), new Point3d(30, 30, 0)) }),
            }).ConfigureAwait(false);
            var p = new Pulled { A = s.A, B = s.B, DirA = s.RepoA.RepoDir, DirB = s.RepoB.RepoDir, Remote = s.Remote, HandlesA = s.HandlesA };
            foreach (string handle in p.HandlesA)
            {
                p.Oids.Add((await ctx.ReadOidAsync(p.A, handle).ConfigureAwait(false))!);
                p.HandlesB.Add(await ctx.SameObjectAsync(p.A, handle, p.B).ConfigureAwait(false));
            }

            await ctx.EditAsync(p.B, p.HandlesB[0], (e, tr) => ((Line)e).EndPoint = new Point3d(10, 4, 0)).ConfigureAwait(false);
            await ctx.EditAsync(p.B, p.HandlesB[1], (e, tr) => ((Polyline)e).SetPointAt(2, new Point2d(10, 18))).ConfigureAwait(false);
            await ctx.EditAsync(p.B, p.HandlesB[ConflictIndex], (e, tr) => ((Circle)e).Radius = 5.0).ConfigureAwait(false);
            p.CommitB = await ctx.CommitAllAsync(p.B, p.RepoB(), "selftest: họ đổi hình ba object", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(p.RepoB(), ct, ctx.TokenB).ConfigureAwait(false);

            await ctx.EditAsync(p.A, p.HandlesA[0], (e, tr) => e.ColorIndex = 1).ConfigureAwait(false);
            await ctx.EditAsync(p.A, p.HandlesA[1], (e, tr) =>
            {
                e.LineWeight = LineWeight.LineWeight030;
                e.LayerId = Ctx.EnsureLayer(e.Database, tr, Road);
            }).ConfigureAwait(false);
            await ctx.EditAsync(p.A, p.HandlesA[ConflictIndex], (e, tr) =>
            {
                ((Circle)e).Center = new Point3d(29, 5, 0);
                e.LayerId = Ctx.EnsureLayer(e.Database, tr, Road);
            }).ConfigureAwait(false);
            p.CommitA = await ctx.CommitAllAsync(p.A, p.RepoA(), "selftest: mình đổi thuộc tính, dời một object").ConfigureAwait(false);
            await CommandScenarios.RequireCleanAsync(ctx, r, p.A, "BeforePull").ConfigureAwait(false);
            p.DrawingBefore = await DrawingAsync(ctx, p.A).ConfigureAwait(false);
            p.TreeBefore = p.RepoA().ReadCommit(p.CommitA).Tree;
            r.Measurements["drawingBeforePull"] = p.DrawingBefore;
            Expect("kịch bản dựng sai: bản vẽ A trước khi pull", p.DrawingBefore, Drawing(p.Oids, p.HandlesA, MyCircle, BaseLine, BasePolyline));

            var ask = new MessageBoxStep("cadgit - CG_PULL", true);
            CommandRun pull = await CommandDriver.RunAsync(p.A, "_.CG_PULL ", "CG_PULL", new[] { "Còn 1 xung đột" }, qsave: true,
                steps: new UiStep[] { ask }).ConfigureAwait(false);
            r.Measurements["pullAsk"] = ask.Text;
            r.Measurements["pull"] = pull.Tail(2);
            if (!ask.Text.Contains("Pull sẽ tạo 1 xung đột")) throw new ScenarioFailure("hộp hỏi của CG_PULL phải nói 1 xung đột, nói: " + ask.Text);

            string drawing = await DrawingAsync(ctx, p.A).ConfigureAwait(false);
            r.Measurements["drawingAfterPull"] = drawing;
            Expect("bản vẽ A sau khi pull", drawing, Drawing(p.Oids, p.HandlesA, MyCircle));
            Expect("HEAD trong lúc merge dở", p.RepoA().Refs.ReadHead().Hash, p.CommitA);
            ResolvePalette? opened = await UiThread.InvokeAsync(() => DocUiRegistry.Get(p.A).Resolve).ConfigureAwait(false);
            if (opened == null || !await UiThread.InvokeAsync(() => opened.ShownForTest).ConfigureAwait(false))
                throw new ScenarioFailure("CG_PULL có xung đột mà không mở bảng CG_RESOLVE");
            await RequireOnlyConflictAsync(r, opened, p, "CG_PULL").ConfigureAwait(false);
            return p;
        }

        /// <summary>Bảng có đúng một dòng, của object cả hai cùng đổi hình, chi tiết nêu cả layer chỉ mình đổi.</summary>
        private static async Task RequireOnlyConflictAsync(ScenarioResult r, ResolvePalette palette, Pulled p, string openedBy)
        {
            await ResolveTableScenarios.WaitDetailsAsync(palette).ConfigureAwait(false);
            List<string[]> rows = await ResolveTableScenarios.RowsAsync(palette).ConfigureAwait(false);
            r.Measurements["rows" + openedBy] = new JArray(rows.Select(x => (object)string.Join("|", x)).ToArray());
            Expect("các dòng của bảng mở bởi " + openedBy, string.Join(" / ", rows.Select(x => string.Join("|", x))),
                "Sửa–sửa|Circle " + StatusPresentation.OidShort(p.Oids[ConflictIndex]) + "|" + Road + " / " + House + "|hình dạng, layer|(chưa chọn)");
        }

        private static void Expect(string what, string? actual, string expected)
        {
            if (actual != expected) throw new ScenarioFailure(what + " phải là '" + expected + "', được '" + actual + "'");
        }

        /// <summary>`CG_STATUS` thật: dòng lệnh và bảng trạng thái đều không có mục nào.</summary>
        private static async Task RequireCleanStatusAsync(Ctx ctx, ScenarioResult r, Document doc, string label)
        {
            await CommandScenarios.RequireStatusPaletteMatchesAsync(ctx, r, doc, "Command" + label, 0).ConfigureAwait(false);
            await CommandScenarios.RequireCleanAsync(ctx, r, doc, label).ConfigureAwait(false);
        }

        private static async Task RequireNoOverlayAsync(ScenarioResult r, Document doc, string when)
        {
            var failures = new List<string>();
            await CommandScenarios.RequireNoOverlayAsync(doc, r, "overlay", when, failures).ConfigureAwait(false);
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        // ================================================================ đọc bản vẽ

        /// <summary>
        /// Bản vẽ mong đợi: object 0 giữ màu của A, object 1 giữ độ dày và layer của A, object 2 ở layer mới của A.
        /// Hình của object 0 và 1 mặc định là của B.
        /// </summary>
        private static string Drawing(List<string> oids, List<string> handles, string circle,
            string line = TheirLine, string polyline = TheirPolyline, string road = BaseRoad, int roadColor = ByLayerColor) =>
            Join(new[]
            {
                Row(handles[0], oids[0], line, 1, ByLayerWeight, House),
                Row(handles[1], oids[1], polyline, ByLayerColor, (int)LineWeight.LineWeight030, Road),
                Row(handles[ConflictIndex], oids[ConflictIndex], circle, ByLayerColor, ByLayerWeight, Road),
                Row(handles[3], oids[3], road, roadColor, ByLayerWeight, Road),
            });

        private static string Row(string handle, string? oid, string shape, int color, int weight, string layer) =>
            handle + " " + StatusPresentation.OidShort(oid) + " " + shape + " màu=" + color + " dày=" + weight + " layer=" + layer;

        private static string Join(IEnumerable<string> rows) => string.Join("; ", rows.OrderBy(x => x, StringComparer.Ordinal));

        /// <summary>Mọi entity của model space, đọc thẳng từ AutoCAD: thừa hay thiếu một entity cũng lộ ra.</summary>
        private static Task<string> DrawingAsync(Ctx ctx, Document doc) =>
            ctx.OnUiRead(doc, () =>
            {
                var rows = new List<string>();
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                    foreach (ObjectId id in model)
                    {
                        var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
                        rows.Add(Row(entity.Handle.ToString(), OidXData.ReadOid(entity, tr), ShapeOf(entity),
                            entity.ColorIndex, (int)entity.LineWeight, entity.Layer));
                    }
                    tr.Commit();
                }
                return Join(rows);
            });

        private static string ShapeOf(Entity entity)
        {
            switch (entity)
            {
                case Line line:
                    return "Line " + At(line.StartPoint) + " " + At(line.EndPoint);
                case Polyline poly:
                    return "Polyline " + string.Join(" ", Enumerable.Range(0, poly.NumberOfVertices).Select(i => At(poly.GetPoint3dAt(i))));
                case Circle circle:
                    return "Circle " + At(circle.Center) + " r" + Num(circle.Radius);
                default:
                    return entity.GetType().Name;
            }
        }

        private static string At(Point3d p) => "(" + Num(p.X) + ";" + Num(p.Y) + ")";

        private static string Num(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

        /// <summary>Mã cây dựng lại từ entity và layer đang có trong bản vẽ, để so với cây của commit.</summary>
        private static Task<string> TreeOfDrawingAsync(Ctx ctx, Document doc, LocalRepo repo) =>
            ctx.OnUi(doc, () =>
            {
                var tree = new AcadWorkingTree(doc.Database);
                var layers = new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance);
                foreach (var pair in tree.ListLayers())
                {
                    if (repo.Config.TrackedLayers.Contains(pair.Key)) layers[pair.Key] = pair.Value;
                }
                var objects = new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance);
                foreach (WtEntity entity in tree.ListEntities(repo.Config.TrackedLayers))
                {
                    if (entity.Oid == null) throw new ScenarioFailure("entity " + entity.Handle + " không có oid");
                    objects[entity.Oid] = new SnapshotObject(entity.LayerKey, EntityConverter.ToBlob(entity.ToWorkingTreeObject()).Hash);
                }
                return TreeBuilder.BuildTree(new Snapshot(layers, objects)).Root;
            });
    }
}
