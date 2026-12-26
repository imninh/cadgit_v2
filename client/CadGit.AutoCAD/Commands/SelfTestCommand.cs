using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using CadGit.AutoCAD.SelfTest;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>
    /// `CG_SELFTEST` — bài tự kiểm cho smoke test GUI.
    ///
    /// KHÔNG dành cho người dùng: chỉ chạy khi có biến môi trường
    /// `CADGIT_SELFTEST` trỏ tới file tham số JSON do script tự kiểm
    /// tạo. Lớp này chỉ điều phối: đọc tham số, chọn suite (`smoke` mặc định là
    /// bài 9 bước của `SelfTest/SmokeSuite.cs`; `single` là các kịch bản một
    /// bản vẽ của `SelfTest/SingleDocScenarios.cs`; `multi` là các kịch bản hai
    /// bản vẽ, hai tài khoản của `SelfTest/MultiDocScenarios.cs`; `commands` gọi
    /// đúng tên lệnh `CG_*` qua dòng lệnh, `SelfTest/CommandScenarios.cs`), kết quả ghi
    /// `selftest-result.json` kể cả khi lỗi.
    /// </summary>
    public class SelfTestCommand
    {
        [CommandMethod("CG_SELFTEST")]
        public void SelfTest()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            string? path = Environment.GetEnvironmentVariable("CADGIT_SELFTEST");
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                doc.Editor.WriteMessage("\nCG_SELFTEST chỉ dùng cho kiểm thử (thiếu biến CADGIT_SELFTEST).\n");
                return;
            }
            SelfTestConfig cfg;
            try
            {
                cfg = SelfTestConfig.Load(path);
            }
            catch (System.Exception ex)
            {
                doc.Editor.WriteMessage("\nCG_SELFTEST: tham số sai: " + ex.Message + "\n");
                CadGitLog.Error("SELFTEST: bad parameter: " + ex.Message);
                return;
            }
            CadGitLog.Info("SELFTEST: start, suite=" + cfg.Suite + ", workDir=" + cfg.WorkDir);
            // Chạy nền để trả quyền cho vòng lặp thông điệp của AutoCAD; mọi
            // API AutoCAD trong các bước đi qua UiThread.
            if (cfg.Suite == "single")
                _ = Task.Run(() => SingleDocScenarios.RunAsync(doc, cfg));
            else if (cfg.Suite == "multi")
                _ = Task.Run(() => MultiDocScenarios.RunAsync(doc, cfg));
            else if (cfg.Suite == "commands")
                _ = Task.Run(() => CommandScenarios.RunAsync(doc, cfg));
            else
                _ = Task.Run(() => SmokeSuite.RunAsync(doc, cfg));
        }

        /// <summary>Tên lệnh nội bộ của self-test (không thuộc 22 lệnh CG_*, không có trong CADGIT).</summary>
        internal const string RunCommandName = "CGT_RUN";

        private static readonly object PendingGate = new object();
        private static Action? _pending;

        /// <summary>Đặt việc cho lần `CGT_RUN` kế tiếp (self-test gửi lệnh ngay sau đó).</summary>
        internal static void SetPending(Action action)
        {
            lock (PendingGate) _pending = action;
        }

        /// <summary>Gỡ việc chưa chạy (lệnh hết giờ hoặc lỗi gửi).</summary>
        internal static void ClearPending()
        {
            lock (PendingGate) _pending = null;
        }

        /// <summary>
        /// `CGT_RUN`: chạy việc self-test đã đặt sẵn BÊN TRONG một lệnh
        /// AutoCAD thật, để việc đó có nhóm UNDO riêng đúng như khi người dùng gõ
        /// lệnh (ví dụ phần "làm" của CG_REVERT, rồi `U`). Thao tác từ ngữ cảnh
        /// ứng dụng bị AutoCAD gộp chung một nhóm UNDO nên không đo được `U`.
        /// Chỉ chạy khi có `CADGIT_SELFTEST` và có việc đang chờ.
        /// </summary>
        [CommandMethod("CGT_RUN")]
        public void RunPending()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CADGIT_SELFTEST")))
            {
                doc.Editor.WriteMessage("\nCGT_RUN chỉ dùng cho kiểm thử.\n");
                return;
            }
            Action? action;
            lock (PendingGate)
            {
                action = _pending;
                _pending = null;
            }
            if (action == null)
            {
                doc.Editor.WriteMessage("\nCGT_RUN: không có việc nào đang chờ.\n");
                return;
            }
            action();
        }

        /// <summary>Hai bước đầu của mọi suite: health + lưu cấu hình, đăng nhập.</summary>
        internal static async Task<bool> ConfigAndLoginAsync(
            List<StepResult> steps, SelfTestConfig cfg, Action<CommitAuthor> setAuthor)
        {
            bool ok = await SelfTestRunner.StepAsync(steps, "config", cfg, async ct =>
            {
                if (!await AsyncRunner.CheckHealthAsync(cfg.ServerUrl, ct).ConfigureAwait(false))
                    throw new InvalidOperationException("health: máy chủ không trả lời " + cfg.ServerUrl);
                await UiThread.InvokeAsync(() => PluginCommands.SaveServerConfig(cfg.ServerUrl, true))
                    .ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (!ok) return false;
            return await SelfTestRunner.StepAsync(steps, "login", cfg, async ct =>
            {
                using (var client = new CadGitClient(cfg.ServerUrl, cfg.Token))
                {
                    var me = await client.GetMeAsync(ct).ConfigureAwait(false);
                    setAuthor(new CommitAuthor(me.Id, me.Login));
                    await UiThread.InvokeAsync(() => PluginCommands.CompleteLogin(me))
                        .ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Kiểm bản vẽ đang mở đúng là file do script tạo sẵn (không
        /// ghi file bằng lệnh lưu-thành-tên, vì lệnh đó từ dòng lệnh hỏi phiên
        /// bản file rồi kẹt).
        /// Sai file thì ném lỗi, bước gọi hàm này FAIL với lý do rõ.
        /// </summary>
        internal static async Task EnsureExpectedDrawingOpenAsync(Document doc, string dwgPath)
        {
            string expected = Path.GetFullPath(dwgPath);
            string actual = await UiThread.InvokeAsync(() => doc.Name).ConfigureAwait(false);
            string actualFull = string.IsNullOrEmpty(actual) ? string.Empty : Path.GetFullPath(actual);
            CadGitLog.Info("SELFTEST: open drawing = " + actualFull);
            if (!string.Equals(actualFull, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "bản vẽ đang mở là '" + actualFull + "', phải là '" + expected + "'");
            if (!File.Exists(expected))
                throw new InvalidOperationException("thiếu file bản vẽ " + expected);
        }
    }
}
