using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Mapping.Presentation
{
    /// <summary>
    /// Chữ cho người đọc từ entity dạng working tree (`EntityConverter.FromBlob`): tóm tắt hình,
    /// màu, nét, độ dày. Số in đủ 6 chữ số lẻ (độ mịn của blob) nên hai hình khác nhau thì chữ khác nhau,
    /// trừ các kiểu nhiều đỉnh.
    /// </summary>
    public static class EntitySummary
    {
        private const int MaxContents = 60;

        public static string Geometry(string type, JObject geom)
        {
            switch (type)
            {
                case "Line":
                    return Point(geom["start"]) + " → " + Point(geom["end"]);
                case "Point":
                    return Point(geom["position"]);
                case "Circle":
                    return "tâm " + Point(geom["center"]) + ", bán kính " + Number(geom["radius"]);
                case "Arc":
                    return "tâm " + Point(geom["center"]) + ", bán kính " + Number(geom["radius"])
                        + ", góc " + Degrees(geom["startAngle"]) + " → " + Degrees(geom["endAngle"]);
                case "Ellipse":
                    return "tâm " + Point(geom["center"]) + ", trục lớn " + Point(geom["majorAxis"])
                        + ", tỉ lệ " + Number(geom["radiusRatio"])
                        + (geom["closed"] != null ? string.Empty : ", cung");
                case "LWPolyline":
                case "Polyline2d":
                case "Polyline3d":
                    return Polyline(geom);
                case "Text":
                    return Contents(geom) + ", tại " + Point(geom["position"]) + ", cao " + Number(geom["height"]);
                case "MText":
                    return Contents(geom) + ", tại " + Point(geom["location"]) + ", cao " + Number(geom["height"]);
                case "BlockReference":
                    return BlockReference(geom);
                default:
                    return type;
            }
        }

        public static string Color(string? spec)
        {
            if (spec == null) return "?";
            if (spec.StartsWith("aci:", StringComparison.Ordinal)) return "ACI " + spec.Substring(4);
            if (spec.StartsWith("rgb:", StringComparison.Ordinal)) return "RGB " + spec.Substring(4);
            return Inherited(spec);
        }

        public static string Linetype(string? spec) => spec == null ? "?" : Inherited(spec);

        public static string Lineweight(string? spec)
        {
            if (spec == null) return "?";
            if (spec == "default") return "Mặc định";
            if (spec.StartsWith("lw:", StringComparison.Ordinal)
                && int.TryParse(spec.Substring(3), NumberStyles.None, CultureInfo.InvariantCulture, out int hundredths))
                return Number(hundredths / 100.0) + " mm";
            return Inherited(spec);
        }

        private static string Inherited(string spec) =>
            spec == "bylayer" ? "ByLayer" : spec == "byblock" ? "ByBlock" : spec;

        private static string Polyline(JObject geom)
        {
            var vertices = (JArray)geom["vertices"]!;
            string text = vertices.Count + " đỉnh, " + (geom["closed"] != null ? "kín" : "hở");
            if (vertices.Count == 0) return text;
            return text + ", đỉnh đầu " + Point(vertices[0], 2);
        }

        /// <summary>Góc và tỉ lệ chỉ nêu khi khác mặc định.</summary>
        private static string BlockReference(JObject geom)
        {
            string text = "khối \"" + (string?)geom["name"] + "\", tại " + Point(geom["position"]);
            if ((double)geom["rotation"]! != 0.0) text += ", góc " + Degrees(geom["rotation"]);
            if (geom["scale"] is JArray scale)
                text += ", tỉ lệ (" + Number(scale[0]) + "; " + Number(scale[1]) + "; " + Number(scale[2]) + ")";
            return text + ", " + ((JArray)geom["parts"]!).Count + " phần";
        }

        private static string Contents(JObject geom)
        {
            string text = ((string?)geom["contents"] ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
            return "\"" + (text.Length > MaxContents ? text.Substring(0, MaxContents) + "…" : text) + "\"";
        }

        /// <summary>Tọa độ; z bằng 0 thì bỏ. `take` chặn số thành phần (đỉnh LWPolyline còn có bulge, bề rộng).</summary>
        private static string Point(JToken? token, int take = 3)
        {
            var parts = new List<string>();
            var values = (JArray)token!;
            for (int i = 0; i < values.Count && i < take; i++)
            {
                double value = (double)values[i];
                if (i == 2 && value == 0.0) break;
                parts.Add(Number(value));
            }
            return "(" + string.Join("; ", parts) + ")";
        }

        private static string Number(JToken? token) => Number((double)token!);

        private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

        private static string Degrees(JToken? token) =>
            ((double)token! * 180.0 / Math.PI).ToString("0.####", CultureInfo.InvariantCulture) + "°";
    }
}
