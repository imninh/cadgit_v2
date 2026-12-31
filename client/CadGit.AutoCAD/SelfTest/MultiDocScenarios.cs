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
using CadGit.AutoCAD.Ui;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Suite `multi`: kịch bản đồng bộ giữa hai bản vẽ và hai tài
    /// khoản trong cùng một phiên AutoCAD. Vai A (bản vẽ `&lt;id&gt;-a.dwg`) dùng
    /// token của `tham-do`, vai B (`&lt;id&gt;-b.dwg`) dùng token của `thiet-ke`.
    /// Mọi thao tác "làm" đi qua đúng hàm lệnh thật gọi; hộp thoại hỏi người
    /// dùng được thay bằng lựa chọn truyền sẵn (xung đột: giữ của tôi; lệch
    /// điểm đồng bộ: `SyncGuard.AnswerOverride`; cảnh báo layer: tiếp tục).
    /// </summary>
    internal static class MultiDocScenarios
    {
        private const int DefaultTimeoutSeconds = 300;

        private sealed class Definition
        {
            public Definition(string id, string checklist, Func<Ctx, ScenarioResult, CancellationToken, Task> body, int timeoutSeconds = DefaultTimeoutSeconds)
            {
                Id = id;
                Checklist = checklist;
                Body = body;
                TimeoutSeconds = timeoutSeconds;
            }

            public string Id { get; }
            public string Checklist { get; }
            public Func<Ctx, ScenarioResult, CancellationToken, Task> Body { get; }
            public int TimeoutSeconds { get; }
        }

        private static readonly Definition[] Definitions =
        {
            new Definition("reopen-clean", "Mở lại sạch", ReopenCleanAsync),
            new Definition("undo-revert", "UNDO sau revert", UndoRevertAsync),
            new Definition("pull-in-place", "Pull sửa tại chỗ", PullInPlaceAsync),
            new Definition("pline2d-width-pull", "Pull giữ bề rộng", Pline2dWidthPullAsync),
            new Definition("pline-vertex-count-pull", "Pull đổi số đỉnh", PlineVertexCountPullAsync),
            new Definition("pull-missing-style", "Pull thiếu style", PullMissingStyleAsync),
            new Definition("fetch-only", "CG_FETCH", FetchOnlyAsync),
            new Definition("two-accounts-flow", "Hai tài khoản", TwoAccountsFlowAsync),
            new Definition("sync-mismatch-reopen", "Lệch, mở lại", SyncMismatchReopenAsync),
            new Definition("sync-mismatch-undo", "Lệch do UNDO", SyncMismatchUndoAsync),
            new Definition("push-denied", "Push bị từ chối", PushDeniedAsync),
            new Definition("branch-switch", "Đổi nhánh", BranchSwitchAsync),
            new Definition("branch-merge", "Gộp nhánh", BranchMergeAsync),
            new Definition("blame-untrack-cleanup", "Blame, untrack, cleanup", BlameUntrackCleanupAsync),
            new Definition("layer-summary", "Tóm tắt layer", LayerSummaryAsync),
            new Definition("foreign-layer", "Layer đội khác", ForeignLayerAsync),
            new Definition("impact-count", "Cảnh báo ảnh hưởng", ImpactCountAsync),
            // Thời hạn dài để lượt chạy với Core cũ vẫn đo được số giây.
            new Definition("large-merge", "Merge lớn", LargeMergeAsync, 900),
            new Definition("other-window", "Cửa sổ khác", RightDocumentScenarios.OtherWindowAsync),
            new Definition("closed-window", "Đóng cửa sổ", RightDocumentScenarios.ClosedWindowAsync),
            new Definition("content-merge", "Gộp hình, thuộc tính", ContentMergeScenarios.ContentMergeAsync),
            new Definition("content-merge-abort", "Hủy gộp nội dung", ContentMergeScenarios.ContentMergeAbortAsync),
            new Definition("block-pull", "Pull khối", BlockScenarios.PullAsync),
        };

        internal static IEnumerable<string> Ids => Definitions.Select(d => d.Id);

        // Câu trả lời truyền sẵn cho "Áp lại HEAD" và các lần plugin phát hiện lệch.
        private static readonly object Gate = new object();
        private static readonly List<string> Mismatches = new List<string>();
        private static bool _reapply;

        private static void ResetMismatches(bool reapply)
        {
            lock (Gate)
            {
                Mismatches.Clear();
                _reapply = reapply;
            }
        }

        private static List<string> MismatchesSoFar()
        {
            lock (Gate) return new List<string>(Mismatches);
        }

        internal static async Task RunAsync(Document hostDoc, SelfTestConfig cfg)
        {
            var steps = new List<StepResult>();
            var scenarios = new List<ScenarioResult>();
            DateTimeOffset started = DateTimeOffset.Now;
            CommitAuthor author = new CommitAuthor(0, string.Empty);
            CommitAuthor authorB = new CommitAuthor(0, string.Empty);

            bool ok = await SelfTestRunner.StepAsync(steps, "drawing", cfg,
                ct => SelfTestCommand.EnsureExpectedDrawingOpenAsync(hostDoc, cfg.DwgPath)).ConfigureAwait(false);
            if (ok)
                ok = await SelfTestCommand.ConfigAndLoginAsync(steps, cfg, a => author = a).ConfigureAwait(false);
            if (ok)
            {
                ok = await SelfTestRunner.StepAsync(steps, "login-b", cfg, async ct =>
                {
                    using (var client = new CadGitClient(cfg.ServerUrl, cfg.TokenB))
                    {
                        var me = await client.GetMeAsync(ct).ConfigureAwait(false);
                        authorB = new CommitAuthor(me.Id, me.Login);
                    }
                    if (authorB.Id == author.Id)
                        throw new InvalidOperationException("hai token cùng một tài khoản " + author.Name);
                }).ConfigureAwait(false);
            }

            SyncGuard.AnswerOverride = (doc, when) =>
            {
                string name = string.Empty;
                try { name = Path.GetFileName(doc.Name); } catch (System.Exception) { }
                lock (Gate)
                {
                    Mismatches.Add(name + " (" + when + ")");
                    CadGitLog.Info("SELFTEST sync mismatch " + name + " (" + when + "), reapply=" + _reapply);
                    return _reapply;
                }
            };
            try
            {
                if (ok)
                {
                    foreach (Definition def in Definitions.Where(d => cfg.Runs(d.Id)))
                    {
                        var current = def;
                        ResetMismatches(false);
                        ScenarioResult result = await SelfTestRunner.ScenarioAsync(
                            current.Id, current.Checklist, current.TimeoutSeconds,
                            async (r, ct) =>
                            {
                                var ctx = new Ctx(cfg, current.Id, author, authorB);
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
            }
            finally
            {
                SyncGuard.AnswerOverride = null;
            }

            bool all = ok && scenarios.Count == Definitions.Count(d => cfg.Runs(d.Id)) && scenarios.All(s => s.Ok);
            if (!SelfTestRunner.AddDiagnostics(steps)) all = false;
            SelfTestRunner.WriteResult(cfg, steps, scenarios, all, started);
        }

        // ================================================================ dựng chung

        /// <summary>Hai bản vẽ cùng một kho dùng một lần: A init + commit + push, B clone bằng token B.</summary>
        internal sealed class Shared
        {
            public Document A = null!;
            public LocalRepo RepoA = null!;
            public Document B = null!;
            public LocalRepo RepoB = null!;
            public string Remote = string.Empty;
            public List<string> HandlesA = new List<string>();
        }

        internal static async Task<Shared> SetupSharedAsync(Ctx ctx, CancellationToken ct,
            IReadOnlyList<(string Layer, Func<Database, Transaction, IEnumerable<Entity>> Make)> content)
        {
            var s = new Shared { Remote = ctx.RequireRemote() };
            s.A = await ctx.OpenAsync("a").ConfigureAwait(false);
            foreach (var part in content)
                s.HandlesA.AddRange(await ctx.AddEntitiesAsync(s.A, part.Layer, part.Make).ConfigureAwait(false));
            s.RepoA = await ctx.InitAsync(s.A, content.Select(p => p.Layer).Distinct(), s.Remote).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.A, s.RepoA, "selftest: " + "base").ConfigureAwait(false);
            await ctx.PushAsync(s.RepoA, ct).ConfigureAwait(false);
            s.B = await ctx.OpenAsync("b").ConfigureAwait(false);
            s.RepoB = await ctx.CloneAsync(s.B, s.Remote, ct, ctx.TokenB).ConfigureAwait(false);
            StatusResult statusB = await ctx.StatusAsync(s.B, s.RepoB).ConfigureAwait(false);
            if (statusB.Items.Count != 0)
                throw new ScenarioFailure("bản clone của B phải sạch ngay sau clone, được " + Ctx.Describe(statusB));
            return s;
        }

        internal static (string, Func<Database, Transaction, IEnumerable<Entity>>) Part(string layer, Func<Database, Transaction, IEnumerable<Entity>> make) =>
            (layer, make);

        /// <summary>Pull đầy đủ như `CG_PULL` với câu trả lời "Có" ở hộp hỏi xung đột.</summary>
        private static async Task<(PullCommand.PullPreview Preview, PullResult Result)> PullAsync(
            Ctx ctx, Document doc, LocalRepo repo, CancellationToken ct, string token, CommitAuthor author)
        {
            PullCommand.PullPreview preview = await ctx.PreviewPullAsync(repo, ct, token).ConfigureAwait(false);
            PullResult result = await ctx.ApplyPullAsync(doc, repo, author).ConfigureAwait(false);
            return (preview, result);
        }

        private static async Task RequireCleanAsync(Ctx ctx, ScenarioResult r, Document doc, LocalRepo repo, string label)
        {
            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            r.Measurements["status" + label] = Ctx.Describe(status);
            if (status.Items.Count != 0)
            {
                r.Measurements["dirty" + label] = await ctx.DirtyDetailsAsync(doc, repo, status).ConfigureAwait(false);
                throw new ScenarioFailure("status " + label + " phải sạch, được " + Ctx.Describe(status));
            }
        }

        private static Line L(double x1, double y1, double x2, double y2) =>
            new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));

        // ================================================================ kịch bản

        private static async Task ReopenCleanAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            int created = (await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[]
            {
                L(0, 0, 10, 5),
                new Circle(new Point3d(20, 0, 0), Vector3d.ZAxis, 4.0),
                new Arc(new Point3d(30, 0, 0), 5.0, 0.25, 2.5),
                OldStylePolyline(0.0),
                Poly3d(),
                LwPoly(),
                LeftText(db, "Mở lại"),
            }).ConfigureAwait(false)).Count;
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: reopen-clean").ConfigureAwait(false);
            await RequireCleanAsync(ctx, r, a, repo, "BeforeSave").ConfigureAwait(false);
            await ctx.QsaveAsync(a).ConfigureAwait(false);
            string path = await ctx.CloseDiscardAsync(a).ConfigureAwait(false);

            Document reopened = await ctx.OpenPathAsync(path).ConfigureAwait(false);
            LocalRepo repo2 = LocalRepo.Open(CommandHelpers.RepoDirOf(path));
            r.Measurements["created"] = created;
            await RequireCleanAsync(ctx, r, reopened, repo2, "AfterReopen").ConfigureAwait(false);
            var mismatches = MismatchesSoFar();
            r.Measurements["syncMismatches"] = new JArray(mismatches.Cast<object>().ToArray());
            if (mismatches.Count != 0)
                throw new ScenarioFailure("mở lại bản vẽ đã lưu mà plugin báo lệch điểm đồng bộ: " + string.Join("; ", mismatches));
        }

        private static async Task UndoRevertAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            string handle = (await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[]
            {
                new Circle(new Point3d(5, 5, 0), Vector3d.ZAxis, 2.5),
            }).ConfigureAwait(false))[0];
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: undo-revert").ConfigureAwait(false);
            // Như mọi lệnh CG_* (RequireRepo): đăng ký nghe U/UNDO cho bản vẽ này.
            await ctx.OnUi(a, () => { SyncGuard.Ensure(a); return true; }).ConfigureAwait(false);

            // Sửa và revert, mỗi việc trong một lệnh AutoCAD thật (CGT_RUN) nên
            // có nhóm UNDO riêng như MOVE và CG_REVERT người dùng gõ.
            await ctx.RunAsCommandAsync(a, () =>
            {
                using (var tr = a.Database.TransactionManager.StartTransaction())
                {
                    ((Entity)tr.GetObject(Ctx.IdOf(a.Database, handle), OpenMode.ForWrite))
                        .TransformBy(Matrix3d.Displacement(new Vector3d(3, -2, 0)));
                    tr.Commit();
                }
                return true;
            }).ConfigureAwait(false);
            // Mọi lần đọc từ đây tới U dùng khóa đọc: khóa ghi mở thêm nhóm UNDO
            // và U sẽ hoàn tác nhóm rỗng đó thay cho lệnh revert.
            string modifiedJson = await ctx.EntityJsonReadAsync(a, repo, handle).ConfigureAwait(false);
            StatusResult modified = await ctx.StatusReadAsync(a, repo).ConfigureAwait(false);
            if (modified.Items.Count != 1 || modified.Items[0].Kind != StatusKind.Modified)
                throw new ScenarioFailure("sau khi sửa phải đúng 1 modified, được " + Ctx.Describe(modified));
            var ids = modified.Items.Select(i => i.Id).ToList();
            await ctx.RunAsCommandAsync(a, () => { RevertCommand.RevertIds(a, repo, ids); return true; }).ConfigureAwait(false);
            StatusResult afterRevert = await ctx.StatusReadAsync(a, repo).ConfigureAwait(false);
            r.Measurements["statusAfterRevert"] = Ctx.Describe(afterRevert);
            if (afterRevert.Items.Count != 0)
                throw new ScenarioFailure("status AfterRevert phải sạch, được " + Ctx.Describe(afterRevert));

            await ctx.SendCommandAsync(a, "U").ConfigureAwait(false);
            StatusResult afterUndo = await ctx.StatusReadAsync(a, repo).ConfigureAwait(false);
            string jsonNow = await ctx.EntityJsonReadAsync(a, repo, handle).ConfigureAwait(false);
            var mismatches = MismatchesSoFar();
            r.Measurements["statusAfterUndo"] = Ctx.Describe(afterUndo);
            r.Measurements["entityBackToModified"] = jsonNow == modifiedJson;
            r.Measurements["syncMismatches"] = new JArray(mismatches.Cast<object>().ToArray());
            if (jsonNow != modifiedJson)
            {
                r.Measurements["jsonModified"] = modifiedJson;
                r.Measurements["jsonAfterUndo"] = jsonNow;
                // Chẩn đoán: thêm một lần U nữa xem bản đã sửa có quay lại không.
                await ctx.SendCommandAsync(a, "U").ConfigureAwait(false);
                r.Measurements["jsonAfterSecondUndo"] = await ctx.EntityJsonReadAsync(a, repo, handle).ConfigureAwait(false);
                throw new ScenarioFailure("U sau revert không đưa entity về trạng thái đã sửa");
            }
            if (afterUndo.Items.Count != 1 || afterUndo.Items[0].Kind != StatusKind.Modified)
                throw new ScenarioFailure("status sau U phải đúng 1 modified, được " + Ctx.Describe(afterUndo));
            if (mismatches.Count != 0)
                throw new ScenarioFailure("U sau revert làm plugin báo lệch điểm đồng bộ: " + string.Join("; ", mismatches));
        }

        private static async Task PullInPlaceAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("SELFTEST", (db, tr) => new Entity[] { new DBPoint(new Point3d(3, 7, 0)), LeftText(db, "Trước khi sửa") }),
            }).ConfigureAwait(false);
            string pointA = s.HandlesA[0], textA = s.HandlesA[1];
            string pointB = await ctx.SameObjectAsync(s.A, pointA, s.B).ConfigureAwait(false);
            string textB = await ctx.SameObjectAsync(s.A, textA, s.B).ConfigureAwait(false);

            await ctx.MoveAsync(s.B, pointB, new Vector3d(5, 2, 0)).ConfigureAwait(false);
            await ctx.EditAsync(s.B, textB, (e, tr) => ((DBText)e).TextString = "Sau khi sửa").ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B dời điểm, sửa chữ", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);

            var (_, result) = await PullAsync(ctx, s.A, s.RepoA, ct, ctx.Token, ctx.Author).ConfigureAwait(false);
            r.Measurements["outcome"] = result.Outcome.ToString();
            Point3d posA = await ctx.ReadAsync(s.A, pointA, (e, tr) => ((DBPoint)e).Position).ConfigureAwait(false);
            string contentA = await ctx.ReadAsync(s.A, textA, (e, tr) => ((DBText)e).TextString).ConfigureAwait(false);
            string? pointNow = await ctx.FindHandleByOidAsync(s.A, (await ctx.ReadOidAsync(s.A, pointA).ConfigureAwait(false))!).ConfigureAwait(false);
            string? textNow = await ctx.FindHandleByOidAsync(s.A, (await ctx.ReadOidAsync(s.A, textA).ConfigureAwait(false))!).ConfigureAwait(false);
            r.Measurements["pointA"] = P(posA);
            r.Measurements["textA"] = contentA;
            r.Measurements["handles"] = pointA + "," + textA + " -> " + (pointNow ?? "?") + "," + (textNow ?? "?");
            if (result.Outcome != PullOutcome.FastForward)
                throw new ScenarioFailure("pull phải fast-forward, được " + result.Outcome);
            if (posA.DistanceTo(new Point3d(8, 9, 0)) > 1e-6)
                throw new ScenarioFailure("điểm ở A chưa dời theo B: " + P(posA));
            if (contentA != "Sau khi sửa")
                throw new ScenarioFailure("nội dung chữ ở A chưa đổi theo B: '" + contentA + "'");
            if (pointNow != pointA || textNow != textA)
                throw new ScenarioFailure("handle đổi sau pull (xóa rồi tạo lại thay vì sửa tại chỗ)");
            await RequireCleanAsync(ctx, r, s.A, s.RepoA, "A").ConfigureAwait(false);
        }

        private static async Task Pline2dWidthPullAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("SELFTEST", (db, tr) => new Entity[] { WidePolyline(0.5) }),
            }).ConfigureAwait(false);
            string polyA = s.HandlesA[0];
            List<double[]> before = await ctx.OnUi(s.A, () => ReadVertices2d(s.A, polyA)).ConfigureAwait(false);
            if (before.Any(v => Math.Abs(v[3] - 0.5) > 1e-9 || Math.Abs(v[4] - 0.5) > 1e-9))
                throw new ScenarioFailure("kịch bản dựng sai: bề rộng ban đầu khác 0,5");
            string polyB = await ctx.SameObjectAsync(s.A, polyA, s.B).ConfigureAwait(false);

            await ctx.OnUi(s.B, () =>
            {
                using (var tr = s.B.Database.TransactionManager.StartTransaction())
                {
                    var poly = (Polyline2d)tr.GetObject(Ctx.IdOf(s.B.Database, polyB), OpenMode.ForRead);
                    ObjectId second = poly.Cast<ObjectId>().Where(x => !x.IsErased).ElementAt(1);
                    var vertex = (Vertex2d)tr.GetObject(second, OpenMode.ForWrite);
                    vertex.Position = new Point3d(vertex.Position.X, vertex.Position.Y + 4.0, 0);
                    tr.Commit();
                }
                return true;
            }).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B dời một đỉnh", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);

            var (_, result) = await PullAsync(ctx, s.A, s.RepoA, ct, ctx.Token, ctx.Author).ConfigureAwait(false);
            List<double[]> after = await ctx.OnUi(s.A, () => ReadVertices2d(s.A, polyA)).ConfigureAwait(false);
            List<double[]> inB = await ctx.OnUi(s.B, () => ReadVertices2d(s.B, polyB)).ConfigureAwait(false);
            r.Measurements["outcome"] = result.Outcome.ToString();
            r.Measurements["verticesA"] = new JArray(after.Select(v => (object)(Num(v[0]) + "," + Num(v[1]) + " w=" + Num(v[3]) + "/" + Num(v[4]))).ToArray());
            if (after.Count != inB.Count || after.Zip(inB, (x, y) => Math.Abs(x[0] - y[0]) + Math.Abs(x[1] - y[1])).Any(d => d > 1e-6))
                throw new ScenarioFailure("hình ở A chưa đổi theo B");
            if (after.Any(v => Math.Abs(v[3] - 0.5) > 1e-9 || Math.Abs(v[4] - 0.5) > 1e-9))
                throw new ScenarioFailure("bề rộng đỉnh ở A bị mất sau pull: " + string.Join("; ", after.Select(v => Num(v[3]) + "/" + Num(v[4]))));
            await RequireCleanAsync(ctx, r, s.A, s.RepoA, "A").ConfigureAwait(false);
        }

        private static async Task PlineVertexCountPullAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("SELFTEST", (db, tr) => new Entity[] { OldStylePolyline(0.0), Poly3d() }),
            }).ConfigureAwait(false);
            string p2A = s.HandlesA[0], p3A = s.HandlesA[1];
            string p2B = await ctx.SameObjectAsync(s.A, p2A, s.B).ConfigureAwait(false);
            string p3B = await ctx.SameObjectAsync(s.A, p3A, s.B).ConfigureAwait(false);

            // Lượt 1: B thêm một đỉnh ở cả hai polyline.
            await ctx.OnUi(s.B, () =>
            {
                using (var tr = s.B.Database.TransactionManager.StartTransaction())
                {
                    var p2 = (Polyline2d)tr.GetObject(Ctx.IdOf(s.B.Database, p2B), OpenMode.ForWrite);
                    var v2 = new Vertex2d(new Point3d(40, 70, 0), 0.0, 0.0, 0.0, 0.0);
                    p2.AppendVertex(v2);
                    tr.AddNewlyCreatedDBObject(v2, true);
                    var p3 = (Polyline3d)tr.GetObject(Ctx.IdOf(s.B.Database, p3B), OpenMode.ForWrite);
                    var v3 = new PolylineVertex3d(new Point3d(60, 25, 9));
                    p3.AppendVertex(v3);
                    tr.AddNewlyCreatedDBObject(v3, true);
                    tr.Commit();
                }
                return true;
            }).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B thêm đỉnh", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);
            var (_, add) = await PullAsync(ctx, s.A, s.RepoA, ct, ctx.Token, ctx.Author).ConfigureAwait(false);
            await CompareVertexCountsAsync(ctx, r, s, p2A, p3A, p2B, p3B, "Add", 5, 4).ConfigureAwait(false);
            r.Measurements["outcomeAdd"] = add.Outcome.ToString();
            await RequireCleanAsync(ctx, r, s.A, s.RepoA, "AfterAdd").ConfigureAwait(false);

            // Lượt 2: B bớt đỉnh thứ hai ở cả hai polyline.
            await ctx.OnUi(s.B, () =>
            {
                using (var tr = s.B.Database.TransactionManager.StartTransaction())
                {
                    foreach (string h in new[] { p2B, p3B })
                    {
                        var poly = (System.Collections.IEnumerable)tr.GetObject(Ctx.IdOf(s.B.Database, h), OpenMode.ForRead);
                        ObjectId second = poly.Cast<ObjectId>().Where(x => !x.IsErased).ElementAt(1);
                        tr.GetObject(second, OpenMode.ForWrite).Erase();
                    }
                    tr.Commit();
                }
                return true;
            }).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B bớt đỉnh", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);
            var (_, remove) = await PullAsync(ctx, s.A, s.RepoA, ct, ctx.Token, ctx.Author).ConfigureAwait(false);
            r.Measurements["outcomeRemove"] = remove.Outcome.ToString();
            await CompareVertexCountsAsync(ctx, r, s, p2A, p3A, p2B, p3B, "Remove", 4, 3).ConfigureAwait(false);
            await RequireCleanAsync(ctx, r, s.A, s.RepoA, "AfterRemove").ConfigureAwait(false);

            // Lưu, đóng, mở lại: vẫn sạch.
            await ctx.QsaveAsync(s.A).ConfigureAwait(false);
            string path = await ctx.CloseDiscardAsync(s.A).ConfigureAwait(false);
            Document reopened = await ctx.OpenPathAsync(path).ConfigureAwait(false);
            await RequireCleanAsync(ctx, r, reopened, LocalRepo.Open(CommandHelpers.RepoDirOf(path)), "AfterReopen").ConfigureAwait(false);
        }

        private static async Task CompareVertexCountsAsync(Ctx ctx, ScenarioResult r, Shared s,
            string p2A, string p3A, string p2B, string p3B, string label, int expect2, int expect3)
        {
            List<double[]> a2 = await ctx.OnUi(s.A, () => ReadVertices2d(s.A, p2A)).ConfigureAwait(false);
            List<double[]> b2 = await ctx.OnUi(s.B, () => ReadVertices2d(s.B, p2B)).ConfigureAwait(false);
            List<double[]> a3 = await ctx.OnUi(s.A, () => ReadVertices3d(s.A, p3A)).ConfigureAwait(false);
            List<double[]> b3 = await ctx.OnUi(s.B, () => ReadVertices3d(s.B, p3B)).ConfigureAwait(false);
            r.Measurements["vertices" + label] = "2d A=" + a2.Count + " B=" + b2.Count + ", 3d A=" + a3.Count + " B=" + b3.Count;
            if (b2.Count != expect2 || b3.Count != expect3)
                throw new ScenarioFailure("kịch bản dựng sai: B có " + b2.Count + "/" + b3.Count + " đỉnh, phải " + expect2 + "/" + expect3);
            if (a2.Count != b2.Count || a3.Count != b3.Count)
                throw new ScenarioFailure("sau pull (" + label + ") A có " + a2.Count + " đỉnh 2d, " + a3.Count + " đỉnh 3d; B có " + b2.Count + ", " + b3.Count);
            double diff = a2.Zip(b2, (x, y) => Math.Abs(x[0] - y[0]) + Math.Abs(x[1] - y[1])).Concat(
                a3.Zip(b3, (x, y) => Math.Abs(x[0] - y[0]) + Math.Abs(x[1] - y[1]) + Math.Abs(x[2] - y[2]))).DefaultIfEmpty(0).Max();
            if (diff > 1e-6)
                throw new ScenarioFailure("tọa độ đỉnh ở A khác B sau pull (" + label + "), lệch " + Num(diff));
        }

        private static async Task PullMissingStyleAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("SELFTEST", (db, tr) => new Entity[] { L(0, 0, 20, 0), LeftText(db, "Kiểu chữ") }),
            }).ConfigureAwait(false);
            string lineA = s.HandlesA[0], textA = s.HandlesA[1];
            string lineB = await ctx.SameObjectAsync(s.A, lineA, s.B).ConfigureAwait(false);
            string textB = await ctx.SameObjectAsync(s.A, textA, s.B).ConfigureAwait(false);

            // B tạo linetype và text style riêng (không có trong acad.lin), gán cho hai entity.
            await ctx.OnUi(s.B, () =>
            {
                var db = s.B.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lts = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForWrite);
                    var ltTable = new LinetypeTableRecord { Name = "SELFTEST_LT", AsciiDescription = "selftest __ . __", PatternLength = 0.75 };
                    ltTable.NumDashes = 2;
                    ltTable.SetDashLengthAt(0, 0.5);
                    ltTable.SetDashLengthAt(1, -0.25);
                    ObjectId ltId = lts.Add(ltTable);
                    tr.AddNewlyCreatedDBObject(ltTable, true);
                    var sts = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
                    var st = new TextStyleTableRecord { Name = "SELFTEST_ST", FileName = "txt.shx", TextSize = 0.0 };
                    ObjectId stId = sts.Add(st);
                    tr.AddNewlyCreatedDBObject(st, true);
                    ((Entity)tr.GetObject(Ctx.IdOf(db, lineB), OpenMode.ForWrite)).LinetypeId = ltId;
                    ((DBText)tr.GetObject(Ctx.IdOf(db, textB), OpenMode.ForWrite)).TextStyleId = stId;
                    tr.Commit();
                }
                return true;
            }).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B đổi linetype và text style", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);

            long logOffset = LogLength();
            var (_, result) = await PullAsync(ctx, s.A, s.RepoA, ct, ctx.Token, ctx.Author).ConfigureAwait(false);
            string ltName = await ctx.ReadAsync(s.A, lineA, (e, tr) => ((LinetypeTableRecord)tr.GetObject(e.LinetypeId, OpenMode.ForRead)).Name).ConfigureAwait(false);
            string stName = await ctx.ReadAsync(s.A, textA, (e, tr) => ((TextStyleTableRecord)tr.GetObject(((DBText)e).TextStyleId, OpenMode.ForRead)).Name).ConfigureAwait(false);
            string newLog = ReadLogFrom(logOffset);
            bool warnLt = newLog.Contains("missing linetype selftest_lt");
            bool warnSt = newLog.Contains("missing text style selftest_st");
            r.Measurements["outcome"] = result.Outcome.ToString();
            r.Measurements["linetypeA"] = ltName;
            r.Measurements["textStyleA"] = stName;
            r.Measurements["warnLinetypeInLog"] = warnLt;
            r.Measurements["warnStyleInLog"] = warnSt;
            if (!ltName.Equals("Continuous", StringComparison.OrdinalIgnoreCase))
                throw new ScenarioFailure("entity ở A phải dùng Continuous, được " + ltName);
            if (!stName.Equals("Standard", StringComparison.OrdinalIgnoreCase))
                throw new ScenarioFailure("chữ ở A phải dùng Standard, được " + stName);
            if (!warnLt || !warnSt)
                throw new ScenarioFailure("thiếu cảnh báo thay tài nguyên (linetype " + warnLt + ", style " + warnSt + ")");
            // Blob giữ tên gốc: status sạch, commit sau không có sửa giả.
            await RequireCleanAsync(ctx, r, s.A, s.RepoA, "A").ConfigureAwait(false);
        }

        private static async Task FetchOnlyAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("HIEN_TRANG", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5) }),
            }).ConfigureAwait(false);
            string lineB = await ctx.SameObjectAsync(s.A, s.HandlesA[0], s.B).ConfigureAwait(false);
            await ctx.MoveAsync(s.B, lineB, new Vector3d(0, 2, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B sửa một đường", ctx.AuthorB).ConfigureAwait(false);
            PushResult pushed = await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);

            string? headBefore = s.RepoA.Refs.ReadHead().Hash;
            Dictionary<string, string> blobsBefore = await ctx.BlobsByOidAsync(s.A, s.RepoA).ConfigureAwait(false);
            string summary = await ctx.FetchAsync(s.RepoA, ct, ctx.Token).ConfigureAwait(false);
            string? headAfter = LocalRepo.Open(CommandHelpers.RepoDirOf(s.A.Name)).Refs.ReadHead().Hash;
            string? remote = s.RepoA.Refs.ReadRemote("main");
            Dictionary<string, string> blobsAfter = await ctx.BlobsByOidAsync(s.A, s.RepoA).ConfigureAwait(false);
            r.Measurements["summary"] = summary;
            r.Measurements["headUnchanged"] = headBefore == headAfter;
            r.Measurements["remoteIsNew"] = remote == pushed.Head;
            if (summary.IndexOf("1 commit mới", StringComparison.Ordinal) < 0)
                throw new ScenarioFailure("CG_FETCH phải báo có commit mới, được: '" + summary + "'");
            if (remote != pushed.Head)
                throw new ScenarioFailure("origin/main ở A chưa trỏ commit mới của B");
            if (headBefore != headAfter)
                throw new ScenarioFailure("fetch đổi HEAD cục bộ");
            if (blobsBefore.Count != blobsAfter.Count || blobsBefore.Any(p => !blobsAfter.TryGetValue(p.Key, out string? v) || v != p.Value))
                throw new ScenarioFailure("fetch đổi bản vẽ A");
            await RequireCleanAsync(ctx, r, s.A, s.RepoA, "A").ConfigureAwait(false);
        }

        private static async Task TwoAccountsFlowAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            string remote = ctx.RequireRemote();
            var t = new JObject();
            r.Measurements["timingsMs"] = t;
            var total = Stopwatch.StartNew();
            var clock = Stopwatch.StartNew();
            void Mark(string step) { t[step] = clock.ElapsedMilliseconds; clock.Restart(); }

            // B2 — tham-do: init, commit, push.
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> ht = await ctx.AddEntitiesAsync(a, "HIEN_TRANG", (db, tr) => new Entity[]
            {
                L(0, 0, 50, 0), L(0, 10, 50, 10), new Circle(new Point3d(25, 25, 0), Vector3d.ZAxis, 5.0),
            }).ConfigureAwait(false);
            List<string> road = await ctx.AddEntitiesAsync(a, "DUONG", (db, tr) => new Entity[]
            {
                L(0, 40, 50, 40), L(0, 45, 50, 45), L(0, 50, 50, 50),
            }).ConfigureAwait(false);
            clock.Restart();
            LocalRepo repoA = await ctx.InitAsync(a, new[] { "HIEN_TRANG", "DUONG" }, remote).ConfigureAwait(false);
            Mark("b2Init");
            string c1 = await ctx.CommitAllAsync(a, repoA, "Hiện trạng 01/2020").ConfigureAwait(false);
            Mark("b2Commit");
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);
            Mark("b2Push");

            // B3 — thiet-ke: clone, sửa layer đường, commit, push.
            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            clock.Restart();
            LocalRepo repoB = await ctx.CloneAsync(b, remote, ct, ctx.TokenB).ConfigureAwait(false);
            Mark("b3Clone");
            string road0B = await ctx.SameObjectAsync(a, road[0], b).ConfigureAwait(false);
            string road1B = await ctx.SameObjectAsync(a, road[1], b).ConfigureAwait(false);
            clock.Restart();
            await ctx.MoveAsync(b, road0B, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.MoveAsync(b, road1B, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            string cB = await ctx.CommitAllAsync(b, repoB, "Thiết kế: sửa layer đường", ctx.AuthorB).ConfigureAwait(false);
            Mark("b3EditCommit");
            await ctx.PushAsync(repoB, ct, ctx.TokenB).ConfigureAwait(false);
            Mark("b3Push");

            // B4 — tham-do sửa vài object, gồm đường road[0] mà thiet-ke vừa sửa; push bị từ chối.
            clock.Restart();
            await ctx.MoveAsync(a, road[0], new Vector3d(0, -3, 0)).ConfigureAwait(false);
            await ctx.MoveAsync(a, ht[0], new Vector3d(2, 0, 0)).ConfigureAwait(false);
            await ctx.MoveAsync(a, ht[2], new Vector3d(0, 2, 0)).ConfigureAwait(false);
            string cA = await ctx.CommitAllAsync(a, repoA, "Hiện trạng: cập nhật đo đạc").ConfigureAwait(false);
            Mark("b4EditCommit");
            string pushError;
            try
            {
                await ctx.PushAsync(repoA, ct).ConfigureAwait(false);
                throw new ScenarioFailure("push của tham-do phải bị từ chối (không fast-forward) nhưng lại thành công");
            }
            catch (NonFastForwardException ex)
            {
                pushError = FetchPushCommands.FriendlyError(ex);
            }
            Mark("b4PushRejected");
            r.Measurements["pushRejected"] = pushError;
            if (pushError.IndexOf("CG_PULL", StringComparison.Ordinal) < 0)
                throw new ScenarioFailure("thông báo push bị từ chối phải nhắc CG_PULL, được: " + pushError);

            // B5 — pull: phần không chồng lấn gộp tự động, road[0] xung đột, giữ của tôi.
            string road0Mine = await ctx.EntityJsonAsync(a, repoA, road[0]).ConfigureAwait(false);
            string ht0Mine = await ctx.EntityJsonAsync(a, repoA, ht[0]).ConfigureAwait(false);
            clock.Restart();
            PullCommand.PullPreview preview = await ctx.PreviewPullAsync(repoA, ct, ctx.Token).ConfigureAwait(false);
            Mark("b5Preview");
            r.Measurements["previewSummary"] = preview.Summary;
            if (!preview.HasConflicts || preview.ConflictCount != 1)
                throw new ScenarioFailure("pull phải báo đúng 1 xung đột, được: " + preview.Summary);
            PullResult pulled = await ctx.ApplyPullAsync(a, repoA).ConfigureAwait(false);
            Mark("b5Apply");
            if (pulled.Outcome != PullOutcome.Conflicts)
                throw new ScenarioFailure("pull phải dừng ở xung đột, được " + pulled.Outcome);
            string road1A = await ctx.EntityJsonAsync(a, repoA, road[1]).ConfigureAwait(false);
            string road1Theirs = await ctx.EntityJsonAsync(b, repoB, road1B).ConfigureAwait(false);
            if (road1A != road1Theirs)
                throw new ScenarioFailure("đường thiet-ke sửa mà tham-do không sửa chưa được gộp tự động vào A");
            if (await ctx.EntityJsonAsync(a, repoA, ht[0]).ConfigureAwait(false) != ht0Mine)
                throw new ScenarioFailure("sửa của tham-do ở HIEN_TRANG bị mất sau pull");

            MergeSession? session = MergeSession.Load(repoA);
            string? road0Oid = await ctx.ReadOidAsync(a, road[0]).ConfigureAwait(false);
            if (session == null || session.Conflicts.Count != 1 || session.Conflicts[0].Oid != road0Oid)
                throw new ScenarioFailure("xung đột phải đúng là đường cả hai cùng sửa");
            var choices = new Dictionary<string, ConflictChoice>
            {
                [ConflictModel.ChoiceKey(session.Conflicts[0].Oid, session.Conflicts[0].Layer)] = ConflictChoice.KeepOurs,
            };
            clock.Restart();
            await ctx.OnUi(a, () => { ResolveCommand.ResolveChoices(a, repoA, choices); return true; }).ConfigureAwait(false);
            Mark("b5Resolve");
            string merge = await ctx.OnUi(a, () => ResolveCommand.FinishMergeCore(a, repoA, "Merge branch 'main'", ctx.Author)).ConfigureAwait(false);
            Mark("b5FinishMerge");
            if (await ctx.EntityJsonAsync(a, repoA, road[0]).ConfigureAwait(false) != road0Mine)
                throw new ScenarioFailure("chọn giữ của tôi mà đường xung đột không còn bản của tham-do");
            await RequireCleanAsync(ctx, r, a, repoA, "AfterMerge").ConfigureAwait(false);
            PushResult pushed = await ctx.PushAsync(repoA, ct).ConfigureAwait(false);
            Mark("b5Push");
            t["total"] = total.ElapsedMilliseconds;

            JToken detail = await ctx.ApiGetAsync("/repos/" + ctx.RemoteOwner + "/" + remote + "/commits/" + merge, ctx.Token, ct).ConfigureAwait(false);
            var parents = ((JArray?)detail["parents"] ?? new JArray()).Select(p => (string?)p ?? string.Empty).ToList();
            r.Measurements["mergeParents"] = new JArray(parents.Select(p => (object)p.Substring(0, Math.Min(8, p.Length))).ToArray());
            if (!pushed.Pushed)
                throw new ScenarioFailure("push sau merge không gửi gì");
            if (parents.Count != 2 || !parents.Contains(cA) || !parents.Contains(cB))
                throw new ScenarioFailure("commit merge trên server phải có hai cha (commit của tham-do và của thiet-ke), được " + parents.Count);
            r.Measurements["commits"] = "base " + c1.Substring(0, 8) + ", thiet-ke " + cB.Substring(0, 8) + ", tham-do " + cA.Substring(0, 8) + ", merge " + merge.Substring(0, 8);
        }

        private static async Task SyncMismatchReopenAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }),
            }).ConfigureAwait(false);
            await ctx.QsaveAsync(s.A).ConfigureAwait(false);
            string lineB = await ctx.SameObjectAsync(s.A, s.HandlesA[0], s.B).ConfigureAwait(false);
            await ctx.MoveAsync(s.B, lineB, new Vector3d(0, 3, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B dời đường", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);

            var (_, pulled) = await PullAsync(ctx, s.A, s.RepoA, ct, ctx.Token, ctx.Author).ConfigureAwait(false);
            if (pulled.Outcome != PullOutcome.FastForward)
                throw new ScenarioFailure("pull phải fast-forward, được " + pulled.Outcome);
            // Không lưu, đóng bỏ, mở lại; chọn "Áp lại HEAD" khi được hỏi.
            string path = await ctx.CloseDiscardAsync(s.A).ConfigureAwait(false);
            ResetMismatches(true);
            Document reopened = await ctx.OpenPathAsync(path).ConfigureAwait(false);
            List<string> seen = await WaitMismatchAsync(5000).ConfigureAwait(false);
            r.Measurements["detectedOnOpen"] = new JArray(seen.Cast<object>().ToArray());
            if (seen.Count == 0)
                throw new ScenarioFailure("mở lại bản vẽ chưa lưu sau pull mà plugin không phát hiện lệch điểm đồng bộ");
            LocalRepo repo = LocalRepo.Open(CommandHelpers.RepoDirOf(path));
            await RequireCleanAsync(ctx, r, reopened, repo, "AfterReapply").ConfigureAwait(false);
            string jsonA = await ctx.EntityJsonAsync(reopened, repo, s.HandlesA[0]).ConfigureAwait(false);
            string jsonB = await ctx.EntityJsonAsync(s.B, s.RepoB, lineB).ConfigureAwait(false);
            if (jsonA != jsonB)
                throw new ScenarioFailure("áp lại HEAD xong, đường ở A khác bản đã pull");
        }

        private static async Task SyncMismatchUndoAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }),
            }).ConfigureAwait(false);
            await ctx.OnUi(s.A, () => { SyncGuard.Ensure(s.A); return true; }).ConfigureAwait(false);
            string lineB = await ctx.SameObjectAsync(s.A, s.HandlesA[0], s.B).ConfigureAwait(false);
            await ctx.MoveAsync(s.B, lineB, new Vector3d(0, 3, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B dời đường", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);

            // Pha áp của pull như lệnh CG_PULL đối với UNDO.
            PullCommand.PullPreview preview = await ctx.PreviewPullAsync(s.RepoA, ct, ctx.Token).ConfigureAwait(false);
            PullResult pulled = await ctx.AsCommandAsync(s.A, "CG_PULL",
                () => PullCommand.ApplyPullCore(s.A, s.RepoA, ctx.Author, false)).ConfigureAwait(false);
            if (pulled.Outcome != PullOutcome.FastForward)
                throw new ScenarioFailure("pull phải fast-forward, được " + pulled.Outcome + " (" + preview.Summary + ")");
            ResetMismatches(false);
            await ctx.SendCommandAsync(s.A, "U").ConfigureAwait(false);
            List<string> seen = await WaitMismatchAsync(5000).ConfigureAwait(false);
            r.Measurements["detectedAfterU"] = new JArray(seen.Cast<object>().ToArray());
            if (seen.Count == 0)
                throw new ScenarioFailure("gửi U sau pull mà plugin không phát hiện lệch điểm đồng bộ");

            // Chưa xử lý: CG_COMMIT bị từ chối (hỏi lại, trả lời Không; phần commit báo sync_mismatch).
            bool guardAllows = await ctx.OnUi(s.A, () => SyncGuard.Check(s.A, "trước CG_COMMIT")).ConfigureAwait(false);
            string commitOutcome = await ctx.OnUi(s.A, () =>
            {
                try
                {
                    CommitCommand.CommitSelected(s.A, s.RepoA, new List<string>(), "selftest: phải bị từ chối", ctx.Author);
                    return "không bị từ chối";
                }
                catch (CoreException ex) when (ex.Code == CoreErrorCode.SyncMismatch)
                {
                    return "sync_mismatch";
                }
            }).ConfigureAwait(false);
            r.Measurements["guardAllowsCommit"] = guardAllows;
            r.Measurements["commitWhileMismatch"] = commitOutcome;
            if (guardAllows || commitOutcome != "sync_mismatch")
                throw new ScenarioFailure("commit khi điểm đồng bộ lệch phải bị từ chối (guard " + guardAllows + ", commit " + commitOutcome + ")");

            // Xử lý: chọn "Áp lại HEAD"; status sạch, điểm đồng bộ khớp.
            ResetMismatches(true);
            bool handled = await ctx.OnUi(s.A, () => SyncGuard.Check(s.A, "sau UNDO/REDO")).ConfigureAwait(false);
            r.Measurements["reapplied"] = handled;
            if (!handled)
                throw new ScenarioFailure("áp lại HEAD không thành công");
            await RequireCleanAsync(ctx, r, s.A, s.RepoA, "AfterReapply").ConfigureAwait(false);
        }

        private static async Task PushDeniedAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }),
            }).ConfigureAwait(false);
            string lineB = await ctx.SameObjectAsync(s.A, s.HandlesA[0], s.B).ConfigureAwait(false);
            await ctx.MoveAsync(s.B, lineB, new Vector3d(0, 3, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: tài khoản chỉ đọc", ctx.AuthorB).ConfigureAwait(false);

            string readOnly = await PushErrorAsync(ctx, s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);
            string badToken = await PushErrorAsync(ctx, s.RepoB, ct, "cgp_selftest_" + Guid.NewGuid().ToString("N")).ConfigureAwait(false);
            r.Measurements["readOnly"] = readOnly;
            r.Measurements["badToken"] = badToken;
            if (!readOnly.StartsWith("api 403:", StringComparison.Ordinal) || readOnly.IndexOf("quyền đọc", StringComparison.Ordinal) < 0)
                throw new ScenarioFailure("push bằng tài khoản chỉ có quyền Read phải báo 403 quyền đọc, được: " + readOnly);
            if (!badToken.StartsWith("api 401:", StringComparison.Ordinal)
                || (badToken.IndexOf("CG_LOGIN", StringComparison.Ordinal) < 0 && badToken.IndexOf("đăng nhập", StringComparison.OrdinalIgnoreCase) < 0))
                throw new ScenarioFailure("push bằng token sai phải báo lỗi đăng nhập (401, nhắc đăng nhập lại), được: " + badToken);
        }

        /// <summary>Push và trả dòng lỗi `CG_PUSH` sẽ in (đúng nhánh của AsyncRunner), kèm loại lỗi.</summary>
        private static async Task<string> PushErrorAsync(Ctx ctx, LocalRepo repo, CancellationToken ct, string token)
        {
            try
            {
                await ctx.PushAsync(repo, ct, token).ConfigureAwait(false);
                return "không lỗi";
            }
            catch (CadGitApiException ex)
            {
                return "api " + ex.Status + ": " + AsyncRunner.FailureMessage(AsyncRunner.ApiFailureText(ex), ex, FetchPushCommands.FriendlyError);
            }
            catch (System.Exception ex) when (!(ex is ScenarioFailure))
            {
                return "ngoại lệ " + ex.GetType().Name + ": " + ex.Message;
            }
        }

        private static async Task BranchSwitchAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "LAYER_A", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5) }).ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, "LAYER_B", (db, tr) => new Entity[] { L(0, 20, 10, 20) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { "LAYER_A", "LAYER_B" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: branch-switch base").ConfigureAwait(false);
            string baseX = await ctx.EntityJsonAsync(a, repo, h[0]).ConfigureAwait(false);
            var service = new SyncService(null!, NullSyncUi.Instance);

            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repo, "thiet-ke"))).ConfigureAwait(false);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(a.Database), "thiet-ke"))).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 2, 0)).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[1], new Vector3d(0, 2, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: sửa trên nhánh thiet-ke").ConfigureAwait(false);

            // Hai object bẩn mà nhánh main sẽ ghi đè: đổi layer x, dời y.
            await ctx.EditAsync(a, h[0], (e, tr) => e.LayerId = Ctx.EnsureLayer(a.Database, tr, "LAYER_B")).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[1], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            string oidX = (await ctx.ReadOidAsync(a, h[0]).ConfigureAwait(false))!;
            string oidY = (await ctx.ReadOidAsync(a, h[1]).ConfigureAwait(false))!;
            string blocked = await ctx.OnUi(a, () =>
            {
                try
                {
                    AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(a.Database), "main"));
                    return "không bị từ chối";
                }
                catch (CoreException ex) when (ex.Code == CoreErrorCode.DirtyConflict)
                {
                    return ex.Message;
                }
            }).ConfigureAwait(false);
            r.Measurements["blocked"] = blocked;
            r.Measurements["branchAfterBlocked"] = repo.Refs.ReadHead().Branch;
            if (blocked == "không bị từ chối")
                throw new ScenarioFailure("switch khi có object bẩn chồng lên nhánh đích phải bị từ chối");
            if (repo.Refs.ReadHead().Branch != "thiet-ke")
                throw new ScenarioFailure("switch bị từ chối mà HEAD vẫn đổi nhánh");

            StatusResult dirty = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            var ids = dirty.Items.Select(i => i.Id).ToList();
            await ctx.OnUi(a, () => { RevertCommand.RevertIds(a, repo, ids); return true; }).ConfigureAwait(false);
            string head = await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(a.Database), "main"))).ConfigureAwait(false);
            r.Measurements["branchAfterRevert"] = repo.Refs.ReadHead().Branch;
            if (repo.Refs.ReadHead().Branch != "main")
                throw new ScenarioFailure("revert xong mà switch về main không được");
            if (await ctx.EntityJsonAsync(a, repo, h[0]).ConfigureAwait(false) != baseX)
                throw new ScenarioFailure("về main mà object chưa trở lại bản của main");
            await RequireCleanAsync(ctx, r, a, repo, "OnMain").ConfigureAwait(false);
            // Lời từ chối phải liệt kê đủ object chặn ("các object dưới đây" của CG_SWITCH).
            if (blocked.IndexOf(oidX, StringComparison.Ordinal) < 0 || blocked.IndexOf(oidY, StringComparison.Ordinal) < 0)
                throw new ScenarioFailure("lời từ chối switch phải liệt kê cả hai object chặn " + oidX.Substring(0, 8) + ", "
                    + oidY.Substring(0, 8) + "; được: " + blocked);
        }

        private static async Task BranchMergeAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5), L(0, 10, 10, 10) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: branch-merge base").ConfigureAwait(false);
            await ctx.PushAsync(repo, ct).ConfigureAwait(false);
            var service = new SyncService(null!, NullSyncUi.Instance);
            Func<string, Task<string>> switchTo = name =>
                ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(a.Database), name)));
            Func<string, Task<PullResult>> mergeFrom = name =>
                ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.MergeAsync(repo, new AcadWorkingTree(a.Database), name, ctx.Author)));

            // Gộp sạch: nhánh thiet-ke sửa p, main sửa q.
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repo, "thiet-ke"))).ConfigureAwait(false);
            await switchTo("thiet-ke").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: thiet-ke sửa p").ConfigureAwait(false);
            string pTheirs = await ctx.EntityJsonAsync(a, repo, h[0]).ConfigureAwait(false);
            await switchTo("main").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[1], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: main sửa q").ConfigureAwait(false);
            PullResult clean = await mergeFrom("thiet-ke").ConfigureAwait(false);
            r.Measurements["cleanMerge"] = clean.Outcome.ToString();
            if (clean.Outcome != PullOutcome.Merged)
                throw new ScenarioFailure("merge thiet-ke vào main phải gộp sạch, được " + clean.Outcome);
            if (repo.ReadCommit(clean.Head).Parents.Count != 2)
                throw new ScenarioFailure("commit gộp sạch phải có hai cha");
            if (await ctx.EntityJsonAsync(a, repo, h[0]).ConfigureAwait(false) != pTheirs)
                throw new ScenarioFailure("sửa của nhánh thiet-ke chưa vào main sau merge");
            await RequireCleanAsync(ctx, r, a, repo, "AfterCleanMerge").ConfigureAwait(false);

            // Biến thể xung đột: hai nhánh cùng sửa r; resolve lấy của nhánh kia rồi push.
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repo, "thiet-ke-2"))).ConfigureAwait(false);
            await switchTo("thiet-ke-2").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[2], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: thiet-ke-2 sửa r").ConfigureAwait(false);
            string rTheirs = await ctx.EntityJsonAsync(a, repo, h[2]).ConfigureAwait(false);
            await switchTo("main").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[2], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: main sửa r").ConfigureAwait(false);
            PullResult conflicted = await mergeFrom("thiet-ke-2").ConfigureAwait(false);
            r.Measurements["conflictMerge"] = conflicted.Outcome.ToString();
            MergeSession? session = MergeSession.Load(repo);
            if (conflicted.Outcome != PullOutcome.Conflicts || session == null || session.Conflicts.Count != 1)
                throw new ScenarioFailure("merge thiet-ke-2 phải có đúng 1 xung đột, được " + conflicted.Outcome);
            var choices = new Dictionary<string, ConflictChoice>
            {
                [ConflictModel.ChoiceKey(session.Conflicts[0].Oid, session.Conflicts[0].Layer)] = ConflictChoice.TakeTheirs,
            };
            await ctx.OnUi(a, () => { ResolveCommand.ResolveChoices(a, repo, choices); return true; }).ConfigureAwait(false);
            string merge = await ctx.OnUi(a, () => ResolveCommand.FinishMergeCore(a, repo, "Merge branch 'thiet-ke-2'", ctx.Author)).ConfigureAwait(false);
            if (await ctx.EntityJsonAsync(a, repo, h[2]).ConfigureAwait(false) != rTheirs)
                throw new ScenarioFailure("chọn lấy của nhánh kia mà r không phải bản của thiet-ke-2");
            await RequireCleanAsync(ctx, r, a, repo, "AfterResolve").ConfigureAwait(false);
            PushResult pushed = await ctx.PushAsync(repo, ct).ConfigureAwait(false);
            JToken detail = await ctx.ApiGetAsync("/repos/" + ctx.RemoteOwner + "/" + remote + "/commits/" + merge, ctx.Token, ct).ConfigureAwait(false);
            int parents = ((JArray?)detail["parents"] ?? new JArray()).Count;
            r.Measurements["pushedMergeParents"] = parents;
            if (!pushed.Pushed || parents != 2)
                throw new ScenarioFailure("push commit merge sau resolve: pushed " + pushed.Pushed + ", số cha trên server " + parents);
        }

        private static async Task BlameUntrackCleanupAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            string k = (await ctx.AddEntitiesAsync(a, "L_KEEP", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false))[0];
            string u = (await ctx.AddEntitiesAsync(a, "L_UNTRACK", (db, tr) => new Entity[] { L(0, 20, 10, 20) }).ConfigureAwait(false))[0];
            LocalRepo repo = await ctx.InitAsync(a, new[] { "L_KEEP", "L_UNTRACK" }, remote).ConfigureAwait(false);
            string c1 = await ctx.CommitAllAsync(a, repo, "selftest: thêm").ConfigureAwait(false);
            await ctx.MoveAsync(a, k, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            string c2 = await ctx.CommitAllAsync(a, repo, "selftest: sửa").ConfigureAwait(false);
            await ctx.PushAsync(repo, ct).ConfigureAwait(false);
            string oidK = (await ctx.ReadOidAsync(a, k).ConfigureAwait(false))!;

            // Blame: bảng online (API) và cục bộ.
            List<BlameCommand.BlameRow> online;
            using (var client = new CadGitClient(ctx.ServerUrl, ctx.Token))
                online = BlameCommand.ToRows(await client.GetObjectHistoryAsync(ctx.RemoteOwner, remote, oidK, ct).ConfigureAwait(false));
            List<BlameCommand.BlameRow> local = BlameCommand.LocalRows(repo, oidK);
            r.Measurements["blameOnline"] = new JArray(online.Select(x => (object)(x.Hash.Substring(0, 8) + " " + x.Author + " " + x.Kind)).ToArray());
            r.Measurements["blameLocal"] = new JArray(local.Select(x => (object)(x.Hash.Substring(0, 8) + " " + x.Author + " " + x.Kind)).ToArray());
            // Ba phần độc lập: phần nào hỏng thì ghi lý do rồi làm tiếp phần sau.
            var failures = new List<string>();
            foreach (var (label, rows) in new[] { ("online", online), ("cục bộ", local) })
            {
                var kindOf = rows.GroupBy(x => x.Hash).ToDictionary(g => g.Key, g => string.Join("+", g.Select(x => x.Kind)));
                if (rows.Count != 2 || rows.Any(x => x.Author != ctx.Author.Name)
                    || !kindOf.TryGetValue(c1, out string? k1) || k1 != "Thêm"
                    || !kindOf.TryGetValue(c2, out string? k2) || k2 != "Sửa")
                    failures.Add("blame " + label + " phải là " + c1.Substring(0, 8) + " Thêm, " + c2.Substring(0, 8) + " Sửa (tác giả "
                        + ctx.Author.Name + "), được: " + string.Join("; ", rows.Select(x => x.Hash.Substring(0, 8) + " " + x.Author + " " + x.Kind)));
            }

            // Untrack: commit sau ghi deleted.
            string oidU = (await ctx.ReadOidAsync(a, u).ConfigureAwait(false))!;
            UntrackCleanupCommands.UntrackLayers(repo, new[] { "L_UNTRACK" });
            StatusResult afterUntrack = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["statusAfterUntrack"] = Ctx.Describe(afterUntrack);
            if (afterUntrack.Items.Count == 0)
            {
                failures.Add("sau CG_UNTRACK status sạch, commit sau không thể ghi object của L_UNTRACK là deleted");
            }
            else
            {
                string c3 = await ctx.CommitAllAsync(a, repo, "selftest: sau untrack").ConfigureAwait(false);
                DiffResult diff = Diff.DiffSnapshots(repo.LoadSnapshot(c2), repo.LoadSnapshot(c3));
                r.Measurements["untrackCommit"] = string.Join(",", diff.Changes.Select(c => c.Kind + "@" + (c.OldLayer ?? c.NewLayer)));
                if (!diff.Changes.Any(c => c.Kind == ChangeKind.Delete && c.Oid == oidU))
                    failures.Add("commit sau untrack phải ghi object của L_UNTRACK là deleted");
                await RequireCleanAsync(ctx, r, a, repo, "AfterUntrack").ConfigureAwait(false);
            }

            // Cleanup sau merge dở.
            var service = new SyncService(null!, NullSyncUi.Instance);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repo, "nhanh-do"))).ConfigureAwait(false);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(a.Database), "nhanh-do"))).ConfigureAwait(false);
            await ctx.MoveAsync(a, k, new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: nhánh dở").ConfigureAwait(false);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(a.Database), "main"))).ConfigureAwait(false);
            await ctx.MoveAsync(a, k, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: main").ConfigureAwait(false);
            PullResult merged = await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.MergeAsync(repo, new AcadWorkingTree(a.Database), "nhanh-do", ctx.Author))).ConfigureAwait(false);
            if (merged.Outcome != PullOutcome.Conflicts || MergeSession.Load(repo) == null)
                throw new ScenarioFailure("kịch bản dựng sai: merge phải dở vì xung đột, được " + merged.Outcome);
            bool syncOk = await ctx.OnUi(a, () => UntrackCleanupCommands.CleanupCore(a, repo, true)).ConfigureAwait(false);
            bool mergeHeadGone = MergeSession.Load(LocalRepo.Open(CommandHelpers.RepoDirOf(a.Name))) == null;
            r.Measurements["cleanupSyncOk"] = syncOk;
            r.Measurements["mergeHeadGone"] = mergeHeadGone;
            if (!mergeHeadGone)
                failures.Add("CG_CLEANUP không xóa MERGE_HEAD");
            if (!syncOk || MismatchesSoFar().Count != 0)
                failures.Add("sau CG_CLEANUP điểm đồng bộ phải khớp");
            StatusResult afterCleanup = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["statusAfterCleanup"] = Ctx.Describe(afterCleanup);
            if (afterCleanup.Items.Count != 0)
                failures.Add("status sau CG_CLEANUP phải sạch, được " + Ctx.Describe(afterCleanup));
            if (failures.Count > 0)
                throw new ScenarioFailure(string.Join(" | ", failures));
        }

        private static async Task LayerSummaryAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("HIEN_TRANG", (db, tr) => Enumerable.Range(0, 5).Select(i => (Entity)L(0, i * 5, 10, i * 5)).ToList()),
                Part("KHAC", (db, tr) => new Entity[] { L(0, 100, 10, 100) }),
            }).ConfigureAwait(false);
            var hB = new List<string>();
            for (int i = 0; i < 5; i++)
                hB.Add(await ctx.SameObjectAsync(s.A, s.HandlesA[i], s.B).ConfigureAwait(false));

            // B: +2, sửa 3, −1 trên HIEN_TRANG.
            await ctx.AddEntitiesAsync(s.B, "HIEN_TRANG", (db, tr) => new Entity[] { L(20, 0, 30, 0), L(20, 5, 30, 5) }).ConfigureAwait(false);
            for (int i = 0; i < 3; i++)
                await ctx.MoveAsync(s.B, hB[i], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.EraseAsync(s.B, hB[3]).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B sửa HIEN_TRANG", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);

            string fetched1 = await ctx.FetchAsync(s.RepoA, ct, ctx.Token).ConfigureAwait(false);
            var (preview1, pulled1) = await PullAsync(ctx, s.A, s.RepoA, ct, ctx.Token, ctx.Author).ConfigureAwait(false);
            r.Measurements["fetch1"] = fetched1;
            r.Measurements["pull1"] = preview1.LayerSummaryText;
            string expect1 = "HIEN_TRANG: +2, sửa 3, −1 (" + ctx.AuthorB.Name + ")";
            if (fetched1.IndexOf(expect1, StringComparison.Ordinal) < 0)
                throw new ScenarioFailure("CG_FETCH phải in '" + expect1 + "', được: " + fetched1);
            if (preview1.LayerSummaryText.IndexOf(expect1, StringComparison.Ordinal) < 0)
                throw new ScenarioFailure("CG_PULL phải in cùng bảng trước khi áp, được: " + preview1.LayerSummaryText);
            if (pulled1.Outcome != PullOutcome.FastForward)
                throw new ScenarioFailure("pull lượt 1 phải fast-forward, được " + pulled1.Outcome);

            // B: chuyển h4 sang KHAC, đổi màu layer KHAC.
            await ctx.EditAsync(s.B, hB[4], (e, tr) => e.LayerId = Ctx.EnsureLayer(s.B.Database, tr, "KHAC")).ConfigureAwait(false);
            await ctx.OnUi(s.B, () =>
            {
                var db = s.B.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    var layer = (LayerTableRecord)tr.GetObject(table["KHAC"], OpenMode.ForWrite);
                    layer.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 3);
                    tr.Commit();
                }
                return true;
            }).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B chuyển layer, đổi màu", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);
            string fetched2 = await ctx.FetchAsync(s.RepoA, ct, ctx.Token).ConfigureAwait(false);
            r.Measurements["fetch2"] = fetched2;
            var lines2 = fetched2.Split('\n').Select(x => x.Trim()).ToList();
            bool movedOut = lines2.Any(x => x.StartsWith("HIEN_TRANG:", StringComparison.Ordinal) && x.Contains("chuyển ra 1"));
            bool movedIn = lines2.Any(x => x.StartsWith("KHAC:", StringComparison.Ordinal) && x.Contains("chuyển vào 1"));
            bool props = lines2.Any(x => x.StartsWith("KHAC:", StringComparison.Ordinal) && x.Contains("đổi thuộc tính layer"));
            if (!movedOut || !movedIn || !props)
                throw new ScenarioFailure("tóm tắt lượt 2 thiếu (chuyển ra " + movedOut + ", chuyển vào " + movedIn + ", đổi thuộc tính " + props + "): " + fetched2);
            await ctx.ApplyPullAsync(s.A, s.RepoA).ConfigureAwait(false);

            // Không có commit mới: fetch và pull không in bảng.
            string fetched3 = await ctx.FetchAsync(s.RepoA, ct, ctx.Token).ConfigureAwait(false);
            PullCommand.PullPreview preview3 = await ctx.PreviewPullAsync(s.RepoA, ct, ctx.Token).ConfigureAwait(false);
            r.Measurements["fetch3"] = fetched3;
            r.Measurements["pull3"] = preview3.LayerSummaryText;
            if (fetched3.Length != 0 || preview3.LayerSummaryText.Length != 0)
                throw new ScenarioFailure("không có commit mới mà vẫn in bảng tóm tắt: '" + fetched3 + "' / '" + preview3.LayerSummaryText + "'");
            await RequireCleanAsync(ctx, r, s.A, s.RepoA, "A").ConfigureAwait(false);
        }

        /// <summary>Ghi lại câu hỏi cảnh báo layer của đội khác lúc push và trả lời "tiếp tục".</summary>
        private sealed class RecordingForeignPrompt : ISyncUi, IForeignLayerPrompt
        {
            public List<string> Asked { get; } = new List<string>();
            public IProgress<SyncProgress> Progress { get; } = new Progress<SyncProgress>(_ => { });
            public void Warn(string message) { }

            public Task<bool> ConfirmForeignLayersAsync(IReadOnlyList<ForeignLayerInfo> layers, CancellationToken ct)
            {
                lock (Asked) Asked.AddRange(layers.Select(l => l.Layer + " (" + l.Owners + ")"));
                return Task.FromResult(true);
            }
        }

        private static async Task ForeignLayerAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("HT_A", (db, tr) => new Entity[] { L(0, 0, 10, 0) }),
                Part("TK_B", (db, tr) => new Entity[] { L(0, 20, 10, 20) }),
            }).ConfigureAwait(false);
            string onA = await ctx.SameObjectAsync(s.A, s.HandlesA[0], s.B).ConfigureAwait(false);
            string onB = await ctx.SameObjectAsync(s.A, s.HandlesA[1], s.B).ConfigureAwait(false);

            // B (thiet-ke) sửa layer HT_A của tham-do: cảnh báo ở commit và ở push.
            await ctx.MoveAsync(s.B, onA, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            var foreign1 = await CheckForeignAsync(ctx, s, ct, ctx.ServerUrl).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: sửa layer của đội khác", ctx.AuthorB).ConfigureAwait(false);
            var prompt1 = new RecordingForeignPrompt();
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB, prompt1).ConfigureAwait(false);
            r.Measurements["commitWarn"] = new JArray(foreign1.Select(f => (object)(f.Layer + " (" + f.Owners + ")")).ToArray());
            r.Measurements["pushWarn"] = new JArray(prompt1.Asked.Cast<object>().ToArray());
            if (foreign1.Count != 1 || foreign1[0].Layer != "HT_A" || foreign1[0].Owners.IndexOf(ctx.Author.Name, StringComparison.Ordinal) < 0)
                throw new ScenarioFailure("commit phải cảnh báo đúng layer HT_A (chủ " + ctx.Author.Name + "), được: "
                    + string.Join("; ", foreign1.Select(f => f.Layer + " (" + f.Owners + ")")));
            if (prompt1.Asked.Count != 1 || !prompt1.Asked[0].StartsWith("HT_A (", StringComparison.Ordinal) || prompt1.Asked[0].IndexOf(ctx.Author.Name, StringComparison.Ordinal) < 0)
                throw new ScenarioFailure("push phải hỏi đúng layer HT_A, được: " + string.Join("; ", prompt1.Asked));

            // B sửa layer TK_B của mình: không cảnh báo.
            await ctx.MoveAsync(s.B, onB, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            var foreign2 = await CheckForeignAsync(ctx, s, ct, ctx.ServerUrl).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: sửa layer của mình", ctx.AuthorB).ConfigureAwait(false);
            var prompt2 = new RecordingForeignPrompt();
            await ctx.PushAsync(s.RepoB, ct, ctx.TokenB, prompt2).ConfigureAwait(false);
            r.Measurements["ownLayerWarn"] = foreign2.Count + prompt2.Asked.Count;
            if (foreign2.Count != 0 || prompt2.Asked.Count != 0)
                throw new ScenarioFailure("sửa layer của mình mà vẫn cảnh báo: " + string.Join("; ", foreign2.Select(f => f.Layer)) + " / " + string.Join("; ", prompt2.Asked));

            // Mất mạng: commit vẫn được, không cảnh báo, không treo.
            await ctx.MoveAsync(s.B, onA, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            var clock = Stopwatch.StartNew();
            var foreign3 = await CheckForeignAsync(ctx, s, ct, "http://127.0.0.1:9").ConfigureAwait(false);
            long offlineMs = clock.ElapsedMilliseconds;
            string hash = await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: commit khi mất mạng", ctx.AuthorB).ConfigureAwait(false);
            r.Measurements["offlineCheckMs"] = offlineMs;
            r.Measurements["offlineWarn"] = foreign3.Count;
            if (foreign3.Count != 0 || offlineMs > 10000 || string.IsNullOrEmpty(hash))
                throw new ScenarioFailure("mất mạng: phải commit được, không cảnh báo, không treo (" + offlineMs + " ms, " + foreign3.Count + " cảnh báo)");
        }

        /// <summary>Phần kiểm của `CG_COMMIT`: layer đã chạm trong các mục sẽ commit, hỏi server chủ layer.</summary>
        private static async Task<IReadOnlyList<ForeignLayerInfo>> CheckForeignAsync(Ctx ctx, Shared s, CancellationToken ct, string serverUrl)
        {
            StatusResult status = await ctx.StatusAsync(s.B, s.RepoB).ConfigureAwait(false);
            var ids = status.Items.Where(i => CommitModel.IsCommittable(i.Kind)).Select(i => i.Id).ToList();
            List<string> touched = CommitCommand.TouchedLayerKeys(status, ids);
            using (var client = new CadGitClient(serverUrl, ctx.TokenB))
                return await new SyncService(client, NullSyncUi.Instance).CheckForeignLayersAsync(s.RepoB, touched, ct).ConfigureAwait(false);
        }

        /// <summary>Client giả lỗi mạng ở riêng phần cờ "cần xem lại", phần còn lại gọi server thật.</summary>
        private sealed class FailingImpactClient : CadGitClient
        {
            public FailingImpactClient(string url, string token) : base(url, token)
            {
            }

            public override Task<ImpactFlagList> GetImpactFlagsAsync(string owner, string repo, CancellationToken ct = default, IProgress<SyncProgress>? progress = null) =>
                throw new CadGitApiException(0, "network_error", "selftest: mất mạng giả ở impact-flags");
        }

        private static async Task ImpactCountAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var s = await SetupSharedAsync(ctx, ct, new[]
            {
                Part("HT_NGUON", (db, tr) => new Entity[] { L(0, 0, 10, 0) }),
                Part("TK_DICH", (db, tr) => new Entity[] { L(0, 2, 10, 2), L(0, 3, 10, 3), L(0, 500, 10, 500) }),
            }).ConfigureAwait(false);
            string remote = s.Remote;
            // A đẩy thay đổi gần object của layer B theo dõi.
            await ctx.MoveAsync(s.A, s.HandlesA[0], new Vector3d(0, 0.5, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.A, s.RepoA, "selftest: A dời đường nguồn").ConfigureAwait(false);
            await ctx.PushAsync(s.RepoA, ct).ConfigureAwait(false);

            // Server ghi cờ khi nạp commit: chờ tới khi có cờ mở.
            JToken flags = new JObject();
            for (int i = 0; i < 20; i++)
            {
                flags = await ctx.ApiGetAsync("/repos/" + ctx.RemoteOwner + "/" + remote + "/impact-flags", ctx.TokenB, ct).ConfigureAwait(false);
                if (((JArray?)flags["flags"] ?? new JArray()).Count > 0) break;
                await Task.Delay(500, ct).ConfigureAwait(false);
            }

            // Lỗi mạng ở riêng phần cờ không làm hỏng pull.
            PullCommand.PullPreview broken;
            using (var failing = new FailingImpactClient(ctx.ServerUrl, ctx.TokenB))
                broken = await ctx.PreviewPullAsync(s.RepoB, ct, client: failing).ConfigureAwait(false);
            PullResult pulled = await ctx.ApplyPullAsync(s.B, s.RepoB, ctx.AuthorB).ConfigureAwait(false);
            r.Measurements["brokenImpact"] = broken.ImpactTrackedCount + " / '" + broken.ImpactNote + "'";
            r.Measurements["outcome"] = pulled.Outcome.ToString();
            if (broken.ImpactTrackedCount != 0 || broken.ImpactNote.Length != 0)
                throw new ScenarioFailure("lỗi mạng ở phần cờ mà vẫn có dòng 'cần xem lại'");
            if (pulled.Outcome != PullOutcome.FastForward)
                throw new ScenarioFailure("pull khi lỗi phần cờ phải vẫn fast-forward, được " + pulled.Outcome);
            await RequireCleanAsync(ctx, r, s.B, s.RepoB, "B").ConfigureAwait(false);

            // Số plugin báo = số API trả cho đúng các layer B theo dõi.
            PullCommand.PullPreview real = await ctx.PreviewPullAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);
            var tracked = new HashSet<string>(s.RepoB.Config.TrackedLayers, StringComparer.Ordinal);
            var list = ((JArray?)flags["flags"] ?? new JArray()).ToList();
            int expected = list.Count(f => (string?)f["state"] == "open" && f["targetLayer"] != null
                && f["targetLayer"]!.Type == JTokenType.String && tracked.Contains((string)f["targetLayer"]!));
            r.Measurements["pluginCount"] = real.ImpactTrackedCount;
            r.Measurements["apiCount"] = expected;
            r.Measurements["apiTotal"] = list.Count;
            r.Measurements["note"] = real.ImpactNote;
            if (expected == 0)
                throw new ScenarioFailure("server không ghi cờ nào cho thay đổi gần layer TK_DICH (quy tắc HT_* → TK_* chưa dựng?)");
            if (real.ImpactTrackedCount != expected)
                throw new ScenarioFailure("plugin báo " + real.ImpactTrackedCount + " object cần xem lại, API trả " + expected);
            if (real.ImpactNote.IndexOf(expected.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) < 0)
                throw new ScenarioFailure("dòng báo 'cần xem lại' không có số " + expected + ": " + real.ImpactNote);
        }

        // ================================================================ dựng entity, đọc lại

        /// <summary>Polyline2d kiểu cũ (PLINETYPE 0), 4 đỉnh, bề rộng mặc định đầu/cuối.</summary>
        private static Polyline2d OldStylePolyline(double width)
        {
            var pts = new Point3dCollection();
            pts.Add(new Point3d(0, 60, 0));
            pts.Add(new Point3d(10, 60, 0));
            pts.Add(new Point3d(20, 65, 0));
            pts.Add(new Point3d(30, 60, 0));
            return new Polyline2d(Poly2dType.SimplePoly, pts, 0.0, false, width, width, new DoubleCollection(new[] { 0.0, 0.0, 0.0, 0.0 }));
        }

        private static Polyline2d WidePolyline(double width)
        {
            var poly = OldStylePolyline(width);
            return poly;
        }

        private static Polyline3d Poly3d()
        {
            var pts = new Point3dCollection();
            pts.Add(new Point3d(40, 20, 0));
            pts.Add(new Point3d(45, 25, 3));
            pts.Add(new Point3d(50, 20, 6));
            return new Polyline3d(Poly3dType.SimplePoly, pts, false);
        }

        private static Polyline LwPoly()
        {
            var lw = new Polyline();
            lw.AddVertexAt(0, new Point2d(0, 20), 0.0, 0.0, 0.0);
            lw.AddVertexAt(1, new Point2d(10, 20), 0.6, 0.0, 0.0);
            lw.AddVertexAt(2, new Point2d(10, 30), 0.0, 0.0, 0.0);
            lw.Closed = true;
            return lw;
        }

        private static DBText LeftText(Database db, string content)
        {
            var text = new DBText();
            text.SetDatabaseDefaults(db);
            text.Position = new Point3d(0, 40, 0);
            text.Height = 2.5;
            text.TextString = content;
            return text;
        }

        /// <summary>Đỉnh của Polyline2d: x, y, bulge, bề rộng đầu, bề rộng cuối.</summary>
        private static List<double[]> ReadVertices2d(Document doc, string handle)
        {
            var list = new List<double[]>();
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var poly = (Polyline2d)tr.GetObject(Ctx.IdOf(doc.Database, handle), OpenMode.ForRead);
                foreach (ObjectId id in poly)
                {
                    if (id.IsErased) continue;
                    var v = (Vertex2d)tr.GetObject(id, OpenMode.ForRead);
                    list.Add(new[] { v.Position.X, v.Position.Y, v.Bulge, v.StartWidth, v.EndWidth });
                }
                tr.Commit();
            }
            return list;
        }

        private static List<double[]> ReadVertices3d(Document doc, string handle)
        {
            var list = new List<double[]>();
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var poly = (Polyline3d)tr.GetObject(Ctx.IdOf(doc.Database, handle), OpenMode.ForRead);
                foreach (ObjectId id in poly)
                {
                    if (id.IsErased) continue;
                    var v = (PolylineVertex3d)tr.GetObject(id, OpenMode.ForRead);
                    list.Add(new[] { v.Position.X, v.Position.Y, v.Position.Z });
                }
                tr.Commit();
            }
            return list;
        }

        private static async Task<List<string>> WaitMismatchAsync(int ms)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < ms)
            {
                var seen = MismatchesSoFar();
                if (seen.Count > 0) return seen;
                await Task.Delay(200).ConfigureAwait(false);
            }
            return MismatchesSoFar();
        }

        private static string LogPath() =>
            Path.Combine(CadGitLog.LogDirectory, "cadgit-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");

        internal static long LogLength()
        {
            try
            {
                var info = new FileInfo(LogPath());
                return info.Exists ? info.Length : 0;
            }
            catch (System.Exception)
            {
                return 0;
            }
        }

        internal static string ReadLogFrom(long offset)
        {
            try
            {
                using (var stream = new FileStream(LogPath(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (offset > stream.Length) offset = 0;
                    stream.Seek(offset, SeekOrigin.Begin);
                    using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8))
                        return reader.ReadToEnd();
                }
            }
            catch (System.Exception ex)
            {
                return "(không đọc được log: " + ex.Message + ")";
            }
        }

        /// <summary>
        /// Kho bản vẽ lớn có xung đột. Fixture tự dựng (không phải dữ liệu
        /// thật): 2.100 đoạn thẳng và 48 đường tròn = 2.148 object, bằng cỡ kho
        /// `mo-than-a/hien-trang` nơi "Tạo commit merge" từng mất 2,5 phút.
        /// Hai tài khoản cùng dời một đường tròn, pull có xung đột, giải trong palette
        /// thật (CG_RESOLVE, chọn dòng, Giữ của tôi, Áp dụng, Tạo commit merge).
        /// Tạo commit merge phải xong dưới 10 giây; sau đó status sạch, không còn
        /// hình xem trước, push được commit hai cha.
        /// </summary>
        private static async Task LargeMergeAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            const int lineCount = 2100;
            const int circleCount = 48;
            const long finishLimitMs = 10000;
            string remote = ctx.RequireRemote();
            var t = new JObject();
            r.Measurements["timingsMs"] = t;
            var clock = Stopwatch.StartNew();
            void Mark(string step) { t[step] = clock.ElapsedMilliseconds; clock.Restart(); }

            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> lines = await ctx.AddEntitiesAsync(a, "HT_LON", (db, tr) =>
                Enumerable.Range(0, lineCount).Select(i =>
                {
                    double x = (i % 50) * 20.0;
                    double y = (i / 50) * 20.0;
                    return (Entity)L(x, y, x + 15.0, y + 5.0);
                }).ToList()).ConfigureAwait(false);
            List<string> circles = await ctx.AddEntitiesAsync(a, "HT_LON", (db, tr) =>
                Enumerable.Range(0, circleCount).Select(i =>
                    (Entity)new Circle(new Point3d(i * 20.0, -40.0, 0), Vector3d.ZAxis, 6.0)).ToList()).ConfigureAwait(false);
            int total = lines.Count + circles.Count;
            r.Measurements["objects"] = total;
            Mark("draw");
            LocalRepo repoA = await ctx.InitAsync(a, new[] { "HT_LON" }, remote).ConfigureAwait(false);
            string c0 = await ctx.CommitAllAsync(a, repoA, "selftest: large base").ConfigureAwait(false);
            Mark("baseCommit");
            int inBase = repoA.LoadSnapshot(c0).Objects.Count;
            if (inBase != total)
                throw new ScenarioFailure("commit nền phải có " + total + " object, được " + inBase);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);
            Mark("basePush");

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            LocalRepo repoB = await ctx.CloneAsync(b, remote, ct, ctx.TokenB).ConfigureAwait(false);
            Mark("cloneB");
            string target = circles[circleCount / 2];
            string targetB = await ctx.SameObjectAsync(a, target, b).ConfigureAwait(false);
            await ctx.MoveAsync(b, targetB, new Vector3d(0, 5, 0)).ConfigureAwait(false);
            string cB = await ctx.CommitAllAsync(b, repoB, "Thiết kế: dời đường tròn", ctx.AuthorB).ConfigureAwait(false);
            await ctx.PushAsync(repoB, ct, ctx.TokenB).ConfigureAwait(false);
            Mark("bEditPush");

            await ctx.MoveAsync(a, target, new Vector3d(5, 0, 0)).ConfigureAwait(false);
            string mine = await ctx.EntityJsonAsync(a, repoA, target).ConfigureAwait(false);
            string cA = await ctx.CommitAllAsync(a, repoA, "Hiện trạng: dời đường tròn").ConfigureAwait(false);
            Mark("aEditCommit");
            var (preview, pulled) = await PullAsync(ctx, a, repoA, ct, ctx.Token, ctx.Author).ConfigureAwait(false);
            Mark("pull");
            r.Measurements["previewSummary"] = preview.Summary;
            if (pulled.Outcome != PullOutcome.Conflicts)
                throw new ScenarioFailure("pull phải dừng ở xung đột, được " + pulled.Outcome);
            MergeSession? session = MergeSession.Load(repoA);
            string? targetOid = await ctx.ReadOidAsync(a, target).ConfigureAwait(false);
            if (session == null || session.Conflicts.Count != 1 || session.Conflicts[0].Oid != targetOid)
                throw new ScenarioFailure("xung đột phải đúng là đường tròn cả hai cùng dời");

            // Giải trong palette thật: chọn dòng (vẽ hình xem trước), Giữ của tôi, Áp dụng, Tạo commit merge.
            ResolvePalette palette = await CommandScenarios.OpenResolveByCommandAsync(a, "Còn 1 xung đột").ConfigureAwait(false);
            await CommandScenarios.PreviewFirstRowAsync(a, palette, r, "overlayAfterSelect", "Giữ của tôi").ConfigureAwait(false);
            Mark("openSelect");
            await UiThread.InvokeAsync(() => { ResolveCommand.LastFinishMergeMsForTest = -1; return true; }).ConfigureAwait(false);
            CommandRun finish = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Đã tạo commit merge" }, qsave: true,
                steps: new UiStep[]
                {
                    new DialogStep("cadgit - Lời nhắn merge", form =>
                    {
                        UiAutomation.Find<System.Windows.Forms.ComboBox>(form).Text = "Merge branch 'main'";
                        UiAutomation.Click(form, "Tạo commit merge");
                    }),
                },
                timeoutSeconds: 800,
                uiTrigger: () => UiAutomation.Click(palette.ViewForTest, "Áp dụng")).ConfigureAwait(false);
            Mark("applyToMerged");
            long finishMs = await UiThread.InvokeAsync(() => ResolveCommand.LastFinishMergeMsForTest).ConfigureAwait(false);
            r.Measurements["finishMergeMs"] = finishMs;
            r.Measurements["finish"] = finish.Tail(2);

            var failures = new List<string>();
            if (finishMs < 0) failures.Add("không đo được thời gian tạo commit merge");
            else if (finishMs >= finishLimitMs)
                failures.Add("tạo commit merge trên " + total + " object chậm: " + finishMs + " ms (giới hạn " + finishLimitMs + " ms)");
            await CommandScenarios.RequireNoOverlayAsync(a, r, "overlayAfterMerge", "tạo commit merge", failures).ConfigureAwait(false);
            bool shown = await UiThread.InvokeAsync(() => palette.ShownForTest).ConfigureAwait(false);
            if (shown) failures.Add("đã tạo commit merge mà palette giải xung đột vẫn hiện");
            if (MergeSession.Load(repoA) != null) failures.Add("còn merge dở sau commit merge");
            if (await ctx.EntityJsonAsync(a, repoA, target).ConfigureAwait(false) != mine)
                failures.Add("chọn giữ của tôi mà đường tròn không còn bản của tham-do");
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
            await RequireCleanAsync(ctx, r, a, repoA, "AfterMerge").ConfigureAwait(false);
            Mark("checks");

            string merge = repoA.Refs.ReadHead().Hash!;
            PushResult pushed = await ctx.PushAsync(repoA, ct).ConfigureAwait(false);
            Mark("mergePush");
            if (!pushed.Pushed) throw new ScenarioFailure("push sau merge không gửi gì");
            JToken detail = await ctx.ApiGetAsync("/repos/" + ctx.RemoteOwner + "/" + remote + "/commits/" + merge, ctx.Token, ct).ConfigureAwait(false);
            var parents = ((JArray?)detail["parents"] ?? new JArray()).Select(p => (string?)p ?? string.Empty).ToList();
            if (parents.Count != 2 || !parents.Contains(cA) || !parents.Contains(cB))
                throw new ScenarioFailure("commit merge trên server phải có hai cha (tham-do và thiet-ke), được " + parents.Count);
        }

        private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        private static string P(Point3d p) => Num(p.X) + "," + Num(p.Y) + "," + Num(p.Z);
    }
}
