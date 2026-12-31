using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using Presentation = CadGit.AutoCAD.Mapping.StatusPresentation;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Suite `commands`: gọi ĐÚNG TÊN lệnh `CG_*` qua dòng lệnh
    /// (`SendStringToExecute`, như người dùng gõ), trả lời từ khóa và chuỗi trên
    /// dòng lệnh, điền và bấm hộp thoại thật của lệnh như người dùng (`UiStep`),
    /// rồi kiểm kết quả thấy được: kho `.cadgit`, bản vẽ, server, chữ lệnh in ra
    /// trên dòng lệnh, nội dung palette. Phần dựng sẵn (vẽ entity, kho không remote,
    /// commit nền) dùng lại `Ctx` như hai suite kia; phần đang kiểm luôn đi qua lệnh.
    /// Cấu hình và token của plugin bị lệnh thay đổi; script lưu và trả lại sau suite.
    /// </summary>
    internal static class CommandScenarios
    {
        private const int DefaultTimeoutSeconds = 300;

        private sealed class Definition
        {
            public Definition(string id, string commands, Func<Ctx, ScenarioResult, CancellationToken, Task> body)
            {
                Id = id;
                Commands = commands;
                Body = body;
            }

            public string Id { get; }
            public string Commands { get; }
            public Func<Ctx, ScenarioResult, CancellationToken, Task> Body { get; }
        }

        private static readonly Definition[] Definitions =
        {
            new Definition("config", "CG_CONFIG", ConfigAsync),
            new Definition("login-logout", "CG_LOGIN CG_LOGOUT", LoginLogoutAsync),
            new Definition("init-to-pull", "CG_INIT..CG_PULL", InitToPullAsync),
            new Definition("log-diff", "CG_LOG CG_DIFF", LogDiffAsync),
            new Definition("branch-merge-resolve", "CG_BRANCH..RESOLVE", BranchMergeResolveAsync),
            new Definition("blame-revert", "CG_BLAME CG_REVERT", BlameRevertAsync),
            new Definition("untrack-cleanup", "CG_UNTRACK CLEANUP", UntrackCleanupAsync),
            new Definition("panel", "CG_PANEL CADGIT", PanelAsync),
            new Definition("resolve-overlay", "CG_RESOLVE xem trước", ResolveOverlayAsync),
            new Definition("resolve-partial", "CG_RESOLVE từng phần", ResolvePartialAsync),
            new Definition("merge-abort", "Hủy merge", MergeAbortAsync),
            new Definition("reapply-head", "Áp lại HEAD", RightDocumentScenarios.ReapplyHeadAsync),
            new Definition("clone-unfinished", "CG_CLONE dở, Hủy", RightDocumentScenarios.CloneUnfinishedAsync),
            new Definition("log-actions", "Nút của CG_LOG", SmallFixScenarios.LogActionsAsync),
            new Definition("palette-close", "Đóng palette bằng X", SmallFixScenarios.PaletteCloseAsync),
            new Definition("server-token", "Token theo máy chủ", SmallFixScenarios.ServerTokenAsync),
            new Definition("progress", "Tiến độ mạng", SmallFixScenarios.ProgressAsync),
            new Definition("autosave-layer", "AutoSave, layer mới", SmallFixScenarios.AutoSaveLayerAsync),
            new Definition("clone-readonly", "CG_CLONE kho chỉ đọc", SmallFixScenarios.CloneReadonlyAsync),
            new Definition("origin-branch", "CG_SWITCH CG_MERGE nhánh origin", OriginBranchAsync),
            new Definition("resolve-table", "CG_RESOLVE tick, lọc", ResolveTableScenarios.ResolveTableAsync),
            new Definition("resolve-2000", "CG_RESOLVE 2.000 dòng", ResolveTableScenarios.ResolveManyAsync),
            new Definition("commit-diff", "CG_LOG diff hai commit", ResolveTableScenarios.CommitDiffAsync),
            new Definition("resolve-other-drawing", "CG_RESOLVE hai bản vẽ", ResolveTableScenarios.OtherDrawingAsync),
            new Definition("block-overlay", "CG_DIFF CG_RESOLVE khối", BlockCommandScenarios.OverlayAsync),
            new Definition("block-editing", "BEDIT, REFEDIT", BlockCommandScenarios.EditingAsync),
            // Để lại một bản vẽ đang mở cho lúc thoát AutoCAD: luôn đứng cuối.
            new Definition("close-drawings", "Đóng bản vẽ còn hình tạm", CloseDrawingScenarios.CloseDrawingsAsync),
        };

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
            {
                // Chỉ đọc tài khoản của token; cấu hình và đăng nhập do kịch bản làm bằng lệnh.
                ok = await SelfTestRunner.StepAsync(steps, "me", cfg, async ct =>
                {
                    using (var client = new CadGitClient(cfg.ServerUrl, cfg.Token))
                    {
                        var me = await client.GetMeAsync(ct).ConfigureAwait(false);
                        author = new CommitAuthor(me.Id, me.Login);
                    }
                }).ConfigureAwait(false);
            }

            if (ok)
            {
                foreach (Definition def in Definitions.Where(d => cfg.Runs(d.Id)))
                {
                    var current = def;
                    ScenarioResult result = await SelfTestRunner.ScenarioAsync(
                        current.Id, current.Commands, DefaultTimeoutSeconds,
                        async (r, ct) =>
                        {
                            var ctx = new Ctx(cfg, current.Id, author);
                            try
                            {
                                await current.Body(ctx, r, ct).ConfigureAwait(false);
                            }
                            finally
                            {
                                await UiThread.InvokeAsync(() => UiAutomation.DismissAll()).ConfigureAwait(false);
                                await ctx.CloseAllAsync().ConfigureAwait(false);
                            }
                        }).ConfigureAwait(false);
                    scenarios.Add(result);
                }
            }
            await UiThread.InvokeAsync(() =>
            {
                if (PanelCommand.Current != null) PanelCommand.Current.ShownForTest = false;
            }).ConfigureAwait(false);

            bool all = ok && scenarios.Count == Definitions.Count(d => cfg.Runs(d.Id)) && scenarios.All(s => s.Ok);
            if (!SelfTestRunner.AddDiagnostics(steps)) all = false;
            SelfTestRunner.WriteResult(cfg, steps, scenarios, all, started);
        }

        // ================================================================ kịch bản

        /// <summary>CG_CONFIG: hộp hiện URL đang lưu; URL sai bị chặn; máy chủ không trả lời thì không lưu; lưu và đọc lại.</summary>
        private static async Task ConfigAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            const string Sentinel = "http://127.0.0.1:9";
            const string Unreachable = "http://127.0.0.1:1";
            if (!PluginSettings.TryNormalizeServerUrl(ctx.ServerUrl, out string expectedUrl, out string normError))
                throw new ScenarioFailure("URL của script không hợp lệ: " + normError);
            // Dựng sẵn một cấu hình khác hẳn để việc đọc lại có nghĩa.
            await UiThread.InvokeAsync(() =>
            {
                var s = PluginSettings.Load();
                s.ServerUrl = Sentinel;
                s.AutoSaveQsave = true;
                s.Save();
            }).ConfigureAwait(false);

            string shown = string.Empty;
            string invalidError = string.Empty;
            CommandRun unreachable = await CommandDriver.RunAsync(a, "_.CG_CONFIG ", "CG_CONFIG",
                new[] { "Không nối được tới máy chủ", "Máy chủ trả lời" }, steps: new UiStep[]
                {
                    new DialogStep("cadgit - Cấu hình máy chủ", form =>
                    {
                        var box = UiAutomation.Find<TextBox>(form);
                        shown = box.Text;
                        var before = UiAutomation.LabelTexts(form);
                        box.Text = "ftp://khong-hop-le";
                        UiAutomation.Click(form, "Lưu");
                        if (form.DialogResult != DialogResult.None)
                            throw new ScenarioFailure("URL ftp:// mà hộp CG_CONFIG vẫn nhận");
                        invalidError = UiAutomation.NewLabelText(before, form);
                        box.Text = Unreachable;
                        UiAutomation.Click(form, "Lưu");
                    }),
                }).ConfigureAwait(false);
            PluginSettings afterUnreachable = PluginSettings.Load();
            r.Measurements["dialogShowedSaved"] = shown;
            r.Measurements["invalidUrlError"] = invalidError;
            r.Measurements["unreachableOutput"] = unreachable.Tail(3);
            r.Measurements["afterUnreachable"] = afterUnreachable.ServerUrl;

            CommandRun save = await CommandDriver.RunAsync(a, "_.CG_CONFIG ", "CG_CONFIG",
                new[] { "Máy chủ trả lời", "Không nối được tới máy chủ" }, steps: new UiStep[]
                {
                    new DialogStep("cadgit - Cấu hình máy chủ", form =>
                    {
                        UiAutomation.Find<TextBox>(form).Text = ctx.ServerUrl.TrimEnd('/') + "/";
                        UiAutomation.Find<CheckBox>(form).Checked = false;
                        UiAutomation.Click(form, "Lưu");
                    }),
                }).ConfigureAwait(false);
            PluginSettings afterSave = PluginSettings.Load();
            r.Measurements["saveOutput"] = save.Tail(3);
            r.Measurements["afterSave"] = afterSave.ServerUrl + " autoSave=" + afterSave.AutoSaveQsave;

            string shownAgain = string.Empty;
            bool checkboxShown = true;
            CommandRun restore = await CommandDriver.RunAsync(a, "_.CG_CONFIG ", "CG_CONFIG",
                new[] { "Máy chủ trả lời", "Không nối được tới máy chủ" }, steps: new UiStep[]
                {
                    new DialogStep("cadgit - Cấu hình máy chủ", form =>
                    {
                        shownAgain = UiAutomation.Find<TextBox>(form).Text;
                        var check = UiAutomation.Find<CheckBox>(form);
                        checkboxShown = check.Checked;
                        check.Checked = true;
                        UiAutomation.Click(form, "Lưu");
                    }),
                }).ConfigureAwait(false);
            PluginSettings afterRestore = PluginSettings.Load();
            r.Measurements["dialogShowedAfterSave"] = shownAgain + " autoSave=" + checkboxShown;
            r.Measurements["afterRestore"] = afterRestore.ServerUrl + " autoSave=" + afterRestore.AutoSaveQsave;

            var failures = new List<string>();
            if (shown != Sentinel) failures.Add("hộp CG_CONFIG phải hiện URL đang lưu " + Sentinel + ", hiện '" + shown + "'");
            if (invalidError.Length == 0) failures.Add("URL ftp:// không hiện lời báo lỗi trong hộp");
            if (!unreachable.Has("Không nối được tới máy chủ")) failures.Add("máy chủ không trả lời mà lệnh in: " + unreachable.Tail(3));
            if (afterUnreachable.ServerUrl != Sentinel) failures.Add("máy chủ không trả lời mà URL vẫn bị lưu: " + afterUnreachable.ServerUrl);
            if (!save.Has("Đã lưu: " + expectedUrl)) failures.Add("lưu URL đúng mà lệnh in: " + save.Tail(3));
            if (afterSave.ServerUrl != expectedUrl || afterSave.AutoSaveQsave)
                failures.Add("đọc lại sau lưu phải là " + expectedUrl + " autoSave=False, được " + afterSave.ServerUrl + " autoSave=" + afterSave.AutoSaveQsave);
            if (shownAgain != expectedUrl || checkboxShown)
                failures.Add("mở lại CG_CONFIG phải hiện " + expectedUrl + " và ô tự QSAVE bỏ tick, hiện " + shownAgain + " autoSave=" + checkboxShown);
            if (afterRestore.ServerUrl != expectedUrl || !afterRestore.AutoSaveQsave)
                failures.Add("lần lưu cuối phải là " + expectedUrl + " autoSave=True, được " + afterRestore.ServerUrl + " autoSave=" + afterRestore.AutoSaveQsave);
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        /// <summary>CG_LOGIN (token sai, token đúng), CG_LOGOUT, lệnh cần đăng nhập sau khi đăng xuất.</summary>
        private static async Task LoginLogoutAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await EnsureServerAsync(ctx).ConfigureAwait(false);
            string remote = ctx.RequireRemote();
            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            await ctx.AddEntitiesAsync(b, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false);
            await ctx.InitAsync(b, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            string aName = await NameOf(a).ConfigureAwait(false);
            var failures = new List<string>();

            // 1. Đang đăng nhập mà nhập token sai: hộp chặn ô trống; server trả 401 thì token sai
            // không được lưu và token tốt trước đó còn nguyên (trước đó token tốt bị mất).
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            string emptyError = string.Empty;
            string badToken = "cgt-khong-hop-le-" + Guid.NewGuid().ToString("N");
            CommandRun bad = await CommandDriver.RunAsync(a, "_.CG_LOGIN ", "CG_LOGIN",
                new[] { "Token sai hoặc hết hạn", "Đăng nhập: " }, allowError: true, steps: new UiStep[]
                {
                    new DialogStep("cadgit - Đăng nhập", form =>
                    {
                        var before = UiAutomation.LabelTexts(form);
                        UiAutomation.Click(form, "Đăng nhập");
                        if (form.DialogResult != DialogResult.None)
                            throw new ScenarioFailure("ô token trống mà hộp CG_LOGIN vẫn nhận");
                        emptyError = UiAutomation.NewLabelText(before, form);
                        UiAutomation.Find<TextBox>(form).Text = badToken;
                        UiAutomation.Click(form, "Đăng nhập");
                    }),
                }).ConfigureAwait(false);
            r.Measurements["emptyTokenError"] = emptyError;
            r.Measurements["badTokenOutput"] = bad.Tail(3);
            r.Measurements["goodTokenKeptAfterBad"] = CredentialStore.LoadToken(ctx.ServerUrl) == ctx.Token;
            if (emptyError.Length == 0) failures.Add("ô token trống không hiện lời báo");
            if (!bad.Has("Token sai hoặc hết hạn")) failures.Add("token sai mà lệnh in: " + bad.Tail(3));
            if (CredentialStore.LoadToken(ctx.ServerUrl) == badToken) failures.Add("token sai vẫn còn lưu sau 401");
            else if (CredentialStore.LoadToken(ctx.ServerUrl) != ctx.Token) failures.Add("đăng nhập hỏng làm mất token tốt trước đó");

            // 2. Token đúng.
            CommandRun good = await LoginAsync(ctx, a).ConfigureAwait(false);
            PluginSettings afterLogin = PluginSettings.Load();
            bool tokenSaved = CredentialStore.LoadToken(ctx.ServerUrl) == ctx.Token;
            r.Measurements["loginOutput"] = good.Tail(2);
            r.Measurements["tokenSavedMatches"] = tokenSaved;
            r.Measurements["author"] = afterLogin.AuthorId + "/" + afterLogin.AuthorName;
            if (!tokenSaved) failures.Add("sau CG_LOGIN token lưu trên máy không phải token vừa nhập");
            if (afterLogin.AuthorId != ctx.Author.Id || afterLogin.AuthorName != ctx.Author.Name)
                failures.Add("tác giả commit sau CG_LOGIN phải là " + ctx.Author.Name + ", được " + afterLogin.AuthorName);

            // 3. Đăng xuất.
            CommandRun logout = await CommandDriver.RunAsync(a, "_.CG_LOGOUT ", "CG_LOGOUT", new[] { "Đã đăng xuất" }).ConfigureAwait(false);
            r.Measurements["logoutOutput"] = logout.Tail(2);
            r.Measurements["credentialFileAfterLogout"] = File.Exists(CredentialStore.FilePath());
            if (CredentialStore.LoadToken(ctx.ServerUrl) != null || File.Exists(CredentialStore.FilePath()))
                failures.Add("sau CG_LOGOUT vẫn còn token trên máy");

            // 4. Lệnh cần đăng nhập phải nói rõ là chưa đăng nhập.
            string[] outcomes = { "Chưa đăng nhập", "Token sai", "Lỗi", "Đã clone", "Đã fetch" };
            CommandRun clone = await CommandDriver.RunAsync(a, "_.CG_CLONE ", "CG_CLONE", outcomes, allowError: true).ConfigureAwait(false);
            r.Measurements["cloneAfterLogout"] = clone.Tail(3);
            if (!clone.Has("Chưa đăng nhập. Chạy CG_LOGIN trước."))
                failures.Add("CG_CLONE sau CG_LOGOUT phải báo chưa đăng nhập, in: " + clone.Tail(3));
            if (Directory.Exists(CommandHelpers.RepoDirOf(aName)))
                failures.Add("CG_CLONE sau CG_LOGOUT vẫn tạo kho");
            CommandRun fetch = await CommandDriver.RunAsync(b, "_.CG_FETCH ", "CG_FETCH", outcomes, allowError: true).ConfigureAwait(false);
            r.Measurements["fetchAfterLogout"] = fetch.Tail(3);
            if (!fetch.Has("Chưa đăng nhập. Chạy CG_LOGIN trước."))
                failures.Add("CG_FETCH sau CG_LOGOUT phải báo chưa đăng nhập, in: " + fetch.Tail(3));

            // 5. Đăng nhập lại cho các kịch bản sau.
            await LoginAsync(ctx, a).ConfigureAwait(false);
            if (CredentialStore.LoadToken(ctx.ServerUrl) != ctx.Token) failures.Add("đăng nhập lại không lưu token");
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        /// <summary>Một vòng đủ bằng lệnh: CG_INIT, CG_ADD, CG_STATUS, CG_COMMIT, CG_PUSH, CG_CLONE, CG_DIFF, CG_FETCH, CG_PULL.</summary>
        private static async Task InitToPullAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            string remote = ctx.RequireRemote();
            string full = ctx.RemoteOwner + "/" + remote;
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5), L(0, 10, 10, 10) }).ConfigureAwait(false);
            h.AddRange(await ctx.AddEntitiesAsync(a, "OTHER", (db, tr) => new Entity[] { new Circle(new Point3d(30, 0, 0), Vector3d.ZAxis, 3.0) }).ConfigureAwait(false));
            await ctx.OnUi(a, () => { a.Database.Insunits = UnitsValue.Meters; return true; }).ConfigureAwait(false);
            string aName = await NameOf(a).ConfigureAwait(false);

            // CG_INIT: chọn kho bằng ô nhập tay, chỉ theo dõi SELFTEST.
            CommandRun init = await CommandDriver.RunAsync(a, "_.CG_INIT ", "CG_INIT", new[] { "Đã tạo kho" }, qsave: true, steps: new UiStep[]
            {
                RepoPick("cadgit - Chọn kho bản vẽ cho CG_INIT", full),
                new DialogStep("cadgit - Chọn layer theo dõi", form =>
                {
                    UiAutomation.CheckOnly(UiAutomation.Find<CheckedListBox>(form), "SELFTEST");
                    UiAutomation.Click(form, "Xong");
                }),
            }).ConfigureAwait(false);
            LocalRepo repo = LocalRepo.Open(CommandHelpers.RepoDirOf(aName));
            r.Measurements["init"] = init.Tail(2);
            r.Measurements["trackedAfterInit"] = string.Join(",", repo.Config.TrackedLayers);
            if (repo.Config.Remote == null || repo.Config.Remote.Owner != ctx.RemoteOwner || repo.Config.Remote.Repo != remote)
                throw new ScenarioFailure("CG_INIT không gắn remote " + full);
            if (repo.Config.Remote.Url != ctx.ServerUrl.TrimEnd('/'))
                throw new ScenarioFailure("CG_INIT phải ghi máy chủ vào kho, ghi '" + repo.Config.Remote.Url + "'");
            if (repo.Config.TrackedLayers.Count != 1 || repo.Config.TrackedLayers[0] != "SELFTEST")
                throw new ScenarioFailure("CG_INIT phải theo dõi đúng SELFTEST, được " + string.Join(",", repo.Config.TrackedLayers));

            // CG_ADD: thêm OTHER.
            CommandRun add = await CommandDriver.RunAsync(a, "_.CG_ADD ", "CG_ADD", new[] { "Đã theo dõi 1 layer" }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Thêm layer theo dõi", form =>
                {
                    UiAutomation.CheckOnly(UiAutomation.Find<CheckedListBox>(form), "OTHER");
                    UiAutomation.Click(form, "Xong");
                }),
            }).ConfigureAwait(false);
            repo = LocalRepo.Open(CommandHelpers.RepoDirOf(aName));
            r.Measurements["trackedAfterAdd"] = string.Join(",", repo.Config.TrackedLayers);
            if (!repo.Config.TrackedLayers.Contains("OTHER") || !repo.Config.TrackedLayers.Contains("SELFTEST"))
                throw new ScenarioFailure("CG_ADD phải thêm OTHER, đang theo dõi " + string.Join(",", repo.Config.TrackedLayers));

            // CG_STATUS: dòng lệnh và palette khớp StatusService.
            await RequireStatusPaletteMatchesAsync(ctx, r, a, "New", 4).ConfigureAwait(false);

            // CG_COMMIT: lời nhắn trống bị chặn, rồi commit cả 4 mục.
            string c1 = await CommitByCommandAsync(ctx, r, a, "cmd: init-to-pull c1", 4, qsave: true, tryEmpty: true).ConfigureAwait(false);
            repo = LocalRepo.Open(CommandHelpers.RepoDirOf(aName));
            if (repo.LoadSnapshot(c1).Objects.Count != 4)
                throw new ScenarioFailure("commit đầu phải có 4 object, được " + repo.LoadSnapshot(c1).Objects.Count);
            await RequireCleanAsync(ctx, r, a, "AfterCommit").ConfigureAwait(false);

            // CG_PUSH: server có đúng HEAD.
            await PushByCommandAsync(ctx, r, a, remote, c1, ct, "push1").ConfigureAwait(false);

            // CG_CLONE vào bản vẽ trống thứ hai.
            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            string bName = await NameOf(b).ConfigureAwait(false);
            CommandRun clone = await CommandDriver.RunAsync(b, "_.CG_CLONE ", "CG_CLONE", new[] { "Đã clone, HEAD" }, qsave: true, steps: new UiStep[]
            {
                RepoPick("cadgit - Chọn kho bản vẽ cho CG_CLONE", full),
            }).ConfigureAwait(false);
            LocalRepo repoB = LocalRepo.Open(CommandHelpers.RepoDirOf(bName));
            r.Measurements["clone"] = clone.Tail(2);
            if (repoB.Refs.ReadHead().Hash != c1)
                throw new ScenarioFailure("HEAD bản clone phải là " + c1.Substring(0, 8) + ", được " + Short(repoB.Refs.ReadHead().Hash));
            await RequireCleanAsync(ctx, r, b, "CloneB").ConfigureAwait(false);
            await RequireSameObjectsAsync(ctx, a, b, "sau clone").ConfigureAwait(false);

            // CG_DIFF sau một sửa đã biết: đúng object đó, loại sửa.
            await ctx.MoveAsync(a, h[1], new Vector3d(0, 2, 0)).ConfigureAwait(false);
            string oidMoved = (await ctx.ReadOidAsync(a, h[1]).ConfigureAwait(false))!;
            CommandRun diff = await CommandDriver.RunAsync(a, "_.CG_DIFF ", "CG_DIFF", new[] { "Diff: " }).ConfigureAwait(false);
            List<string[]> diffRows = await DiffRowsAsync(a).ConfigureAwait(false);
            r.Measurements["diffWorking"] = diff.Tail(1) + " rows=" + string.Join(";", diffRows.Select(x => x[0] + " " + x[1]));
            RequireSingleRow(diff, diffRows, Presentation.KindText(StatusKind.Modified), oidMoved, "CG_DIFF");

            string c2 = await CommitByCommandAsync(ctx, r, a, "cmd: init-to-pull c2", 1, qsave: true).ConfigureAwait(false);
            await PushByCommandAsync(ctx, r, a, remote, c2, ct, "push2").ConfigureAwait(false);

            // CG_FETCH ở B: chỉ cập nhật ref remote, bản vẽ không đổi.
            string hB = await ctx.SameObjectAsync(a, h[1], b).ConfigureAwait(false);
            repoB = LocalRepo.Open(CommandHelpers.RepoDirOf(bName));
            string beforeFetch = await ctx.EntityJsonAsync(b, repoB, hB).ConfigureAwait(false);
            CommandRun fetch = await CommandDriver.RunAsync(b, "_.CG_FETCH ", "CG_FETCH", new[] { "Đã fetch xong." }).ConfigureAwait(false);
            repoB = LocalRepo.Open(CommandHelpers.RepoDirOf(bName));
            r.Measurements["fetch"] = fetch.Tail(3);
            if (repoB.Refs.ReadRemote("main") != c2)
                throw new ScenarioFailure("sau CG_FETCH origin/main phải là " + c2.Substring(0, 8) + ", được " + Short(repoB.Refs.ReadRemote("main")));
            if (repoB.Refs.ReadHead().Hash != c1)
                throw new ScenarioFailure("CG_FETCH không được dời HEAD");
            if (await ctx.EntityJsonAsync(b, repoB, hB).ConfigureAwait(false) != beforeFetch)
                throw new ScenarioFailure("CG_FETCH không được sửa bản vẽ");

            // CG_PULL ở B: cập nhật nhanh, bản vẽ có sửa của A.
            CommandRun pull = await CommandDriver.RunAsync(b, "_.CG_PULL ", "CG_PULL", new[] { "Đã cập nhật nhanh tới" }, qsave: true).ConfigureAwait(false);
            repoB = LocalRepo.Open(CommandHelpers.RepoDirOf(bName));
            r.Measurements["pull"] = pull.Tail(3);
            if (repoB.Refs.ReadHead().Hash != c2)
                throw new ScenarioFailure("sau CG_PULL HEAD B phải là " + c2.Substring(0, 8));
            await RequireCleanAsync(ctx, r, b, "AfterPull").ConfigureAwait(false);
            await RequireSameObjectsAsync(ctx, a, b, "sau pull").ConfigureAwait(false);
        }

        /// <summary>CG_LOG sau N commit; CG_DIFF với bản làm việc và giữa hai commit (nút của CG_LOG).</summary>
        private static async Task LogDiffAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5), L(0, 10, 10, 10) }).ConfigureAwait(false);
            await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            string[] messages = { "cmd: log 1 thêm ba đường", "cmd: log 2 dời X", "cmd: log 3 dời Y" };
            var commits = new List<string>();
            commits.Add(await CommitByCommandAsync(ctx, r, a, messages[0], 3).ConfigureAwait(false));
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            commits.Add(await CommitByCommandAsync(ctx, r, a, messages[1], 1).ConfigureAwait(false));
            await ctx.MoveAsync(a, h[1], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            commits.Add(await CommitByCommandAsync(ctx, r, a, messages[2], 1).ConfigureAwait(false));
            string oidX = (await ctx.ReadOidAsync(a, h[0]).ConfigureAwait(false))!;
            string oidZ = (await ctx.ReadOidAsync(a, h[2]).ConfigureAwait(false))!;

            // CG_LOG: N mục, mới trước, đúng lời nhắn và tác giả.
            await CommandDriver.RunAsync(a, "_.CG_LOG ", "CG_LOG", null).ConfigureAwait(false);
            List<string[]> logRows = await UiThread.InvokeAsync(() =>
            {
                LogPalette? log = DocUiRegistry.Get(a).Log;
                if (log == null || !log.ShownForTest) throw new ScenarioFailure("CG_LOG không mở palette lịch sử");
                return UiAutomation.Rows(UiAutomation.ListWithHeader(log.ViewForTest, "Nhánh"));
            }).ConfigureAwait(false);
            r.Measurements["logRows"] = new JArray(logRows.Select(x => (object)(x[1] + " " + x[2] + " " + x[3])).ToArray());
            if (logRows.Count != commits.Count)
                throw new ScenarioFailure("CG_LOG phải liệt kê " + commits.Count + " commit, được " + logRows.Count);
            for (int i = 0; i < commits.Count; i++)
            {
                string hash = commits[commits.Count - 1 - i];
                string message = messages[commits.Count - 1 - i];
                string[] row = logRows[i];
                if (row[1] != hash.Substring(0, 8) || row[2] != ctx.Author.Name || !row[3].StartsWith(message + " (", StringComparison.Ordinal))
                    throw new ScenarioFailure("dòng " + i + " của CG_LOG phải là " + hash.Substring(0, 8) + " " + ctx.Author.Name + " '" + message
                        + "', được " + string.Join(" / ", row));
            }

            // Chọn commit 2 trong palette: danh sách thay đổi là đúng X bị sửa.
            List<string[]> changeRows = await UiThread.InvokeAsync(() =>
            {
                var view = DocUiRegistry.Get(a).Log!.ViewForTest;
                UiAutomation.ListWithHeader(view, "Nhánh").Items[1].Selected = true;
                return UiAutomation.Rows(UiAutomation.ListWithHeader(view, "Thay đổi"));
            }).ConfigureAwait(false);
            r.Measurements["logChangesOfCommit2"] = new JArray(changeRows.Select(x => (object)string.Join(" ", x)).ToArray());
            if (changeRows.Count != 1 || !changeRows[0][0].StartsWith(Presentation.KindText(StatusKind.Modified) + ":", StringComparison.Ordinal)
                || changeRows[0][1] != Presentation.OidShort(oidX))
                throw new ScenarioFailure("chọn commit 2 trong CG_LOG phải hiện đúng 1 dòng sửa " + Presentation.OidShort(oidX));

            // Diff giữa hai commit (nút "So với commit khác…" của CG_LOG): c1..c2 chỉ có X.
            CommandRun between = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Diff: " },
                steps: new UiStep[]
                {
                    new DialogStep("cadgit - Chọn hai commit để so", form =>
                    {
                        var boxes = UiAutomation.All(form).OfType<ListBox>().OrderBy(x => x.Top).ToList();
                        if (boxes.Count != 2) throw new ScenarioFailure("hộp chọn commit phải có hai danh sách");
                        UiAutomation.SelectListBoxItem(boxes[0], t => t.StartsWith(commits[0].Substring(0, 8), StringComparison.Ordinal));
                        UiAutomation.SelectListBoxItem(boxes[1], t => t.StartsWith(commits[1].Substring(0, 8), StringComparison.Ordinal));
                        UiAutomation.Click(form, "So sánh");
                    }),
                },
                uiTrigger: () => UiAutomation.Click(DocUiRegistry.Get(a).Log!.ViewForTest, "So với commit khác…")).ConfigureAwait(false);
            List<string[]> betweenRows = await DiffRowsAsync(a).ConfigureAwait(false);
            r.Measurements["diffC1C2"] = between.Tail(1) + " rows=" + string.Join(";", betweenRows.Select(x => x[0] + " " + x[1]));
            RequireSingleRow(between, betweenRows, Presentation.KindText(StatusKind.Modified), oidX, "diff hai commit");

            // CG_DIFF với bản làm việc sau một sửa chưa commit: đúng Z.
            await ctx.MoveAsync(a, h[2], new Vector3d(3, 0, 0)).ConfigureAwait(false);
            CommandRun working = await CommandDriver.RunAsync(a, "_.CG_DIFF ", "CG_DIFF", new[] { "Diff: " }).ConfigureAwait(false);
            List<string[]> workingRows = await DiffRowsAsync(a).ConfigureAwait(false);
            r.Measurements["diffWorking"] = working.Tail(1) + " rows=" + string.Join(";", workingRows.Select(x => x[0] + " " + x[1]));
            RequireSingleRow(working, workingRows, Presentation.KindText(StatusKind.Modified), oidZ, "CG_DIFF");
        }

        /// <summary>CG_BRANCH (tạo, tên sai, xóa), CG_SWITCH, CG_MERGE có xung đột, CG_RESOLVE tới commit merge.</summary>
        private static async Task BranchMergeResolveAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5) }).ConfigureAwait(false);
            await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            string aName = await NameOf(a).ConfigureAwait(false);
            Func<LocalRepo> repoOf = () => LocalRepo.Open(CommandHelpers.RepoDirOf(aName));
            await CommitByCommandAsync(ctx, r, a, "cmd: base", 2).ConfigureAwait(false);
            string baseX = await ctx.EntityJsonAsync(a, repoOf(), h[0]).ConfigureAwait(false);

            CommandRun badName = await CommandDriver.RunAsync(a, "_.CG_BRANCH ", "CG_BRANCH", new[] { "Tên nhánh không hợp lệ" }, steps: new UiStep[]
            {
                BranchCreate("sai..ten"),
            }).ConfigureAwait(false);
            r.Measurements["invalidBranch"] = badName.Tail(1);
            CommandRun created = await CommandDriver.RunAsync(a, "_.CG_BRANCH ", "CG_BRANCH", new[] { "Đã tạo nhánh nhanh-b" }, steps: new UiStep[]
            {
                BranchCreate("nhanh-b"),
            }).ConfigureAwait(false);
            r.Measurements["createBranch"] = created.Tail(1);
            if (!repoOf().Refs.ListBranches().Contains("nhanh-b")) throw new ScenarioFailure("CG_BRANCH không tạo nhánh nhanh-b");
            if (repoOf().Refs.ListBranches().Contains("sai..ten")) throw new ScenarioFailure("CG_BRANCH tạo nhánh tên sai");

            await SwitchByCommandAsync(a, "nhanh-b").ConfigureAwait(false);
            if (repoOf().Refs.ReadHead().Branch != "nhanh-b") throw new ScenarioFailure("CG_SWITCH không chuyển sang nhanh-b");
            await ctx.MoveAsync(a, h[0], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await CommitByCommandAsync(ctx, r, a, "cmd: nhanh-b dời X", 1).ConfigureAwait(false);
            string theirsX = await ctx.EntityJsonAsync(a, repoOf(), h[0]).ConfigureAwait(false);

            await SwitchByCommandAsync(a, "main").ConfigureAwait(false);
            if (repoOf().Refs.ReadHead().Branch != "main") throw new ScenarioFailure("CG_SWITCH không về main");
            if (await ctx.EntityJsonAsync(a, repoOf(), h[0]).ConfigureAwait(false) != baseX)
                throw new ScenarioFailure("CG_SWITCH về main mà X không về bản của main");
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            string mainHead = await CommitByCommandAsync(ctx, r, a, "cmd: main dời X", 1).ConfigureAwait(false);

            // Tạo trùng tên bị từ chối; xóa nhánh chưa gộp phải hỏi, chọn Không thì giữ.
            string? tipB = repoOf().Refs.ReadBranch("nhanh-b");
            CommandRun duplicate = await CommandDriver.RunAsync(a, "_.CG_BRANCH ", "CG_BRANCH", new[] { "đã tồn tại", "Đã tạo nhánh" }, allowError: true, steps: new UiStep[]
            {
                BranchCreate("nhanh-b"),
            }).ConfigureAwait(false);
            r.Measurements["duplicateBranch"] = duplicate.Tail(1);
            if (repoOf().Refs.ReadBranch("nhanh-b") != tipB) throw new ScenarioFailure("CG_BRANCH tạo trùng tên ghi đè nhánh nhanh-b");
            var keep = new MessageBoxStep("cadgit - CG_BRANCH", false);
            await CommandDriver.RunAsync(a, "_.CG_BRANCH ", "CG_BRANCH", null, steps: new UiStep[] { BranchDelete("nhanh-b"), keep }).ConfigureAwait(false);
            r.Measurements["deleteUnmergedAsk"] = keep.Text;
            if (repoOf().Refs.ReadBranch("nhanh-b") != tipB) throw new ScenarioFailure("chọn Không mà CG_BRANCH vẫn xóa nhánh chưa gộp");

            // Entity không hỗ trợ trên layer theo dõi không được cản merge.
            string insert = await AddInsertAsync(ctx, a).ConfigureAwait(false);

            // CG_MERGE: xung đột, palette giải xung đột mở ngay.
            CommandRun merge = await CommandDriver.RunAsync(a, "_.CG_MERGE ", "CG_MERGE", new[] { "Có xung đột" }, qsave: true, steps: new UiStep[]
            {
                PickBranch("cadgit - Chọn nhánh để gộp vào main", "nhanh-b"),
            }).ConfigureAwait(false);
            r.Measurements["merge"] = merge.Tail(2);
            ResolvePalette? fromMerge = await UiThread.InvokeAsync(() => DocUiRegistry.Get(a).Resolve).ConfigureAwait(false);
            if (fromMerge == null || !await UiThread.InvokeAsync(() => fromMerge.ShownForTest).ConfigureAwait(false))
                throw new ScenarioFailure("CG_MERGE có xung đột mà không mở palette giải xung đột");

            // CG_RESOLVE: mở lại palette (một palette cho mỗi bản vẽ).
            CommandRun resolve = await CommandDriver.RunAsync(a, "_.CG_RESOLVE ", "CG_RESOLVE", new[] { "Còn 1 xung đột" }).ConfigureAwait(false);
            r.Measurements["resolve"] = resolve.Tail(1);
            var palettes = await UiThread.InvokeAsync(() =>
            {
                ResolvePalette? now = DocUiRegistry.Get(a).Resolve;
                return (now, fromMerge.ShownForTest, now == null ? new List<string[]>() : UiAutomation.Rows(UiAutomation.ListWithHeader(now.ViewForTest, "Xung đột")));
            }).ConfigureAwait(false);
            r.Measurements["mergePaletteStillShown"] = palettes.Item2;
            r.Measurements["conflictRows"] = new JArray(palettes.Item3.Select(x => (object)string.Join(" / ", x)).ToArray());
            var failures = new List<string>();
            if (palettes.now == null || ReferenceEquals(palettes.now, fromMerge))
                failures.Add("CG_RESOLVE không mở palette mới");
            if (palettes.Item2)
                failures.Add("sau CG_RESOLVE palette cũ của CG_MERGE vẫn hiện (hai palette giải xung đột cùng lúc)");
            if (palettes.Item3.Count != 1)
                throw new ScenarioFailure("palette CG_RESOLVE phải có 1 xung đột, có " + palettes.Item3.Count);
            ResolvePalette current = palettes.now!;

            // Chọn dòng, "Lấy của họ", rồi "Áp dụng" → hộp lời nhắn merge.
            await UiThread.InvokeAsync(() =>
            {
                var view = current.ViewForTest;
                UiAutomation.ListWithHeader(view, "Xung đột").Items[0].Selected = true;
                UiAutomation.Click(view, "Lấy của họ");
            }).ConfigureAwait(false);
            // Chọn dòng vẽ hình xem trước (bản của họ), phải hết sau commit merge.
            var previewed = await OverlayStateAsync(a).ConfigureAwait(false);
            r.Measurements["overlayAfterSelect"] = previewed.Count;
            if (previewed.Count == 0) failures.Add("chọn dòng xung đột mà không vẽ hình xem trước");
            CommandRun finish = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Đã tạo commit merge" }, qsave: true,
                steps: new UiStep[]
                {
                    new DialogStep("cadgit - Lời nhắn merge", form =>
                    {
                        UiAutomation.Find<ComboBox>(form).Text = "Merge nhanh-b vào main";
                        UiAutomation.Click(form, "Tạo commit merge");
                    }),
                },
                uiTrigger: () => UiAutomation.Click(current.ViewForTest, "Áp dụng")).ConfigureAwait(false);
            r.Measurements["finishMerge"] = finish.Tail(2);
            LocalRepo repo = repoOf();
            string head = repo.Refs.ReadHead().Hash!;
            CommitBody body = repo.ReadCommit(head);
            r.Measurements["mergeParents"] = body.Parents.Count;
            if (body.Parents.Count != 2 || !body.Parents.Contains(mainHead) || body.Message != "Merge nhanh-b vào main")
                failures.Add("commit merge phải có hai cha (gồm " + mainHead.Substring(0, 8) + ") và đúng lời nhắn, được " + body.Parents.Count + " cha '" + body.Message + "'");
            if (await ctx.EntityJsonAsync(a, repo, h[0]).ConfigureAwait(false) != theirsX)
                failures.Add("chọn 'Lấy của họ' mà X không phải bản của nhánh nhanh-b");
            if (MergeSession.Load(repo) != null) failures.Add("còn merge dở sau commit merge");
            bool stillShown = await UiThread.InvokeAsync(() => current.ShownForTest || (DocUiRegistry.Get(a).Resolve?.ShownForTest ?? false)).ConfigureAwait(false);
            r.Measurements["resolvePaletteShownAfterMerge"] = stillShown;
            if (stillShown) failures.Add("đã tạo commit merge mà palette giải xung đột vẫn hiện danh sách cũ");
            await RequireNoOverlayAsync(a, r, "overlayAfterMerge", "tạo commit merge", failures).ConfigureAwait(false);
            StatusResult withInsert = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["statusWithInsert"] = Ctx.Describe(withInsert);
            if (withInsert.Items.Count != 1 || withInsert.Items[0].Kind != StatusKind.Unsupported || withInsert.Items[0].Handle != insert)
                failures.Add("sau commit merge chỉ còn INSERT là unsupported, được " + Ctx.Describe(withInsert));
            await ctx.EraseAsync(a, insert).ConfigureAwait(false);
            await RequireCleanAsync(ctx, r, a, "AfterMerge").ConfigureAwait(false);

            // CG_BRANCH xóa nhánh cục bộ đã gộp.
            CommandRun deleted = await CommandDriver.RunAsync(a, "_.CG_BRANCH ", "CG_BRANCH", new[] { "Đã xóa nhánh cục bộ nhanh-b" }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Nhánh", form =>
                {
                    UiAutomation.SelectListBoxItem(UiAutomation.Find<ListBox>(form), t => t == "nhanh-b");
                    UiAutomation.Click(form, "Xóa cục bộ");
                }),
            }).ConfigureAwait(false);
            r.Measurements["deleteBranch"] = deleted.Tail(1);
            if (repoOf().Refs.ListBranches().Contains("nhanh-b")) failures.Add("CG_BRANCH Xóa cục bộ không xóa nhánh");

            // Nhánh chưa gộp, chọn Có thì xóa.
            var service = new SyncService(null!, NullSyncUi.Instance);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repoOf(), "nhanh-tam"))).ConfigureAwait(false);
            await SwitchByCommandAsync(a, "nhanh-tam").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[1], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await CommitByCommandAsync(ctx, r, a, "cmd: nhanh-tam dời Y", 1).ConfigureAwait(false);
            await SwitchByCommandAsync(a, "main").ConfigureAwait(false);
            await CommandDriver.RunAsync(a, "_.CG_BRANCH ", "CG_BRANCH", new[] { "Đã xóa nhánh cục bộ nhanh-tam" },
                steps: new UiStep[] { BranchDelete("nhanh-tam"), new MessageBoxStep("cadgit - CG_BRANCH", true) }).ConfigureAwait(false);
            if (repoOf().Refs.ListBranches().Contains("nhanh-tam")) failures.Add("chọn Có mà CG_BRANCH không xóa nhánh chưa gộp");
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        /// <summary>CG_BLAME (chọn entity bằng handle trên dòng lệnh) và CG_REVERT ba chế độ (Entity, Layer, Tất cả; Có/Không).</summary>
        private static async Task BlameRevertAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5) }).ConfigureAwait(false);
            string z = (await ctx.AddEntitiesAsync(a, "Lớp Revert", (db, tr) => new Entity[] { L(0, 20, 10, 20) }).ConfigureAwait(false))[0];
            await ctx.InitAsync(a, new[] { "SELFTEST", Names.LayerKey("Lớp Revert") }, remote).ConfigureAwait(false);
            string aName = await NameOf(a).ConfigureAwait(false);
            Func<LocalRepo> repoOf = () => LocalRepo.Open(CommandHelpers.RepoDirOf(aName));
            string c1 = await CommitByCommandAsync(ctx, r, a, "cmd: blame 1", 3).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[1], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            string c2 = await CommitByCommandAsync(ctx, r, a, "cmd: blame 2 dời Y", 1).ConfigureAwait(false);
            await PushByCommandAsync(ctx, r, a, remote, c2, ct, "push").ConfigureAwait(false);

            // CG_BLAME: chọn Y bằng (handent ...) ở lời nhắc chọn entity.
            List<string[]> blameRows = new List<string[]>();
            CommandRun blame = await CommandDriver.RunAsync(a, "_.CG_BLAME (handent \"" + h[1] + "\")\n", "CG_BLAME", new[] { "Tìm thấy" }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Lịch sử object", form =>
                {
                    blameRows = UiAutomation.Rows(UiAutomation.Find<ListView>(form));
                    UiAutomation.Click(form, "Đóng");
                }),
            }).ConfigureAwait(false);
            r.Measurements["blame"] = blame.Tail(1);
            r.Measurements["blameRows"] = new JArray(blameRows.Select(x => (object)string.Join(" / ", x)).ToArray());
            var failures = new List<string>();
            if (!blame.Has("Tìm thấy 2 phiên bản.")) failures.Add("CG_BLAME phải tìm thấy 2 phiên bản, in: " + blame.Tail(1));
            if (blameRows.Count != 2
                || blameRows[0][0] != c2.Substring(0, 8) || blameRows[0][1] != ctx.Author.Name || blameRows[0][2] != "Sửa"
                || blameRows[1][0] != c1.Substring(0, 8) || blameRows[1][1] != ctx.Author.Name || blameRows[1][2] != "Thêm")
                failures.Add("bảng CG_BLAME phải là " + c2.Substring(0, 8) + " Sửa, " + c1.Substring(0, 8) + " Thêm (tác giả " + ctx.Author.Name + ")");

            // CG_REVERT Entity: chỉ X về HEAD, Z vẫn sửa.
            string headX = await ctx.EntityJsonAsync(a, repoOf(), h[0]).ConfigureAwait(false);
            string headZ = await ctx.EntityJsonAsync(a, repoOf(), z).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(2, 0, 0)).ConfigureAwait(false);
            await ctx.MoveAsync(a, z, new Vector3d(2, 0, 0)).ConfigureAwait(false);
            var confirmEntity = new MessageBoxStep("cadgit - CG_REVERT", true);
            CommandRun byEntity = await CommandDriver.RunAsync(a, "_.CG_REVERT Entity (handent \"" + h[0] + "\")\n\n", "CG_REVERT",
                new[] { "Đã revert" }, steps: new UiStep[] { confirmEntity }).ConfigureAwait(false);
            StatusResult afterEntity = await ctx.StatusAsync(a, repoOf()).ConfigureAwait(false);
            r.Measurements["revertEntityAsk"] = confirmEntity.Text;
            r.Measurements["revertEntity"] = byEntity.Tail(1) + " status=" + Ctx.Describe(afterEntity);
            if (await ctx.EntityJsonAsync(a, repoOf(), h[0]).ConfigureAwait(false) != headX) failures.Add("CG_REVERT Entity không đưa X về HEAD");
            if (afterEntity.Items.Count != 1) failures.Add("sau CG_REVERT Entity phải còn đúng 1 mục (Z), được " + Ctx.Describe(afterEntity));
            if (!confirmEntity.Text.StartsWith("Bỏ 1 thay đổi", StringComparison.Ordinal)) failures.Add("hộp xác nhận revert phải hỏi về 1 thay đổi: '" + confirmEntity.Text + "'");

            // CG_REVERT Layer: Z về HEAD; tên layer có dấu cách, gõ khác hoa thường.
            CommandRun byLayer = await CommandDriver.RunAsync(a, "_.CG_REVERT Layer lớp revert\n", "CG_REVERT",
                new[] { "Đã revert" }, steps: new UiStep[] { new MessageBoxStep("cadgit - CG_REVERT", true) }).ConfigureAwait(false);
            r.Measurements["revertLayer"] = byLayer.Tail(1);
            if (await ctx.EntityJsonAsync(a, repoOf(), z).ConfigureAwait(false) != headZ) failures.Add("CG_REVERT Layer không đưa Z về HEAD");

            // CG_REVERT Tất cả: chọn Không thì không đổi gì; chọn Có thì sạch.
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 3, 0)).ConfigureAwait(false);
            await CommandDriver.RunAsync(a, "_.CG_REVERT T ", "CG_REVERT", null,
                steps: new UiStep[] { new MessageBoxStep("cadgit - CG_REVERT", false) }).ConfigureAwait(false);
            StatusResult afterNo = await ctx.StatusAsync(a, repoOf()).ConfigureAwait(false);
            r.Measurements["revertAnswerNo"] = Ctx.Describe(afterNo);
            if (afterNo.Items.Count != 1) failures.Add("chọn Không ở hộp revert mà bản vẽ vẫn đổi: " + Ctx.Describe(afterNo));
            CommandRun all = await CommandDriver.RunAsync(a, "_.CG_REVERT _Tatca ", "CG_REVERT",
                new[] { "Đã revert" }, steps: new UiStep[] { new MessageBoxStep("cadgit - CG_REVERT", true) }).ConfigureAwait(false);
            r.Measurements["revertAll"] = all.Tail(1);
            await RequireCleanAsync(ctx, r, a, "AfterRevertAll").ConfigureAwait(false);
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        /// <summary>
        /// Hộp chọn nhánh liệt kê cả nhánh chỉ có ở `origin/*`. CG_SWITCH và CG_MERGE vào
        /// nhánh đó tạo nhánh cục bộ; bản vẽ ghi lại nhánh đang đứng.
        /// </summary>
        private static async Task OriginBranchAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            const string shown = "phu (origin, chưa có ở máy này)";
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            string h = (await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false))[0];
            LocalRepo repoA = await ctx.InitAsync(a, new[] { "SELFTEST" }, remote).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoA, "selftest: gốc").ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);
            var service = new SyncService(null!, NullSyncUi.Instance);
            await ctx.OnUi(a, () =>
            {
                AsyncRunner.AwaitLocal(service.BranchAsync(repoA, "phu"));
                return AsyncRunner.AwaitLocal(service.SwitchAsync(repoA, new AcadWorkingTree(a.Database), "phu"));
            }).ConfigureAwait(false);
            await ctx.MoveAsync(a, h, new Vector3d(0, 4, 0)).ConfigureAwait(false);
            string tip = await ctx.CommitAllAsync(a, repoA, "selftest: phu").ConfigureAwait(false);
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            LocalRepo repoB = await ctx.CloneAsync(b, remote, ct).ConfigureAwait(false);
            var failures = new List<string>();
            if (repoB.Refs.ReadBranch("phu") != null) throw new ScenarioFailure("kịch bản dựng sai: clone đã có sẵn nhánh cục bộ phu");
            CommandRun switched = await CommandDriver.RunAsync(b, "_.CG_SWITCH ", "CG_SWITCH", new[] { "Đã chuyển sang phu" }, qsave: true, steps: new UiStep[]
            {
                PickBranch("cadgit - Chọn nhánh để chuyển", shown),
            }).ConfigureAwait(false);
            r.Measurements["switch"] = switched.Tail(2);
            string? saved = await ctx.OnUi(b, () => CloneCommand.DrawingPoint(b).Branch).ConfigureAwait(false);
            if (repoB.Refs.ReadHead().Branch != "phu" || repoB.Refs.ReadBranch("phu") != tip)
                failures.Add("CG_SWITCH phải đứng ở nhánh cục bộ phu tại " + tip.Substring(0, 8));
            if (saved != "phu") failures.Add("bản vẽ phải ghi nhánh phu, được " + (saved ?? "null"));
            await RequireCleanAsync(ctx, r, b, "AfterSwitch").ConfigureAwait(false);

            await SwitchByCommandAsync(b, "main").ConfigureAwait(false);
            repoB.Refs.DeleteBranch("phu");
            CommandRun merged = await CommandDriver.RunAsync(b, "_.CG_MERGE ", "CG_MERGE", new[] { "Đã tạo nhánh cục bộ phu" }, qsave: true, steps: new UiStep[]
            {
                PickBranch("cadgit - Chọn nhánh để gộp vào main", shown),
            }).ConfigureAwait(false);
            r.Measurements["merge"] = merged.Tail(2);
            if (repoB.Refs.ReadHead().Branch != "main" || repoB.Refs.ReadHead().Hash != tip || repoB.Refs.ReadBranch("phu") != tip)
                failures.Add("CG_MERGE phải tua main tới " + tip.Substring(0, 8) + " và tạo nhánh cục bộ phu");
            await RequireCleanAsync(ctx, r, b, "AfterMerge").ConfigureAwait(false);
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        /// <summary>CG_UNTRACK (commit sau ghi deleted, entity vẫn còn) và CG_CLEANUP gỡ merge dở.</summary>
        private static async Task UntrackCleanupAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            string k = (await ctx.AddEntitiesAsync(a, "L_KEEP", (db, tr) => new Entity[] { L(0, 0, 10, 0) }).ConfigureAwait(false))[0];
            string u = (await ctx.AddEntitiesAsync(a, "L_UNTRACK", (db, tr) => new Entity[] { L(0, 20, 10, 20) }).ConfigureAwait(false))[0];
            await ctx.InitAsync(a, new[] { "L_KEEP", "L_UNTRACK" }, null).ConfigureAwait(false);
            string aName = await NameOf(a).ConfigureAwait(false);
            Func<LocalRepo> repoOf = () => LocalRepo.Open(CommandHelpers.RepoDirOf(aName));
            string c1 = await CommitByCommandAsync(ctx, r, a, "cmd: untrack base", 2).ConfigureAwait(false);
            string oidU = (await ctx.ReadOidAsync(a, u).ConfigureAwait(false))!;

            // Hộp mở ra không tích sẵn layer nào.
            int precheckedLayers = -1;
            CommandRun untrack = await CommandDriver.RunAsync(a, "_.CG_UNTRACK ", "CG_UNTRACK", new[] { "Đã bỏ theo dõi 1 layer" }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Bỏ theo dõi layer", form =>
                {
                    precheckedLayers = UiAutomation.Find<CheckedListBox>(form).CheckedItems.Count;
                    UiAutomation.CheckOnly(UiAutomation.Find<CheckedListBox>(form), "L_UNTRACK");
                    UiAutomation.Click(form, "Xong");
                }),
            }).ConfigureAwait(false);
            r.Measurements["untrack"] = untrack.Tail(1);
            r.Measurements["precheckedLayers"] = precheckedLayers;
            if (precheckedLayers != 0) throw new ScenarioFailure("hộp CG_UNTRACK tích sẵn " + precheckedLayers + " layer, phải là 0");
            LocalRepo repo = repoOf();
            r.Measurements["tracked"] = string.Join(",", repo.Config.TrackedLayers);
            if (repo.Config.TrackedLayers.Count != 1 || repo.Config.TrackedLayers[0] != "L_KEEP")
                throw new ScenarioFailure("CG_UNTRACK phải còn theo dõi đúng L_KEEP, được " + string.Join(",", repo.Config.TrackedLayers));
            StatusResult afterUntrack = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["statusAfterUntrack"] = Ctx.Describe(afterUntrack);
            var untrackObjects = afterUntrack.Items.Where(i => i.Kind != StatusKind.LayerModified).ToList();
            if (untrackObjects.Count != 1 || untrackObjects[0].Kind != StatusKind.Deleted || untrackObjects[0].Oid != oidU)
                throw new ScenarioFailure("sau CG_UNTRACK status phải có đúng 1 deleted (object của L_UNTRACK), được " + Ctx.Describe(afterUntrack));

            string c2 = await CommitByCommandAsync(ctx, r, a, "cmd: sau untrack", 1).ConfigureAwait(false);
            DiffResult diff = Diff.DiffSnapshots(repoOf().LoadSnapshot(c1), repoOf().LoadSnapshot(c2));
            r.Measurements["untrackCommit"] = string.Join(",", diff.Changes.Select(c => c.Kind + "@" + (c.OldLayer ?? c.NewLayer)));
            if (diff.Changes.Count != 1 || diff.Changes[0].Kind != ChangeKind.Delete || diff.Changes[0].Oid != oidU)
                throw new ScenarioFailure("commit sau CG_UNTRACK phải chỉ ghi xóa object của L_UNTRACK");
            bool stillInDrawing = await ctx.OnUi(a, () => !Ctx.IdOf(a.Database, u).IsErased).ConfigureAwait(false);
            if (!stillInDrawing) throw new ScenarioFailure("CG_UNTRACK + commit không được xóa entity khỏi bản vẽ");

            // Dựng merge dở (như suite multi), rồi CG_CLEANUP.
            var service = new SyncService(null!, NullSyncUi.Instance);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repoOf(), "nhanh-do"))).ConfigureAwait(false);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repoOf(), new AcadWorkingTree(a.Database), "nhanh-do"))).ConfigureAwait(false);
            await ctx.MoveAsync(a, k, new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: nhánh dở").ConfigureAwait(false);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repoOf(), new AcadWorkingTree(a.Database), "main"))).ConfigureAwait(false);
            await ctx.MoveAsync(a, k, new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: main").ConfigureAwait(false);
            PullResult merged = await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.MergeAsync(repoOf(), new AcadWorkingTree(a.Database), "nhanh-do", ctx.Author))).ConfigureAwait(false);
            if (merged.Outcome != PullOutcome.Conflicts || MergeSession.Load(repoOf()) == null)
                throw new ScenarioFailure("kịch bản dựng sai: merge phải dở vì xung đột, được " + merged.Outcome);

            CommandRun cleanup = await CommandDriver.RunAsync(a, "_.CG_CLEANUP ", "CG_CLEANUP", new[] { "Đã dọn" }, qsave: true,
                steps: new UiStep[] { new MessageBoxStep(AbortTitle, true) }).ConfigureAwait(false);
            r.Measurements["cleanup"] = cleanup.Tail(1);
            if (!cleanup.Has("Đã dọn: hết merge dở, hết tô màu tạm, sync khớp.")) throw new ScenarioFailure("CG_CLEANUP in: " + cleanup.Tail(2));
            if (MergeSession.Load(repoOf()) != null) throw new ScenarioFailure("CG_CLEANUP không xóa merge dở");
            await RequireCleanAsync(ctx, r, a, "AfterCleanup").ConfigureAwait(false);
        }

        /// <summary>
        /// Hình xem trước của palette giải xung đột (tô sáng bản của mình và
        /// bóng tím bản của họ, vẽ khi chọn một dòng) phải hết khi đóng palette bằng
        /// nút Đóng, khi khung palette bị ẩn (nút X), và khi hủy hộp lời nhắn merge.
        /// Đường "tạo commit merge" kiểm ở `branch-merge-resolve` và `large-merge` (multi).
        /// </summary>
        private static async Task ResolveOverlayAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[]
            {
                new Circle(new Point3d(5, 5, 0), Vector3d.ZAxis, 3.0), L(0, 20, 10, 20),
            }).ConfigureAwait(false);
            await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            string aName = await NameOf(a).ConfigureAwait(false);
            Func<LocalRepo> repoOf = () => LocalRepo.Open(CommandHelpers.RepoDirOf(aName));
            await ctx.CommitAllAsync(a, repoOf(), "cmd: overlay base").ConfigureAwait(false);

            // Merge dở có xung đột trên đường tròn (dựng bằng service như untrack-cleanup).
            var service = new SyncService(null!, NullSyncUi.Instance);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repoOf(), "nhanh-tim"))).ConfigureAwait(false);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repoOf(), new AcadWorkingTree(a.Database), "nhanh-tim"))).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 4, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: nhánh dời tròn").ConfigureAwait(false);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repoOf(), new AcadWorkingTree(a.Database), "main"))).ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(4, 0, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: main dời tròn").ConfigureAwait(false);
            PullResult merged = await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.MergeAsync(repoOf(), new AcadWorkingTree(a.Database), "nhanh-tim", ctx.Author))).ConfigureAwait(false);
            if (merged.Outcome != PullOutcome.Conflicts || MergeSession.Load(repoOf()) == null)
                throw new ScenarioFailure("kịch bản dựng sai: merge phải dở vì xung đột, được " + merged.Outcome);
            // CG_MERGE thật mới mở palette; merge bằng service thì chưa có hình nào.
            var failures = new List<string>();

            // 1. Nút Đóng của palette.
            ResolvePalette p1 = await OpenResolveByCommandAsync(a, "Còn 1 xung đột").ConfigureAwait(false);
            await PreviewFirstRowAsync(a, p1, r, "overlayAfterSelect1", null).ConfigureAwait(false);
            await UiThread.InvokeAsync(() => UiAutomation.Click(p1.ViewForTest, "Đóng")).ConfigureAwait(false);
            await RequireNoOverlayAsync(a, r, "overlayAfterClose", "đóng palette bằng nút Đóng", failures).ConfigureAwait(false);

            // 2. Khung palette bị ẩn như khi người dùng bấm X (AutoCAD ẩn PaletteSet).
            ResolvePalette p2 = await OpenResolveByCommandAsync(a, "Còn 1 xung đột").ConfigureAwait(false);
            await PreviewFirstRowAsync(a, p2, r, "overlayAfterSelect2", null).ConfigureAwait(false);
            await UiThread.InvokeAsync(() => p2.HideFrameForTest()).ConfigureAwait(false);
            await Task.Delay(500).ConfigureAwait(false);
            await RequireNoOverlayAsync(a, r, "overlayAfterFrameHidden", "ẩn khung palette (nút X)", failures).ConfigureAwait(false);

            // 3. Giữ của tôi, Áp dụng, rồi Hủy ở hộp lời nhắn merge.
            ResolvePalette p3 = await OpenResolveByCommandAsync(a, "Còn 1 xung đột").ConfigureAwait(false);
            await PreviewFirstRowAsync(a, p3, r, "overlayAfterSelect3", "Giữ của tôi").ConfigureAwait(false);
            CommandRun cancel = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Đã áp lựa chọn" },
                steps: new UiStep[]
                {
                    new DialogStep("cadgit - Lời nhắn merge", form => UiAutomation.Click(form, "Hủy")),
                },
                uiTrigger: () => UiAutomation.Click(p3.ViewForTest, "Áp dụng")).ConfigureAwait(false);
            r.Measurements["cancelMerge"] = cancel.Tail(2);
            await RequireNoOverlayAsync(a, r, "overlayAfterCancel", "hủy hộp lời nhắn merge", failures).ConfigureAwait(false);
            if (MergeSession.Load(repoOf()) == null) failures.Add("hủy lời nhắn merge mà merge dở bị mất");

            // Dọn merge dở bằng CG_CLEANUP.
            CommandRun cleanup = await CommandDriver.RunAsync(a, "_.CG_CLEANUP ", "CG_CLEANUP", new[] { "Đã dọn" }, qsave: true,
                steps: new UiStep[] { new MessageBoxStep(AbortTitle, true) }).ConfigureAwait(false);
            r.Measurements["cleanup"] = cleanup.Tail(1);
            if (MergeSession.Load(repoOf()) != null) failures.Add("CG_CLEANUP không xóa merge dở");
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        private const string AbortTitle = "cadgit - Hủy merge";

        /// <summary>
        /// Dựng merge dở: nhánh `phu` và main cùng dời đường 0 và 1 (hai xung đột),
        /// `phu` dời thêm đường 2 (gộp tự động); đường 3 không ai đụng. Có một INSERT.
        /// </summary>
        internal static async Task<(Document Doc, List<string> Handles, List<string> Mine, List<string> Theirs, Func<LocalRepo> RepoOf)> StartConflictedMergeAsync(
            Ctx ctx, ScenarioResult r)
        {
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[]
            {
                L(0, 0, 10, 0), L(0, 5, 10, 5), L(0, 10, 10, 10), L(0, 15, 10, 15),
            }).ConfigureAwait(false);
            await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            string aName = await NameOf(a).ConfigureAwait(false);
            Func<LocalRepo> repoOf = () => LocalRepo.Open(CommandHelpers.RepoDirOf(aName));
            await ctx.CommitAllAsync(a, repoOf(), "cmd: base").ConfigureAwait(false);
            var service = new SyncService(null!, NullSyncUi.Instance);
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repoOf(), "phu"))).ConfigureAwait(false);
            await SwitchByCommandAsync(a, "phu").ConfigureAwait(false);
            for (int i = 0; i < 3; i++) await ctx.MoveAsync(a, h[i], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: phu").ConfigureAwait(false);
            List<string> theirs = await JsonOfAsync(ctx, a, repoOf(), h).ConfigureAwait(false);
            await SwitchByCommandAsync(a, "main").ConfigureAwait(false);
            for (int i = 0; i < 2; i++) await ctx.MoveAsync(a, h[i], new Vector3d(0, 1, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoOf(), "cmd: main").ConfigureAwait(false);
            List<string> mine = await JsonOfAsync(ctx, a, repoOf(), h).ConfigureAwait(false);
            await AddInsertAsync(ctx, a).ConfigureAwait(false);
            await MergeByCommandAsync(a).ConfigureAwait(false);
            return (a, h, mine, theirs, repoOf);
        }

        private static async Task MergeByCommandAsync(Document a) =>
            await CommandDriver.RunAsync(a, "_.CG_MERGE ", "CG_MERGE", new[] { "Còn 2 xung đột" }, qsave: true, steps: new UiStep[]
            {
                PickBranch("cadgit - Chọn nhánh để gộp vào main", "phu"),
            }).ConfigureAwait(false);

        private static async Task<List<string>> JsonOfAsync(Ctx ctx, Document doc, LocalRepo repo, List<string> handles)
        {
            var result = new List<string>();
            foreach (string handle in handles)
                result.Add(await ctx.EntityJsonAsync(doc, repo, handle).ConfigureAwait(false));
            return result;
        }

        /// <summary>Thêm một INSERT của khối có khối lồng (cadgit không hỗ trợ) lên layer SELFTEST; trả handle.</summary>
        private static async Task<string> AddInsertAsync(Ctx ctx, Document doc) =>
            (await ctx.AddEntitiesAsync(doc, "SELFTEST", (db, tr) =>
            {
                ObjectId inner = BlockScenarios.Define(db, tr, "CGT_TRONG", Point3d.Origin, new Entity[] { L(0, 0, 1, 1) });
                ObjectId id = BlockScenarios.Define(db, tr, "CGT_KHOI", Point3d.Origin, new Entity[] { L(0, 0, 1, 1), BlockScenarios.At(inner, 1, 0) });
                return new Entity[] { BlockScenarios.At(id, 30, 30) };
            }).ConfigureAwait(false))[0];

        private static Task<(ResolvePalette Palette, List<string[]> Rows)> ResolveRowsAsync(Document doc) =>
            UiThread.InvokeAsync(() =>
            {
                ResolvePalette? palette = DocUiRegistry.Get(doc).Resolve;
                if (palette == null || !palette.ShownForTest) throw new ScenarioFailure("palette giải xung đột không hiện");
                return (palette, UiAutomation.Rows(UiAutomation.ListWithHeader(palette.ViewForTest, "Xung đột")));
            });

        /// <summary>Chọn dòng của object `oid` trong palette rồi bấm nút lựa chọn.</summary>
        private static async Task ChooseAsync(Document doc, string oid, string button)
        {
            var (palette, rows) = await ResolveRowsAsync(doc).ConfigureAwait(false);
            int index = rows.FindIndex(x => x[1].Contains(Presentation.OidShort(oid)));
            if (index < 0) throw new ScenarioFailure("palette không có dòng của " + oid);
            await UiThread.InvokeAsync(() =>
            {
                UiAutomation.ListWithHeader(palette.ViewForTest, "Xung đột").Items[index].Selected = true;
                UiAutomation.Click(palette.ViewForTest, button);
            }).ConfigureAwait(false);
        }

        private static void RequireJson(string actual, string expected, string what)
        {
            if (actual != expected) throw new ScenarioFailure(what);
        }

        /// <summary>
        /// Giải từng xung đột một, sửa tay giữa chừng, hủy lời nhắn rồi mở lại
        /// CG_RESOLVE (vào thẳng lời nhắn), U sau Áp dụng, tới commit merge đúng lựa chọn.
        /// </summary>
        private static async Task ResolvePartialAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var (a, h, mine, theirs, repoOf) = await StartConflictedMergeAsync(ctx, r).ConfigureAwait(false);
            string oid0 = (await ctx.ReadOidAsync(a, h[0]).ConfigureAwait(false))!;
            string oid1 = (await ctx.ReadOidAsync(a, h[1]).ConfigureAwait(false))!;

            // Giải đường 0, Áp dụng: palette mở lại, đường 0 điền sẵn, còn 1.
            await ChooseAsync(a, oid0, "Lấy của họ").ConfigureAwait(false);
            var (first, _) = await ResolveRowsAsync(a).ConfigureAwait(false);
            CommandRun partial = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Còn 1 xung đột" },
                uiTrigger: () => UiAutomation.Click(first.ViewForTest, "Áp dụng")).ConfigureAwait(false);
            r.Measurements["partial"] = partial.Tail(2);
            var (second, rows) = await ResolveRowsAsync(a).ConfigureAwait(false);
            r.Measurements["rowsAfterPartial"] = new JArray(rows.Select(x => (object)string.Join(" / ", x)).ToArray());
            if (rows.Count != 2 || !rows.Any(x => x[1].Contains(Presentation.OidShort(oid0)) && x[4] == "Lấy của họ")
                || !rows.Any(x => x[1].Contains(Presentation.OidShort(oid1)) && x[4] == "(chưa chọn)"))
                throw new ScenarioFailure("palette mở lại phải có 2 dòng, dòng đã giải điền sẵn 'Lấy của họ'");

            // Sửa tay đường 3 giữa chừng, rồi giải nốt đường 1 và hủy lời nhắn.
            await ctx.MoveAsync(a, h[3], new Vector3d(0, 2, 0)).ConfigureAwait(false);
            string edited3 = await ctx.EntityJsonAsync(a, repoOf(), h[3]).ConfigureAwait(false);
            await ChooseAsync(a, oid1, "Giữ của tôi").ConfigureAwait(false);
            CommandRun cancelled = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Merge còn dở" },
                steps: new UiStep[] { new DialogStep("cadgit - Lời nhắn merge", form => UiAutomation.Click(form, "Hủy")) },
                uiTrigger: () => UiAutomation.Click(second.ViewForTest, "Áp dụng")).ConfigureAwait(false);
            r.Measurements["cancelled"] = cancelled.Tail(2);
            RequireJson(await ctx.EntityJsonAsync(a, repoOf(), h[0]).ConfigureAwait(false), theirs[0], "giải đường 1 làm mất lựa chọn của đường 0");
            RequireJson(await ctx.EntityJsonAsync(a, repoOf(), h[3]).ConfigureAwait(false), edited3, "Áp dụng ghi đè chỗ sửa tay ở đường 3");

            // Mở lại: vào thẳng lời nhắn; hủy lần nữa thì palette hiện với cả hai dòng điền sẵn.
            CommandRun reopened = await CommandDriver.RunAsync(a, "_.CG_RESOLVE ", "CG_RESOLVE", new[] { "Còn 0 xung đột" },
                steps: new UiStep[] { new DialogStep("cadgit - Lời nhắn merge", form => UiAutomation.Click(form, "Hủy")) }).ConfigureAwait(false);
            r.Measurements["reopened"] = reopened.Tail(2);
            var (_, prefilled) = await ResolveRowsAsync(a).ConfigureAwait(false);
            if (prefilled.Count != 2 || prefilled.Any(x => x[4] == "(chưa chọn)"))
                throw new ScenarioFailure("mở lại CG_RESOLVE phải điền sẵn cả hai lựa chọn");

            // Bản vẽ bị đưa đường 0 về bản của mình (như U sau Áp dụng): commit merge vẫn phải lấy bản đã chọn.
            await ctx.MoveAsync(a, h[0], new Vector3d(-1, 1, 0)).ConfigureAwait(false);
            RequireJson(await ctx.EntityJsonAsync(a, repoOf(), h[0]).ConfigureAwait(false), mine[0], "kịch bản dựng sai: đường 0 phải về bản của main");
            CommandRun finish = await CommandDriver.RunAsync(a, "_.CG_RESOLVE ", "CG_RESOLVE", new[] { "thay đổi chưa nằm trong commit merge" }, qsave: true,
                steps: new UiStep[]
                {
                    new DialogStep("cadgit - Lời nhắn merge", form =>
                    {
                        UiAutomation.Find<ComboBox>(form).Text = "Merge phu";
                        UiAutomation.Click(form, "Tạo commit merge");
                    }),
                }).ConfigureAwait(false);
            r.Measurements["finish"] = finish.Tail(3);
            LocalRepo repo = repoOf();
            if (repo.ReadCommit(repo.Refs.ReadHead().Hash!).Parents.Count != 2 || MergeSession.Load(repo) != null)
                throw new ScenarioFailure("phải có commit merge hai cha và hết merge dở");
            List<string> now = await JsonOfAsync(ctx, a, repo, h).ConfigureAwait(false);
            RequireJson(now[0], theirs[0], "đường 0 phải là bản của phu");
            RequireJson(now[1], mine[1], "đường 1 phải là bản của main");
            RequireJson(now[2], theirs[2], "đường 2 phải là bản của phu (gộp tự động)");
            RequireJson(now[3], edited3, "chỗ sửa tay ở đường 3 bị mất");
            StatusResult status = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["status"] = Ctx.Describe(status);
            string kinds = string.Join(",", status.Items.Select(i => i.Kind).OrderBy(k => k, StringComparer.Ordinal));
            if (kinds != "modified,unsupported") throw new ScenarioFailure("sau merge phải còn đường 3 sửa tay và INSERT, được " + Ctx.Describe(status));
        }

        /// <summary>
        /// Đang merge dở thì CG_COMMIT, CG_SWITCH, CG_PULL, CG_MERGE từ chối;
        /// "Hủy merge" từ palette và từ CG_CLEANUP hỏi trước rồi đưa bản vẽ về HEAD;
        /// HEAD lệch cả hai điểm đồng bộ thì plugin phải đề nghị áp lại HEAD.
        /// </summary>
        private static async Task MergeAbortAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var (a, h, mine, theirs, repoOf) = await StartConflictedMergeAsync(ctx, r).ConfigureAwait(false);
            string head = repoOf().Refs.ReadHead().Hash!;
            string mergeHead = repoOf().ReadMergeHead()!;
            foreach (string command in new[] { "CG_COMMIT", "CG_SWITCH", "CG_PULL", "CG_MERGE" })
            {
                CommandRun refused = await CommandDriver.RunAsync(a, "_." + command + " ", command, new[] { "Đang có merge dở" }).ConfigureAwait(false);
                r.Measurements["refused" + command] = refused.Tail(1);
                if (!refused.Has("CG_RESOLVE")) throw new ScenarioFailure(command + " phải chỉ sang CG_RESOLVE");
            }
            if (repoOf().Refs.ReadHead().Hash != head || repoOf().ReadMergeHead() != mergeHead || repoOf().ReadConflicts().Count != 2)
                throw new ScenarioFailure("lệnh bị từ chối mà trạng thái merge vẫn đổi");

            // Palette: Không thì giữ, Có thì hủy (đã giải một xung đột bằng "Giữ cả hai").
            string oid0 = (await ctx.ReadOidAsync(a, h[0]).ConfigureAwait(false))!;
            await ChooseAsync(a, oid0, "Giữ cả hai").ConfigureAwait(false);
            var (chosen, _) = await ResolveRowsAsync(a).ConfigureAwait(false);
            await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Còn 1 xung đột" },
                uiTrigger: () => UiAutomation.Click(chosen.ViewForTest, "Áp dụng")).ConfigureAwait(false);
            var (palette, _) = await ResolveRowsAsync(a).ConfigureAwait(false);
            var no = new MessageBoxStep(AbortTitle, false);
            await CommandDriver.RunAsync(a, string.Empty, null, null, steps: new UiStep[] { no },
                uiTrigger: () => UiAutomation.Click(palette.ViewForTest, "Hủy merge")).ConfigureAwait(false);
            r.Measurements["abortAsk"] = no.Text;
            if (repoOf().ReadMergeHead() != mergeHead) throw new ScenarioFailure("chọn Không mà merge vẫn bị hủy");
            CommandRun abort = await CommandDriver.RunAsync(a, string.Empty, null, new[] { "Đã hủy merge" }, qsave: true,
                steps: new UiStep[] { new MessageBoxStep(AbortTitle, true) },
                uiTrigger: () => UiAutomation.Click(palette.ViewForTest, "Hủy merge")).ConfigureAwait(false);
            r.Measurements["abort"] = abort.Tail(1);
            if (await UiThread.InvokeAsync(() => palette.ShownForTest).ConfigureAwait(false)) throw new ScenarioFailure("hủy merge xong mà palette vẫn hiện");
            await RequireAbortedAsync(ctx, r, a, repoOf(), head, h, mine, "AfterPaletteAbort").ConfigureAwait(false);

            // CG_CLEANUP: Không thì giữ merge dở, Có thì hủy.
            await MergeByCommandAsync(a).ConfigureAwait(false);
            CommandRun kept = await CommandDriver.RunAsync(a, "_.CG_CLEANUP ", "CG_CLEANUP", new[] { "Merge dở được giữ nguyên" },
                steps: new UiStep[] { new MessageBoxStep(AbortTitle, false) }).ConfigureAwait(false);
            r.Measurements["cleanupKept"] = kept.Tail(1);
            if (repoOf().ReadMergeHead() != mergeHead || repoOf().ReadConflicts().Count != 2)
                throw new ScenarioFailure("CG_CLEANUP chọn Không mà trạng thái merge bị xóa");
            await CommandDriver.RunAsync(a, "_.CG_CLEANUP ", "CG_CLEANUP", new[] { "Đã dọn: hết merge dở" }, qsave: true,
                steps: new UiStep[] { new MessageBoxStep(AbortTitle, true) }).ConfigureAwait(false);
            await RequireAbortedAsync(ctx, r, a, repoOf(), head, h, mine, "AfterCleanupAbort").ConfigureAwait(false);

            // HEAD đã dời mà bản vẽ chưa áp (trạng thái kẹt cũ). CG_COMMIT phải mở lối "Áp lại HEAD".
            repoOf().Refs.WriteBranch("main", mergeHead, "selftest: HEAD dời mà chưa áp");
            CommandRun reapply = await CommandDriver.RunAsync(a, "_.CG_STATUS ", "CG_STATUS", new[] { "Trạng thái: " },
                steps: new UiStep[] { new DialogStep("cadgit - Lệch điểm đồng bộ", form => UiAutomation.Click(form, "Áp lại HEAD")) }).ConfigureAwait(false);
            r.Measurements["reapply"] = reapply.Tail(3);
            List<string> now = await JsonOfAsync(ctx, a, repoOf(), h).ConfigureAwait(false);
            if (!now.SequenceEqual(theirs)) throw new ScenarioFailure("Áp lại HEAD mà bản vẽ không khớp HEAD");
        }

        private static async Task RequireAbortedAsync(Ctx ctx, ScenarioResult r, Document a, LocalRepo repo, string head, List<string> handles, List<string> mine, string label)
        {
            StatusResult status = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["status" + label] = Ctx.Describe(status);
            if (repo.Refs.ReadHead().Hash != head || MergeSession.Load(repo) != null || repo.ReadMergeProgress() != null)
                throw new ScenarioFailure(label + ": HEAD phải giữ nguyên và hết trạng thái merge");
            if (!(await JsonOfAsync(ctx, a, repo, handles).ConfigureAwait(false)).SequenceEqual(mine))
                throw new ScenarioFailure(label + ": bản vẽ phải về bản của main");
            if (status.Items.Count != 1 || status.Items[0].Kind != StatusKind.Unsupported)
                throw new ScenarioFailure(label + ": chỉ được còn INSERT là unsupported, được " + Ctx.Describe(status));
        }

        /// <summary>Gõ CG_RESOLVE, chờ dòng `expect`, trả palette giải xung đột đang hiện của bản vẽ.</summary>
        internal static async Task<ResolvePalette> OpenResolveByCommandAsync(Document doc, string expect)
        {
            await CommandDriver.RunAsync(doc, "_.CG_RESOLVE ", "CG_RESOLVE", new[] { expect }).ConfigureAwait(false);
            ResolvePalette? palette = await UiThread.InvokeAsync(() => DocUiRegistry.Get(doc).Resolve).ConfigureAwait(false);
            if (palette == null || !await UiThread.InvokeAsync(() => palette.ShownForTest).ConfigureAwait(false))
                throw new ScenarioFailure("CG_RESOLVE không mở palette giải xung đột");
            return palette;
        }

        /// <summary>Chọn dòng đầu của palette (vẽ hình xem trước), bấm nút lựa chọn nếu có; hình phải có.</summary>
        internal static async Task PreviewFirstRowAsync(Document doc, ResolvePalette palette, ScenarioResult r, string label, string? choiceButton)
        {
            await UiThread.InvokeAsync(() =>
            {
                var view = palette.ViewForTest;
                UiAutomation.ListWithHeader(view, "Xung đột").Items[0].Selected = true;
                if (choiceButton != null) UiAutomation.Click(view, choiceButton);
            }).ConfigureAwait(false);
            var state = await OverlayStateAsync(doc).ConfigureAwait(false);
            r.Measurements[label] = state.Count;
            if (state.Count == 0) throw new ScenarioFailure("chọn dòng xung đột mà không vẽ hình xem trước (" + label + ")");
        }

        /// <summary>Số hình tạm của mọi overlay của bản vẽ, và số lần gỡ hình thất bại.</summary>
        internal static Task<(int Count, int EraseFailures)> OverlayStateAsync(Document doc) =>
            UiThread.InvokeAsync(() =>
            {
                DocUi ui = DocUiRegistry.Get(doc);
                return (ui.TransientCountForTest, ui.EraseFailuresForTest);
            });

        internal static async Task RequireNoOverlayAsync(Document doc, ScenarioResult r, string label, string when, List<string> failures)
        {
            var state = await OverlayStateAsync(doc).ConfigureAwait(false);
            r.Measurements[label] = state.Count;
            if (state.Count != 0)
                failures.Add("sau khi " + when + " còn " + state.Count + " hình xem trước trên bản vẽ");
            if (state.EraseFailures != 0)
                failures.Add("sau khi " + when + " có " + state.EraseFailures + " lần gỡ hình xem trước thất bại");
        }

        /// <summary>CG_PANEL: palette hiện đủ 22 nút; bấm nút CG_STATUS ra đúng status; CADGIT gõ tắt; đóng.</summary>
        private static async Task PanelAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            await EnsureLoggedInAsync(ctx, r).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> h = await ctx.AddEntitiesAsync(a, "SELFTEST", (db, tr) => new Entity[] { L(0, 0, 10, 0), L(0, 5, 10, 5) }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { "SELFTEST" }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "cmd: panel base").ConfigureAwait(false);
            await ctx.MoveAsync(a, h[0], new Vector3d(0, 1, 0)).ConfigureAwait(false);

            await CommandDriver.RunAsync(a, "_.CG_PANEL ", "CG_PANEL", null).ConfigureAwait(false);
            var panel = await UiThread.InvokeAsync(() =>
            {
                CommandPanel? p = PanelCommand.Current;
                return (p, p != null && p.ShownForTest,
                    p == null ? new List<string>() : UiAutomation.All(p.ViewForTest).OfType<Button>().Select(x => x.Text).ToList());
            }).ConfigureAwait(false);
            r.Measurements["panelShown"] = panel.Item2;
            r.Measurements["buttons"] = panel.Item3.Count;
            if (panel.p == null || !panel.Item2) throw new ScenarioFailure("CG_PANEL không hiện bảng lệnh");
            var expected = SingleDocScenarios.ExpectedCommands.Where(c => c.StartsWith("CG_", StringComparison.Ordinal)).OrderBy(c => c, StringComparer.Ordinal).ToList();
            var actual = panel.Item3.OrderBy(c => c, StringComparer.Ordinal).ToList();
            if (!expected.SequenceEqual(actual))
                throw new ScenarioFailure("bảng lệnh phải có đúng 22 nút CG_*, có: " + string.Join(",", panel.Item3));

            // Bấm nút CG_STATUS của bảng: lệnh thật chạy, palette status khớp StatusService.
            CommandRun viaButton = await CommandDriver.RunAsync(a, string.Empty, "CG_STATUS", new[] { "Trạng thái: " },
                uiTrigger: () => UiAutomation.Click(panel.p.ViewForTest, "CG_STATUS")).ConfigureAwait(false);
            r.Measurements["statusViaPanel"] = viaButton.Tail(1);
            await RequireStatusPaletteMatchesAsync(ctx, r, a, "ViaPanel", 1, viaButton).ConfigureAwait(false);

            // CADGIT gõ tắt: "CADGIT Log" chạy CG_LOG.
            CommandRun keyword = await CommandDriver.RunAsync(a, "_.CADGIT Log ", "CG_LOG", null).ConfigureAwait(false);
            bool logShown = await UiThread.InvokeAsync(() => DocUiRegistry.Get(a).Log?.ShownForTest ?? false).ConfigureAwait(false);
            r.Measurements["cadgitLog"] = keyword.Events.Count + " sự kiện, palette=" + logShown;
            if (!logShown) throw new ScenarioFailure("CADGIT Log không mở palette lịch sử");

            // Gọi lại CG_PANEL: vẫn một bảng, vẫn hiện; rồi đóng.
            await CommandDriver.RunAsync(a, "_.CG_PANEL ", "CG_PANEL", null).ConfigureAwait(false);
            var again = await UiThread.InvokeAsync(() => (ReferenceEquals(PanelCommand.Current, panel.p), PanelCommand.Current?.ShownForTest ?? false)).ConfigureAwait(false);
            if (!again.Item1 || !again.Item2) throw new ScenarioFailure("gọi lại CG_PANEL phải hiện lại đúng bảng cũ");
            bool closed = await UiThread.InvokeAsync(() =>
            {
                panel.p.ShownForTest = false;
                return !panel.p.ShownForTest;
            }).ConfigureAwait(false);
            r.Measurements["closed"] = closed;
            r.Measurements["colours"] = "không kiểm (màu chỉ nhìn bằng mắt)";
            if (!closed) throw new ScenarioFailure("không đóng được bảng lệnh");
        }

        // ================================================================ dùng chung

        private static Line L(double x1, double y1, double x2, double y2) =>
            new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));

        private static string Short(string? hash) => hash == null ? "(trống)" : hash.Substring(0, Math.Min(8, hash.Length));

        private static Task<string> NameOf(Document doc) => UiThread.InvokeAsync(() => doc.Name);

        private static async Task<CommandRun> LoginAsync(Ctx ctx, Document doc) =>
            await CommandDriver.RunAsync(doc, "_.CG_LOGIN ", "CG_LOGIN", new[] { "Đăng nhập: " + ctx.Author.Name }, steps: new UiStep[]
            {
                new DialogStep("cadgit - Đăng nhập", form =>
                {
                    UiAutomation.Find<TextBox>(form).Text = ctx.Token;
                    UiAutomation.Click(form, "Đăng nhập");
                }),
            }).ConfigureAwait(false);

        /// <summary>Máy chủ đã cấu hình đúng (dựng sẵn khi kịch bản config FAIL).</summary>
        private static Task EnsureServerAsync(Ctx ctx) =>
            UiThread.InvokeAsync(() =>
            {
                var s = PluginSettings.Load();
                if (s.ServerUrl != ctx.ServerUrl.TrimEnd('/') || !s.AutoSaveQsave)
                    PluginCommands.SaveServerConfig(ctx.ServerUrl.TrimEnd('/'), true);
            });

        /// <summary>
        /// Dựng sẵn trạng thái đã đăng nhập bằng phần "làm" của CG_LOGIN (khi kịch bản
        /// login-logout FAIL giữa chừng), để các kịch bản sau vẫn độc lập. Không truyền
        /// `token`, `author` thì là tài khoản chính (vai A).
        /// </summary>
        internal static async Task EnsureLoggedInAsync(Ctx ctx, ScenarioResult r, string? token = null, CommitAuthor? author = null)
        {
            token = token ?? ctx.Token;
            author = author ?? ctx.Author;
            await EnsureServerAsync(ctx).ConfigureAwait(false);
            bool ok = CredentialStore.LoadToken(ctx.ServerUrl) == token;
            var s = PluginSettings.Load();
            if (ok && s.AuthorId == author.Id) return;
            r.Measurements["setupLogin"] = "dựng lại trạng thái đăng nhập";
            await UiThread.InvokeAsync(() =>
            {
                CredentialStore.SaveToken(ctx.ServerUrl, token, author.Id, author.Name);
                PluginCommands.CompleteLogin(new MeInfo { Id = author.Id, Login = author.Name });
            }).ConfigureAwait(false);
        }

        internal static DialogStep RepoPick(string title, string fullName) =>
            new DialogStep(title, form =>
            {
                UiAutomation.Find<TextBox>(form).Text = fullName;
                UiAutomation.Click(form, "Chọn");
            });

        private static DialogStep BranchCreate(string name) =>
            new DialogStep("cadgit - Nhánh", form =>
            {
                UiAutomation.Find<TextBox>(form).Text = name;
                UiAutomation.Click(form, "Tạo nhánh");
            });

        private static DialogStep BranchDelete(string name) =>
            new DialogStep("cadgit - Nhánh", form =>
            {
                UiAutomation.SelectListBoxItem(UiAutomation.Find<ListBox>(form), t => t == name);
                UiAutomation.Click(form, "Xóa cục bộ");
            });

        internal static DialogStep PickBranch(string title, string branch) =>
            new DialogStep(title, form =>
            {
                UiAutomation.SelectListBoxItem(UiAutomation.Find<ListBox>(form), t => t == branch);
                UiAutomation.Click(form, "Chọn");
            });

        internal static async Task SwitchByCommandAsync(Document doc, string branch)
        {
            await CommandDriver.RunAsync(doc, "_.CG_SWITCH ", "CG_SWITCH", new[] { "Đã chuyển sang " + branch }, qsave: true, steps: new UiStep[]
            {
                PickBranch("cadgit - Chọn nhánh để chuyển", branch),
            }).ConfigureAwait(false);
        }

        /// <summary>CG_COMMIT bằng hộp thoại thật: kiểm số dòng, (tùy chọn) lời nhắn trống bị chặn, tick hết, nhập lời nhắn.</summary>
        internal static async Task<string> CommitByCommandAsync(Ctx ctx, ScenarioResult r, Document doc, string message, int expectedRows,
            bool qsave = false, bool tryEmpty = false)
        {
            string name = await NameOf(doc).ConfigureAwait(false);
            LocalRepo beforeRepo = LocalRepo.Open(CommandHelpers.RepoDirOf(name));
            string? before = beforeRepo.Refs.ReadHead().Hash;
            // expectedRows là số object (không tính dòng layer); hộp Commit liệt kê đủ mục của status.
            StatusResult pending = await ctx.StatusAsync(doc, beforeRepo).ConfigureAwait(false);
            int objects = pending.Items.Count(i => i.Kind != StatusKind.LayerModified);
            if (objects != expectedRows)
                throw new ScenarioFailure("kịch bản dựng sai: trước commit '" + message + "' phải có " + expectedRows + " object đổi, có " + Ctx.Describe(pending));
            expectedRows = pending.Items.Count;
            int rows = -1;
            string emptyError = string.Empty;
            CommandRun run = await CommandDriver.RunAsync(doc, "_.CG_COMMIT ", "CG_COMMIT", new[] { "Đã commit " }, qsave: qsave, steps: new UiStep[]
            {
                new DialogStep("cadgit - Commit", form =>
                {
                    var list = UiAutomation.Find<ListView>(form);
                    rows = list.Items.Count;
                    if (rows != expectedRows)
                        throw new ScenarioFailure("hộp Commit phải có " + expectedRows + " dòng, có " + rows);
                    if (list.Items.Cast<ListViewItem>().Any(i => !i.Checked))
                        throw new ScenarioFailure("hộp Commit phải tick sẵn mọi dòng commit được");
                    var box = UiAutomation.Find<ComboBox>(form);
                    if (tryEmpty)
                    {
                        var labels = UiAutomation.LabelTexts(form);
                        box.Text = string.Empty;
                        UiAutomation.Click(form, "Commit");
                        if (form.DialogResult != DialogResult.None)
                            throw new ScenarioFailure("lời nhắn trống mà hộp Commit vẫn nhận");
                        emptyError = UiAutomation.NewLabelText(labels, form);
                    }
                    box.Text = message;
                    UiAutomation.Click(form, "Commit");
                }),
            }).ConfigureAwait(false);
            if (tryEmpty)
            {
                r.Measurements["emptyMessageError"] = emptyError;
                if (emptyError.Length == 0) throw new ScenarioFailure("lời nhắn trống không hiện lời báo trong hộp Commit");
            }
            LocalRepo repo = LocalRepo.Open(CommandHelpers.RepoDirOf(name));
            string? head = repo.Refs.ReadHead().Hash;
            if (head == null || head == before)
                throw new ScenarioFailure("CG_COMMIT '" + message + "' không tạo commit; dòng lệnh: " + run.Tail(3));
            if (!run.Has("Đã commit " + head.Substring(0, 8) + "."))
                throw new ScenarioFailure("CG_COMMIT phải in 'Đã commit " + head.Substring(0, 8) + ".', in: " + run.Tail(3));
            CommitBody body = repo.ReadCommit(head);
            if (body.Message != message || body.AuthorName != ctx.Author.Name)
                throw new ScenarioFailure("commit phải có lời nhắn '" + message + "' và tác giả " + ctx.Author.Name + ", được '" + body.Message + "' " + body.AuthorName);
            return head;
        }

        internal static async Task PushByCommandAsync(Ctx ctx, ScenarioResult r, Document doc, string remote, string expectedHead, CancellationToken ct, string label)
        {
            CommandRun push = await CommandDriver.RunAsync(doc, "_.CG_PUSH ", "CG_PUSH", new[] { "Đã push " }).ConfigureAwait(false);
            r.Measurements[label] = push.Tail(1);
            if (!push.Has("Đã push " + expectedHead.Substring(0, 8)))
                throw new ScenarioFailure("CG_PUSH phải in 'Đã push " + expectedHead.Substring(0, 8) + "', in: " + push.Tail(2));
            using (var client = new CadGitClient(ctx.ServerUrl, ctx.Token))
            {
                RefsResponse refs = await client.GetRefsAsync(ctx.RemoteOwner, remote, ct).ConfigureAwait(false);
                string? main = refs.Refs.Where(x => x.Name == "refs/heads/main").Select(x => x.Commit).FirstOrDefault();
                if (main != expectedHead)
                    throw new ScenarioFailure("sau CG_PUSH main trên server phải là " + expectedHead.Substring(0, 8) + ", được " + Short(main));
            }
        }

        /// <summary>CG_STATUS (hoặc lần chạy đã có): dòng "Trạng thái: N mục." và palette khớp StatusService.</summary>
        internal static async Task RequireStatusPaletteMatchesAsync(Ctx ctx, ScenarioResult r, Document doc, string label, int expected, CommandRun? run = null)
        {
            if (run == null)
                run = await CommandDriver.RunAsync(doc, "_.CG_STATUS ", "CG_STATUS", new[] { "Trạng thái: " }).ConfigureAwait(false);
            string name = await NameOf(doc).ConfigureAwait(false);
            StatusResult status = await ctx.StatusAsync(doc, LocalRepo.Open(CommandHelpers.RepoDirOf(name))).ConfigureAwait(false);
            List<string[]> rows = await UiThread.InvokeAsync(() =>
            {
                StatusPalette? palette = DocUiRegistry.Get(doc).Status;
                if (palette == null || !palette.ShownForTest) throw new ScenarioFailure("CG_STATUS không hiện palette trạng thái");
                return UiAutomation.Rows(UiAutomation.ListWithHeader(palette.ViewForTest, "Trạng thái"));
            }).ConfigureAwait(false);
            var fromService = status.Items.Select(i => Presentation.KindText(i.Kind) + " " + Presentation.OidShort(i.Oid)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var fromPalette = rows.Select(x => x[0] + " " + x[2]).OrderBy(x => x, StringComparer.Ordinal).ToList();
            r.Measurements["status" + label] = run.Tail(1) + " palette=" + string.Join(";", fromPalette);
            // expected là số object; dòng layer (layer mới theo dõi, đổi thuộc tính) tính thêm.
            if (status.Items.Count(i => i.Kind != StatusKind.LayerModified) != expected)
                throw new ScenarioFailure("kịch bản dựng sai: StatusService phải có " + expected + " object, có " + Ctx.Describe(status));
            if (!run.Has("Trạng thái: " + status.Items.Count + " mục"))
                throw new ScenarioFailure("CG_STATUS phải in 'Trạng thái: " + status.Items.Count + " mục', in: " + run.Tail(2));
            if (!fromService.SequenceEqual(fromPalette))
                throw new ScenarioFailure("palette CG_STATUS khác StatusService: palette " + string.Join(";", fromPalette) + ", service " + string.Join(";", fromService));
        }

        internal static Task<List<string[]>> DiffRowsAsync(Document doc) =>
            UiThread.InvokeAsync(() =>
            {
                DiffPalette? palette = DocUiRegistry.Get(doc).Diff;
                if (palette == null || !palette.ShownForTest) throw new ScenarioFailure("không thấy palette Diff");
                return UiAutomation.Rows(UiAutomation.ListWithHeader(palette.ViewForTest, "Thay đổi"));
            });

        private static void RequireSingleRow(CommandRun run, List<string[]> rows, string kindText, string oid, string what)
        {
            if (!run.Has("Diff: 1 mục."))
                throw new ScenarioFailure(what + " phải in 'Diff: 1 mục.', in: " + run.Tail(2));
            if (rows.Count != 1 || rows[0][0] != kindText || rows[0][1] != Presentation.OidShort(oid))
                throw new ScenarioFailure(what + " phải có đúng 1 dòng '" + kindText + " " + Presentation.OidShort(oid) + "', có: "
                    + string.Join("; ", rows.Select(x => string.Join(" ", x))));
        }

        internal static async Task RequireCleanAsync(Ctx ctx, ScenarioResult r, Document doc, string label)
        {
            string name = await NameOf(doc).ConfigureAwait(false);
            StatusResult status = await ctx.StatusAsync(doc, LocalRepo.Open(CommandHelpers.RepoDirOf(name))).ConfigureAwait(false);
            r.Measurements["status" + label] = Ctx.Describe(status);
            if (status.Items.Count != 0)
                throw new ScenarioFailure("status " + label + " phải sạch, được " + Ctx.Describe(status));
        }

        private static async Task RequireSameObjectsAsync(Ctx ctx, Document a, Document b, string when)
        {
            var blobsA = await ctx.BlobsByOidAsync(a, LocalRepo.Open(CommandHelpers.RepoDirOf(await NameOf(a).ConfigureAwait(false)))).ConfigureAwait(false);
            var blobsB = await ctx.BlobsByOidAsync(b, LocalRepo.Open(CommandHelpers.RepoDirOf(await NameOf(b).ConfigureAwait(false)))).ConfigureAwait(false);
            var differ = blobsA.Keys.Union(blobsB.Keys)
                .Where(oid => !blobsA.TryGetValue(oid, out string? x) || !blobsB.TryGetValue(oid, out string? y) || x != y)
                .ToList();
            if (blobsA.Count == 0 || differ.Count > 0)
                throw new ScenarioFailure(when + ": hai bản vẽ phải có cùng object, lệch " + differ.Count + " (A " + blobsA.Count + ", B " + blobsB.Count + ")");
        }
    }
}
