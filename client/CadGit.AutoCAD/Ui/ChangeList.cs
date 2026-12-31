using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>Một dòng của <see cref="ChangeList"/>.</summary>
    internal sealed class ChangeListRow
    {
        public string[] Cells { get; }

        /// <summary>Tiêu đề nhóm (layer).</summary>
        public string Group { get; }

        /// <summary>Màu chữ; `Color.Empty` là màu mặc định.</summary>
        public Color ForeColor { get; }

        public bool CanTick { get; }

        /// <summary>Ô tick mặc định; sau khi hiện thì hỏi `ChangeList.IsTicked`.</summary>
        public bool Ticked { get; set; }

        /// <summary>Giá trị kèm dòng (handle hoặc oid) cho sự kiện bấm đúp.</summary>
        public string? Value { get; }

        public ChangeListRow(string[] cells, string group, string? value, Color foreColor = default, bool canTick = false, bool ticked = false)
        {
            Cells = cells;
            Group = group;
            Value = value;
            ForeColor = foreColor;
            CanTick = canTick;
            Ticked = ticked;
        }
    }

    /// <summary>
    /// Danh sách thay đổi nhóm theo layer của hộp Commit, palette CG_STATUS và CG_DIFF.
    ///
    /// ListView có nhóm chậm theo bình phương số dòng (50.000 dòng treo
    /// khoảng 20 giây, có ô tick thì 50 giây). Quá `VirtualThreshold` dòng thì danh sách
    /// chuyển sang `VirtualMode`: chế độ này không có nhóm và không tự giữ ô tick, nên tên
    /// nhóm thành một dòng đậm và ô tick do lớp này giữ. Ít dòng hơn thì như trước.
    /// </summary>
    internal sealed class ChangeList : ListView
    {
        internal const int VirtualThreshold = 500;

        private IReadOnlyList<ChangeListRow> _rows = new List<ChangeListRow>();

        /// <summary>Chế độ ảo: thứ tự dòng trên màn hình; số âm `-1 - g` là tiêu đề nhóm g.</summary>
        private readonly List<int> _display = new List<int>();
        private readonly List<string> _groupTitles = new List<string>();
        private Font? _headerFont;

        /// <summary>Bấm đúp (hoặc chọn rồi bấm đúp) một dòng; tham số là `ChangeListRow.Value`.</summary>
        public event EventHandler<string>? RowActivated;

        /// <summary>Chọn một dòng (bấm một lần hoặc phím mũi tên); tham số là `ChangeListRow.Value`.</summary>
        public event EventHandler<string>? RowSelected;

        public ChangeList()
        {
            View = View.Details;
            FullRowSelect = true;
            MultiSelect = false;
            HideSelection = false;
            DoubleBuffered = true;
        }

        public int RowCount => _rows.Count;

        public void ShowRows(IReadOnlyList<ChangeListRow> rows)
        {
            BeginUpdate();
            try
            {
                if (VirtualMode)
                {
                    VirtualListSize = 0;
                    VirtualMode = false;
                }
                Groups.Clear();
                Items.Clear();
                _rows = rows;
                _display.Clear();
                _groupTitles.Clear();
                if (rows.Count > VirtualThreshold) ShowVirtual();
                else ShowGrouped();
            }
            finally
            {
                EndUpdate();
            }
        }

        private void ShowGrouped()
        {
            // Mỗi layer một nhóm: dòng của các layer có thể xen kẽ nhau trong bản vẽ.
            var groups = new Dictionary<string, ListViewGroup>(StringComparer.Ordinal);
            foreach (var row in _rows)
            {
                if (!groups.TryGetValue(row.Group, out ListViewGroup? group))
                {
                    group = new ListViewGroup(row.Group);
                    groups[row.Group] = group;
                    Groups.Add(group);
                }
                var item = new ListViewItem(row.Cells, group);
                if (!row.ForeColor.IsEmpty) item.ForeColor = row.ForeColor;
                Items.Add(item);
            }
            if (!CheckBoxes) return;
            for (int i = 0; i < _rows.Count; i++) Items[i].Checked = _rows[i].Ticked;
        }

        private void ShowVirtual()
        {
            var members = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!members.TryGetValue(_rows[i].Group, out List<int>? list))
                {
                    list = new List<int>();
                    members[_rows[i].Group] = list;
                    _groupTitles.Add(_rows[i].Group);
                }
                list.Add(i);
            }
            for (int g = 0; g < _groupTitles.Count; g++)
            {
                _display.Add(-1 - g);
                _display.AddRange(members[_groupTitles[g]]);
            }
            VirtualMode = true;
            VirtualListSize = _display.Count;
        }

        public bool IsTicked(int row) => VirtualMode ? _rows[row].Ticked : Items[row].Checked;

        /// <summary>Tick hoặc bỏ tick mọi dòng; dòng không tick được thì luôn để trống.</summary>
        public void TickAll(bool on)
        {
            if (VirtualMode)
            {
                foreach (var row in _rows) row.Ticked = on && row.CanTick;
                Invalidate();
                return;
            }
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!on || _rows[i].CanTick) Items[i].Checked = on;
            }
        }

        protected override void OnRetrieveVirtualItem(RetrieveVirtualItemEventArgs e)
        {
            int index = _display[e.ItemIndex];
            if (index < 0)
            {
                var cells = new string[Math.Max(1, Columns.Count)];
                for (int i = 0; i < cells.Length; i++) cells[i] = string.Empty;
                cells[0] = _groupTitles[-1 - index];
                _headerFont ??= new Font(Font, FontStyle.Bold);
                e.Item = new ListViewItem(cells) { Font = _headerFont };
            }
            else
            {
                var row = _rows[index];
                e.Item = new ListViewItem(row.Cells);
                if (!row.ForeColor.IsEmpty) e.Item.ForeColor = row.ForeColor;
                if (CheckBoxes) e.Item.StateImageIndex = row.Ticked ? 1 : 0;
            }
            base.OnRetrieveVirtualItem(e);
        }

        protected override void OnItemCheck(ItemCheckEventArgs e)
        {
            if (!VirtualMode && !_rows[e.Index].CanTick) e.NewValue = CheckState.Unchecked;
            base.OnItemCheck(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!VirtualMode || !CheckBoxes || e.Button != MouseButtons.Left) return;
            var hit = HitTest(e.Location);
            if (hit.Item != null && hit.Location == ListViewHitTestLocations.StateImage) Toggle(hit.Item.Index);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!VirtualMode || !CheckBoxes || e.KeyCode != Keys.Space || SelectedIndices.Count == 0) return;
            Toggle(SelectedIndices[0]);
            e.Handled = true;
        }

        private void Toggle(int displayIndex)
        {
            int index = _display[displayIndex];
            if (index < 0 || !_rows[index].CanTick) return;
            _rows[index].Ticked = !_rows[index].Ticked;
            RedrawItems(displayIndex, displayIndex, false);
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            if (SelectedIndices.Count == 0) return;
            Activate(SelectedIndices[0]);
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            if (SelectedIndices.Count == 0) return;
            string? value = ValueAt(SelectedIndices[0]);
            if (value != null) RowSelected?.Invoke(this, value);
        }

        /// <summary>Bấm đúp dòng đang hiện thứ `index` (`CG_SELFTEST` gọi thẳng).</summary>
        internal void Activate(int index)
        {
            string? value = ValueAt(index);
            if (value != null) RowActivated?.Invoke(this, value);
        }

        private string? ValueAt(int index)
        {
            if (VirtualMode) index = _display[index];
            return index < 0 || index >= _rows.Count ? null : _rows[index].Value;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _headerFont?.Dispose();
            base.Dispose(disposing);
        }
    }
}
