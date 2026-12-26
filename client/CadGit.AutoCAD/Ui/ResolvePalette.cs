using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Autodesk.AutoCAD.Windows;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.Core;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>Một dòng xung đột trong palette CG_RESOLVE.</summary>
    public sealed class ConflictRow
    {
        public string Key { get; }
        public string KindText { get; }
        public string Description { get; }
        public IReadOnlyList<ConflictChoice> ValidChoices { get; }

        /// <summary>Lựa chọn đang hiện; điền sẵn khi đã áp ở lần trước.</summary>
        public ConflictChoice? Choice { get; set; }

        /// <summary>Người dùng vừa bấm chọn trong palette này (chưa áp).</summary>
        public bool Changed { get; set; }

        public ConflictRow(string key, string kindText, string description, IReadOnlyList<ConflictChoice> validChoices, ConflictChoice? applied = null)
        {
            Choice = applied;
            Key = key;
            KindText = kindText;
            Description = description;
            ValidChoices = validChoices;
        }
    }

    /// <summary>
    /// Palette CG_RESOLVE (không modal): danh sách xung đột (loại: sửa–sửa,
    /// xóa–sửa, sửa–xóa, layer–layer, layer-props); chọn dòng thì lệnh tô
    /// sáng bản của mình (tím) + bóng bản của họ + zoom; ba nút lựa chọn
    /// (chỉ bật lựa chọn hợp lệ cho từng loại); Áp dụng → Đóng khi hết. "Hủy
    /// merge" bỏ cả lần merge (lệnh hỏi xác nhận). Chọn nhiều dòng (Shift, Ctrl, Ctrl+A)
    /// thì ba nút áp cho mọi dòng đã chọn, và không vẽ xem trước.
    /// </summary>
    public sealed class ResolvePalette : IDisposable
    {
        private readonly PaletteSet _paletteSet;
        private readonly ResolveView _view;
        private bool _disposed;

        /// <summary>Chọn đúng một dòng: vẽ xem trước xung đột đó.</summary>
        public event EventHandler<string>? RowSelected;

        /// <summary>Chọn nhiều dòng: bỏ hình xem trước đang vẽ.</summary>
        public event EventHandler? PreviewCleared;
        public event EventHandler? ApplyClicked;
        public event EventHandler? AbortClicked;
        public event EventHandler? Closed;

        public ResolvePalette()
        {
            _view = new ResolveView();
            _paletteSet = new PaletteSet("cadgit - Giải xung đột");
            _paletteSet.Add("Xung đột", _view);
            _view.RowSelected += (s, key) => RowSelected?.Invoke(this, key);
            _view.PreviewCleared += (s, e) => PreviewCleared?.Invoke(this, EventArgs.Empty);
            _view.ApplyClicked += (s, e) => ApplyClicked?.Invoke(this, EventArgs.Empty);
            _view.AbortClicked += (s, e) => AbortClicked?.Invoke(this, EventArgs.Empty);
            _view.CloseClicked += (s, e) =>
            {
                _paletteSet.Visible = false;
                RaiseClosed();
            };
            // người dùng đóng khung palette (nút X) cũng là đóng palette.
            _paletteSet.StateChanged += (s, e) =>
            {
                if (e.NewState == StateEventIndex.Hide && !_hidingByCode) RaiseClosed();
            };
        }

        private bool _hidingByCode;
        private bool _closedRaised;

        private void RaiseClosed()
        {
            if (_disposed || _closedRaised) return;
            _closedRaised = true;
            Closed?.Invoke(this, EventArgs.Empty);
        }

        public void Show(IReadOnlyList<ConflictRow> rows)
        {
            if (_disposed) return;
            _view.ShowRows(rows);
            _paletteSet.Visible = true;
            _paletteSet.Activate(0);
        }

        /// <summary>Ẩn palette (không bắn `Closed`); dùng khi lệnh tự thay hoặc đóng palette.</summary>
        public void Hide()
        {
            if (_disposed) return;
            _hidingByCode = true;
            try
            {
                _paletteSet.Visible = false;
            }
            finally
            {
                _hidingByCode = false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _paletteSet.Dispose();
            _view.Dispose();
        }

        /// <summary>Chỉ cho `CG_SELFTEST`: đọc và bấm palette như người dùng.</summary>
        internal Control ViewForTest => _view;

        /// <summary>Chỉ cho `CG_SELFTEST`: palette còn đang hiện.</summary>
        internal bool ShownForTest => !_disposed && _paletteSet.Visible;

        /// <summary>Chỉ cho `CG_SELFTEST`: ẩn khung palette như khi người dùng bấm X của khung.</summary>
        internal void HideFrameForTest()
        {
            if (!_disposed) _paletteSet.Visible = false;
        }

        private sealed class ResolveView : UserControl
        {
            private readonly ListView _list;
            private readonly Dictionary<int, ConflictRow> _rows = new Dictionary<int, ConflictRow>();
            private readonly Button _oursButton;
            private readonly Button _theirsButton;
            private readonly Button _bothButton;

            private bool _selectionPending;

            public event EventHandler<string>? RowSelected;
            public event EventHandler? PreviewCleared;
            public event EventHandler? ApplyClicked;
            public event EventHandler? AbortClicked;
            public event EventHandler? CloseClicked;

            public ResolveView()
            {
                Dock = DockStyle.Fill;
                Font = new Font("Segoe UI", 9f);

                _list = new ListView
                {
                    Dock = DockStyle.Fill,
                    View = View.Details,
                    FullRowSelect = true,
                    MultiSelect = true,
                    HideSelection = false,
                };
                _list.Columns.Add("Xung đột", 110);
                _list.Columns.Add("Chi tiết", 200);
                _list.Columns.Add("Lựa chọn", 100);
                _list.SelectedIndexChanged += (s, e) =>
                {
                    if (_list.SelectedIndices.Count <= 1)
                    {
                        SelectionChanged();
                        return;
                    }
                    // Chọn n dòng bắn n sự kiện: gộp lại, chỉ xử lý một lần sau cùng.
                    if (_selectionPending) return;
                    _selectionPending = true;
                    BeginInvoke(new Action(SelectionChanged));
                };
                _list.KeyDown += (s, e) =>
                {
                    if (!e.Control || e.KeyCode != Keys.A) return;
                    _list.BeginUpdate();
                    foreach (ListViewItem item in _list.Items) item.Selected = true;
                    _list.EndUpdate();
                    e.Handled = true;
                };
                var middle = new Panel { Dock = DockStyle.Bottom, Height = 40 };
                _oursButton = new Button { Text = "Giữ của tôi", Location = new Point(8, 6), Size = new Size(110, 28) };
                _theirsButton = new Button { Text = "Lấy của họ", Location = new Point(126, 6), Size = new Size(110, 28) };
                _bothButton = new Button { Text = "Giữ cả hai", Location = new Point(244, 6), Size = new Size(110, 28) };
                _oursButton.Click += (s, e) => Choose(ConflictChoice.KeepOurs);
                _theirsButton.Click += (s, e) => Choose(ConflictChoice.TakeTheirs);
                _bothButton.Click += (s, e) => Choose(ConflictChoice.KeepBoth);
                middle.Controls.Add(_oursButton);
                middle.Controls.Add(_theirsButton);
                middle.Controls.Add(_bothButton);
                var bottom = new Panel { Dock = DockStyle.Bottom, Height = 40 };
                var applyButton = new Button { Text = "Áp dụng", Location = new Point(8, 6), Size = new Size(110, 28) };
                var closeButton = new Button { Text = "Đóng", Location = new Point(126, 6), Size = new Size(110, 28) };
                var abortButton = new Button { Text = "Hủy merge", Location = new Point(244, 6), Size = new Size(110, 28) };
                abortButton.Click += (s, e) => AbortClicked?.Invoke(this, EventArgs.Empty);
                applyButton.Click += (s, e) => ApplyClicked?.Invoke(this, EventArgs.Empty);
                closeButton.Click += (s, e) => CloseClicked?.Invoke(this, EventArgs.Empty);
                bottom.Controls.Add(applyButton);
                bottom.Controls.Add(closeButton);
                bottom.Controls.Add(abortButton);

                Controls.Add(_list);
                Controls.Add(bottom);
                Controls.Add(middle);
                UpdateButtons(new List<ConflictRow>());
            }

            public void ShowRows(IReadOnlyList<ConflictRow> rows)
            {
                _list.BeginUpdate();
                _list.Items.Clear();
                _rows.Clear();
                int row = 0;
                foreach (var item in rows)
                {
                    _list.Items.Add(new ListViewItem(new[]
                    {
                        item.KindText, item.Description,
                        item.Choice.HasValue ? ConflictModel.ChoiceText(item.Choice.Value) : "(chưa chọn)",
                    }));
                    _rows[row] = item;
                    row++;
                }
                _list.EndUpdate();
                UpdateButtons(new List<ConflictRow>());
            }

            private List<ConflictRow> SelectedRows()
            {
                var selected = new List<ConflictRow>();
                foreach (int index in _list.SelectedIndices)
                {
                    if (_rows.TryGetValue(index, out ConflictRow? row) && row != null) selected.Add(row);
                }
                return selected;
            }

            private void SelectionChanged()
            {
                _selectionPending = false;
                if (IsDisposed) return;
                var selected = SelectedRows();
                if (selected.Count == 0) return;
                UpdateButtons(selected);
                if (selected.Count == 1) RowSelected?.Invoke(this, selected[0].Key);
                else PreviewCleared?.Invoke(this, EventArgs.Empty);
            }

            private void Choose(ConflictChoice choice)
            {
                var selected = SelectedRows();
                if (!AllAllow(selected, choice)) return;
                foreach (int index in _list.SelectedIndices)
                {
                    var row = _rows[index];
                    row.Choice = choice;
                    row.Changed = true;
                    _list.Items[index].SubItems[2].Text = ConflictModel.ChoiceText(choice);
                }
                UpdateButtons(selected);
            }

            private void UpdateButtons(IReadOnlyList<ConflictRow> selected)
            {
                _oursButton.Enabled = AllAllow(selected, ConflictChoice.KeepOurs);
                _theirsButton.Enabled = AllAllow(selected, ConflictChoice.TakeTheirs);
                _bothButton.Enabled = AllAllow(selected, ConflictChoice.KeepBoth);
            }

            /// <summary>Có dòng được chọn và lựa chọn hợp lệ với mọi dòng đó.</summary>
            private static bool AllAllow(IReadOnlyList<ConflictRow> selected, ConflictChoice choice)
            {
                foreach (var row in selected)
                {
                    if (!HasChoice(row, choice)) return false;
                }
                return selected.Count > 0;
            }

            private static bool HasChoice(ConflictRow row, ConflictChoice choice)
            {
                foreach (var allowed in row.ValidChoices)
                {
                    if (allowed == choice) return true;
                }
                return false;
            }
        }
    }
}
