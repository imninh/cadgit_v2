using System.Collections.Generic;
using System.Linq;
using CadGit.Core;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Mapping.Presentation
{
    /// <summary>Một dòng của bảng so ba bản; cờ `Differs` là khác bản gốc.</summary>
    public sealed class ComparisonLine
    {
        public string Label { get; }
        public string Base { get; }
        public string Ours { get; }
        public string Theirs { get; }
        public bool OursDiffers { get; }
        public bool TheirsDiffers { get; }

        public ComparisonLine(string label, string @base, string ours, string theirs, bool oursDiffers, bool theirsDiffers)
        {
            Label = label;
            Base = @base;
            Ours = ours;
            Theirs = theirs;
            OursDiffers = oursDiffers;
            TheirsDiffers = theirsDiffers;
        }
    }

    /// <summary>Một bản của object: entity dạng working tree và tên layer của nó.</summary>
    public sealed class ObjectVersion
    {
        public JObject Entity { get; }
        public string LayerKey { get; }
        public string LayerName { get; }

        public ObjectVersion(JObject entity, string layerKey, string layerName)
        {
            Entity = entity;
            LayerKey = layerKey;
            LayerName = layerName;
        }

        public string Type => (string)Entity["type"]!;
    }

    /// <summary>
    /// So bản gốc, bản của tôi, bản của họ của một xung đột (thuần, test được): chữ cho cột
    /// "Chi tiết" và cho bảng so ba bản.
    /// </summary>
    public sealed class ConflictComparison
    {
        private const string Missing = "(không có)";
        private const string Deleted = "(đã xóa)";

        /// <summary>Kiểu entity; "Line → Circle" khi hai bên khác kiểu; "Layer" với thuộc tính layer.</summary>
        public string TypeText { get; }

        /// <summary>Phần nào khác nhau.</summary>
        public string Detail { get; }

        public IReadOnlyList<ComparisonLine> Lines { get; }

        private ConflictComparison(string typeText, string detail, IReadOnlyList<ComparisonLine> lines)
        {
            TypeText = typeText;
            Detail = detail;
            Lines = lines;
        }

        // ---------------------------------------------------------------- object

        public static ConflictComparison OfObject(string kind, ObjectVersion? @base, ObjectVersion? ours, ObjectVersion? theirs)
        {
            var lines = new List<ComparisonLine>();
            if (new[] { @base, ours, theirs }.Where(v => v != null).Select(v => v!.Type).Distinct().Count() > 1)
                lines.Add(Line("Kiểu", @base, ours, theirs, v => v.Type, v => v.Type));
            lines.Add(Line("Hình dạng", @base, ours, theirs,
                v => EntitySummary.Geometry(v.Type, (JObject)v.Entity["geom"]!),
                v => v.Type + v.Entity["geom"]!.ToString(Newtonsoft.Json.Formatting.None)));
            lines.Add(Line("Màu", @base, ours, theirs, v => EntitySummary.Color(Prop(v, "color")), v => Prop(v, "color")));
            lines.Add(Line("Nét", @base, ours, theirs, v => EntitySummary.Linetype(Prop(v, "linetype")), v => Prop(v, "linetype")));
            lines.Add(Line("Độ dày", @base, ours, theirs, v => EntitySummary.Lineweight(Prop(v, "lineweight")), v => Prop(v, "lineweight")));
            lines.Add(Line("Layer", @base, ours, theirs, v => v.LayerName, v => v.LayerKey));
            return new ConflictComparison(TypeOf(@base, ours, theirs), DetailOf(kind, @base, ours, theirs), lines);
        }

        private static string DetailOf(string kind, ObjectVersion? @base, ObjectVersion? ours, ObjectVersion? theirs)
        {
            if (kind == ConflictKind.LayerLayer)
                return ConflictModel.LayerLayerText(ours?.LayerName, theirs?.LayerName);
            if (ours != null && theirs != null) return Join(Parts(ours, theirs));
            var kept = ours ?? theirs;
            if (kept == null) return "cả hai bên đã xóa";
            string changed = @base == null ? "thêm" : "đổi " + Join(Parts(@base, kept));
            return ours == null ? "của tôi: đã xóa; của họ: " + changed : "của tôi: " + changed + "; của họ: đã xóa";
        }

        private static List<string> Parts(ObjectVersion a, ObjectVersion b)
        {
            var parts = new List<string>();
            if (a.Type != b.Type) parts.Add("kiểu");
            else if (!JToken.DeepEquals(a.Entity["geom"], b.Entity["geom"])) parts.Add("hình dạng");
            if (Prop(a, "color") != Prop(b, "color")) parts.Add("màu");
            if (Prop(a, "linetype") != Prop(b, "linetype")) parts.Add("nét");
            if (Prop(a, "lineweight") != Prop(b, "lineweight")) parts.Add("độ dày");
            if (a.LayerKey != b.LayerKey) parts.Add("layer");
            return parts;
        }

        private static string TypeOf(ObjectVersion? @base, ObjectVersion? ours, ObjectVersion? theirs)
        {
            if (ours != null && theirs != null && ours.Type != theirs.Type) return ours.Type + " → " + theirs.Type;
            return (ours ?? theirs ?? @base)?.Type ?? "object";
        }

        private static string? Prop(ObjectVersion version, string name) => (string?)version.Entity["props"]?[name];

        private static ComparisonLine Line(string label, ObjectVersion? @base, ObjectVersion? ours, ObjectVersion? theirs,
            System.Func<ObjectVersion, string> text, System.Func<ObjectVersion, string?> value)
        {
            string gone = @base == null ? Missing : Deleted;
            string Show(ObjectVersion? version, string absent) => version == null ? absent : text(version);
            string baseText = Show(@base, Missing);
            bool oursDiffers = @base != null && (ours == null || value(ours) != value(@base));
            bool theirsDiffers = @base != null && (theirs == null || value(theirs) != value(@base));
            return new ComparisonLine(label, baseText,
                Mark(Show(ours, gone), oursDiffers, baseText), Mark(Show(theirs, gone), theirsDiffers, baseText),
                oursDiffers, theirsDiffers);
        }

        /// <summary>Khác gốc mà chữ tóm tắt giống hệt (polyline cùng số đỉnh, bulge đổi…): phải nói ra.</summary>
        private static string Mark(string text, bool differs, string baseText) =>
            differs && text == baseText ? text + " (khác gốc)" : text;

        // ---------------------------------------------------------------- thuộc tính layer

        public static ConflictComparison OfLayer(LayerInfo? @base, LayerInfo? ours, LayerInfo? theirs)
        {
            var fields = new (string Label, System.Func<LayerInfo, string> Text, System.Func<LayerInfo, string> Value)[]
            {
                ("Tên", i => i.Name, i => i.Name),
                ("Màu", i => EntitySummary.Color(i.Props.Color), i => i.Props.Color),
                ("Nét", i => EntitySummary.Linetype(i.Props.Linetype), i => i.Props.Linetype),
                ("Độ dày", i => EntitySummary.Lineweight(i.Props.Lineweight), i => i.Props.Lineweight),
                ("Mô tả", i => i.Props.Description ?? string.Empty, i => i.Props.Description ?? string.Empty),
            };
            var lines = new List<ComparisonLine>();
            var parts = new List<string>();
            foreach (var field in fields)
            {
                string Show(LayerInfo? info) => info == null ? Missing : field.Text(info);
                bool Differs(LayerInfo? info) => @base != null && (info == null || field.Value(info) != field.Value(@base));
                lines.Add(new ComparisonLine(field.Label, Show(@base), Show(ours), Show(theirs), Differs(ours), Differs(theirs)));
                if (ours != null && theirs != null && field.Value(ours) != field.Value(theirs)) parts.Add(field.Label.ToLowerInvariant());
            }
            return new ConflictComparison("Layer", Join(parts), lines);
        }

        /// <summary>Các thuộc tính layer đã đổi, dạng "màu ACI 1 → ACI 3".</summary>
        public static string LayerChangeText(LayerInfo? old, LayerInfo @new)
        {
            if (old == null) return "layer mới " + @new.Name;
            var changed = OfLayer(old, @new, @new).Lines.Where(l => l.OursDiffers)
                .Select(l => l.Label.ToLowerInvariant() + " " + Quote(l.Base) + " → " + Quote(l.Ours));
            return "layer " + @new.Name + ": " + string.Join(", ", changed);
        }

        private static string Quote(string text) => text.Length == 0 ? "(trống)" : text;

        private static string Join(IReadOnlyList<string> parts) => string.Join(", ", parts);
    }
}
