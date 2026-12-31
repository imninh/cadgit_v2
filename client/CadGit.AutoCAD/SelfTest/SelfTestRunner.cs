using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>Kết quả một bước của bài 9 bước.</summary>
    internal sealed class StepResult
    {
        public StepResult(string name, bool ok, long ms, string? error)
        {
            Name = name;
            Ok = ok;
            Ms = ms;
            Error = error;
        }

        public string Name { get; }
        public bool Ok { get; }
        public long Ms { get; }
        public string? Error { get; }
    }

    /// <summary>Kết quả một kịch bản độc lập.</summary>
    internal sealed class ScenarioResult
    {
        public ScenarioResult(string id, string checklist)
        {
            Id = id;
            Checklist = checklist;
        }

        public string Id { get; }
        public string Checklist { get; }
        public bool Ok { get; set; }
        public long Ms { get; set; }
        public string? Error { get; set; }
        public JObject Measurements { get; } = new JObject();
    }

    /// <summary>
    /// Tham số do script tự kiểm ghi. `suite` thiếu thì là
    /// `smoke` (bài 9 bước cũ, hành vi không đổi).
    /// </summary>
    internal sealed class SelfTestConfig
    {
        public string Suite { get; private set; } = "smoke";
        public string ServerUrl { get; private set; } = string.Empty;
        public string Token { get; private set; } = string.Empty;

        /// <summary>Token của tài khoản thứ hai (suite `multi`, vai B); rỗng ở suite khác.</summary>
        public string TokenB { get; private set; } = string.Empty;

        public string Owner { get; private set; } = string.Empty;
        public string Repo { get; private set; } = string.Empty;
        public string WorkDir { get; private set; } = string.Empty;
        public string DwgPath { get; private set; } = string.Empty;
        public string OutputPath { get; private set; } = string.Empty;
        public int StepTimeoutSeconds { get; private set; } = 120;

        /// <summary>Thư mục chứa bản vẽ riêng của từng kịch bản (`&lt;id&gt;-a.dwg`, `&lt;id&gt;-b.dwg`).</summary>
        public string ScenarioDir { get; private set; } = string.Empty;

        /// <summary>Chủ của các kho bản vẽ dùng một lần (suite `single`).</summary>
        public string RemoteOwner { get; private set; } = string.Empty;

        /// <summary>Id kịch bản → tên kho bản vẽ dùng một lần do script tạo.</summary>
        public Dictionary<string, string> RemoteRepos { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Các kịch bản được chọn bằng `-Only` khi sửa mã; rỗng là chạy cả suite.</summary>
        private readonly HashSet<string> _only = new HashSet<string>(StringComparer.Ordinal);

        public bool Runs(string id) => _only.Count == 0 || _only.Contains(id);

        /// <summary>Id kịch bản → chủ kho khi khác `RemoteOwner` (hạn mức mỗi tài khoản là 20 kho).</summary>
        private readonly Dictionary<string, string> _owners = new Dictionary<string, string>(StringComparer.Ordinal);

        public string OwnerOf(string id) => _owners.TryGetValue(id, out string? owner) && owner != null ? owner : RemoteOwner;

        public static SelfTestConfig Load(string path)
        {
            var json = JObject.Parse(File.ReadAllText(path));
            var cfg = new SelfTestConfig
            {
                ServerUrl = RequireString(json, "serverUrl"),
                Token = RequireString(json, "token"),
                WorkDir = RequireString(json, "workDir"),
                DwgPath = RequireString(json, "dwgPath"),
                OutputPath = RequireString(json, "resultPath"),
            };
            var suite = json["suite"];
            if (suite != null && suite.Type == JTokenType.String)
            {
                string value = ((string?)suite ?? string.Empty).Trim();
                if (value.Length > 0) cfg.Suite = value;
            }
            if (cfg.Suite != "smoke" && cfg.Suite != "single" && cfg.Suite != "multi" && cfg.Suite != "commands")
                throw new InvalidOperationException("suite không biết: '" + cfg.Suite + "'");
            if (cfg.Suite == "multi")
                cfg.TokenB = RequireString(json, "tokenB");
            if (cfg.Suite == "commands" && json["tokenB"] != null)
                cfg.TokenB = RequireString(json, "tokenB"); // chủ của kho chỉ đọc
            if (cfg.Suite == "smoke")
            {
                cfg.Owner = RequireString(json, "owner");
                cfg.Repo = RequireString(json, "repo");
            }
            else
            {
                cfg.ScenarioDir = RequireString(json, "scenarioDir");
                cfg.RemoteOwner = RequireString(json, "remoteOwner");
                if (json["remoteRepos"] is JObject repos)
                {
                    foreach (var pair in repos)
                    {
                        if (pair.Value != null && pair.Value.Type == JTokenType.String)
                            cfg.RemoteRepos[pair.Key] = (string)pair.Value!;
                    }
                }
            }
            if (json["remoteOwners"] is JObject owners)
            {
                foreach (var pair in owners) cfg._owners[pair.Key] = (string)pair.Value!;
            }
            if (json["only"] is JArray only)
            {
                foreach (JToken id in only) cfg._only.Add((string)id!);
            }
            var timeout = json["stepTimeoutSeconds"];
            if (timeout != null && timeout.Type == JTokenType.Integer)
                cfg.StepTimeoutSeconds = Math.Max(10, (int)timeout);
            return cfg;
        }

        private static string RequireString(JObject json, string name)
        {
            var token = json[name];
            if (token == null || token.Type != JTokenType.String)
                throw new InvalidOperationException("thiếu trường chuỗi '" + name + "'");
            string value = ((string?)token)?.Trim() ?? string.Empty;
            if (value.Length == 0)
                throw new InvalidOperationException("trường '" + name + "' rỗng");
            return value;
        }
    }

    /// <summary>Phần dùng chung của các suite: bước có thời hạn, chờ lệnh, ghi kết quả.</summary>
    internal static class SelfTestRunner
    {
        internal static async Task<bool> StepAsync(
            List<StepResult> steps, string name, SelfTestConfig cfg,
            Func<CancellationToken, Task> body)
        {
            var clock = Stopwatch.StartNew();
            using (var cts = new CancellationTokenSource())
            {
                Task work = body(cts.Token);
                Task timeout = Task.Delay(TimeSpan.FromSeconds(cfg.StepTimeoutSeconds));
                if (await Task.WhenAny(work, timeout).ConfigureAwait(false) != work)
                {
                    cts.Cancel();
                    steps.Add(new StepResult(name, false, clock.ElapsedMilliseconds,
                        "timeout " + cfg.StepTimeoutSeconds + " giây"));
                    CadGitLog.Error("SELFTEST: " + name + " TIMEOUT");
                    return false;
                }
                try
                {
                    await work.ConfigureAwait(false);
                    steps.Add(new StepResult(name, true, clock.ElapsedMilliseconds, null));
                    CadGitLog.Info("SELFTEST: " + name + " OK (" + clock.ElapsedMilliseconds + " ms)");
                    return true;
                }
                catch (OperationCanceledException)
                {
                    steps.Add(new StepResult(name, false, clock.ElapsedMilliseconds, "đã hủy"));
                    CadGitLog.Error("SELFTEST: " + name + " CANCELLED");
                    return false;
                }
                catch (System.Exception ex)
                {
                    steps.Add(new StepResult(name, false, clock.ElapsedMilliseconds,
                        ex.GetType().Name + ": " + ex.Message));
                    CadGitLog.Error("SELFTEST: " + name + " ERROR: "
                        + ex.GetType().Name + ": " + ex.Message);
                    return false;
                }
            }
        }

        /// <summary>
        /// Chạy một kịch bản với thời hạn riêng. Lỗi hay hết giờ chỉ đánh dấu
        /// kịch bản FAIL; kịch bản sau vẫn chạy (khác bài 9 bước).
        /// </summary>
        internal static async Task<ScenarioResult> ScenarioAsync(
            string id, string checklist, int timeoutSeconds,
            Func<ScenarioResult, CancellationToken, Task> body)
        {
            var result = new ScenarioResult(id, checklist);
            var clock = Stopwatch.StartNew();
            CadGitLog.Info("SELFTEST scenario " + id + ": start");
            using (var cts = new CancellationTokenSource())
            {
                Task work;
                try
                {
                    work = body(result, cts.Token);
                }
                catch (System.Exception ex)
                {
                    work = Task.FromException(ex);
                }
                Task timeout = Task.Delay(TimeSpan.FromSeconds(timeoutSeconds));
                if (await Task.WhenAny(work, timeout).ConfigureAwait(false) != work)
                {
                    cts.Cancel();
                    result.Ok = false;
                    result.Error = "timeout " + timeoutSeconds + " giây";
                }
                else
                {
                    try
                    {
                        await work.ConfigureAwait(false);
                        result.Ok = true;
                    }
                    catch (System.Exception ex)
                    {
                        result.Ok = false;
                        result.Error = ex is ScenarioFailure ? ex.Message : ex.GetType().Name + ": " + ex.Message;
                    }
                }
            }
            result.Ms = clock.ElapsedMilliseconds;
            CadGitLog.Info("SELFTEST scenario " + id + ": " + (result.Ok ? "PASS" : "FAIL")
                + " (" + result.Ms + " ms)" + (result.Error == null ? string.Empty : " " + result.Error));
            return result;
        }

        /// <summary>
        /// Chạy một việc trên luồng chính rồi chờ lệnh AutoCAD tương ứng kết
        /// thúc (`CommandEnded`) — không giả định QSAVE đã xong.
        /// </summary>
        internal static async Task RunOnUiAndWaitCommandAsync(
            Document doc, string commandName, int timeoutSeconds, Action action)
        {
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CommandEventHandler handler = (sender, args) =>
            {
                string name = (args.GlobalCommandName ?? string.Empty).Trim();
                CadGitLog.Info("SELFTEST cmd ended: '" + name + "' (waiting for " + commandName + ")");
                if (string.Equals(name, commandName, StringComparison.OrdinalIgnoreCase))
                    completed.TrySetResult(true);
            };
            doc.CommandEnded += handler;
            try
            {
                CadGitLog.Info("SELFTEST: sending command " + commandName);
                await UiThread.InvokeAsync(action).ConfigureAwait(false);
                CadGitLog.Info("SELFTEST: sent command " + commandName);
                Task timeout = Task.Delay(TimeSpan.FromSeconds(timeoutSeconds));
                if (await Task.WhenAny(completed.Task, timeout).ConfigureAwait(false) != completed.Task)
                    throw new TimeoutException("chờ lệnh " + commandName + " quá " + timeoutSeconds + " giây");
            }
            finally
            {
                doc.CommandEnded -= handler;
            }
        }

        /// <summary>Thêm bước `diagnostics` FAIL nếu bộ dò thấy sai luồng/ngoại lệ không bắt.</summary>
        internal static bool AddDiagnostics(List<StepResult> steps)
        {
            if (Diagnostics.HasThreadViolation)
            {
                steps.Add(new StepResult("diagnostics", false, 0, "wrong thread: Idle (see log)"));
                return false;
            }
            if (Diagnostics.HasUnhandledException)
            {
                steps.Add(new StepResult("diagnostics", false, 0, "unhandled: có ngoại lệ không bắt (xem log)"));
                return false;
            }
            return true;
        }

        internal static void WriteResult(
            SelfTestConfig cfg, List<StepResult> steps, List<ScenarioResult>? scenarios,
            bool ok, DateTimeOffset started)
        {
            var array = new JArray();
            foreach (StepResult step in steps)
            {
                array.Add(new JObject
                {
                    ["name"] = step.Name,
                    ["ok"] = step.Ok,
                    ["ms"] = step.Ms,
                    ["error"] = step.Error == null ? JValue.CreateNull() : new JValue(step.Error),
                });
            }
            var payload = new JObject
            {
                ["ok"] = ok,
                ["suite"] = cfg.Suite,
                ["startedAt"] = started.ToString("o"),
                ["finishedAt"] = DateTimeOffset.Now.ToString("o"),
                ["steps"] = array,
            };
            if (scenarios != null)
            {
                var list = new JArray();
                foreach (ScenarioResult s in scenarios)
                {
                    list.Add(new JObject
                    {
                        ["id"] = s.Id,
                        ["checklist"] = s.Checklist,
                        ["ok"] = s.Ok,
                        ["ms"] = s.Ms,
                        ["error"] = s.Error == null ? JValue.CreateNull() : new JValue(s.Error),
                        ["measurements"] = s.Measurements,
                    });
                }
                payload["scenarios"] = list;
            }
            string dir = Path.GetDirectoryName(cfg.OutputPath) ?? string.Empty;
            if (dir.Length > 0) Directory.CreateDirectory(dir);
            File.WriteAllText(cfg.OutputPath, payload.ToString(Formatting.Indented),
                new UTF8Encoding(false));
            CadGitLog.Info("SELFTEST: result " + (ok ? "PASS" : "FAIL") + " -> " + cfg.OutputPath);
        }
    }

    /// <summary>Kịch bản không đạt điều kiện PASS (lý do đọc được, không kèm tên lớp ngoại lệ).</summary>
    internal sealed class ScenarioFailure : System.Exception
    {
        public ScenarioFailure(string message) : base(message)
        {
        }
    }
}
