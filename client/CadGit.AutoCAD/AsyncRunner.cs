using System;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using CadGit.AutoCAD.Commands;
using CadGit.Core.Net;

namespace CadGit.AutoCAD
{
    /// <summary>
    /// Quy ước chạy lệnh mạng DUY NHẤT của plugin (ghi ở đây):
    ///
    /// 1. Lệnh (`[CommandMethod]`, đồng bộ, `void`) đọc cấu hình/token rồi mở
    ///    `ProgressWindow` bằng `Application.ShowModelessDialog`.
    /// 2. Việc mạng chạy trên luồng nền (`Task.Run`), dùng chung một
    ///    `HttpClient` của `CadGitClient` (Core), nhận `CancellationToken`.
    ///    TUYỆT ĐỐI không chờ đồng bộ trên luồng UI (treo AutoCAD, lỗi G16).
    ///    Kiểm chứng bằng Select-String.
    /// 3. Xong (hoặc lỗi/hủy), kết quả quay về **luồng chính** qua `UiThread`
    ///    (BeginInvoke) rồi mới đóng hộp tiến trình và gọi API AutoCAD.
    ///    `ExecuteInApplicationContext` chỉ được gọi bên trong callback đã ở
    ///    luồng chính (`UiThread.RunInApplicationContext`), không bao giờ từ
    ///    thread pool. Mọi sửa DB nằm trong `doc.LockDocument()`.
    ///    Không `async void` trên lệnh: bọc try/catch ở mức lệnh.
    /// 4. Kết quả luôn vào ĐÚNG bản vẽ đã gọi lệnh, không phải bản vẽ
    ///    đang hiện: người dùng có thể đã chuyển cửa sổ. Bản vẽ đã đóng thì báo và
    ///    không áp. Bấm Hủy trước lúc áp thì không áp; việc không có phần áp
    ///    (push, fetch) đã xong thật thì vẫn báo là xong.
    /// </summary>
    public static class AsyncRunner
    {
        public static void Run<T>(
            Document doc,
            string title,
            Func<CadGitClient, CancellationToken, IProgress<SyncProgress>, Task<T>> work,
            Func<T, string> describe,
            Action<Document, T>? apply = null,
            bool clearTokenOn401 = false,
            bool lockApply = true)
        {
            var ed = doc.Editor;
            var settings = PluginSettings.Load();
            if (string.IsNullOrEmpty(settings.ServerUrl))
            {
                ed.WriteMessage("\nChưa cấu hình máy chủ. Chạy CG_CONFIG trước.\n");
                return;
            }
            var token = CredentialStore.LoadToken(settings.ServerUrl);
            if (token == null || token.Length == 0)
            {
                ed.WriteMessage("\nChưa đăng nhập. Chạy CG_LOGIN trước.\n");
                return;
            }

            RunWithToken(doc, title, settings.ServerUrl, token, work, describe, apply, clearTokenOn401, lockApply: lockApply);
        }

        /// <summary>
        /// Chạy việc nền KHÔNG cần token (dùng cho CG_CONFIG kiểm tra health).
        /// Mở hộp tiến trình modeless, health xong mới lưu URL.
        /// </summary>
        public static void RunAnonymous<T>(
            Document doc,
            string title,
            Func<CancellationToken, Task<T>> work,
            Func<T, string> describe,
            Action<Document, T>? apply = null,
            bool lockApply = true,
            bool touchesDrawing = true)
        {
            string docName = NameOf(doc);
            var window = new ProgressWindow(title);
            try
            {
                Application.ShowModelessDialog(window);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                doc.Editor.WriteMessage("\nKhông mở được hộp tiến trình: " + ex.Message + "\n");
                window.Dispose();
                return;
            }

            var cts = CancellationTokenSource.CreateLinkedTokenSource(window.Token);
            var task = Task.Run(() => work(cts.Token));
            _ = HandleAsync(window, doc, docName, title, task, describe, apply, cts,
                clearTokenOn401: false, lockApply: lockApply, touchesDrawing: touchesDrawing);
        }

