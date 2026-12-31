using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.Windows;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.Core;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>
    /// Palette CG_RESOLVE (không modal): bộ lọc, bảng xung đột có ô tick, ba nút lựa chọn,
    /// "Áp cho mục còn lại", bảng so ba bản của dòng đang bôi đen. Lọc, tick, hợp lệ đều ở
    /// `ConflictTable`; lớp này chỉ vẽ và chuyển thao tác. Bôi đen đúng một dòng thì lệnh vẽ
    /// xem trước lên bản vẽ; nhiều dòng thì không. Áp dụng → Đóng khi hết. "Hủy merge" bỏ
    /// cả lần merge (lệnh hỏi xác nhận).
    /// </summary>
    public sealed class ResolvePalette : IDisposable
    {
        private readonly PaletteSet _paletteSet;
        private readonly ResolveView _view;
        private bool _disposed;

        /// <summary>Chọn đúng một dòng: vẽ xem trước xung đột đó.</summary>
        public event EventHandler<ConflictRow>? RowSelected;

        /// <summary>Không còn đúng một dòng bôi đen: bỏ hình xem trước đang vẽ.</summary>
        public event EventHandler? PreviewCleared;
        public event EventHandler? ApplyClicked;
        public event EventHandler? AbortClicked;
        public event EventHandler? Closed;

        public ResolvePalette()
        {
            _view = new ResolveView();
            _paletteSet = new PaletteSet("cadgit - Giải xung đột");
            _paletteSet.Add("Xung đột", _view);
            _view.RowSelected += (s, row) => RowSelected?.Invoke(this, row);
            _view.PreviewCleared += (s, e) => PreviewCleared?.Invoke(this, EventArgs.Empty);
            _view.ApplyClicked += (s, e) => ApplyClicked?.Invoke(this, EventArgs.Empty);
            _view.AbortClicked += (s, e) => AbortClicked?.Invoke(this, EventArgs.Empty);
            _view.CloseClicked += (s, e) =>
            {
                _paletteSet.Visible = false;
                RaiseClosed();
            };
            // Người dùng đóng khung palette (nút X) cũng là đóng palette.
            _paletteSet.StateChanged += (s, e) =>
            {
                if (e.NewState == StateEventIndex.Hide && !_hidingByCode) RaiseClosed();
            };
        }

        private ConflictDetailLoader? _details;
        private bool _hidingByCode;
        private bool _closedRaised;

        private void RaiseClosed()
        {
            if (_disposed || _closedRaised) return;
            _closedRaised = true;
            _details?.Cancel();
            Closed?.Invoke(this, EventArgs.Empty);
        }

        /// <param name="details">Phần chi tiết đang đọc ở luồng nền; null khi các dòng đã đủ chữ.</param>
        public void Show(IReadOnlyList<ConflictRow> rows, ConflictDetailLoader? details = null)
        {
            if (_disposed) return;
            _details = details;
            _view.ShowRows(rows, details);
            _paletteSet.Visible = true;
            _paletteSet.Activate(0);
            // Khung mặc định của AutoCAD quá nhỏ cho năm cột và bảng so ba bản; đặt trước khi hiện thì không có tác dụng.
            float scale = _view.DeviceDpi / 96f;
            _paletteSet.Size = new Size((int)(820 * scale), (int)(760 * scale));
        }

        /// <summary>Ẩn palette (không bắn `Closed`); dùng khi lệnh tự thay hoặc đóng palette.</summary>
        public void Hide()
        {
            if (_disposed) return;
            _details?.Cancel();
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
            _details?.Cancel();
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
            private const string AnyKind = "Mọi loại";
            private const string AnyLayer = "Mọi layer";
            private static readonly ConflictChoice[] Choices = { ConflictChoice.KeepOurs, ConflictChoice.TakeTheirs, ConflictChoice.KeepBoth };

            private readonly ComboBox _kindBox;
            private readonly ComboBox _layerBox;
            private readonly ComboBox _stateBox;
            private readonly CheckBox _tickAll;
            private readonly TickList _list;
            private readonly Label _summary;
            private readonly Label _note;
            private readonly Button[] _choiceButtons;
            private readonly ComboBox _restBox;
            private readonly Button _restButton;
            private readonly DataGridView _compare;
            private readonly Font _bold;
            private readonly Timer _timer;

            private ConflictTable _table = new ConflictTable(new ConflictRow[0]);
            private ConflictDetailLoader? _details;
            private ConflictRow? _previewed;

            /// <summary>Các dòng bôi đen: danh sách ảo chỉ nhớ vị trí, đổi bộ lọc hay thứ tự thì phải tìm lại theo dòng.</summary>
            private IReadOnlyList<ConflictRow> _highlighted = new ConflictRow[0];
            private bool _selectionPending;

            /// <summary>Mã đang tự đổi bộ lọc hoặc dòng bôi đen: sự kiện khi đó không phải thao tác của người dùng.</summary>
            private bool _syncing;

            public event EventHandler<ConflictRow>? RowSelected;
            public event EventHandler? PreviewCleared;
            public event EventHandler? ApplyClicked;
            public event EventHandler? AbortClicked;
            public event EventHandler? CloseClicked;

            public ResolveView()
            {
                Dock = DockStyle.Fill;
                Font = new Font("Segoe UI", 9f);
                _bold = new Font(Font, FontStyle.Bold);
                float scale = DeviceDpi / 96f;

                _kindBox = FilterBox(scale, 130);
                _layerBox = FilterBox(scale, 150);
                _stateBox = FilterBox(scale, 100);
                _stateBox.Items.AddRange(new object[] { "Tất cả", "Chưa chọn", "Đã chọn" });
                _stateBox.SelectedIndex = 0;
                foreach (var box in new[] { _kindBox, _layerBox, _stateBox }) box.SelectedIndexChanged += (s, e) => FilterChanged();
                // Ba trạng thái do mã đặt; bấm vào thì chỉ có tick hết hoặc bỏ hết.
                _tickAll = new CheckBox { Text = "Chọn tất cả đang hiện", AutoSize = true, ThreeState = true, AutoCheck = false, Margin = new Padding(6, 5, 3, 3) };
                _tickAll.Click += (s, e) =>
                {
                    _table.ToggleVisibleTicks();
                    TicksChanged();
                };
                var filters = Row(
                    Labelled("Loại:", _kindBox), Labelled("Layer:", _layerBox), Labelled("Trạng thái:", _stateBox));

                _list = new TickList { Dock = DockStyle.Fill };
                AddColumn("Xung đột", 125, scale);
                AddColumn("Kiểu", 135, scale);
                AddColumn("Layer", 150, scale);
                AddColumn("Chi tiết", 260, scale);
                AddColumn("Lựa chọn", 90, scale);
                _list.SelectedIndexChanged += (s, e) => HighlightChanged();
                _list.VirtualItemsSelectionRangeChanged += (s, e) => HighlightChanged();
                _list.RetrieveVirtualItem += (s, e) =>
                {
                    var row = _table.Visible[e.ItemIndex];
                    var cells = Enumerable.Range(0, 5).Select(i => ConflictTable.CellText(row, (ConflictColumn)i)).ToArray();
                    e.Item = new ListViewItem(cells) { StateImageIndex = row.Ticked ? 1 : 0, ToolTipText = row.Detail };
                };
                _list.TickClicked += (s, index) =>
                {
                    _table.ToggleTicks(new[] { _table.Visible[index] });
                    TicksChanged();
                };
                _list.ColumnClick += (s, e) =>
                {
                    _table.SortBy((ConflictColumn)e.Column);
                    RebuildList();
                };
                _list.KeyDown += (s, e) =>
                {
                    if (e.Control && e.KeyCode == Keys.A)
                    {
                        Highlight(_table.Visible);
                        SelectionChanged();
                    }
                    else if (e.KeyCode == Keys.Space && !e.Control && !e.Alt)
                    {
                        _table.ToggleTicks(Highlighted());
                        TicksChanged();
                    }
                    else
                    {
                        return;
                    }
                    // Không để ListView tự đổi thêm lần nữa ô tick của dòng đang có focus.
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                };

                _summary = Caption(string.Empty);
                _note = Caption(string.Empty);
                _choiceButtons = Choices.Select(choice =>
                {
                    var button = ActionButton(ConflictModel.ChoiceText(choice), scale);
                    button.Click += (s, e) => Choose(choice);
                    return button;
                }).ToArray();

                _restBox = FilterBox(scale, 110);
                _restBox.Items.AddRange(Choices.Select(c => (object)ConflictModel.ChoiceText(c)).ToArray());
                _restBox.SelectedIndex = 0;
                _restButton = ActionButton("Áp cho mục còn lại", scale);
                _restButton.Click += (s, e) => ChooseRest();

                _compare = new DataGridView
                {
                    Dock = DockStyle.Fill,
                    ReadOnly = true,
                    AllowUserToAddRows = false,
                    AllowUserToDeleteRows = false,
                    AllowUserToResizeRows = false,
                    AllowUserToOrderColumns = false,
                    RowHeadersVisible = false,
                    BackgroundColor = SystemColors.Window,
                    BorderStyle = BorderStyle.FixedSingle,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                    AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
                    ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                    SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                };
                _compare.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                // Dòng được chọn trong bảng chỉ đọc không mang nghĩa gì: không tô khác đi.
                _compare.DefaultCellStyle.SelectionBackColor = SystemColors.Window;
                _compare.DefaultCellStyle.SelectionForeColor = SystemColors.WindowText;
                foreach (var (title, weight) in new[] { ("So ba bản", 45), ("Gốc (bóng xám)", 100), ("Của tôi (làm sáng)", 100), ("Của họ (bóng tím)", 100) })
                {
                    _compare.Columns.Add(new DataGridViewTextBoxColumn
                    {
                        HeaderText = title, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable,
                    });
                }

                var applyButton = ActionButton("Áp dụng", scale);
                var closeButton = ActionButton("Đóng", scale);
                var abortButton = ActionButton("Hủy merge", scale);
                applyButton.Click += (s, e) => ApplyClicked?.Invoke(this, EventArgs.Empty);
                closeButton.Click += (s, e) => CloseClicked?.Invoke(this, EventArgs.Empty);
                abortButton.Click += (s, e) => AbortClicked?.Invoke(this, EventArgs.Empty);

                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(4) };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
                Place(layout, filters, null);
                Place(layout, Row(_tickAll), null);
                Place(layout, _list, 60f);
                Place(layout, Row(_summary), null);
                Place(layout, Row(_choiceButtons), null);
                Place(layout, Row(_restBox, _restButton), null);
                Place(layout, Row(_note), null);
                Place(layout, _compare, 40f);
                Place(layout, Row(applyButton, closeButton, abortButton), null);
                Controls.Add(layout);
                // Khung hẹp hay thấp hơn mức này thì cuộn, để bảng xung đột không bị các hàng nút che mất.
                AutoScroll = true;
                AutoScrollMinSize = new Size((int)(380 * scale), (int)(600 * scale));

                _timer = new Timer { Interval = 200 };
                _timer.Tick += (s, e) => TakeDetails();
                UpdateState();
            }

            // -------------------------------------------------------- dựng control

            private static ComboBox FilterBox(float scale, int width) => new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = (int)(width * scale),
            };

            private static Label Caption(string text) => new Label { Text = text, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };

            /// <summary>Nhãn và ô chọn đi liền nhau khi hàng phải xuống dòng.</summary>
            private static Control Labelled(string text, Control box)
            {
                var pair = Row(Caption(text), box);
                pair.Dock = DockStyle.None;
                pair.WrapContents = false;
                return pair;
            }

            private static Button ActionButton(string text, float scale) => new Button
            {
                Text = text,
                AutoSize = true,
                MinimumSize = new Size((int)(100 * scale), (int)(28 * scale)),
            };

            private static FlowLayoutPanel Row(params Control[] controls)
            {
                var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
                row.Controls.AddRange(controls);
                return row;
            }

            private static void Place(TableLayoutPanel layout, Control control, float? percent)
            {
                layout.RowStyles.Add(percent.HasValue ? new RowStyle(SizeType.Percent, percent.Value) : new RowStyle(SizeType.AutoSize));
                layout.Controls.Add(control, 0, layout.RowCount++);
            }

            private void AddColumn(string title, int width, float scale) => _list.Columns.Add(title, (int)(width * scale));

            // -------------------------------------------------------- dữ liệu

            public void ShowRows(IReadOnlyList<ConflictRow> rows, ConflictDetailLoader? details)
            {
                _table = new ConflictTable(rows);
                _details = details;
                _previewed = null;
                ShowComparison(null);
                FillFilters();
                RebuildList();
                _timer.Enabled = details != null;
            }

            private void FillFilters()
            {
                bool before = _syncing;
                _syncing = true;
                Fill(_kindBox, AnyKind, _table.Kinds());
                Fill(_layerBox, AnyLayer, _table.Layers());
                _syncing = before;
            }

            private static void Fill(ComboBox box, string any, IReadOnlyList<string> values)
            {
                string? current = box.SelectedIndex > 0 ? (string)box.SelectedItem : null;
                box.BeginUpdate();
                box.Items.Clear();
                box.Items.Add(any);
                foreach (string value in values) box.Items.Add(value);
                box.EndUpdate();
                int index = 0;
                for (int i = 0; current != null && i < values.Count; i++)
                {
                    if (values[i] == current) index = i + 1;
                }
                box.SelectedIndex = index;
            }

            private void FilterChanged()
            {
                if (_syncing) return;
                _table.Filter(
                    _kindBox.SelectedIndex > 0 ? (string)_kindBox.SelectedItem : null,
                    _layerBox.SelectedIndex > 0 ? (string)_layerBox.SelectedItem : null,
                    (ConflictStateFilter)_stateBox.SelectedIndex);
                _note.Text = string.Empty;
                RebuildList();
            }

            /// <summary>Hiện lại bảng theo bộ lọc và thứ tự; dòng bôi đen nào còn hiện thì vẫn bôi đen.</summary>
            private void RebuildList()
            {
                bool before = _syncing;
                _syncing = true;
                _list.VirtualListSize = _table.Visible.Count;
                _syncing = before;
                Highlight(_highlighted);
                _list.Invalidate();
                SelectionChanged();
            }

            private void Highlight(IReadOnlyCollection<ConflictRow> rows)
            {
                var wanted = new HashSet<ConflictRow>(rows);
                bool before = _syncing;
                _syncing = true;
                _list.BeginUpdate();
                _list.SelectedIndices.Clear();
                for (int i = 0; i < _table.Visible.Count; i++)
                {
                    if (wanted.Contains(_table.Visible[i])) _list.SelectedIndices.Add(i);
                }
                _list.EndUpdate();
                _syncing = before;
            }

            /// <summary>Lấy các dòng đã đọc xong chi tiết từ luồng nền.</summary>
            private void TakeDetails()
            {
                if (_details == null)
                {
                    _timer.Stop();
                    return;
                }
                // Hỏi "xong chưa" trước khi lấy: dòng xong ở giữa hai lời gọi thì lần sau lấy nốt.
                bool finished = _details.Finished;
                if (_details.Take().Count > 0) _list.Invalidate();
                if (!finished) return;
                _timer.Stop();
                _details = null;
                FillFilters();
                _table.Resort();
                RebuildList();
            }

            // -------------------------------------------------------- tick, bôi đen, lựa chọn

            private void HighlightChanged()
            {
                if (_syncing) return;
                if (_list.SelectedIndices.Count <= 1)
                {
                    SelectionChanged();
                    return;
                }
                // Chọn n dòng bắn n sự kiện: gộp lại, chỉ xử lý một lần sau cùng.
                if (_selectionPending) return;
                _selectionPending = true;
                BeginInvoke(new Action(SelectionChanged));
            }

            private List<ConflictRow> Highlighted() =>
                _list.SelectedIndices.Cast<int>().Where(i => i < _table.Visible.Count).Select(i => _table.Visible[i]).ToList();

            private void TicksChanged()
            {
                _list.Invalidate();
                UpdateState();
            }

            private void SelectionChanged()
            {
                _selectionPending = false;
                if (IsDisposed) return;
                var rows = Highlighted();
                _highlighted = rows;
                var single = rows.Count == 1 ? rows[0] : null;
                UpdateState();
                // Bấm sang dòng khác thì ListView báo "không chọn dòng nào" trước: giữ hình tới khi biết dòng mới,
                // trừ khi dòng đang xem đã bị lọc ẩn.
                if (rows.Count == 0 && _previewed != null && _table.Visible.Contains(_previewed)) return;
                if (single == _previewed) return;
                _previewed = single;
                if (single != null) RowSelected?.Invoke(this, single);
                else PreviewCleared?.Invoke(this, EventArgs.Empty);
                _list.Invalidate();
                ShowComparison(single?.Comparison);
            }

            private void Choose(ConflictChoice choice)
            {
                var targets = _table.Targets(Highlighted());
                int count = _table.Apply(targets, choice);
                ChoicesChanged("Đã đặt \"" + ConflictModel.ChoiceText(choice) + "\" cho " + count + " dòng.");
            }

            private void ChooseRest()
            {
                var choice = Choices[_restBox.SelectedIndex];
                var (applied, skipped) = _table.ApplyToRest(choice);
                ChoicesChanged("Đã đặt \"" + ConflictModel.ChoiceText(choice) + "\" cho " + applied + " dòng còn lại"
                    + (skipped > 0 ? "; bỏ qua " + skipped + " dòng không cho cách này." : "."));
            }

            private void ChoicesChanged(string note)
            {
                _note.Text = note;
                RebuildList();
            }

            private void UpdateState()
            {
                _summary.Text = _table.Summary();
                var ticks = _table.VisibleTicks;
                _tickAll.CheckState = ticks == TickState.All ? CheckState.Checked
                    : ticks == TickState.Some ? CheckState.Indeterminate : CheckState.Unchecked;
                _tickAll.Enabled = _table.Visible.Count > 0;
                var targets = _table.Targets(Highlighted());
                for (int i = 0; i < Choices.Length; i++) _choiceButtons[i].Enabled = ConflictTable.CanApply(targets, Choices[i]);
                _restButton.Enabled = _table.Visible.Any(r => !r.Choice.HasValue);
            }

            private void ShowComparison(ConflictComparison? comparison)
            {
                _compare.Rows.Clear();
                if (comparison == null) return;
                foreach (var line in comparison.Lines)
                {
                    var row = _compare.Rows[_compare.Rows.Add(line.Label, line.Base, line.Ours, line.Theirs)];
                    if (line.OursDiffers) row.Cells[2].Style.Font = _bold;
                    if (line.TheirsDiffers) row.Cells[3].Style.Font = _bold;
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _timer.Dispose();
                    _bold.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        /// <summary>
        /// Bảng có ô tick ở chế độ ảo: thêm và tick từng dòng của ListView thường mất hơn một giây với
        /// 2.000 dòng. Chế độ ảo không tự giữ ô tick, nên bấm ô tick chỉ báo ra `TickClicked`.
        /// </summary>
        private sealed class TickList : ListView
        {
            public event EventHandler<int>? TickClicked;

            public TickList()
            {
                View = View.Details;
                VirtualMode = true;
                CheckBoxes = true;
                FullRowSelect = true;
                MultiSelect = true;
                HideSelection = false;
                ShowItemToolTips = true;
                DoubleBuffered = true;
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                var hit = HitTest(e.Location);
                if (hit.Item != null && hit.Location == ListViewHitTestLocations.StateImage) TickClicked?.Invoke(this, hit.Item.Index);
            }
        }
    }
}
