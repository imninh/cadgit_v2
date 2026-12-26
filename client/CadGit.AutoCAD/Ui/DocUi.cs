using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using CadGit.AutoCAD.Ui.Overlay;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>Trạng thái giao diện khóa theo từng bản vẽ.</summary>
    public sealed class DocUi : IDisposable
    {
        public StatusPalette? Status;
        public TransientOverlay StatusOverlay = new TransientOverlay();
        public DiffPalette? Diff;
        public TransientOverlay DiffOverlay = new TransientOverlay();
        public LogPalette? Log;
        public TransientOverlay LogOverlay = new TransientOverlay();
        public ResolvePalette? Resolve;

        // hình xem trước của palette giải xung đột có overlay riêng. Trước đây
        // nó vẽ vào DiffOverlay, chỉ CG_DIFF và CG_CLEANUP xóa, nên còn lại sau merge.
        public TransientOverlay ResolveOverlay = new TransientOverlay();

        /// <summary>Chỉ cho `CG_SELFTEST`: tổng hình tạm của mọi overlay của bản vẽ.</summary>
        internal int TransientCountForTest =>
            StatusOverlay.CountForTest + DiffOverlay.CountForTest + LogOverlay.CountForTest + ResolveOverlay.CountForTest;

        /// <summary>Chỉ cho `CG_SELFTEST`: tổng lần gỡ hình tạm thất bại.</summary>
        internal int EraseFailuresForTest =>
            StatusOverlay.EraseFailuresForTest + DiffOverlay.EraseFailuresForTest + LogOverlay.EraseFailuresForTest
            + ResolveOverlay.EraseFailuresForTest;

        public void Dispose()
        {
            if (Status != null) { Status.Dispose(); Status = null; }
            if (Diff != null) { Diff.Dispose(); Diff = null; }
            if (Log != null) { Log.Dispose(); Log = null; }
            if (Resolve != null) { Resolve.Dispose(); Resolve = null; }
            StatusOverlay.Dispose();
            DiffOverlay.Dispose();
            LogOverlay.Dispose();
            ResolveOverlay.Dispose();
        }
    }

    /// <summary>
    /// Sổ `DocUi` theo `Document`, dọn khi đóng bản vẽ (gọi từ `SyncGuard`).
    /// Mọi palette/tô màu của lệnh đều qua đây, không biến tĩnh toàn cục.
    /// </summary>
    public static class DocUiRegistry
    {
        // khóa theo danh tính đối tượng. `Document` đã đóng (IsDisposed) đổi
        // GetHashCode, nên với so sánh mặc định `Map[key]` ở vòng dọn ném
        // KeyNotFoundException: sau khi đóng một bản vẽ đã mở palette, mọi
        // CG_STATUS/CG_LOG/CG_MERGE/CG_CLEANUP ở bản vẽ khác đều in "Lỗi".
        private static readonly Dictionary<Document, DocUi> Map = new Dictionary<Document, DocUi>(new IdentityComparer());

        internal sealed class IdentityComparer : IEqualityComparer<Document>
        {
            public bool Equals(Document? x, Document? y) => ReferenceEquals(x, y);

            public int GetHashCode(Document obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        public static DocUi Get(Document doc)
        {
            lock (Map)
            {
                // Quét dọn bản vẽ đã đóng (không có sự kiện đóng tin cậy).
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
                    Map[key].Dispose();
                    Map.Remove(key);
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
            var documents = Application.DocumentManager;
            if (documents.MdiActiveDocument == doc)
            {
                overlay.Clear();
                return;
            }
            DocumentCollectionEventHandler? activated = null;
            activated = (s, e) =>
            {
                bool open = AsyncRunner.IsOpen(doc);
                if (open && e.Document != doc) return;
                documents.DocumentActivated -= activated;
                if (open) overlay.Clear();
            };
            documents.DocumentActivated += activated;
        }

        public static void Release(Document doc)
        {
            lock (Map)
            {
                if (Map.TryGetValue(doc, out DocUi? ui) && ui != null)
                {
                    ui.Dispose();
                    Map.Remove(doc);
                }
            }
        }
    }
}