        /// <summary>
        /// Hỏi người dùng trên luồng chính từ một tác vụ nền (ví dụ chọn repo
        /// trong lúc đang tải). Đi qua `UiThread.InvokeAsync` — KHÔNG gọi
        /// `ExecuteInApplicationContext` từ thread pool.
        /// </summary>
        public static Task<T> AskOnUiThread<T>(Document doc, Func<T> ask)
        {
            return UiThread.InvokeAsync(() =>
            {
                if (!IsOpen(doc)) throw new InvalidOperationException("Bản vẽ gọi lệnh đã đóng.");
                return ask();
            });
        }

        internal static void RunWithToken<T>(
            Document doc,
            string title,
            string serverUrl,
            string token,
            Func<CadGitClient, CancellationToken, IProgress<SyncProgress>, Task<T>> work,
            Func<T, string> describe,
            Action<Document, T>? apply,
            bool clearTokenOn401,
            Func<System.Exception, string>? describeError = null,
            bool lockApply = true,
            bool touchesDrawing = true,
            Action<T>? discard = null)
        {
            // Các lệnh mạng truyền thẳng token đã lưu (rỗng sau CG_LOGOUT);
            // báo rõ như `Run` thay vì gửi yêu cầu không token rồi in lỗi máy chủ.
            if (string.IsNullOrEmpty(serverUrl))
            {
                doc.Editor.WriteMessage("\nChưa cấu hình máy chủ. Chạy CG_CONFIG trước.\n");
                return;
            }
            bool otherServer = RepoServer.DiffersFromConfigured(serverUrl, out string configured);
            if (otherServer)
                doc.Editor.WriteMessage("\nKho này dùng máy chủ " + serverUrl + ", khác máy chủ đang cấu hình ("
                    + (configured.Length == 0 ? "chưa có" : configured) + ").\n");
            if (string.IsNullOrEmpty(token))
            {
                doc.Editor.WriteMessage(otherServer
                    ? "\nChưa đăng nhập ở " + serverUrl + ". Chạy CG_CONFIG chọn máy chủ đó rồi CG_LOGIN.\n"
                    : "\nChưa đăng nhập. Chạy CG_LOGIN trước.\n");
                return;
            }
            string docName = NameOf(doc);
            var window = new ProgressWindow(title);
            try
            {
                Application.ShowModelessDialog(window);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                doc.Editor.WriteMessage("\nKhông mở được hộp tiến trình: " + ex.Message + "\n");
                window.Dispose();
                return;
            }

            var progress = new WindowProgress(window);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(window.Token);

            var task = Task.Run(async () =>
            {
                using (var client = new CadGitClient(serverUrl, token))
                {
                    return await work(client, cts.Token, progress).ConfigureAwait(false);
                }
            });
            _ = HandleAsync(window, doc, docName, title, task, describe, apply, cts, clearTokenOn401, describeError,
                lockApply, touchesDrawing, discard, () => CredentialStore.Forget(serverUrl, token));
        }

        /// <summary>Báo thẳng từ luồng nền, giữ đúng thứ tự (`Progress&lt;T&gt;` có thể đảo thứ tự khi không có ngữ cảnh).</summary>
        private sealed class WindowProgress : IProgress<SyncProgress>
        {
            private readonly ProgressWindow _window;

            public WindowProgress(ProgressWindow window)
            {
                _window = window;
            }

            public void Report(SyncProgress value) => _window.Report(value.Describe());
        }

