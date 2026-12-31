using System;
using System.Collections.Generic;
using System.Linq;
using CadGit.Core;

namespace CadGit.AutoCAD.Mapping.Presentation
{
    /// <summary>Một dòng xung đột trong bảng CG_RESOLVE.</summary>
    public sealed class ConflictRow
    {
        /// <summary>`oid`, hoặc `layer:KEY` với xung đột thuộc tính layer.</summary>
        public string Key { get; }
        public string KindText { get; }
        public IReadOnlyList<ConflictChoice> ValidChoices { get; }

        /// <summary>Kiểu entity kèm `oid` rút gọn; kiểu chỉ có sau khi đọc blob.</summary>
        public string EntityText { get; set; }

        /// <summary>Tên layer của hai bên (một tên khi giống nhau). Rỗng khi chưa đọc xong.</summary>
        public IReadOnlyList<string> Layers { get; set; }

        public string Detail { get; set; }

        /// <summary>So ba bản; null khi chưa đọc blob.</summary>
        public ConflictComparison? Comparison { get; set; }

        /// <summary>Lựa chọn đang hiện; điền sẵn khi đã áp ở lần trước.</summary>
        public ConflictChoice? Choice { get; set; }

        /// <summary>Người dùng vừa bấm chọn trong bảng này (chưa áp vào bản vẽ).</summary>
        public bool Changed { get; set; }

        public bool Ticked { get; set; }

        public string LayerText => string.Join(" / ", Layers);

        public string ChoiceText => Choice.HasValue ? ConflictModel.ChoiceText(Choice.Value) : "(chưa chọn)";

        public ConflictRow(string key, string kindText, string detail, IReadOnlyList<ConflictChoice> validChoices,
            ConflictChoice? applied = null, IReadOnlyList<string>? layers = null)
        {
            Key = key;
            KindText = kindText;
            Detail = detail;
            ValidChoices = validChoices;
            Choice = applied;
            Layers = layers ?? new string[0];
            EntityText = ConflictModel.EntityText(key, null);
        }

        public bool Allows(ConflictChoice choice) => ValidChoices.Contains(choice);
    }

    public enum ConflictStateFilter
    {
        All,
        Pending,
        Chosen,
    }

    public enum ConflictColumn
    {
        Kind,
        Entity,
        Layer,
        Detail,
        Choice,
    }

    public enum TickState
    {
        None,
        Some,
        All,
    }

    /// <summary>
    /// Trạng thái bảng xung đột (thuần, test được): lọc, sắp xếp, tick, áp lựa chọn.
    /// Mọi thao tác chỉ đổi các dòng ĐANG HIỆN; dòng bị lọc ẩn giữ nguyên tick và lựa chọn.
    /// </summary>
    public sealed class ConflictTable
    {
        private readonly IReadOnlyList<ConflictRow> _rows;
        private List<ConflictRow> _order;
        private List<ConflictRow> _visible;
        private string? _kind;
        private string? _layer;
        private ConflictStateFilter _state;

        public ConflictTable(IReadOnlyList<ConflictRow> rows)
        {
            _rows = rows;
            _order = rows.ToList();
            _visible = _order;
        }

        public IReadOnlyList<ConflictRow> Rows => _rows;

        public IReadOnlyList<ConflictRow> Visible => _visible;

        public ConflictColumn? SortColumn { get; private set; }

        public bool Descending { get; private set; }

        /// <summary>Các loại xung đột có trong bảng, theo thứ tự gặp.</summary>
        public IReadOnlyList<string> Kinds() => _rows.Select(r => r.KindText).Distinct().ToList();

        public IReadOnlyList<string> Layers() =>
            _rows.SelectMany(r => r.Layers).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();

        /// <summary>Đặt bộ lọc; null là không lọc theo tiêu chí đó.</summary>
        public void Filter(string? kind, string? layer, ConflictStateFilter state)
        {
            _kind = kind;
            _layer = layer;
            _state = state;
            Refresh();
        }

        /// <summary>Tính lại các dòng đang hiện sau khi lựa chọn hoặc layer của dòng đổi.</summary>
        public void Refresh() => _visible = _order.Where(Matches).ToList();

        private bool Matches(ConflictRow row) =>
            (_kind == null || row.KindText == _kind)
            && (_layer == null || row.Layers.Contains(_layer))
            && (_state == ConflictStateFilter.All || row.Choice.HasValue == (_state == ConflictStateFilter.Chosen));

        /// <summary>Bấm tiêu đề cột: sắp tăng; bấm lại cột đang sắp thì đảo chiều.</summary>
        public void SortBy(ConflictColumn column)
        {
            Descending = SortColumn == column && !Descending;
            SortColumn = column;
            Resort();
        }

