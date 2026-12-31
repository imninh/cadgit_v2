using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Autodesk.AutoCAD.Windows;
using CadGit.AutoCAD.Mapping;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>
    /// Palette CG_STATUS (không modal, kiểu TortoiseGit "Check for
    /// modifications"): danh sách thay đổi nhóm theo layer (trạng thái,
    /// kiểu, oid rút gọn, mô tả), cảnh báo `unsupported`/`sync_mismatch`,
    /// nút Làm mới. Mở bằng `ShowModelessDialog` qua `PaletteSet`.
    /// KHÔNG gọi mạng (dữ liệu do lệnh tính sẵn, chỉ vẽ lại).
    /// </summary>
    public sealed class StatusPalette : IDisposable
    {
        private readonly PaletteSet _paletteSet;
        private readonly StatusView _view;
        private bool _disposed;

        public event EventHandler? RefreshClicked;
        public event EventHandler<string>? RowActivated;
        public event EventHandler? Closed;

        public StatusPalette()
        {
            _view = new StatusView();
            _paletteSet = new PaletteSet("cadgit - Trạng thái");
            _paletteSet.Add("Thay đổi", _view);
            _view.RefreshClicked += (s, e) => RefreshClicked?.Invoke(this, EventArgs.Empty);
            _view.RowActivated += (s, handle) => RowActivated?.Invoke(this, handle);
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

        public void Show(IReadOnlyList<StatusGroup> groups, IReadOnlyList<string> warnings, string unsupportedSummary)
        {
            if (_disposed) return;
            _view.ShowData(groups, warnings, unsupportedSummary);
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

        private sealed class StatusView : UserControl
        {
            private readonly ChangeList _list;
            private readonly Label _warningsLabel;
            private readonly Button _refreshButton;

            public event EventHandler? RefreshClicked;
            public event EventHandler<string>? RowActivated;
            public event EventHandler? CloseClicked;

            public StatusView()
            {
                Dock = DockStyle.Fill;
                Font = new Font("Segoe UI", 9f);

                _warningsLabel = new Label
                {
                    Dock = DockStyle.Top,
                    Height = 44,
                    ForeColor = Color.FromArgb(150, 80, 0),
                };
                _list = new ChangeList { Dock = DockStyle.Fill };
                _list.Columns.Add("Trạng thái", 90);
                _list.Columns.Add("Kiểu", 90);
                _list.Columns.Add("Oid", 80);
                _list.Columns.Add("Mô tả", 220);
                _list.RowActivated += (s, handle) => RowActivated?.Invoke(this, handle);
                var bottom = new Panel { Dock = DockStyle.Bottom, Height = 40 };
                _refreshButton = new Button { Text = "Làm mới", Location = new Point(8, 6), Size = new Size(96, 28) };
                _refreshButton.Click += (s, e) => RefreshClicked?.Invoke(this, EventArgs.Empty);
                var closeButton = new Button { Text = "Đóng", Location = new Point(112, 6), Size = new Size(96, 28) };
                closeButton.Click += (s, e) => CloseClicked?.Invoke(this, EventArgs.Empty);
                bottom.Controls.Add(_refreshButton);
                bottom.Controls.Add(closeButton);

                Controls.Add(_list);
                Controls.Add(bottom);
                Controls.Add(_warningsLabel);
            }

            public void ShowData(IReadOnlyList<StatusGroup> groups, IReadOnlyList<string> warnings, string unsupportedSummary)
            {
                var rows = new List<ChangeListRow>();
                foreach (var group in groups)
                {
                    string title = group.LayerName + " (" + group.Rows.Count + ")";
                    foreach (var item in group.Rows)
                    {
                        rows.Add(new ChangeListRow(
                            new[] { item.KindText, item.Type ?? "?", item.OidShort, item.Description },
                            title, item.Handle ?? string.Empty));
                    }
                }
                _list.ShowRows(rows);
                var lines = new List<string>(warnings);
                if (unsupportedSummary.Length > 0) lines.Add(unsupportedSummary);
                _warningsLabel.Text = string.Join(Environment.NewLine, lines);
                _warningsLabel.Visible = lines.Count > 0;
            }
        }
    }
}