        private static async Task HandleAsync<T>(
            ProgressWindow window,
            Document doc,
            string docName,
            string title,
            Task<T> task,
            Func<T, string> describe,
            Action<Document, T>? apply,
            CancellationTokenSource cts,
            bool clearTokenOn401,
            Func<System.Exception, string>? describeError = null,
            bool lockApply = true,
            bool touchesDrawing = true,
            Action<T>? discard = null,
            Func<bool>? forgetToken = null)
        {
            T value = default!;
            bool ok = false;
            string? failure = null;
            bool unauthorized = false;
            bool cancelled = false;
            System.Exception? taskFailure = null;
            try
            {
                // Lấy giá trị bằng await (task đã xong nên không chặn luồng).
                value = await task.ConfigureAwait(false);
                ok = true;
            }
            catch (OperationCanceledException ex)
            {
                cancelled = true;
                taskFailure = ex;
            }
            catch (CadGitApiException ex) when (IsCancelled(ex))
            {
                cancelled = true;
                taskFailure = ex;
            }
            catch (CadGitApiException ex)
            {
                failure = ApiFailureText(ex);
                unauthorized = ex.Status == 401;
                taskFailure = ex;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                taskFailure = ex;
            }
            // Đang ở thread pool: quay về luồng chính rồi mới đóng cửa sổ và
            // gọi API AutoCAD. TUYỆT ĐỐI không gọi ExecuteInApplicationContext
            // từ đây (làm AutoCAD phát Idle trên luồng nền).
            try
            {
                UiThread.Post(() =>
                {
                    // Nút Hủy còn bấm được tới đúng lúc này: đọc trước khi đóng cửa sổ.
                    if (window.CancelRequested && apply != null) cancelled = true;
                    // Lỗi đóng cửa sổ KHÔNG được chặn Finish:
                    // Close nằm trong try riêng, vẫn chạy Finish dù Close ném.
                    try
                    {
                        if (!window.IsDisposed) window.Close();
                    }
                    catch (Exception ex)
                    {
                        CadGitLog.Error("AsyncRunner: closing progress window failed: "
                            + ex.GetType().Name + ": " + ex.Message);
                    }
                    try
                    {
                        UiThread.RunInApplicationContext(() =>
                        {
                            bool applied = false;
                            try
                            {
                                applied = Finish(doc, docName, title, ok, cancelled, unauthorized, failure, value,
                                    describe, apply, clearTokenOn401, describeError, taskFailure, lockApply, touchesDrawing, forgetToken);
                            }
                            finally
                            {
                                if (ok && !applied) discard?.Invoke(value);
                            }
                        });
                    }
                    finally
                    {
                        cts.Dispose();
                    }
                });
            }
            catch (Exception ex)
            {
                CadGitLog.Error("AsyncRunner.HandleAsync: cannot return to main thread: "
                    + ex.GetType().Name + ": " + ex.Message);
                cts.Dispose();
            }
        }

