using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace CadGit.AutoCAD.Ui.Overlay
{
    /// <summary>
    /// Tô màu tạm bằng `TransientManager` (không để lại rác trong bản vẽ):
    /// - Entity còn trong bản vẽ: chế độ `Highlight` (sáng theo chọn).
    /// - Bóng entity đã xóa (geom từ blob HEAD): entity trong bộ nhớ (KHÔNG
    ///   append vào DB) vẽ chế độ `DirectShortTerm` với màu ACI của loại
    ///   (`StatusPresentation`: thêm 3, sửa 30, xóa 1, xung đột 200).
    ///
    /// `Clear()` khi đóng palette, làm mới hoặc đổi bản vẽ. Mọi thao tác vẽ
    /// gọi từ luồng UI trong document lock (caller đảm bảo).
    ///
    /// Bản vẽ sắp đóng thì `Dispose()` ngay trong lúc nó còn sống
    /// (`DocUiRegistry.Release`). Bản vẽ đã bị hủy thì chỉ được `Abandon()`: entity
    /// của nó trỏ vào vùng nhớ đã giải phóng, đưa cho `EraseTransient` là sập
    /// AutoCAD (Access Violation, không bắt được bằng `catch`).
    /// </summary>
    public sealed class TransientOverlay : IDisposable
    {
        private const int AllViewports = 128;

        /// <summary>Hình đang vẽ; `Owned` là bóng do plugin tạo, plugin phải giải phóng.</summary>
        private readonly List<(Entity Shape, bool Owned)> _drawn = new List<(Entity, bool)>();
        private bool _disposed;
        private int _eraseFailures;

        /// <summary>Số hình tạm đang vẽ.</summary>
        public int Count => _drawn.Count;

        /// <summary>Số lần đã xóa: lời xóa hoãn lại dùng để biết hình đang có là của lần vẽ sau.</summary>
        internal int Clears { get; private set; }

        /// <summary>Chỉ cho `CG_SELFTEST`: số hình tạm đang vẽ.</summary>
        internal int CountForTest => Count;

        /// <summary>Chỉ cho `CG_SELFTEST`: số lần `EraseTransient` không gỡ được hình.</summary>
        internal int EraseFailuresForTest => _eraseFailures;

        /// <summary>Chỉ cho `CG_SELFTEST`: màu ACI của các bóng đang vẽ, theo thứ tự vẽ.</summary>
        internal IReadOnlyList<int> GhostAcisForTest => GhostsForTest.Select(g => g.ColorIndex).ToList();

        /// <summary>Chỉ cho `CG_SELFTEST`: các bóng đang vẽ, để kiểm đã giải phóng khi đóng bản vẽ.</summary>
        internal IReadOnlyList<Entity> GhostsForTest => _drawn.Where(d => d.Owned).Select(d => d.Shape).ToList();

        public void Highlight(Entity entity)
        {
            if (_disposed) return;
            TransientManager.CurrentTransientManager.AddTransient(
                entity, TransientDrawingMode.Highlight, AllViewports, new IntegerCollection());
            _drawn.Add((entity, false));
        }

        /// <summary>Vẽ một bóng; từ đây overlay giữ và giải phóng `ghost`, kể cả khi không vẽ được.</summary>
        public void Ghost(Entity ghost, int aci)
        {
            if (_disposed)
            {
                ghost.Dispose();
                return;
            }
            try
            {
                ghost.ColorIndex = (short)aci;
                TransientManager.CurrentTransientManager.AddTransient(
                    ghost, TransientDrawingMode.DirectShortTerm, AllViewports, new IntegerCollection());
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                // Không để entity cho finalizer: nó chạy ở luồng khác.
                ghost.Dispose();
                throw;
            }
            _drawn.Add((ghost, true));
        }

        /// <summary>
        /// Vẽ các hình của một object; hình không vẽ được thì giải phóng cả các hình chưa vẽ rồi mới báo lỗi.
        /// </summary>
        public void GhostAll(IReadOnlyList<Entity> ghosts, int aci)
        {
            for (int i = 0; i < ghosts.Count; i++)
            {
                try
                {
                    Ghost(ghosts[i], aci);
                }
                catch
                {
                    for (int rest = i + 1; rest < ghosts.Count; rest++) ghosts[rest].Dispose();
                    throw;
                }
            }
        }

        public void Clear()
        {
            if (_disposed) return;
            Clears++;
            var manager = TransientManager.CurrentTransientManager;
            foreach (var (shape, owned) in _drawn)
            {
                bool erased = false;
                try
                {
                    erased = manager.EraseTransient(shape, new IntegerCollection());
                }
                catch (Autodesk.AutoCAD.Runtime.Exception)
                {
                }
                if (!erased) _eraseFailures++;
                if (!owned) continue;
                if (erased) shape.Dispose();
                else GC.SuppressFinalize(shape); // AutoCAD còn giữ con trỏ tới hình: giải phóng là sập, đành bỏ lại.
            }
            _drawn.Clear();
        }

        /// <summary>Bản vẽ đã bị hủy: quên các hình, không gọi AutoCAD và không đụng entity nào. Trả số hình bị bỏ.</summary>
        internal int Abandon()
        {
            int left = _drawn.Count;
            foreach (var (shape, owned) in _drawn)
            {
                if (owned) GC.SuppressFinalize(shape);
            }
            _drawn.Clear();
            _disposed = true;
            return left;
        }

        public void Dispose()
        {
            if (_disposed) return;
            // `Clear` không làm gì khi đã `_disposed`.
            Clear();
            _disposed = true;
        }
    }
}