        /// <summary>Sắp lại theo cột đang chọn (chữ của dòng vừa đổi do đọc xong blob).</summary>
        public void Resort()
        {
            if (SortColumn.HasValue)
            {
                Func<ConflictRow, string> text = row => CellText(row, SortColumn.Value);
                // OrderBy giữ thứ tự gốc cho các dòng bằng nhau, cả khi đảo chiều.
                _order = (Descending
                    ? _rows.OrderByDescending(text, StringComparer.CurrentCultureIgnoreCase)
                    : _rows.OrderBy(text, StringComparer.CurrentCultureIgnoreCase)).ToList();
            }
            Refresh();
        }

        public static string CellText(ConflictRow row, ConflictColumn column)
        {
            switch (column)
            {
                case ConflictColumn.Kind: return row.KindText;
                case ConflictColumn.Entity: return row.EntityText;
                case ConflictColumn.Layer: return row.LayerText;
                case ConflictColumn.Detail: return row.Detail;
                default: return row.ChoiceText;
            }
        }

        // ---------------------------------------------------------------- tick

        public TickState VisibleTicks
        {
            get
            {
                int ticked = _visible.Count(r => r.Ticked);
                return ticked == 0 ? TickState.None : ticked == _visible.Count ? TickState.All : TickState.Some;
            }
        }

        /// <summary>Ô "Chọn tất cả đang hiện": chưa tick hết thì tick hết, đã tick hết thì bỏ hết.</summary>
        public void ToggleVisibleTicks() => ToggleTicks(_visible);

        /// <summary>Phím cách: có dòng chưa tick thì tick hết các dòng đó, không thì bỏ tick hết.</summary>
        public void ToggleTicks(IEnumerable<ConflictRow> rows)
        {
            var shown = Shown(rows);
            bool on = shown.Any(r => !r.Ticked);
            foreach (var row in shown) row.Ticked = on;
        }

        public int TickedCount => _rows.Count(r => r.Ticked);

        public int HiddenTickedCount => TickedCount - _visible.Count(r => r.Ticked);

        // ---------------------------------------------------------------- lựa chọn

        /// <summary>Dòng mà ba nút tác động: các dòng đang hiện đã tick; không có thì các dòng bôi đen.</summary>
        public IReadOnlyList<ConflictRow> Targets(IEnumerable<ConflictRow> highlighted)
        {
            var ticked = _visible.Where(r => r.Ticked).ToList();
            return ticked.Count > 0 ? ticked : Shown(highlighted);
        }

        /// <summary>Có dòng để áp và lựa chọn hợp lệ với mọi dòng đó.</summary>
        public static bool CanApply(IReadOnlyList<ConflictRow> targets, ConflictChoice choice) =>
            targets.Count > 0 && targets.All(r => r.Allows(choice));

        /// <summary>Đặt lựa chọn cho các dòng; trả số dòng đã đặt (0 khi không hợp lệ).</summary>
        public int Apply(IReadOnlyList<ConflictRow> targets, ConflictChoice choice)
        {
            if (!CanApply(targets, choice)) return 0;
            foreach (var row in targets) Set(row, choice);
            Refresh();
            return targets.Count;
        }

        /// <summary>
        /// "Áp cho mục còn lại": mọi dòng đang hiện chưa chọn; dòng không cho cách giải đó thì bỏ qua.
        /// </summary>
        public (int Applied, int Skipped) ApplyToRest(ConflictChoice choice)
        {
            int applied = 0;
            int skipped = 0;
            foreach (var row in _visible)
            {
                if (row.Choice.HasValue) continue;
                if (row.Allows(choice))
                {
                    Set(row, choice);
                    applied++;
                }
                else
                {
                    skipped++;
                }
            }
            Refresh();
            return (applied, skipped);
        }

        private static void Set(ConflictRow row, ConflictChoice choice)
        {
            row.Choice = choice;
            row.Changed = true;
        }

        private List<ConflictRow> Shown(IEnumerable<ConflictRow> rows)
        {
            var visible = new HashSet<ConflictRow>(_visible);
            return rows.Where(visible.Contains).ToList();
        }

        /// <summary>Dòng tổng dưới bảng.</summary>
        public string Summary()
        {
            string text = "Đã chọn " + _rows.Count(r => r.Choice.HasValue) + "/" + _rows.Count + "; " + TickedCount + " dòng đang tick";
            int hidden = HiddenTickedCount;
            return hidden == 0 ? text : text + " (" + hidden + " dòng tick đang bị lọc ẩn, các nút không đổi chúng)";
        }
    }
}
