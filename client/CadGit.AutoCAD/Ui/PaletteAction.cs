using System;
using Autodesk.AutoCAD.ApplicationServices;
using CadGit.AutoCAD.Commands;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>
    /// Chạy phần xử lý của một nút hay một dòng trong palette. Đoạn mã đó
    /// chạy ngoài lệnh AutoCAD nên lỗi phải thành dòng báo ở đây, không thoát ra luồng giao
    /// diện. Palette thuộc bản vẽ đã mở nó: bản vẽ khác đang hiện thì đưa bản vẽ đó ra trước.
    /// </summary>
    internal static class PaletteAction
    {
        internal static void Run(Document doc, string name, Action action)
        {
            try
            {
                if (!AsyncRunner.IsOpen(doc)) return;
                if (AcApp.DocumentManager.MdiActiveDocument != doc)
                    AcApp.DocumentManager.MdiActiveDocument = doc;
                action();
            }
            catch (System.Exception ex)
            {
                CadGitLog.Error(name + ": " + ex.GetType().Name + ": " + ex.Message);
                CommandHelpers.TryWriteMessage("\nLỗi: " + ex.Message + "\n");
            }
        }

        /// <summary>
        /// Giải phóng palette sau khi sự kiện đang chạy kết thúc: sự kiện có thể đến từ chính palette đó.
        /// AutoCAD đang tắt (`UiThread` đã dừng) thì thôi, không ném lỗi vào sự kiện đóng palette.
        /// </summary>
        internal static void DisposeLater(IDisposable? palette)
        {
            if (palette != null && UiThread.IsInitialized) UiThread.Post(palette.Dispose);
        }
    }
}
