using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Ui.Overlay;
using CadGit.AutoCAD.Wt;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Text Aligned và Fit bị lật (`IsMirroredInX`, `IsMirroredInY`). Commit, lưu, đóng,
    /// mở lại, clone sang bản vẽ khác, rồi đổi kiểu lật và pull tại chỗ: sau mỗi bước `CG_STATUS` sạch,
    /// mã blob bằng commit, và chữ ở hai bản vẽ nằm cùng một chỗ.
    /// </summary>
    internal static class TextMirroredScenario
    {
        private const string Layer = "SELFTEST";

        /// <summary>Hai điểm đã làm tròn q6 nên góc, cỡ chữ, khung lệch cỡ 1e-6.</summary>
        private const double Tolerance = 1e-5;

        /// <summary>Nội dung chữ → kiểu lật; đợt hai đổi vòng để lần pull vừa bật vừa tắt từng cờ.</summary>
        private static readonly (string Name, TextHorizontalMode Mode, string First, string Second)[] Texts =
        {
            ("aligned-1", TextHorizontalMode.TextAlign, "", "x"),
            ("aligned-2", TextHorizontalMode.TextAlign, "x", "y"),
            ("aligned-3", TextHorizontalMode.TextAlign, "y", ""),
            ("fit-1", TextHorizontalMode.TextFit, "", "x"),
            ("fit-2", TextHorizontalMode.TextFit, "x", "y"),
            ("fit-3", TextHorizontalMode.TextFit, "y", ""),
        };

        private sealed class State
        {
            public string Mirror = string.Empty;
            public int HAlign;
            public double Rotation;

            /// <summary>Điểm đầu (3), điểm cuối (3), cao, hệ số rộng, khung bao (6).</summary>
            public double[] Values = new double[0];

            public override string ToString() =>
                "lật=" + (Mirror.Length == 0 ? "không" : Mirror) + " h=" + HAlign + " góc=" + Num(Rotation)
                + " " + string.Join(";", Values.Select(Num));
        }

        internal static async Task RunAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> handlesA = await ctx.AddEntitiesAsync(a, Layer, (db, tr) => Texts.Select((t, i) =>
            {
                var text = new DBText();
                text.SetDatabaseDefaults(db);
                text.Height = 2.5;
                text.TextString = t.Name;
                text.HorizontalMode = t.Mode;
                text.Position = Start(i);
                text.AlignmentPoint = End(i);
                return (Entity)text;
            }).ToList()).ConfigureAwait(false);
            r.Measurements["drawn"] = Dump(await StatesAsync(ctx, a).ConfigureAwait(false));
            await MirrorAsync(ctx, a, handlesA, second: false).ConfigureAwait(false);
            Dictionary<string, State> first = await StatesAsync(ctx, a).ConfigureAwait(false);
            r.Measurements["mirrored"] = Dump(first);
            RequireMirror("bản vẽ A", first, second: false, failures);

            LocalRepo repoA = await ctx.InitAsync(a, new[] { Layer }, remote).ConfigureAwait(false);
            string head = await ctx.CommitAllAsync(a, repoA, "selftest: chữ lật").ConfigureAwait(false);
            Dictionary<string, string> expected = Blobs(repoA, head);
            r.Measurements["blobs"] = new JArray(expected.Values.Select(h => (object)repoA.Objects.Get(h).Body).ToArray());
            await CheckAsync(ctx, r, "A sau commit", a, repoA, expected, failures).ConfigureAwait(false);

            // Lưu, đóng, mở lại: mọi giá trị AutoCAD đọc từ file phải như trước.
            await ctx.QsaveAsync(a).ConfigureAwait(false);
            a = await ctx.OpenPathAsync(await ctx.CloseDiscardAsync(a).ConfigureAwait(false)).ConfigureAwait(false);
            await CheckAsync(ctx, r, "A mở lại", a, repoA, expected, failures).ConfigureAwait(false);
            Compare("A trước và sau khi mở lại", first, await StatesAsync(ctx, a).ConfigureAwait(false), failures);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            // Clone: chữ được tạo mới từ blob.
            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            LocalRepo repoB = await ctx.CloneAsync(b, remote, ct).ConfigureAwait(false);
            await CheckAsync(ctx, r, "B sau clone", b, repoB, expected, failures).ConfigureAwait(false);
            Dictionary<string, State> cloned = await StatesAsync(ctx, b).ConfigureAwait(false);
            r.Measurements["cloned"] = Dump(cloned);
            Compare("A và bản clone B", first, cloned, failures);
            await RequireGhostsMatchAsync(ctx, r, b, "B sau clone", failures).ConfigureAwait(false);
            b = await ctx.OpenPathAsync(await ctx.CloseDiscardAsync(b).ConfigureAwait(false)).ConfigureAwait(false);
            await CheckAsync(ctx, r, "B mở lại", b, repoB, expected, failures).ConfigureAwait(false);

            // Pull: chữ được sửa tại chỗ, mỗi cờ có một lần bật và một lần tắt.
            var handlesB = new List<string>();
            foreach (string handle in handlesA)
                handlesB.Add(await ctx.SameObjectAsync(a, handle, b).ConfigureAwait(false));
            // AutoCAD chỉ tự tính lại góc của chữ hai điểm trong bản vẽ đang hiện, là bản vẽ người dùng sửa.
            await ctx.ActivateAsync(a).ConfigureAwait(false);
            await MirrorAsync(ctx, a, handlesA, second: true).ConfigureAwait(false);
            Dictionary<string, State> second = await StatesAsync(ctx, a).ConfigureAwait(false);
            r.Measurements["mirroredAgain"] = Dump(second);
            RequireMirror("bản vẽ A đợt hai", second, second: true, failures);
            head = await ctx.CommitAllAsync(a, repoA, "selftest: đổi kiểu lật").ConfigureAwait(false);
            expected = Blobs(repoA, head);
            await CheckAsync(ctx, r, "A sau khi đổi kiểu lật", a, repoA, expected, failures).ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            await ctx.PreviewPullAsync(repoB, ct).ConfigureAwait(false);
            await ctx.ActivateAsync(b).ConfigureAwait(false);
            PullResult pulled = await ctx.ApplyPullAsync(b, repoB).ConfigureAwait(false);
            if (pulled.Outcome != PullOutcome.FastForward || pulled.Head != head)
                failures.Add("pull phải cập nhật nhanh tới " + head.Substring(0, 8) + ", được " + pulled.Outcome + " " + pulled.Head);
            await CheckAsync(ctx, r, "B sau pull", b, repoB, expected, failures).ConfigureAwait(false);
            Dictionary<string, State> updated = await StatesAsync(ctx, b).ConfigureAwait(false);
            r.Measurements["pulled"] = Dump(updated);
            Compare("A và B sau pull", second, updated, failures);
            await RequireGhostsMatchAsync(ctx, r, b, "B sau pull", failures).ConfigureAwait(false);
            for (int i = 0; i < Texts.Length; i++)
            {
                if (await ctx.SameObjectAsync(a, handlesA[i], b).ConfigureAwait(false) != handlesB[i])
                    failures.Add(Texts[i].Name + ": pull đổi handle");
            }

            await ctx.QsaveAsync(b).ConfigureAwait(false);
            b = await ctx.OpenPathAsync(await ctx.CloseDiscardAsync(b).ConfigureAwait(false)).ConfigureAwait(false);
            await CheckAsync(ctx, r, "B mở lại sau pull", b, repoB, expected, failures).ConfigureAwait(false);
            Compare("B trước và sau khi mở lại", updated, await StatesAsync(ctx, b).ConfigureAwait(false), failures);
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        // Hai điểm nghiêng, nhiều chữ số lẻ: làm tròn q6 đổi được góc và khoảng cách.
        private static Point3d Start(int i) => new Point3d(0.70710678118 + 20.1234567891 * i, 1.41421356237, 0);

        private static Point3d End(int i) => Start(i) + new Vector3d(14.87024348801, 5.77350269189, 0);

        /// <summary>Như đổi ô Backward, Upside down của chữ đã vẽ trong bảng Properties.</summary>
        private static async Task MirrorAsync(Ctx ctx, Document doc, List<string> handles, bool second)
        {
            for (int i = 0; i < Texts.Length; i++)
            {
                string mirror = second ? Texts[i].Second : Texts[i].First;
                await ctx.EditAsync(doc, handles[i], (e, tr) =>
                {
                    var text = (DBText)e;
                    text.IsMirroredInX = mirror == "x";
                    text.IsMirroredInY = mirror == "y";
                }).ConfigureAwait(false);
            }
        }

        private static void RequireMirror(string what, Dictionary<string, State> states, bool second, List<string> failures)
        {
            foreach (var t in Texts)
            {
                string want = second ? t.Second : t.First;
                State got = states[t.Name];
                if (got.Mirror != want) failures.Add(what + ", " + t.Name + ": đặt lật '" + want + "' mà AutoCAD giữ '" + got.Mirror + "'");
                if (got.HAlign != (int)t.Mode) failures.Add(what + ", " + t.Name + ": kiểu căn đổi thành " + got.HAlign);
            }
        }

        private static Dictionary<string, string> Blobs(LocalRepo repo, string commit) =>
            repo.LoadSnapshot(commit).Objects.ToDictionary(p => p.Key, p => p.Value.Blob, StringComparer.Ordinal);

        /// <summary>Gõ thật `CG_STATUS` (0 mục) và so mã blob đọc từ bản vẽ với commit.</summary>
        private static async Task CheckAsync(Ctx ctx, ScenarioResult r, string when, Document doc, LocalRepo repo,
            Dictionary<string, string> expected, List<string> failures)
        {
            CommandRun run = await CommandDriver.RunAsync(doc, "_.CG_STATUS ", "CG_STATUS", new[] { "Trạng thái: " }).ConfigureAwait(false);
            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            Dictionary<string, string> now = await ctx.BlobsByOidAsync(doc, repo).ConfigureAwait(false);
            int same = expected.Count(p => now.TryGetValue(p.Key, out string? blob) && blob == p.Value);
            r.Measurements[when] = run.Tail(1) + " blob giống " + same + "/" + expected.Count;
            if (!run.Has("Trạng thái: 0 mục") || status.Items.Count != 0)
            {
                failures.Add(when + ": CG_STATUS phải sạch, được " + Ctx.Describe(status));
                r.Measurements[when + ", chi tiết"] = await ctx.DirtyDetailsAsync(doc, repo, status).ConfigureAwait(false);
            }
            if (expected.Count != Texts.Length || now.Count != expected.Count || same != expected.Count)
                failures.Add(when + ": mã blob giống commit " + same + "/" + expected.Count + ", bản vẽ có " + now.Count);
        }

        private static Task<Dictionary<string, State>> StatesAsync(Ctx ctx, Document doc) =>
            ctx.OnUiRead(doc, () =>
            {
                var result = new Dictionary<string, State>(StringComparer.Ordinal);
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                    foreach (ObjectId id in model)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is DBText text)) continue;
                        Point3d p = text.Position, q = text.AlignmentPoint;
                        Extents3d box = text.GeometricExtents;
                        result[text.TextString] = new State
                        {
                            Mirror = (text.IsMirroredInX ? "x" : string.Empty) + (text.IsMirroredInY ? "y" : string.Empty),
                            HAlign = (int)text.HorizontalMode,
                            Rotation = text.Rotation,
                            Values = new[]
                            {
                                p.X, p.Y, p.Z, q.X, q.Y, q.Z, text.Height, text.WidthFactor,
                                box.MinPoint.X, box.MinPoint.Y, box.MinPoint.Z, box.MaxPoint.X, box.MaxPoint.Y, box.MaxPoint.Z,
                            },
                        };
                    }
                    tr.Commit();
                }
                return result;
            });

        private static void Compare(string what, Dictionary<string, State> x, Dictionary<string, State> y, List<string> failures)
        {
            if (x.Count != Texts.Length || y.Count != Texts.Length)
                failures.Add(what + ": số Text " + x.Count + " và " + y.Count + ", phải " + Texts.Length);
            foreach (var pair in x)
            {
                if (!y.TryGetValue(pair.Key, out State? other)) continue;
                double turn = Math.IEEERemainder(pair.Value.Rotation - other.Rotation, 2.0 * Math.PI);
                double diff = pair.Value.Values.Zip(other.Values, (m, n) => Math.Abs(m - n)).Concat(new[] { Math.Abs(turn) }).Max();
                if (pair.Value.Mirror != other.Mirror || pair.Value.HAlign != other.HAlign || diff > Tolerance)
                    failures.Add(what + ", " + pair.Key + " lệch " + Num(diff) + ": " + pair.Value + " và " + other);
            }
        }

        /// <summary>
        /// Hình tạm của `CG_DIFF`, `CG_LOG`, `CG_RESOLVE` dựng từ blob của mỗi Text phải nằm đúng chỗ của Text đó.
        /// </summary>
        internal static async Task RequireGhostsMatchAsync(Ctx ctx, ScenarioResult r, Document doc, string when, List<string> failures)
        {
            await ctx.ActivateAsync(doc).ConfigureAwait(false);
            Dictionary<string, double> diffs = await ctx.OnUiRead(doc, () =>
            {
                var result = new Dictionary<string, double>(StringComparer.Ordinal);
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var ghosts = new GhostFactory(doc.Database, tr);
                    var model = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                    foreach (ObjectId id in model)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is DBText text)) continue;
                        ReadEntity read = AcadReader.Read(text, tr);
                        using (Entity ghost = ghosts.CreateAll(new JObject { ["type"] = read.Type, ["geom"] = read.Geom, ["props"] = read.Props }).Single())
                        {
                            Extents3d x = text.GeometricExtents, y = ghost.GeometricExtents;
                            result[text.TextString] = Math.Max(x.MinPoint.DistanceTo(y.MinPoint), x.MaxPoint.DistanceTo(y.MaxPoint));
                        }
                    }
                    tr.Commit();
                }
                return result;
            }).ConfigureAwait(false);
            r.Measurements[when + ", hình tạm lệch"] = JObject.FromObject(diffs);
            if (diffs.Count == 0) failures.Add(when + ": không có Text để dựng hình tạm");
            foreach (var pair in diffs.Where(p => !(p.Value <= Tolerance)))
                failures.Add(when + ": hình tạm của " + pair.Key + " lệch " + Num(pair.Value));
        }

        private static JObject Dump(Dictionary<string, State> states)
        {
            var o = new JObject();
            foreach (var pair in states) o[pair.Key] = pair.Value.ToString();
            return o;
        }

        private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    }
}
