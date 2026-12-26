using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Ui;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Presentation = CadGit.AutoCAD.Mapping.StatusPresentation;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Kịch bản của P5-25 cho suite `commands`. Lỗi được gom
    /// lại tới cuối kịch bản, để một lần chạy trên mã cũ cho thấy hết các mục hỏng.
    /// </summary>
    internal static class SmallFixScenarios
    {
        private static Line L(double x1, double y1, double x2, double y2) =>
            new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));

        private static void ThrowIfAny(List<string> failures)
        {
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        private static async Task<LocalRepo> RepoOfAsync(Document doc) =>
            LocalRepo.Open(CommandHelpers.RepoDirOf(await UiThread.InvokeAsync(() => doc.Name).ConfigureAwait(false)));

        /// <summary>Bấm một nút của palette; lỗi thoát ra khỏi trình xử lý nút được trả về dạng chữ.</summary>
        private static async Task<string> ClickAsync(Document doc, Func<Control> view, string button, List<string> output)
        {
            string escaped = string.Empty;
            CommandRun run = await CommandDriver.RunAsync(doc, string.Empty, null, null, allowError: true, uiTrigger: () =>
            {
                try
                {
                    UiAutomation.Click(view(), button);
                }
                catch (System.Exception ex) when (!(ex is ScenarioFailure))
                {
                    escaped = ex.GetType().Name + ": " + ex.Message;
                }
            }).ConfigureAwait(false);
            output.AddRange(run.Lines.Where(l => l.Trim().Length > 0));
            return escaped;
        }

        /// <summary>
        /// B9: trong CG_LOG, "Revert mục đã chọn" chạy được với object đã sửa (khóa của mục status
        /// là `handle:`); "Diff với bản làm việc" so với commit đang chọn; lỗi trong nút của
        /// CG_LOG và nút "Làm mới" của CG_STATUS thành dòng báo lỗi, không thoát ra luồng giao diện.
        /// </summary>
        internal static async Task LogActionsAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            string c1 = await ctx.CommitAllAsync(a, repo, "cmd: gốc").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "cmd: dời X").ConfigureAwait(false);
            string oidX = (await ctx.ReadOidAsync(a, h[0]).ConfigureAwait(false))!;

            await CommandDriver.RunAsync(a, "_.CG_LOG ", "CG_LOG", null).ConfigureAwait(false);
            Control View() => DocUiRegistry.Get(a).Log!.ViewForTest;
            Task SelectCommitAsync(int row) => UiThread.InvokeAsync(() =>
            {
                UiAutomation.ListWithHeader(View(), "Nhánh").Items[row].Selected = true;
            });
            Task TickAllChangesAsync() => UiThread.InvokeAsync(() =>
            {
                foreach (ListViewItem item in UiAutomation.ListWithHeader(View(), "Thay đổi").Items) item.Checked = true;
            });

            // Diff với bản làm việc khi đang chọn commit gốc: X khác, dù bản vẽ trùng HEAD.
            await SelectCommitAsync(1).ConfigureAwait(false);
            var diffOut = new List<string>();
            string diffEscaped = await ClickAsync(a, View, "Diff với bản làm việc", diffOut).ConfigureAwait(false);
            r.Measurements["diffWithSelected"] = string.Join(" | ", diffOut) + diffEscaped;
            if (!diffOut.Any(l => l.Contains("Diff: 1 mục")) || !diffOut.Any(l => l.Contains(c1.Substring(0, 8))))
                failures.Add("diff với commit đang chọn " + c1.Substring(0, 8) + " phải có 1 mục và nêu commit, in: " + string.Join(" | ", diffOut) + diffEscaped);
            else
            {
                List<string[]> rows = await CommandScenarios.DiffRowsAsync(a).ConfigureAwait(false);
                if (rows.Count != 1 || rows[0][0] != Presentation.KindText(StatusKind.Modified) || rows[0][1] != Presentation.OidShort(oidX))
                    failures.Add("diff với commit đang chọn phải có đúng 1 dòng sửa X");
            }

            // Revert một object đã sửa, chọn từ danh sách thay đổi của commit.
            string headX = await ctx.EntityJsonAsync(a, repo, h[0]).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(4, 0, 0)).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[1], new Vector3d(4, 0, 0)).ConfigureAwait(false);
            await SelectCommitAsync(0).ConfigureAwait(false);
            await TickAllChangesAsync().ConfigureAwait(false);
            var revertOut = new List<string>();
            string revertEscaped = await ClickAsync(a, View, "Revert mục đã chọn", revertOut).ConfigureAwait(false);
            StatusResult after = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["revert"] = string.Join(" | ", revertOut) + revertEscaped + " status=" + Ctx.Describe(after);
            if (revertEscaped.Length > 0) failures.Add("revert từ CG_LOG: lỗi thoát ra luồng giao diện: " + revertEscaped);
            if (await ctx.EntityJsonAsync(a, repo, h[0]).ConfigureAwait(false) != headX) failures.Add("revert từ CG_LOG không đưa X về HEAD");
            if (after.Items.Count != 1 || after.Items[0].Handle != h[1]) failures.Add("revert từ CG_LOG phải để yên thay đổi khác, status: " + Ctx.Describe(after));

            // Chọn lại đúng mục đó khi không còn gì để bỏ: nói rõ, không lỗi.
            var nothingOut = new List<string>();
            string nothingEscaped = await ClickAsync(a, View, "Revert mục đã chọn", nothingOut).ConfigureAwait(false);
            r.Measurements["revertNothing"] = string.Join(" | ", nothingOut) + nothingEscaped;
            if (nothingEscaped.Length > 0 || !nothingOut.Any(l => l.Contains("không có thay đổi chưa commit")))
                failures.Add("revert mục không đổi phải nói rõ, in: " + string.Join(" | ", nothingOut) + nothingEscaped);

            // Đơn vị bản vẽ bị đổi thì việc tính status ném lỗi: từng nút phải báo, không ném ra ngoài.
            await CommandDriver.RunAsync(a, "_.CG_STATUS ", "CG_STATUS", new[] { "Trạng thái: " }).ConfigureAwait(false);
            await ctx.OnUi(a, () => { a.Database.Insunits = UnitsValue.Millimeters; return true; }).ConfigureAwait(false);
            foreach (string button in new[] { "Diff với bản làm việc", "Revert mục đã chọn", "Làm mới" })
            {
                var output = new List<string>();
                Func<Control> view = button == "Làm mới" ? () => DocUiRegistry.Get(a).Status!.ViewForTest : (Func<Control>)View;
                string escaped = await ClickAsync(a, view, button, output).ConfigureAwait(false);
                r.Measurements["error " + button] = string.Join(" | ", output) + escaped;
                if (escaped.Length > 0) failures.Add("nút '" + button + "': lỗi thoát ra luồng giao diện: " + escaped);
                else if (!output.Any(l => l.IndexOf("đơn vị", StringComparison.OrdinalIgnoreCase) >= 0)) failures.Add("nút '" + button + "' không báo lỗi: " + string.Join(" | ", output));
            }
            ThrowIfAny(failures);
        }

        /// <summary>
        /// đóng palette bằng nút X của khung xóa hình tạm và bỏ palette, kể cả khi bản vẽ khác
        /// đang hiện; bấm đúp một dòng của CG_DIFF đưa khung nhìn tới object.
        /// </summary>
        internal static async Task PaletteCloseAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(5000, 5000, 5010, 5000) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "cmd: gốc").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[1], new Vector3d(0, 1, 0)).ConfigureAwait(false);

            await CommandDriver.RunAsync(a, "_.CG_DIFF ", "CG_DIFF", new[] { "Diff: 1 mục" }).ConfigureAwait(false);
            await CommandDriver.RunAsync(a, "_.ZOOM _W -100,-100 100,100 ", "ZOOM", null).ConfigureAwait(false);
            Point3d centre = await UiThread.InvokeAsync(() =>
            {
                ((ChangeList)UiAutomation.ListWithHeader(DocUiRegistry.Get(a).Diff!.ViewForTest, "Thay đổi")).Activate(0);
                return (Point3d)AcApp.GetSystemVariable("VIEWCTR");
            }).ConfigureAwait(false);
            r.Measurements["centreAfterRow"] = centre.X.ToString("F0") + "," + centre.Y.ToString("F0");
            if (Math.Abs(centre.X - 5005) > 50 || Math.Abs(centre.Y - 5001) > 50) failures.Add("bấm đúp dòng CG_DIFF không zoom tới object, tâm " + centre);

            async Task CheckAsync(string name, Action hide, Func<bool> stillThere)
            {
                int before = await UiThread.InvokeAsync(() => DocUiRegistry.Get(a).TransientCountForTest).ConfigureAwait(false);
                int failuresBefore = await UiThread.InvokeAsync(() => DocUiRegistry.Get(a).EraseFailuresForTest).ConfigureAwait(false);
                await UiThread.InvokeAsync(hide).ConfigureAwait(false);
                await Task.Delay(500).ConfigureAwait(false);
                // Hình tạm của bản vẽ không hiện chỉ gỡ được khi nó hiện lại; người dùng cũng chỉ thấy lúc đó.
                await ctx.ActivateAsync(a).ConfigureAwait(false);
                await Task.Delay(500).ConfigureAwait(false);
                var now = await UiThread.InvokeAsync(() => (DocUiRegistry.Get(a).TransientCountForTest, stillThere())).ConfigureAwait(false);
                r.Measurements[name] = "hình tạm " + before + " → " + now.Item1 + ", palette còn trong sổ: " + now.Item2;
                if (before == 0 && name != "CG_LOG") failures.Add(name + ": kịch bản dựng sai, chưa có hình tạm");
                int eraseFailures = await UiThread.InvokeAsync(() => DocUiRegistry.Get(a).EraseFailuresForTest).ConfigureAwait(false) - failuresBefore;
                if (eraseFailures != 0) failures.Add(name + ": AutoCAD không gỡ được " + eraseFailures + " hình tạm");
                if (now.Item1 != 0) failures.Add(name + ": đóng bằng X còn " + now.Item1 + " hình tạm");
                if (now.Item2) failures.Add(name + ": đóng bằng X mà palette chưa được bỏ");
            }

            await CheckAsync("CG_DIFF", () => DocUiRegistry.Get(a).Diff!.HideFrameForTest(), () => DocUiRegistry.Get(a).Diff != null).ConfigureAwait(false);
            await CommandDriver.RunAsync(a, "_.CG_LOG ", "CG_LOG", null).ConfigureAwait(false);
            await CheckAsync("CG_LOG", () => DocUiRegistry.Get(a).Log!.HideFrameForTest(), () => DocUiRegistry.Get(a).Log != null).ConfigureAwait(false);
            await CommandDriver.RunAsync(a, "_.CG_STATUS ", "CG_STATUS", new[] { "Trạng thái: 1 mục" }).ConfigureAwait(false);
            await UiThread.InvokeAsync(() =>
                ((ChangeList)UiAutomation.ListWithHeader(DocUiRegistry.Get(a).Status!.ViewForTest, "Trạng thái")).Activate(0)).ConfigureAwait(false);
            await CheckAsync("CG_STATUS", () => DocUiRegistry.Get(a).Status!.HideFrameForTest(), () => DocUiRegistry.Get(a).Status != null).ConfigureAwait(false);

            // Bản vẽ khác đang hiện: vẫn phải dọn đúng bản vẽ của palette.
            await CommandDriver.RunAsync(a, "_.CG_DIFF ", "CG_DIFF", new[] { "Diff: 1 mục" }).ConfigureAwait(false);
            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            await ctx.ActivateAsync(b).ConfigureAwait(false);
            await CheckAsync("CG_DIFF, bản vẽ khác đang hiện", () => DocUiRegistry.Get(a).Diff!.HideFrameForTest(), () => DocUiRegistry.Get(a).Diff != null).ConfigureAwait(false);

            // Mở lại được sau khi đóng bằng X.
            await CommandDriver.RunAsync(a, "_.CG_DIFF ", "CG_DIFF", new[] { "Diff: 1 mục" }).ConfigureAwait(false);
            if ((await CommandScenarios.DiffRowsAsync(a).ConfigureAwait(false)).Count != 1) failures.Add("CG_DIFF sau khi đóng bằng X không hiện lại đủ dòng");
            ThrowIfAny(failures);
        }

        /// <summary>
        /// C2: đổi máy chủ không gửi token cũ sang máy chủ mới; kho nhớ máy chủ của nó và lệnh
        /// mạng đi tới đó, nói rõ khi khác máy chủ đang cấu hình; đăng nhập hỏng không làm mất
        /// token tốt; tệp token kiểu cũ (một token) vẫn dùng được với máy chủ đang cấu hình.
        /// </summary>
        internal static async Task ServerTokenAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            string real = ctx.ServerUrl.TrimEnd('/');
            string remote = ctx.RequireRemote();
            // Tệp token như bản trước P5-25 ghi: base64 của DPAPI của đúng một token.
            byte[] legacy = ProtectedData.Protect(Encoding.UTF8.GetBytes(ctx.Token), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(CredentialStore.FilePath(), Encoding.ASCII.GetBytes(Convert.ToBase64String(legacy)));

            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false);
            LocalRepo repoA = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoA, "cmd: gốc").ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            await CommandDriver.RunAsync(b, "_.CG_CLONE ", "CG_CLONE", new[] { "Đã clone, HEAD" }, qsave: true, steps: new UiStep[]
            {
                CommandScenarios.RepoPick("cadgit - Chọn kho bản vẽ cho CG_CLONE", ctx.RemoteOwner + "/" + remote),
            }).ConfigureAwait(false);
            string? url = (await RepoOfAsync(b).ConfigureAwait(false)).Config.Remote?.Url;
            r.Measurements["urlAfterClone"] = url;
            if (url != real) failures.Add("CG_CLONE phải ghi máy chủ " + real + " vào kho, ghi '" + url + "'");
            await ctx.AddEntitiesAsync(b, "SELFTEST", (db, tr) => new Entity[] { L(0, 9, 10, 9) }).ConfigureAwait(false);
            string c2 = await ctx.CommitAllAsync(b, await RepoOfAsync(b).ConfigureAwait(false), "cmd: thêm một đường").ConfigureAwait(false);

            string[] outcomes = { "Đã fetch xong", "Đã push", "Chưa đăng nhập", "Lỗi", "không cần push" };
            using (var fake = new FakeServer())
            {
                await ConfigureAsync(b, fake.Url).ConfigureAwait(false);

                CommandRun fetch = await CommandDriver.RunAsync(b, "_.CG_FETCH ", "CG_FETCH", outcomes, allowError: true).ConfigureAwait(false);
                r.Measurements["fetchOtherServer"] = fetch.Tail(3);
                if (!fetch.Has("Đã fetch xong")) failures.Add("CG_FETCH phải tới máy chủ của kho, in: " + fetch.Tail(3));
                if (!fetch.Has(real) || !fetch.Has(fake.Url)) failures.Add("CG_FETCH phải nói kho dùng máy chủ khác máy chủ đang cấu hình, in: " + fetch.Tail(3));
                CommandRun push = await CommandDriver.RunAsync(b, "_.CG_PUSH ", "CG_PUSH", outcomes, allowError: true).ConfigureAwait(false);
                r.Measurements["pushOtherServer"] = push.Tail(3);
                if (!push.Has("Đã push " + c2.Substring(0, 8))) failures.Add("CG_PUSH phải tới máy chủ của kho, in: " + push.Tail(3));

                // Kho cũ chưa ghi máy chủ: dùng máy chủ đang cấu hình, nơi chưa đăng nhập.
                CommandRun legacyFetch = await CommandDriver.RunAsync(a, "_.CG_FETCH ", "CG_FETCH", outcomes, allowError: true).ConfigureAwait(false);
                r.Measurements["legacyRepoOtherServer"] = legacyFetch.Tail(3);
                if (!legacyFetch.Has("Chưa đăng nhập")) failures.Add("máy chủ mới chưa đăng nhập thì phải báo, in: " + legacyFetch.Tail(3));
                r.Measurements["requestsWithTokenToNewServer"] = fake.WithToken;
                if (fake.WithToken != 0) failures.Add("token cũ bị gửi sang máy chủ mới " + fake.WithToken + " lần");

                // Đăng nhập hỏng ở máy chủ mới (token giả tự đặt, máy chủ giả trả 401).
                CommandRun bad = await CommandDriver.RunAsync(b, "_.CG_LOGIN ", "CG_LOGIN", new[] { "Token sai", "Đăng nhập: " }, allowError: true, steps: new UiStep[]
                {
                    new DialogStep("cadgit - Đăng nhập", form =>
                    {
                        UiAutomation.Find<TextBox>(form).Text = "cgt-gia-" + Guid.NewGuid().ToString("N");
                        UiAutomation.Click(form, "Đăng nhập");
                    }),
                }).ConfigureAwait(false);
                r.Measurements["badLoginNewServer"] = bad.Tail(2);
                if (!bad.Has("Token sai")) failures.Add("đăng nhập hỏng phải báo token sai, in: " + bad.Tail(2));
            }

            // Quay lại máy chủ cũ: vẫn đăng nhập, không phải nhập token lại.
            await ConfigureAsync(a, real).ConfigureAwait(false);
            CommandRun back = await CommandDriver.RunAsync(a, "_.CG_FETCH ", "CG_FETCH", outcomes, allowError: true).ConfigureAwait(false);
            r.Measurements["fetchAfterReturn"] = back.Tail(3);
            if (!back.Has("Đã fetch xong")) failures.Add("quay lại máy chủ cũ phải còn đăng nhập, in: " + back.Tail(3));
            ThrowIfAny(failures);
        }

        /// <summary>D1: CG_PUSH, CG_CLONE, CG_FETCH, CG_PULL báo số object trong hộp tiến trình.</summary>
        internal static async Task ProgressAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => Enumerable.Range(0, 40).Select(i => (Entity)L(0, i, 10, i)).ToArray()).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "cmd: 40 đường").ConfigureAwait(false);
            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);

            async Task CheckAsync(string command, string word, Func<Task> run)
            {
                var seen = new ConcurrentQueue<string>();
                ProgressWindow.ReportedForTest = seen;
                try
                {
                    await run().ConfigureAwait(false);
                    await Task.Delay(200).ConfigureAwait(false);
                }
                finally
                {
                    ProgressWindow.ReportedForTest = null;
                }
                r.Measurements[command] = string.Join(" | ", seen);
                if (!seen.Any(m => m.StartsWith(word, StringComparison.Ordinal) && m.Contains("object") && m.Any(char.IsDigit)))
                    failures.Add(command + " không báo tiến độ '" + word + " … object', có: " + string.Join(" | ", seen));
            }

            await CheckAsync("CG_PUSH", "Đang gửi", () => CommandDriver.RunAsync(a, "_.CG_PUSH ", "CG_PUSH", new[] { "Đã push" })).ConfigureAwait(false);
            await CheckAsync("CG_CLONE", "Đang tải", () => CommandDriver.RunAsync(b, "_.CG_CLONE ", "CG_CLONE", new[] { "Đã clone, HEAD" }, qsave: true, steps: new UiStep[]
            {
                CommandScenarios.RepoPick("cadgit - Chọn kho bản vẽ cho CG_CLONE", ctx.RemoteOwner + "/" + remote),
            })).ConfigureAwait(false);
            for (int i = 0; i < 2; i++)
            {
                string command = i == 0 ? "CG_FETCH" : "CG_PULL";
                double y = 100 + i;
                await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, y, 10, y) }).ConfigureAwait(false);
                await ctx.CommitAllAsync(a, repo, "cmd: thêm cho " + command).ConfigureAwait(false);
                await ctx.PushAsync(repo, ct).ConfigureAwait(false);
                await CheckAsync(command, "Đang tải", () => CommandDriver.RunAsync(b, "_." + command + " ", command,
                    new[] { i == 0 ? "Đã fetch xong" : "Đã cập nhật nhanh" }, qsave: i == 1)).ConfigureAwait(false);
            }
            ThrowIfAny(failures);
        }

        /// <summary>
        /// tắt tự QSAVE ở CG_CONFIG thì CG_COMMIT không QSAVE; bỏ tick dòng layer mới mà vẫn
        /// tick object của nó thì hộp Commit nói rõ và chưa đóng.
        /// </summary>
        internal static async Task AutoSaveLayerAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            string h = (await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false))[0];
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            // Như kho do CG_INIT và CG_CLONE tạo.
            repo.Config.AutoSave = true;
            repo.SaveConfig();
            try
            {
                await UiThread.InvokeAsync(() => PluginCommands.SaveServerConfig(ctx.ServerUrl.TrimEnd('/'), false)).ConfigureAwait(false);
                int saves = 0;
                CommandEventHandler ended = (s, e) =>
                {
                    if ((e.GlobalCommandName ?? string.Empty).ToUpperInvariant() == "QSAVE") saves++;
                };
                await UiThread.InvokeAsync(() => a.CommandEnded += ended).ConfigureAwait(false);
                await CommandScenarios.CommitByCommandAsync(ctx, r, a, "cmd: tự lưu tắt", 1).ConfigureAwait(false);
                await Task.Delay(3000).ConfigureAwait(false);
                await UiThread.InvokeAsync(() => a.CommandEnded -= ended).ConfigureAwait(false);
                r.Measurements["qsaveWhenOff"] = saves;
                if (saves != 0) failures.Add("tắt tự QSAVE ở CG_CONFIG mà CG_COMMIT vẫn QSAVE");
            }
            finally
            {
                await UiThread.InvokeAsync(() => PluginCommands.SaveServerConfig(ctx.ServerUrl.TrimEnd('/'), true)).ConfigureAwait(false);
            }
            await ctx.MoveAsync(a, h, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await CommandScenarios.CommitByCommandAsync(ctx, r, a, "cmd: tự lưu bật", 1, qsave: true).ConfigureAwait(false);

            // Layer mới.
            await ctx.AddEntitiesAsync(a, "LAYER_MOI", (db, tr) => new Entity[] { L(0, 20, 10, 20) }).ConfigureAwait(false);
            await ctx.OnUi(a, () => { AddService.AddLayer(repo, new AcadWorkingTree(a.Database), "LAYER_MOI"); return true; }).ConfigureAwait(false);
            string shown = string.Empty;
            bool stayed = false;
            CommandRun run = await CommandDriver.RunAsync(a, "_.CG_COMMIT ", "CG_COMMIT", new[] { "Đã commit ", "Lỗi" }, allowError: true, steps: new UiStep[]
            {
                new DialogStep("cadgit - Commit", form =>
                {
                    var list = UiAutomation.Find<ListView>(form);
                    ListViewItem layerRow = list.Items.Cast<ListViewItem>().Single(i => i.SubItems[0].Text == Presentation.KindText(StatusKind.LayerModified));
                    layerRow.Checked = false;
                    UiAutomation.Find<ComboBox>(form).Text = "cmd: layer mới";
                    var before = UiAutomation.LabelTexts(form);
                    UiAutomation.Click(form, "Commit");
                    stayed = form.DialogResult == DialogResult.None;
                    if (!stayed) return;
                    shown = UiAutomation.NewLabelText(before, form);
                    layerRow.Checked = true;
                    UiAutomation.Click(form, "Commit");
                }),
            }).ConfigureAwait(false);
            r.Measurements["layerUnticked"] = "hộp còn mở: " + stayed + "; chữ trong hộp: " + shown + "; dòng lệnh: " + run.Tail(2);
            if (!stayed || !shown.Contains("LAYER_MOI")) failures.Add("bỏ tick layer mới phải báo ngay trong hộp, nêu tên layer; hộp: '" + shown + "', dòng lệnh: " + run.Tail(2));
            if (stayed && !run.Has("Đã commit ")) failures.Add("tick lại layer mới rồi mà không commit được: " + run.Tail(2));
            ThrowIfAny(failures);
        }

        /// <summary>D3: danh sách của CG_CLONE có kho chỉ được đọc và clone được; CG_INIT vẫn chỉ liệt kê kho được ghi.</summary>
        internal static async Task CloneReadonlyAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            await CommandScenarios.EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            string remote = ctx.RequireRemote();
            CommitAuthor owner;
            using (var client = new CadGitClient(ctx.ServerUrl, ctx.TokenB))
            {
                MeInfo me = await client.GetMeAsync(ct).ConfigureAwait(false);
                owner = new CommitAuthor(me.Id, me.Login);
            }
            string full = owner.Name + "/" + remote;
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            repo.Config.Remote!.Owner = owner.Name;
            repo.SaveConfig();
            string head = await ctx.CommitAllAsync(a, repo, "cmd: của chủ kho", owner).ConfigureAwait(false);
            await ctx.PushAsync(repo, ct, ctx.TokenB).ConfigureAwait(false);

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            await ctx.OnUi(b, () => { b.Database.Insunits = UnitsValue.Meters; return true; }).ConfigureAwait(false);
            bool initLists = true;
            await CommandDriver.RunAsync(b, "_.CG_INIT ", "CG_INIT", new[] { "Đã hủy" }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Chọn kho bản vẽ cho CG_INIT", form =>
                {
                    initLists = UiAutomation.Find<ListBox>(form).Items.Cast<object>().Any(i => (i?.ToString() ?? string.Empty).StartsWith(full, StringComparison.Ordinal));
                    UiAutomation.Click(form, "Hủy");
                }),
            }).ConfigureAwait(false);
            if (initLists) failures.Add("CG_INIT liệt kê kho chỉ được đọc " + full);

            int listed = 0;
            bool found = false;
            CommandRun clone = await CommandDriver.RunAsync(b, "_.CG_CLONE ", "CG_CLONE", new[] { "Đã clone, HEAD", "Đã hủy" }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Chọn kho bản vẽ cho CG_CLONE", form =>
                {
                    var box = UiAutomation.Find<ListBox>(form);
                    listed = box.Items.Count;
                    found = box.Items.Cast<object>().Any(i => (i?.ToString() ?? string.Empty).StartsWith(full, StringComparison.Ordinal));
                    if (found) UiAutomation.SelectListBoxItem(box, t => t.StartsWith(full, StringComparison.Ordinal));
                    UiAutomation.Click(form, found ? "Chọn" : "Hủy");
                }),
            }).ConfigureAwait(false);
            r.Measurements["listed"] = listed;
            r.Measurements["readonlyListed"] = found;
            r.Measurements["clone"] = clone.Tail(2);
            if (!found) failures.Add("CG_CLONE không liệt kê kho chỉ được đọc " + full);
            else if (!clone.Has("Đã clone, HEAD " + head.Substring(0, 8))) failures.Add("clone kho chỉ đọc chọn trong danh sách không xong: " + clone.Tail(2));
            else await Task.Delay(1500).ConfigureAwait(false); // chờ QSAVE của clone
            ThrowIfAny(failures);
        }

        private static async Task ConfigureAsync(Document doc, string url)
        {
            await CommandDriver.RunAsync(doc, "_.CG_CONFIG ", "CG_CONFIG", new[] { "Máy chủ trả lời" }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Cấu hình máy chủ", form =>
                {
                    UiAutomation.Find<TextBox>(form).Text = url;
                    UiAutomation.Click(form, "Lưu");
                }),
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Máy chủ giả trên loopback: `/health` trả 200, mọi thứ khác trả 401. Chỉ ĐẾM yêu cầu có
        /// kèm token, không giữ hay ghi giá trị token.
        /// </summary>
        private sealed class FakeServer : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private int _withToken;

            public FakeServer()
            {
                _listener.Start();
                Url = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptAsync);
            }

            public string Url { get; }

            public int WithToken => Volatile.Read(ref _withToken);

            public void Dispose() => _listener.Stop();

            private async Task AcceptAsync()
            {
                while (true)
                {
                    TcpClient client;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    }
                    catch (System.Exception)
                    {
                        return; // đã Stop
                    }
                    try
                    {
                        using (client)
                        using (var stream = client.GetStream())
                            await AnswerAsync(stream).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                    }
                }
            }

            private async Task AnswerAsync(NetworkStream stream)
            {
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    if (await stream.ReadAsync(one, 0, 1).ConfigureAwait(false) == 0) return;
                    head.Append((char)one[0]);
                }
                string[] lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Any(l => l.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))) Interlocked.Increment(ref _withToken);
                string? length = lines.FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                for (int left = length == null ? 0 : int.Parse(length.Substring(15)); left > 0; left--)
                {
                    if (await stream.ReadAsync(one, 0, 1).ConfigureAwait(false) == 0) return;
                }
                bool health = lines[0].Contains("/health");
                string body = health ? "{\"status\":\"ok\"}" : "{\"error\":{\"code\":\"unauthorized\",\"message\":\"gia\"}}";
                byte[] answer = Encoding.ASCII.GetBytes("HTTP/1.1 " + (health ? "200 OK" : "401 Unauthorized")
                    + "\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n" + body);
                await stream.WriteAsync(answer, 0, answer.Length).ConfigureAwait(false);
            }
        }
    }
}
