using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using CadGit.AutoCAD.Mapping;
using CadGit.AutoCAD.Ui.Overlay;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>Trạng thái giao diện khóa theo từng bản vẽ.</summary>
    public sealed class DocUi : IDisposable
    {
        public StatusPalette? Status;
        public TransientOverlay StatusOverlay = new TransientOverlay();
        public DiffPalette? Diff;

        /// <summary>Zoom tới object của một dòng, theo diff đang hiện trong palette.</summary>
        public Action<StatusRow>? DiffZoom;
        public TransientOverlay DiffOverlay = new TransientOverlay();
        public LogPalette? Log;
        public TransientOverlay LogOverlay = new TransientOverlay();
        public ResolvePalette? Resolve;

        // Hình xem trước của palette giải xung đột có overlay riêng. Trước đây
        // nó vẽ vào DiffOverlay, chỉ CG_DIFF và CG_CLEANUP xóa, nên còn lại sau merge.
        public TransientOverlay ResolveOverlay = new TransientOverlay();

        /// <summary>Chỉ cho `CG_SELFTEST`: tổng hình tạm của mọi overlay của bản vẽ.</summary>
        internal int TransientCountForTest =>
            StatusOverlay.CountForTest + DiffOverlay.CountForTest + LogOverlay.CountForTest + ResolveOverlay.CountForTest;

        /// <summary>Chỉ cho `CG_SELFTEST`: tổng lần gỡ hình tạm thất bại.</summary>
        internal int EraseFailuresForTest =>
            StatusOverlay.EraseFailuresForTest + DiffOverlay.EraseFailuresForTest + LogOverlay.EraseFailuresForTest
            + ResolveOverlay.EraseFailuresForTest;

        /// <summary>Bản vẽ sắp đóng và còn sống: gỡ mọi hình tạm, bỏ các palette.</summary>
        public void Dispose()
        {
            StatusOverlay.Dispose();
            DiffOverlay.Dispose();
            LogOverlay.Dispose();
            ResolveOverlay.Dispose();
            ClosePalettes();
        }

        /// <summary>Bản vẽ đã bị hủy: bỏ các palette, quên hình tạm mà không đụng tới chúng. Trả số hình bị bỏ.</summary>
        internal int Abandon()
        {
            ClosePalettes();
            return StatusOverlay.Abandon() + DiffOverlay.Abandon() + LogOverlay.Abandon() + ResolveOverlay.Abandon();
        }

        /// <summary>Gỡ palette khỏi sổ ngay, giải phóng sau: nơi gọi có thể đang ở trong sự kiện của AutoCAD.</summary>
        private void ClosePalettes()
        {
            foreach (IDisposable? palette in new IDisposable?[] { Status, Diff, Log, Resolve }) PaletteAction.DisposeLater(palette);
            Status = null;
            Diff = null;
            DiffZoom = null;
            Log = null;
            Resolve = null;
        }
    }

    /// <summary>
    /// Sổ `DocUi` theo `Document`, dọn khi đóng bản vẽ (gọi từ `SyncGuard`).
    /// Mọi palette/tô màu của lệnh đều qua đây, không biến tĩnh toàn cục.
    /// </summary>
    public static class DocUiRegistry
    {
        // Khóa theo danh tính đối tượng. `Document` đã đóng (IsDisposed) đổi
        // GetHashCode, nên với so sánh mặc định `Map[key]` ở vòng dọn ném
        // KeyNotFoundException: sau khi đóng một bản vẽ đã mở palette, mọi
        // CG_STATUS/CG_LOG/CG_MERGE/CG_CLEANUP ở bản vẽ khác đều in "Lỗi".
        private static readonly Dictionary<Document, DocUi> Map = new Dictionary<Document, DocUi>(new IdentityComparer());

        internal sealed class IdentityComparer : IEqualityComparer<Document>
        {
            public bool Equals(Document? x, Document? y) => ReferenceEquals(x, y);

            public int GetHashCode(Document obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        /// <summary>Chỉ cho `CG_SELFTEST`: số hình tạm phải bỏ lại vì bản vẽ bị hủy trước khi gỡ.</summary>
        internal static int AbandonedForTest { get; private set; }

        /// <summary>Chỉ cho `CG_SELFTEST`: số bản vẽ đang có trong sổ.</summary>
        internal static int CountForTest
        {
            get { lock (Map) return Map.Count; }
        }

        public static DocUi Get(Document doc)
        {
            lock (Map)
            {
                // Bình thường `Release` đã dọn trước khi bản vẽ bị hủy; đây là lưới đỡ cho bản vẽ
                // đóng mà không báo. Lúc này entity của nó không còn hợp lệ: chỉ được bỏ lại.
                var dead = new List<Document>();
                foreach (var key in Map.Keys)
                {
                    bool gone = false;
                    try
                    {
                        gone = key.IsDisposed;
                    }
                    catch (System.Exception)
                    {
                        gone = true;
                    }
                    if (gone) dead.Add(key);
                }
                foreach (var key in dead)
                {
                    int left = Map[key].Abandon();
                    Map.Remove(key);
                    AbandonedForTest += left;
                    if (left > 0) CadGitLog.Warn("DocUi: drawing destroyed without release, " + left + " shapes abandoned");
                }
                if (!Map.TryGetValue(doc, out DocUi? ui) || ui == null)
                {
                    ui = new DocUi();
                    Map[doc] = ui;
                }
                return ui;
            }
        }

        /// <summary>
        /// Xóa hình tạm khi đóng palette. AutoCAD chỉ gỡ được hình tạm của bản vẽ
        /// đang hiện, nên bản vẽ khác đang hiện thì đợi tới lúc `doc` hiện lại.
        /// </summary>
        public static void ClearWhenShown(Document doc, TransientOverlay overlay)
        {
            // Bản vẽ đã đóng: `Release` đã gỡ hình của nó.
            if (!AsyncRunner.IsOpen(doc)) return;
            var documents = Application.DocumentManager;
            if (documents.MdiActiveDocument == doc)
            {
                overlay.Clear();
                return;
            }
            // AutoCAD báo `DocumentActivated` sau khi nơi đổi cửa sổ đã chạy tiếp: palette có thể đã
            // xóa và vẽ hình mới trước lúc đó.
            int clears = overlay.Clears;
            DocumentCollectionEventHandler? activated = null;
            activated = (s, e) =>
            {
                bool open = AsyncRunner.IsOpen(doc);
                if (open && e.Document != doc) return;
                documents.DocumentActivated -= activated;
                if (open && overlay.Clears == clears) overlay.Clear();
            };
            documents.DocumentActivated += activated;
        }

        /// <summary>
        /// Gỡ hình tạm và bỏ palette của bản vẽ sắp đóng. Chỉ gọi khi `doc` còn sống
        /// (`DocumentToBeDestroyed`, từ `SyncGuard`): sau đó entity của nó là con trỏ chết.
        /// </summary>
        public static void Release(Document doc)
        {
            DocUi? ui;
            lock (Map)
            {
                if (!Map.TryGetValue(doc, out ui) || ui == null) return;
                Map.Remove(doc);
            }
            int shapes = ui.TransientCountForTest;
            int before = ui.EraseFailuresForTest;
            ui.Dispose();
            if (shapes == 0) return;
            CadGitLog.Info("DocUi: closing drawing, shapes=" + shapes + " not erased=" + (ui.EraseFailuresForTest - before)
                + " shown=" + (Application.DocumentManager.MdiActiveDocument == doc));
        }
    }
}
