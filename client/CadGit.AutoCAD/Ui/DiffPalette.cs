using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Autodesk.AutoCAD.Windows;
using CadGit.AutoCAD.Mapping;
using CadGit.AutoCAD.Mapping.Presentation;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>
    /// Palette CG_DIFF (không modal): danh sách thay đổi nhóm theo layer
    /// (màu + nhãn chữ theo loại, quy tắc giao diện §7.3 phía web) + bản đồ tạm
    /// do lệnh vẽ (bóng bản cũ màu xám, bản mới màu cam). Lớp này chỉ vẽ.
    /// </summary>
    public sealed class DiffPalette : IDisposable
    {
        private readonly PaletteSet _paletteSet;
        private readonly DiffView _view;
        private bool _disposed;

        /// <summary>Bấm đúp một dòng có object trong bản vẽ (tham số là handle).</summary>
        public event EventHandler<string>? RowActivated;
        public event EventHandler? Closed;

        public DiffPalette(string title)
        {
            _view = new DiffView();
            _paletteSet = new PaletteSet(title);
            _paletteSet.Add("Thay đổi", _view);
            _view.RowActivated += (s, handle) => RowActivated?.Invoke(this, handle);
            _view.CloseClicked += (s, e) =>
            {
                _paletteSet.Visible = false;
                RaiseClosed();
            };
            // nút X của khung cũng là đóng palette, như ResolvePalette.
            _paletteSet.StateChanged += (s, e) =>
            {
                if (e.NewState == StateEventIndex.Hide) RaiseClosed();
            };
        }

        private bool _closedRaised;

        private void RaiseClosed()
        {
            if (_disposed || _closedRaised) return;
            _closedRaised = true;
            Closed?.Invoke(this, EventArgs.Empty);
        }

        public void Show(IReadOnlyList<StatusGroup> groups)
        {
            if (_disposed) return;
            _view.ShowData(groups);
            _paletteSet.Visible = true;
            _paletteSet.Activate(0);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _paletteSet.Dispose();
            _view.Dispose();
        }

        /// <summary>Chỉ cho `CG_SELFTEST`: đọc nội dung palette như người dùng thấy.</summary>
        internal Control ViewForTest => _view;

        /// <summary>Chỉ cho `CG_SELFTEST`: palette còn đang hiện.</summary>
        internal bool ShownForTest => !_disposed && _paletteSet.Visible;

        /// <summary>Chỉ cho `CG_SELFTEST`: ẩn khung palette như khi người dùng bấm X của khung.</summary>
        internal void HideFrameForTest()
        {
            if (!_disposed) _paletteSet.Visible = false;
        }

        private sealed class DiffView : UserControl
        {
            private readonly ChangeList _list;

            public event EventHandler<string>? RowActivated;
            public event EventHandler? CloseClicked;

            public DiffView()
            {
                Dock = DockStyle.Fill;
                Font = new Font("Segoe UI", 9f);

                _list = new ChangeList { Dock = DockStyle.Fill };
                _list.Columns.Add("Thay đổi", 110);
                _list.Columns.Add("Oid", 80);
                _list.Columns.Add("Mô tả", 240);
                _list.RowActivated += (s, handle) => RowActivated?.Invoke(this, handle);
                var bottom = new Panel { Dock = DockStyle.Bottom, Height = 40 };
                var close = new Button { Text = "Đóng", Location = new Point(8, 6), Size = new Size(96, 28) };
                close.Click += (s, e) => CloseClicked?.Invoke(this, EventArgs.Empty);
                bottom.Controls.Add(close);

                Controls.Add(_list);
                Controls.Add(bottom);
            }

            public void ShowData(IReadOnlyList<StatusGroup> groups)
            {
                var rows = new List<ChangeListRow>();
                foreach (var group in groups)
                {
                    string title = group.LayerName + " (" + group.Rows.Count + ")";
                    foreach (var item in group.Rows)
                    {
                        rows.Add(new ChangeListRow(
                            new[] { item.KindText, item.OidShort, item.Description },
                            title, item.Handle, AciColor(item.Aci)));
                    }
                }
                _list.ShowRows(rows);
            }

            private static Color AciColor(int aci)
            {
                switch (aci)
                {
                    case 1: return Color.FromArgb(207, 34, 46);
                    case 3: return Color.FromArgb(26, 127, 55);
                    case 30: return Color.FromArgb(188, 76, 0);
                    case 200: return Color.FromArgb(130, 80, 223);
                    default: return SystemColors.WindowText;
                }
            }
        }
    }
}
