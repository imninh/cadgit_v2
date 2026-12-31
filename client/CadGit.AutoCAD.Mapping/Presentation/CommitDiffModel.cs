using System;
using System.Collections.Generic;
using System.Linq;
using CadGit.Core;
using CadGit.Core.Wt;

namespace CadGit.AutoCAD.Mapping.Presentation
{
    /// <summary>Một hình tạm phải vẽ: blob nào, màu ACI nào.</summary>
    public sealed class DiffShape
    {
        public string Oid { get; }
        public string Blob { get; }
        public int Aci { get; }

        /// <summary>Số hình tạm phải vẽ: 1, hoặc số phần của khối chèn.</summary>
        public int Weight { get; }

        public DiffShape(string oid, string blob, int aci, int weight = 1)
        {
            Oid = oid;
            Blob = blob;
            Aci = aci;
            Weight = weight;
        }
    }

    /// <summary>Một mục chú thích màu; `Aci` null là hình được làm sáng, không có màu riêng.</summary>
    public sealed class LegendItem
    {
        public string Text { get; }
        public int? Aci { get; }

        public LegendItem(string text, int? aci)
        {
            Text = text;
            Aci = aci;
        }
    }

    /// <summary>
    /// Diff hai commit (thuần, test được): dòng của danh sách, hình phải vẽ, chú thích màu.
    /// </summary>
    public sealed class CommitDiffModel
    {
        public static readonly IReadOnlyList<LegendItem> CommitLegend = new[]
        {
            new LegendItem("Thêm", StatusPresentation.TransientAci.Added),
            new LegendItem("Sửa, bản cũ", StatusPresentation.TransientAci.OldGhost),
            new LegendItem("Sửa, bản mới", StatusPresentation.TransientAci.Modified),
            new LegendItem("Xóa", StatusPresentation.TransientAci.DeletedGhost),
            new LegendItem("Đổi layer", StatusPresentation.TransientAci.Moved),
        };

        /// <summary>CG_DIFF với bản làm việc: object còn trong bản vẽ chỉ được làm sáng.</summary>
        public static readonly IReadOnlyList<LegendItem> WorkingLegend = new[]
        {
            new LegendItem("Thêm hoặc sửa, bản đang có: làm sáng", null),
            new LegendItem("Sửa, bản cũ", StatusPresentation.TransientAci.OldGhost),
            new LegendItem("Xóa", StatusPresentation.TransientAci.DeletedGhost),
        };

        public IReadOnlyList<StatusRow> Rows { get; }

        /// <summary>Hình theo thứ tự vẽ (bản cũ trước bản mới), đã cắt ở giới hạn.</summary>
        public IReadOnlyList<DiffShape> Shapes { get; }

        /// <summary>Có thay đổi không được vẽ vì đủ giới hạn.</summary>
        public bool Truncated { get; }

        private readonly Dictionary<string, IReadOnlyList<DiffShape>> _shapesByOid;

        private CommitDiffModel(IReadOnlyList<StatusRow> rows, IReadOnlyList<DiffShape> shapes, bool truncated,
            Dictionary<string, IReadOnlyList<DiffShape>> shapesByOid)
        {
            Rows = rows;
            Shapes = shapes;
            Truncated = truncated;
            _shapesByOid = shapesByOid;
        }

        /// <summary>Hình của một object, kể cả object không được vẽ vì đủ giới hạn.</summary>
        public IReadOnlyList<DiffShape> ShapesOf(string oid) =>
            _shapesByOid.TryGetValue(oid, out IReadOnlyList<DiffShape>? shapes) && shapes != null ? shapes : new DiffShape[0];

        /// <param name="partsOfBlob">Số phần của một blob khối chèn; vắng thì mỗi blob tính một hình.</param>
        public static CommitDiffModel Build(Snapshot from, Snapshot to, Func<string, string?> typeOfBlob, int maxShapes,
            Func<string, int>? partsOfBlob = null)
        {
            var diff = Diff.DiffSnapshots(from, to);
            string? NameOf(string? key)
            {
                if (key == null) return null;
                if (to.Layers.TryGetValue(key, out LayerInfo? info) && info != null) return info.Name;
                return from.Layers.TryGetValue(key, out info) && info != null ? info.Name : key;
            }

            var rows = new List<StatusRow>();
            var shapes = new List<DiffShape>();
            var byOid = new Dictionary<string, IReadOnlyList<DiffShape>>(StringComparer.Ordinal);
            bool truncated = false;
            int drawn = 0;
            foreach (var change in diff.Changes)
            {
                string kind = StatusKindOf(change.Kind);
                string? type = typeOfBlob((change.NewBlob ?? change.OldBlob)!);
                string key = (change.NewLayer ?? change.OldLayer)!;
                string description = StatusPresentation.Describe(kind, type, NameOf(change.NewLayer), NameOf(change.OldLayer));
                if (kind == StatusKind.Deleted) description = (type ?? "object") + " đã xóa";
                if (kind == StatusKind.Moved) description = (type ?? "object") + " " + description;
                if (kind == StatusKind.Modified && change.OldLayer != change.NewLayer)
                    description += ", chuyển từ " + NameOf(change.OldLayer) + " → " + NameOf(change.NewLayer);
                rows.Add(new StatusRow(key, NameOf(key)!, kind, StatusPresentation.KindText(kind), type,
                    StatusPresentation.OidShort(change.Oid), null, description, StatusPresentation.CommitDiffAci(kind), change.Oid));

                var own = ShapesFor(change, kind, partsOfBlob);
                int weight = own.Sum(shape => shape.Weight);
                byOid[change.Oid] = own;
                // Dừng hẳn ở mục đầu tiên không đủ chỗ: phần được vẽ luôn là các mục đầu, không vẽ nửa mục.
                if (truncated || drawn + weight > maxShapes)
                {
                    truncated = true;
                    continue;
                }
                shapes.AddRange(own);
                drawn += weight;
            }
            foreach (var change in diff.LayerChanges)
            {
                rows.Add(new StatusRow(change.Layer, change.New.Name, StatusKind.LayerModified,
                    StatusPresentation.KindText(StatusKind.LayerModified), null, string.Empty, null,
                    ConflictComparison.LayerChangeText(change.Old, change.New),
                    StatusPresentation.CommitDiffAci(StatusKind.LayerModified)));
            }
            return new CommitDiffModel(rows, shapes, truncated, byOid);
        }

        public static string StatusKindOf(string changeKind)
        {
            switch (changeKind)
            {
                case ChangeKind.Add: return StatusKind.New;
                case ChangeKind.Delete: return StatusKind.Deleted;
                case ChangeKind.Move: return StatusKind.Moved;
                default: return StatusKind.Modified;
            }
        }

        private static IReadOnlyList<DiffShape> ShapesFor(Change change, string kind, Func<string, int>? partsOfBlob)
        {
            DiffShape Shape(string blob, int color) => new DiffShape(change.Oid, blob, color, partsOfBlob?.Invoke(blob) ?? 1);
            int aci = StatusPresentation.CommitDiffAci(kind);
            if (kind == StatusKind.Deleted) return new[] { Shape(change.OldBlob!, aci) };
            var now = Shape(change.NewBlob!, aci);
            return kind == StatusKind.Modified
                ? new[] { Shape(change.OldBlob!, StatusPresentation.TransientAci.OldGhost), now }
                : new[] { now };
        }
    }
}
