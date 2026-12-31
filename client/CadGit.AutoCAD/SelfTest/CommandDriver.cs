using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Một câu trả lời giao diện mà lệnh sẽ hỏi trong lúc chạy (suite
    /// `commands`): hộp thoại WinForms của plugin hoặc MessageBox. Bước chạy trên luồng
    /// chính, theo đúng thứ tự khai báo.
    /// </summary>
    internal abstract class UiStep
    {
        protected UiStep(string title)
        {
            Title = title;
        }

        /// <summary>Tiêu đề cửa sổ (khớp đúng, như người dùng thấy).</summary>
        public string Title { get; }

        public bool Done { get; protected set; }

        public string? Error { get; protected set; }

        /// <summary>Chạy trên luồng chính; true khi đã trả lời xong bước này.</summary>
        internal abstract bool TryHandle(ISet<Form> handledForms);

        protected static string Describe(System.Exception ex) =>
            ex is ScenarioFailure ? ex.Message : ex.GetType().Name + ": " + ex.Message;
    }

    /// <summary>Trả lời một hộp thoại WinForms (điền ô, tick, bấm nút) bằng `answer`.</summary>
    internal sealed class DialogStep : UiStep
    {
        private readonly Action<Form> _answer;

        public DialogStep(string title, Action<Form> answer)
            : base(title)
        {
            _answer = answer;
        }

        internal override bool TryHandle(ISet<Form> handledForms)
        {
            Form? form = UiAutomation.FindDialog(Title, handledForms);
            if (form == null) return false;
            handledForms.Add(form);
            try
            {
                _answer(form);
            }
            catch (System.Exception ex)
            {
                Error = "hộp '" + Title + "': " + Describe(ex);
                UiAutomation.CancelForm(form);
            }
            Done = true;
            return true;
        }
    }

    /// <summary>Trả lời một MessageBox (Yes/No) theo tiêu đề; giữ lại chữ trong hộp.</summary>
    internal sealed class MessageBoxStep : UiStep
    {
        private readonly bool _yes;

        public MessageBoxStep(string title, bool yes)
            : base(title)
        {
            _yes = yes;
        }

        public string Text { get; private set; } = string.Empty;

        internal override bool TryHandle(ISet<Form> handledForms)
        {
            IntPtr box = UiAutomation.FindMessageBox(Title);
            if (box == IntPtr.Zero) return false;
            Text = UiAutomation.MessageBoxText(box);
            UiAutomation.AnswerMessageBox(box, _yes);
            Done = true;
            return true;
        }
    }

    /// <summary>Kết quả một lần chạy lệnh: các dòng dòng lệnh in ra sau mốc, sự kiện lệnh.</summary>
    internal sealed class CommandRun
    {
        public CommandRun(List<string> lines, List<string> events, long ms)
        {
            Lines = lines;
            Events = events;
            Ms = ms;
        }

        public List<string> Lines { get; }

        public List<string> Events { get; }

        public long Ms { get; }

        public bool Has(string fragment) => Lines.Any(l => l.IndexOf(fragment, StringComparison.Ordinal) >= 0);

        public string? First(string fragment) => Lines.FirstOrDefault(l => l.IndexOf(fragment, StringComparison.Ordinal) >= 0);

        /// <summary>Các dòng có nội dung (bỏ dòng trống), để ghi vào số đo.</summary>
        public string Tail(int count = 12) =>
            string.Join(" | ", Lines.Where(l => l.Trim().Length > 0).Reverse().Take(count).Reverse());
    }

    /// <summary>
    /// Chạy lệnh thật theo tên: ghi một mốc lên dòng lệnh, gửi chuỗi
    /// `input` bằng `SendStringToExecute` như người dùng gõ, trả lời các hộp thoại
    /// theo `UiStep`, chờ `CommandEnded`, dòng chữ mong đợi trên dòng lệnh và
    /// QSAVE (nếu có). Hộp thoại "cadgit" không có trong kịch bản thì bị hủy và
    /// lần chạy FAIL (không treo AutoCAD).
    /// </summary>
    internal static class CommandDriver
    {
        private static int _sequence;

        internal static async Task<CommandRun> RunAsync(
            Document doc,
            string input,
            string? endCommand,
            string[]? waitAny,
            bool qsave = false,
            IList<UiStep>? steps = null,
            bool allowError = false,
            int timeoutSeconds = 120,
            Action? uiTrigger = null)
        {
            string marker = "[cgt-" + Interlocked.Increment(ref _sequence) + "]";
            var events = new ConcurrentQueue<string>();
            CommandEventHandler ended = (s, a) => events.Enqueue("end:" + Name(a));
            CommandEventHandler cancelled = (s, a) => events.Enqueue("cancel:" + Name(a));
            CommandEventHandler failed = (s, a) => events.Enqueue("fail:" + Name(a));
            await UiThread.InvokeAsync(() =>
            {
                if (AcApp.DocumentManager.MdiActiveDocument != doc)
                    AcApp.DocumentManager.MdiActiveDocument = doc;
                doc.CommandEnded += ended;
                doc.CommandCancelled += cancelled;
                doc.CommandFailed += failed;
                UiAutomation.ResetAnswered();
                doc.Editor.WriteMessage("\n" + marker + "\n");
            }).ConfigureAwait(false);

            var stepList = steps ?? new List<UiStep>();
            var unexpected = new ConcurrentQueue<string>();
            var clock = Stopwatch.StartNew();
            List<string> lines = new List<string>();
            Task? trigger = null;
            using (var stop = new CancellationTokenSource())
            {
                Task driver = DriveAsync(stepList, unexpected, stop.Token);
                try
                {
                    CadGitLog.Info("SELFTEST commands: run " + marker + " " + (uiTrigger != null ? "(bấm giao diện)" : input.Trim()));
                    if (uiTrigger != null)
                        trigger = UiThread.InvokeAsync(uiTrigger);
                    else
                        await UiThread.InvokeAsync(() => doc.SendStringToExecute(input, true, false, false)).ConfigureAwait(false);

                    while (true)
                    {
                        await Task.Delay(200).ConfigureAwait(false);
                        lines = await UiThread.InvokeAsync(() => LinesAfter(marker)).ConfigureAwait(false);
                        string[] seen = events.ToArray();
                        if (endCommand != null && (seen.Contains("cancel:" + endCommand) || seen.Contains("fail:" + endCommand)))
                            throw Fail("lệnh " + endCommand + " bị hủy hoặc lỗi", lines, seen, stepList);
                        if (!allowError)
                        {
                            string? error = lines.FirstOrDefault(l => l.IndexOf("Lỗi", StringComparison.Ordinal) >= 0);
                            if (error != null) throw Fail("lệnh in lỗi: " + error.Trim(), lines, seen, stepList);
                        }
                        string? refused = lines.FirstOrDefault(l => l.IndexOf("Invalid option keyword", StringComparison.Ordinal) >= 0);
                        if (refused != null) throw Fail("AutoCAD không nhận câu trả lời ở lời nhắc: " + refused.Trim(), lines, seen, stepList);
                        if (!unexpected.IsEmpty)
                            throw Fail("hộp thoại không có trong kịch bản: " + string.Join(", ", unexpected), lines, seen, stepList);
                        UiStep? broken = stepList.FirstOrDefault(s => s.Error != null);
                        if (broken != null) throw Fail(broken.Error!, lines, seen, stepList);
                        if (trigger != null && trigger.IsFaulted)
                            throw Fail("thao tác giao diện lỗi: " + trigger.Exception?.GetBaseException().Message, lines, seen, stepList);

                        bool commandDone = endCommand == null || seen.Contains("end:" + endCommand);
                        bool lineDone = waitAny == null || waitAny.Any(w => lines.Any(l => l.IndexOf(w, StringComparison.Ordinal) >= 0));
                        bool qsaveDone = !qsave || seen.Contains("end:QSAVE");
                        bool stepsDone = stepList.All(s => s.Done);
                        bool triggerDone = trigger == null || trigger.IsCompleted;
                        if (commandDone && lineDone && qsaveDone && stepsDone && triggerDone) break;
                        if (clock.Elapsed.TotalSeconds > timeoutSeconds)
                        {
                            var missing = new List<string>();
                            if (!commandDone) missing.Add("CommandEnded " + endCommand);
                            if (!lineDone) missing.Add("dòng '" + string.Join("' hoặc '", waitAny!) + "'");
                            if (!qsaveDone) missing.Add("QSAVE");
                            if (!stepsDone) missing.Add("hộp " + string.Join(", ", stepList.Where(s => !s.Done).Select(s => "'" + s.Title + "'")));
                            if (!triggerDone) missing.Add("thao tác giao diện");
                            throw Fail("quá " + timeoutSeconds + " giây, còn chờ: " + string.Join("; ", missing), lines, seen, stepList);
                        }
                    }
                }
                finally
                {
                    stop.Cancel();
                    try
                    {
                        await driver.ConfigureAwait(false);
                    }
                    catch (System.Exception ex)
                    {
                        CadGitLog.Warn("SELFTEST commands: driver: " + ex.GetType().Name + ": " + ex.Message);
                    }
                    // Không để hộp thoại nào treo lại cho kịch bản sau.
                    try
                    {
                        await UiThread.InvokeAsync(() => UiAutomation.DismissAll()).ConfigureAwait(false);
                    }
                    catch (System.Exception ex)
                    {
                        CadGitLog.Warn("SELFTEST commands: dismiss: " + ex.GetType().Name + ": " + ex.Message);
                    }
                    await UiThread.InvokeAsync(() =>
                    {
                        doc.CommandEnded -= ended;
                        doc.CommandCancelled -= cancelled;
                        doc.CommandFailed -= failed;
                    }).ConfigureAwait(false);
                }
            }
            var run = new CommandRun(lines, events.ToList(), clock.ElapsedMilliseconds);
            CadGitLog.Info("SELFTEST commands: done " + marker + " (" + run.Ms + " ms): " + run.Tail(6));
            return run;
        }

        private static async Task DriveAsync(IList<UiStep> steps, ConcurrentQueue<string> unexpected, CancellationToken stop)
        {
            var handled = new HashSet<Form>();
            int index = 0;
            while (!stop.IsCancellationRequested)
            {
                int current = index;
                bool advanced = await UiThread.InvokeAsync(() =>
                {
                    bool done = current < steps.Count && steps[current].TryHandle(handled);
                    // Hộp "cadgit" không phải bước hiện tại hay bước sau: hủy để lệnh không treo.
                    var pending = new HashSet<string>(steps.Skip(done ? current + 1 : current).Select(s => s.Title), StringComparer.Ordinal);
                    foreach (string title in UiAutomation.DismissUnexpected(pending, handled))
                        unexpected.Enqueue(title);
                    return done;
                }).ConfigureAwait(false);
                if (advanced)
                {
                    index++;
                    continue;
                }
                try
                {
                    await Task.Delay(150, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        /// <summary>
        /// Các dòng dòng lệnh sau mốc, theo thứ tự thời gian (gọi trên luồng chính).
        /// `GetLastCommandLines` của AutoCAD 2024 trả dòng MỚI NHẤT TRƯỚC (đo khi
        /// chạy thật). Chưa thấy mốc thì coi như chưa có dòng nào.
        /// </summary>
        private static List<string> LinesAfter(string marker)
        {
            List<string> all = Autodesk.AutoCAD.Internal.Utils.GetLastCommandLines(600, true) ?? new List<string>();
            int at = all.FindIndex(l => l != null && l.IndexOf(marker, StringComparison.Ordinal) >= 0);
            if (at < 0) return new List<string>();
            var after = all.Take(at).Where(l => l != null).ToList();
            after.Reverse();
            return after;
        }

        private static string Name(CommandEventArgs args) => (args.GlobalCommandName ?? string.Empty).Trim().ToUpperInvariant();

        private static ScenarioFailure Fail(string reason, List<string> lines, string[] events, IList<UiStep> steps)
        {
            string tail = string.Join(" | ", lines.Where(l => l.Trim().Length > 0).Reverse().Take(8).Reverse());
            return new ScenarioFailure(reason + " [dòng lệnh: " + tail + "] [sự kiện: " + string.Join(",", events)
                + "] [hộp: " + string.Join(",", steps.Select(s => s.Title + (s.Done ? "=xong" : "=chưa"))) + "]");
        }
    }

    /// <summary>
    /// Đọc và bấm giao diện WinForms như người dùng (suite `commands`). Mọi hàm
    /// chạy trên luồng chính. Nút chỉ bấm được khi đang bật và nhìn thấy
    /// (`PerformClick` như chuột), không gọi thẳng hàm xử lý.
    /// </summary>
    internal static class UiAutomation
    {
        private const uint WmCommand = 0x0111;
        private const int IdYes = 6;
        private const int IdNo = 7;

        internal static IEnumerable<Control> All(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (Control inner in All(child))
                    yield return inner;
            }
        }

        internal static T Find<T>(Control root, Func<T, bool>? match = null)
            where T : Control
        {
            T? found = All(root).OfType<T>().FirstOrDefault(c => match == null || match(c));
            if (found == null)
                throw new ScenarioFailure("không thấy " + typeof(T).Name + " trong '" + root.Text + "'");
            return found;
        }

        /// <summary>ListView có cột đầu tên `firstHeader`.</summary>
        internal static ListView ListWithHeader(Control root, string firstHeader) =>
            Find<ListView>(root, l => l.Columns.Count > 0 && l.Columns[0].Text == firstHeader);

        internal static List<string[]> Rows(ListView list)
        {
            var rows = new List<string[]>();
            // Theo chỉ số: danh sách ảo không cho duyệt bằng foreach.
            for (int i = 0; i < list.Items.Count; i++)
                rows.Add(list.Items[i].SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text).ToArray());
            return rows;
        }

        internal static void Click(Control root, string text)
        {
            Button? button = All(root).OfType<Button>().FirstOrDefault(b => b.Text == text);
            if (button == null) throw new ScenarioFailure("không thấy nút '" + text + "'");
            if (!button.Enabled) throw new ScenarioFailure("nút '" + text + "' đang tắt");
            if (!button.CanSelect) throw new ScenarioFailure("nút '" + text + "' không bấm được (đang ẩn)");
            button.PerformClick();
        }

        internal static List<string> LabelTexts(Control root) =>
            All(root).OfType<Label>().Select(l => l.Text).Where(t => !string.IsNullOrEmpty(t)).ToList();

        /// <summary>Chữ mới hiện ra ở nhãn sau một thao tác (lời báo lỗi của hộp thoại).</summary>
        internal static string NewLabelText(List<string> before, Control root) =>
            string.Join(" ", LabelTexts(root).Where(t => !before.Contains(t)));

        internal static void SelectListBoxItem(ListBox box, Func<string, bool> match)
        {
            for (int i = 0; i < box.Items.Count; i++)
            {
                if (match(box.Items[i]?.ToString() ?? string.Empty))
                {
                    box.SelectedIndex = i;
                    return;
                }
            }
            throw new ScenarioFailure("danh sách không có mục cần chọn; có: "
                + string.Join(", ", box.Items.Cast<object>().Select(o => o?.ToString())));
        }

        internal static void CheckOnly(CheckedListBox box, params string[] names)
        {
            var missing = new List<string>(names);
            for (int i = 0; i < box.Items.Count; i++)
            {
                string text = box.Items[i]?.ToString() ?? string.Empty;
                bool on = names.Contains(text);
                box.SetItemChecked(i, on);
                missing.Remove(text);
            }
            if (missing.Count > 0)
                throw new ScenarioFailure("hộp chọn layer thiếu: " + string.Join(", ", missing) + "; có: "
                    + string.Join(", ", box.Items.Cast<object>().Select(o => o?.ToString())));
        }

        internal static Form? FindDialog(string title, ISet<Form> handled)
        {
            foreach (Form form in OpenForms())
            {
                if (form.Visible && !handled.Contains(form) && !(form is ProgressWindow)
                    && form.DialogResult == DialogResult.None && form.Text == title)
                    return form;
            }
            return null;
        }

        internal static void CancelForm(Form form)
        {
            try
            {
                if (!form.IsDisposed) form.DialogResult = DialogResult.Cancel;
            }
            catch (System.Exception ex)
            {
                CadGitLog.Warn("SELFTEST commands: cancel dialog: " + ex.Message);
            }
        }

        /// <summary>Hủy hộp "cadgit" không nằm trong `pending`; trả tiêu đề các hộp đã hủy.</summary>
        internal static List<string> DismissUnexpected(ISet<string> pending, ISet<Form> handled)
        {
            var dismissed = new List<string>();
            foreach (Form form in OpenForms())
            {
                if (!form.Visible || handled.Contains(form) || form is ProgressWindow) continue;
                if (form.DialogResult != DialogResult.None) continue;
                if (!form.Text.StartsWith("cadgit", StringComparison.Ordinal) || pending.Contains(form.Text)) continue;
                handled.Add(form);
                dismissed.Add(form.Text);
                CancelForm(form);
            }
            foreach (var box in MessageBoxes())
            {
                if (!box.Title.StartsWith("cadgit", StringComparison.Ordinal) || pending.Contains(box.Title)) continue;
                dismissed.Add(box.Title + " (MessageBox: " + MessageBoxText(box.Handle) + ")");
                AnswerMessageBox(box.Handle, false);
            }
            return dismissed;
        }

        /// <summary>Đóng mọi hộp "cadgit" còn mở (sau một lần chạy lệnh, kể cả khi FAIL).</summary>
        internal static void DismissAll()
        {
            foreach (Form form in OpenForms())
            {
                if (form.Visible && !(form is ProgressWindow) && form.DialogResult == DialogResult.None
                    && form.Text.StartsWith("cadgit", StringComparison.Ordinal))
                {
                    CadGitLog.Warn("SELFTEST commands: closing leftover dialog " + form.Text);
                    CancelForm(form);
                }
            }
            foreach (var box in MessageBoxes())
            {
                if (box.Title.StartsWith("cadgit", StringComparison.Ordinal))
                    AnswerMessageBox(box.Handle, false);
            }
        }

        private static List<Form> OpenForms()
        {
            try
            {
                return System.Windows.Forms.Application.OpenForms.Cast<Form>().ToList();
            }
            catch (InvalidOperationException)
            {
                return new List<Form>();
            }
        }

        // ------------------------------------------------------------ MessageBox (Win32)

        internal static IntPtr FindMessageBox(string title)
        {
            foreach (var box in MessageBoxes())
            {
                if (box.Title == title) return box.Handle;
            }
            return IntPtr.Zero;
        }

        internal static string MessageBoxText(IntPtr box)
        {
            IntPtr text = GetDlgItem(box, 0xFFFF);
            if (text == IntPtr.Zero) return string.Empty;
            var buffer = new StringBuilder(2048);
            GetWindowText(text, buffer, buffer.Capacity);
            return buffer.ToString();
        }

        /// <summary>
        /// MessageBox đã trả lời (PostMessage không đồng bộ, hộp còn hiện thêm một
        /// lúc): bỏ qua để không trả lời lần hai hay coi là hộp lạ. Chỉ dùng trên luồng chính.
        /// </summary>
        private static readonly HashSet<IntPtr> Answered = new HashSet<IntPtr>();

        internal static void ResetAnswered() => Answered.Clear();

        internal static void AnswerMessageBox(IntPtr box, bool yes)
        {
            Answered.Add(box);
            PostMessage(box, WmCommand, new IntPtr(yes ? IdYes : IdNo), IntPtr.Zero);
        }

        private static List<(IntPtr Handle, string Title)> MessageBoxes()
        {
            var found = new List<(IntPtr, string)>();
            uint self = (uint)Process.GetCurrentProcess().Id;
            EnumWindows((hwnd, lParam) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != self || !IsWindowVisible(hwnd) || Answered.Contains(hwnd)) return true;
                var cls = new StringBuilder(64);
                GetClassName(hwnd, cls, cls.Capacity);
                if (cls.ToString() != "#32770") return true;
                var title = new StringBuilder(256);
                GetWindowText(hwnd, title, title.Capacity);
                found.Add((hwnd, title.ToString()));
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDlgItem(IntPtr dialog, int id);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    }
}
