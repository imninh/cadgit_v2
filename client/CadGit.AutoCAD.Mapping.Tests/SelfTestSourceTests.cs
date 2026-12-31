using System;
using System.IO;
using System.Linq;
using Xunit;

namespace CadGit.AutoCAD.Mapping.Tests
{
    /// <summary>
    /// Chống tái phát: `CG_SELFTEST` phải được đăng ký như mọi lệnh
    /// khác, và bộ dò `Diagnostics` chỉ được ghi nhận — không được đánh dấu
    /// Handled cho ngoại lệ của AutoCAD.
    /// </summary>
    public class SelfTestSourceTests
    {
        [Fact]
        public void CgSelfTestDuocDangKy()
        {
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string app = File.ReadAllText(Path.Combine(pluginDir, "PluginApp.cs"));
            string command = File.ReadAllText(
                Path.Combine(pluginDir, "Commands", "SelfTestCommand.cs"));

            Assert.Contains(
                "[assembly: CommandClass(typeof(CadGit.AutoCAD.Commands.SelfTestCommand))]", app);
            Assert.Contains("[CommandMethod(\"CG_SELFTEST\")]", command);
            Assert.Contains("CADGIT_SELFTEST", command);
        }

        [Fact]
        public void CgSelfTestKhongDungSaveAs()
        {
            // SAVEAS từ dòng lệnh kẹt ở câu hỏi phiên bản file. Bài thử
            // mở sẵn DWG do script tự kiểm tạo, không gọi SAVEAS.
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string command = File.ReadAllText(
                Path.Combine(pluginDir, "Commands", "SelfTestCommand.cs"));

            Assert.DoesNotContain("SAVEAS", command);
            Assert.Contains("EnsureExpectedDrawingOpenAsync", command);
        }

        [Fact]
        public void DiagnosticsBatDuBonLoaiVaKhongNuot()
        {
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string text = File.ReadAllText(Path.Combine(pluginDir, "Diagnostics.cs"));

            Assert.Contains("AcApp.Idle +=", text);
            Assert.Contains("AppDomain.CurrentDomain.UnhandledException +=", text);
            Assert.Contains("System.Windows.Forms.Application.ThreadException +=", text);
            Assert.Contains("Dispatcher.CurrentDispatcher.UnhandledException +=", text);
            Assert.Contains("UiThread.IsOnUiThread", text);
            Assert.Contains("wrong thread: Idle", text);
            Assert.Contains("unhandled:", text);
            // Chỉ ghi nhận: không được đánh dấu Handled cho ngoại lệ.
            Assert.DoesNotContain("Handled =", text);
        }

        [Fact]
        public void PluginAppBatDiagnosticsSauUiThread()
        {
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string app = File.ReadAllText(Path.Combine(pluginDir, "PluginApp.cs"));

            int ui = app.IndexOf("UiThread.Initialize();", StringComparison.Ordinal);
            int diag = app.IndexOf("Diagnostics.Initialize();", StringComparison.Ordinal);
            Assert.True(ui >= 0, "PluginApp.Initialize phai goi UiThread.Initialize().");
            Assert.True(diag > ui,
                "PluginApp.Initialize phai goi Diagnostics.Initialize() SAU UiThread.Initialize().");
        }

        [Fact]
        public void AsyncRunnerDongCuaSoTrongTryRieng()
        {
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string text = File.ReadAllText(Path.Combine(pluginDir, "AsyncRunner.cs"));

            Assert.Contains("window.Close()", text);
            Assert.Contains("closing progress window failed", text);
            Assert.Contains("finally", text);
        }

        [Fact]
        public void AsyncRunnerBaoLoiKhongNemTiep()
        {
            // `Finish` bắt lỗi thì ghi log trước, rồi ghi dòng lệnh bằng hàm không ném
            // (bản vẽ vừa đóng thì chính WriteMessage ném eNotApplicable).
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string text = File.ReadAllText(Path.Combine(pluginDir, "AsyncRunner.cs"));
            int say = text.IndexOf("Lỗi không lường trước", StringComparison.Ordinal);
            int at = text.LastIndexOf("catch (Exception ex)", say, StringComparison.Ordinal);
            string block = text.Substring(at, say - at);
            Assert.Contains("CadGitLog.Error(title", block);
            Assert.Contains("CommandHelpers.TryWriteMessage(", block);
            Assert.DoesNotContain("editor", block);
        }

