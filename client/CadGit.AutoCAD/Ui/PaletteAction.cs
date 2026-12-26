using System;
using Autodesk.AutoCAD.ApplicationServices;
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
                AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\nLỗi: " + ex.Message + "\n");
            }
        }
    }
}
