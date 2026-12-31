using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Autodesk.AutoCAD.Windows;
using CadGit.AutoCAD.Mapping;
using CadGit.AutoCAD.Mapping.Presentation;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>
    /// Palette CG_DIFF (không modal): danh sách thay đổi nhóm theo layer
    /// (màu + nhãn chữ theo loại, giống phía web), dòng chú thích
    /// màu + bản đồ tạm do lệnh vẽ. Lớp này chỉ vẽ.
    /// </summary>
    public sealed class DiffPalette : IDisposable
    {
        private readonly PaletteSet _paletteSet;
        private readonly DiffView _view;
        private bool _disposed;

        /// <summary>Chọn hoặc bấm đúp một dòng: lệnh zoom tới object của dòng đó.</summary>
        public event EventHandler<StatusRow>? RowActivated;
        public event EventHandler? Closed;

        public DiffPalette(string title)
        {
            _view = new DiffView();
            _paletteSet = new PaletteSet(title);
            _paletteSet.Add("Thay đổi", _view);
            _view.RowActivated += (s, row) => RowActivated?.Invoke(this, row);
            _view.CloseClicked += (s, e) =>
            {
                _paletteSet.Visible = false;
                RaiseClosed();
            };
            // Nút X của khung cũng là đóng palette, như ResolvePalette.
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

        public void Show(string caption, IReadOnlyList<StatusGroup> groups, IReadOnlyList<LegendItem> legend)
        {
            if (_disposed) return;
            _view.ShowData(caption, groups, legend);
            bool opening = !_paletteSet.Visible;
            _paletteSet.Visible = true;
            _paletteSet.Activate(0);
            // Chỉ lúc mở: diff lần sau dùng lại khung người dùng đã kéo.
            float scale = _view.DeviceDpi / 96f;
            if (opening) _paletteSet.Size = new Size((int)(560 * scale), (int)(480 * scale));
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
            private readonly Label _caption;
            private readonly FlowLayoutPanel _legend;
            private readonly List<StatusRow> _rows = new List<StatusRow>();

            public event EventHandler<StatusRow>? RowActivated;
            public event EventHandler? CloseClicked;

            public DiffView()
            {
                Dock = DockStyle.Fill;
                Font = new Font("Segoe UI", 9f);

                _list = new ChangeList { Dock = DockStyle.Fill };
                _list.Columns.Add("Thay đổi", 140);
                _list.Columns.Add("Oid", 80);
                _list.Columns.Add("Mô tả", 240);
                _list.RowActivated += (s, index) => Activate(index);
                _list.RowSelected += (s, index) => Activate(index);
                _caption = new Label { Dock = DockStyle.Top, Height = 24, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
                _legend = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 2, 4, 4) };
                var bottom = new Panel { Dock = DockStyle.Bottom, Height = 40 };
                var close = new Button { Text = "Đóng", Location = new Point(8, 6), Size = new Size(96, 28) };
                close.Click += (s, e) => CloseClicked?.Invoke(this, EventArgs.Empty);
                bottom.Controls.Add(close);

                Controls.Add(_list);
                Controls.Add(bottom);
                Controls.Add(_legend);
                Controls.Add(_caption);
            }

            private void Activate(string index) =>
                RowActivated?.Invoke(this, _rows[int.Parse(index, CultureInfo.InvariantCulture)]);

            public void ShowData(string caption, IReadOnlyList<StatusGroup> groups, IReadOnlyList<LegendItem> legend)
            {
                _caption.Text = caption;
                ShowLegend(legend);
                _rows.Clear();
                var rows = new List<ChangeListRow>();
                foreach (var group in groups)
                {
                    string title = group.LayerName + " (" + group.Rows.Count + ")";
                    foreach (var item in group.Rows)
                    {
                        rows.Add(new ChangeListRow(
                            new[] { item.KindText, item.OidShort, item.Description },
                            title, _rows.Count.ToString(CultureInfo.InvariantCulture), AciColor(item.Aci)));
                        _rows.Add(item);
                    }
                }
                _list.ShowRows(rows);
            }

            /// <summary>Ô màu lấy đúng màu ACI của hình tạm trên bản vẽ, không phải màu chữ của danh sách.</summary>
            private void ShowLegend(IReadOnlyList<LegendItem> legend)
            {
                _legend.SuspendLayout();
                while (_legend.Controls.Count > 0) _legend.Controls[0].Dispose();
                int side = _legend.Font.Height - 4;
                foreach (var item in legend)
                {
                    if (item.Aci.HasValue)
                    {
                        _legend.Controls.Add(new Panel
                        {
                            BackColor = Autodesk.AutoCAD.Colors.Color.FromColorIndex(
                                Autodesk.AutoCAD.Colors.ColorMethod.ByAci, (short)item.Aci.Value).ColorValue,
                            BorderStyle = BorderStyle.FixedSingle,
                            Size = new Size(side, side),
                            Margin = new Padding(4, 4, 2, 2),
                        });
                    }
                    _legend.Controls.Add(new Label { Text = item.Text, AutoSize = true, Margin = new Padding(2, 2, 10, 2) });
                }
                _legend.ResumeLayout(true);
            }

            private static Color AciColor(int aci)
            {
                switch (aci)
                {
                    case 1: return Color.FromArgb(207, 34, 46);
                    case 3: return Color.FromArgb(26, 127, 55);
                    case 30: return Color.FromArgb(188, 76, 0);
                    case 150: return Color.FromArgb(9, 105, 218);
                    case 200: return Color.FromArgb(130, 80, 223);
                    default: return SystemColors.WindowText;
                }
            }
        }
    }
}