        [Fact]
        public void SuiteSingleCoDu13KichBanKhopScript()
        {
            // Đủ 13 kịch bản, đúng id mà script tự kiểm dùng
            // để tạo bản vẽ và kho (test chạy trong container chỉ có client/ và
            // spec/, nên danh sách của script đối chiếu bằng tay).
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string scenarios = File.ReadAllText(Path.Combine(pluginDir, "SelfTest", "SingleDocScenarios.cs"));
            string command = File.ReadAllText(Path.Combine(pluginDir, "Commands", "SelfTestCommand.cs"));
            string[] ids =
            {
                "commands", "entities-roundtrip", "clone-equal", "copy-dup-oid", "units-mismatch",
                "status-kinds", "commit-partial", "revert", "pline2d-bulge", "pline2d-fit",
                "mtext-ucs", "text-tilted", "status-10000",
                "text-aligned-clone",
                "text-mirrored",
                "update-and-move-layer", "attach-sync", "unreadable-entity", "merge-keeps-dirty",
                "locked-layer", "layer-props-back", "missing-resource-once",
                "attach-behind", "layer-missing-linetype", "copy-missing-resource",
                "large-drawing",
                "block-placement", "block-roundtrip", "block-unsupported",
            };
            foreach (string id in ids)
            {
                Assert.Contains("new Definition(\"" + id + "\"", scenarios);
            }
            Assert.Equal(ids.Length, CountOf(scenarios, "new Definition(\""));
            Assert.Contains("SingleDocScenarios.RunAsync", command);
            Assert.Contains("SmokeSuite.RunAsync", command);
        }

        [Fact]
        public void SuiteMultiCoDu17KichBanVaKhongHoiNguoiDung()
        {
            // Đủ 17 kịch bản; câu hỏi "Áp lại HEAD" được thay bằng
            // câu trả lời truyền sẵn và luôn được gỡ khi suite kết thúc.
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string scenarios = File.ReadAllText(Path.Combine(pluginDir, "SelfTest", "MultiDocScenarios.cs"));
            string command = File.ReadAllText(Path.Combine(pluginDir, "Commands", "SelfTestCommand.cs"));
            string[] ids =
            {
                "reopen-clean", "undo-revert", "pull-in-place", "pline2d-width-pull", "pline-vertex-count-pull",
                "pull-missing-style", "fetch-only", "two-accounts-flow", "sync-mismatch-reopen", "sync-mismatch-undo",
                "push-denied", "branch-switch", "branch-merge", "blame-untrack-cleanup", "layer-summary",
                "foreign-layer", "impact-count",
                "large-merge",
                "other-window", "closed-window",
                "content-merge", "content-merge-abort",
                "block-pull",
            };
            foreach (string id in ids)
            {
                Assert.Contains("new Definition(\"" + id + "\"", scenarios);
            }
            Assert.Equal(ids.Length, CountOf(scenarios, "new Definition(\""));
            Assert.Contains("MultiDocScenarios.RunAsync", command);
            Assert.Contains("SyncGuard.AnswerOverride = null;", scenarios);
        }