        /// <summary>Báo kết quả và áp. Trả true khi `apply` đã được gọi (kể cả khi nó ném lỗi).</summary>
        private static bool Finish<T>(
            Document doc,
            string docName,
            string title,
            bool ok,
            bool cancelled,
            bool unauthorized,
            string? failure,
            T value,
            Func<T, string> describe,
            Action<Document, T>? apply,
            bool clearTokenOn401,
            Func<System.Exception, string>? describeError,
            System.Exception? taskFailure,
            bool lockApply,
            bool touchesDrawing,
            Func<bool>? forgetToken)
        {
            UiThread.AssertOnUiThread("AsyncRunner.Finish");
            bool open = IsOpen(doc);
            var active = Application.DocumentManager.MdiActiveDocument;
            // Dòng lệnh của bản vẽ không hiện thì không ghi được (eNotApplicable): báo ở
            // bản vẽ đang hiện, kèm tên bản vẽ đã gọi lệnh.
            Document? shown = active;
            var editor = active?.Editor;
            string prefix = active == doc ? string.Empty : "[" + docName + "] ";
            bool applied = false;
            try
            {
                if (cancelled)
                {
                    editor?.WriteMessage("\n" + prefix + "Đã hủy bỏ.\n");
                    CadGitLog.Info(title + ": user cancelled");
                }
                else if (!ok)
                {
                    if (unauthorized && clearTokenOn401)
                    {
                        bool removed = forgetToken != null && forgetToken();
                        editor?.WriteMessage("\n" + prefix + (removed
                            ? "Token sai hoặc hết hạn. Đã xóa token, hãy chạy CG_LOGIN lại.\n"
                            : "Token sai hoặc hết hạn, không được lưu. Hãy chạy CG_LOGIN lại.\n"));
                        CadGitLog.Warn(title + ": 401, " + (removed ? "token removed" : "token not saved"));
                    }
                    else
                    {
                        string message = FailureMessage(failure ?? "Lỗi không rõ.", taskFailure, describeError);
                        CadGitLog.Warn(title + ": error: " + message);
                        editor?.WriteMessage("\n" + prefix + "Lỗi: " + message + "\n");
                    }
                }
                else if (!open && touchesDrawing)
                {
                    // `describe` của lệnh có thể ghi vào `doc.Editor`: không gọi khi đã đóng.
                    editor?.WriteMessage("\n" + title + ": bản vẽ " + docName + " đã đóng trong lúc lệnh chạy"
                        + (apply == null ? "; phần việc với máy chủ đã xong.\n" : ", kết quả không được áp vào bản vẽ nào.\n"));
                    CadGitLog.Warn(title + ": drawing closed, not applied: " + docName);
                }
                else
                {
                    if (apply != null && touchesDrawing && active != doc)
                    {
                        // Đưa bản vẽ đã gọi lệnh ra trước: hộp hỏi, palette, dòng lệnh và
                        // QSAVE của phần áp đều cần nó là bản vẽ hiện hành.
                        Application.DocumentManager.MdiActiveDocument = doc;
                        shown = doc;
                        editor = doc.Editor;
                        prefix = string.Empty;
                        CadGitLog.Info(title + ": activated " + docName);
                    }
                    editor?.WriteMessage("\n" + prefix + describe(value) + "\n");
                    CadGitLog.Info(title + ": done");
                    if (apply != null)
                    {
                        applied = true;
                        if (lockApply && open)
                        {
                            using (doc.LockDocument())
                            {
                                apply(doc, value);
                            }
                        }
                        else
                        {
                            apply(doc, value);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // Lỗi có thể đến từ chính việc ghi dòng lệnh (bản vẽ vừa đóng): log trước, rồi ghi không ném.
                CadGitLog.Error(title + ": " + ex.GetType().Name + ": " + ex.Message);
                CommandHelpers.TryWriteMessage("\n" + prefix + "Lỗi không lường trước: " + ex.Message + "\n", shown);
            }
            return applied;
        }

        /// <summary>Bản vẽ còn mở không. Gọi trên luồng chính.</summary>
        internal static bool IsOpen(Document doc)
        {
            if (doc.IsDisposed) return false;
            foreach (Document candidate in Application.DocumentManager)
            {
                if (candidate == doc) return true;
            }
            return false;
        }

        private static string NameOf(Document doc) => System.IO.Path.GetFileName(doc.Name);

        /// <summary>`CadGitClient` báo người dùng hủy bằng mã này, không bằng `OperationCanceledException`.</summary>
        internal static bool IsCancelled(CadGitApiException ex) => ex.Code == "cancelled";

        /// <summary>Chữ lỗi mặc định cho lỗi API (khi lệnh không có `describeError`).</summary>
        internal static string ApiFailureText(CadGitApiException ex) =>
            ex.Status == 0 ? "Không nối được tới máy chủ (" + ex.Code + ")."
                : ex.Status == 401 ? "Phiên hết hạn." : "Máy chủ trả lời " + ex.Status + " (" + ex.Code + ").";

        /// <summary>
        /// Dòng "Lỗi: ..." người dùng thấy khi việc nền lỗi (không phải 401 có
        /// xóa token). Tách ra để `CG_SELFTEST` kiểm đúng chữ lệnh thật in.
        /// </summary>
        internal static string FailureMessage(string failure, System.Exception? taskFailure,
            Func<System.Exception, string>? describeError)
        {
            string message = failure;
            if (describeError != null && taskFailure != null)
            {
                try
                {
                    message = describeError(taskFailure);
                }
                catch (System.Exception)
                {
                }
            }
            return message;
        }

        /// <summary>
        /// Chờ task CỤC BỘ trên luồng gọi. CHỈ dùng cho `SyncService.CommitAsync`
        /// và `RevertAsync`: toàn bộ là gọi đồng bộ (file + AutoCAD API đòi đúng
        /// luồng lệnh), `await` duy nhất là `CompletedTask` nên không bao giờ treo
        /// UI. TUYỆT ĐỐI không dùng cho mạng (mạng đi `Run`/`RunWithToken`).
        /// </summary>
        public static T AwaitLocal<T>(System.Threading.Tasks.Task<T> task) =>
            task.GetAwaiter().GetResult();

        /// <summary>Kiểm tra `GET /api/v1/health` đồng bộ trên luồng nền (dùng cho CG_CONFIG).</summary>
        public static async Task<bool> CheckHealthAsync(string serverUrl, CancellationToken ct)
        {
            try
            {
                using (var http = new System.Net.Http.HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(10);
                    using (var response = await http.GetAsync(serverUrl.TrimEnd('/') + "/api/v1/health", ct).ConfigureAwait(false))
                    {
                        return response.IsSuccessStatusCode;
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