        [Fact]
        public void CadgitTuKhoaKhongBiTuKhoaTruocChe()
        {
            // AutoCAD chọn từ khóa đầu tiên mà chữ gõ là tiền tố. Từ khóa đứng
            // sau một từ khóa dài hơn cùng tiền tố thì gõ đủ tên vẫn ra lệnh khác
            // (lỗi cũ: `CADGIT Log` chạy CG_LOGIN).
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string source = File.ReadAllText(Path.Combine(pluginDir, "Commands", "CadGitCommand.cs"));
            var keywords = System.Text.RegularExpressions.Regex.Matches(source, "\\(\"([A-Za-z]+)\", \"CG_[A-Z]+\"\\)")
                .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).ToList();
            Assert.Equal(22, keywords.Count);
            for (int later = 0; later < keywords.Count; later++)
            {
                for (int earlier = 0; earlier < later; earlier++)
                {
                    Assert.False(keywords[earlier].StartsWith(keywords[later], StringComparison.OrdinalIgnoreCase),
                        "từ khóa " + keywords[later] + " bị " + keywords[earlier] + " đứng trước che mất");
                }
            }
        }

        [Fact]
        public void SuiteCommandsGoiDungTenLenhQuaDongLenh()
        {
            // 8 kịch bản gọi lệnh CG_* bằng tên qua dòng lệnh.
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string scenarios = File.ReadAllText(Path.Combine(pluginDir, "SelfTest", "CommandScenarios.cs"));
            string command = File.ReadAllText(Path.Combine(pluginDir, "Commands", "SelfTestCommand.cs"));
            string[] ids =
            {
                "config", "login-logout", "init-to-pull", "log-diff",
                "branch-merge-resolve", "blame-revert", "untrack-cleanup", "panel",
                "resolve-overlay",
                "resolve-partial", "merge-abort",
                "reapply-head", "clone-unfinished",
                "log-actions", "palette-close", "server-token",
                "progress", "autosave-layer", "clone-readonly",
                "origin-branch",
                "resolve-table", "resolve-2000", "commit-diff", "resolve-other-drawing", "close-drawings",
                "block-overlay", "block-editing",
            };
            foreach (string id in ids)
            {
                Assert.Contains("new Definition(\"" + id + "\"", scenarios);
            }
            Assert.Equal(ids.Length, CountOf(scenarios, "new Definition(\""));
            Assert.Contains("CommandScenarios.RunAsync", command);
            foreach (string name in new[] { "CG_CONFIG", "CG_LOGIN", "CG_LOGOUT", "CG_LOG", "CG_DIFF", "CG_PANEL" })
                Assert.Contains("\"_." + name + " \"", scenarios);
        }

        [Fact]
        public void CgtRunChiDanhChoSelfTest_KhongLoRaNguoiDung()
        {
            // Lệnh nội bộ để self-test chạy phần "làm" như lệnh thật (nhóm
            // UNDO riêng). Chỉ chạy khi có CADGIT_SELFTEST; không nằm trong
            // CADGIT, palette hay PackageContents.
            string pluginDir = Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD");
            string command = File.ReadAllText(Path.Combine(pluginDir, "Commands", "SelfTestCommand.cs"));
            int at = command.IndexOf("[CommandMethod(\"CGT_RUN\")]", StringComparison.Ordinal);
            Assert.True(at >= 0, "SelfTestCommand phai dang ky CGT_RUN.");
            Assert.True(command.IndexOf("CADGIT_SELFTEST", at, StringComparison.Ordinal) > at,
                "CGT_RUN phai kiem CADGIT_SELFTEST.");
            foreach (string file in new[] { Path.Combine("Commands", "CadGitCommand.cs"), Path.Combine("Ui", "CommandPanel.cs"), "PackageContents.xml" })
                Assert.DoesNotContain("CGT_", File.ReadAllText(Path.Combine(pluginDir, file)));
            string scenarios = File.ReadAllText(Path.Combine(pluginDir, "SelfTest", "MultiDocScenarios.cs"));
            Assert.Contains("RunAsCommandAsync(a, () => { RevertCommand.RevertIds(", scenarios);
        }

        private static int CountOf(string text, string needle)
        {
            int count = 0;
            int at = 0;
            while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
            {
                count++;
                at += needle.Length;
            }
            return count;
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "client", "CadGit.AutoCAD", "PluginApp.cs")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException(
                "Khong tim thay thu muc goc repo tu " + AppContext.BaseDirectory);
        }
    }
}
