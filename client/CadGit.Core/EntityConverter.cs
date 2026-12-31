using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace CadGit.Core;

/// <summary>
/// Chuyển đổi giữa entity của working tree và blob (spec/format.md §6, §10).
///
/// Luồng ToBlob: kiểm tra working tree → lượng tử hóa (số thực → số nguyên) →
/// bỏ trường mặc định → kiểm tra blob → ghi canonical → băm.
/// Luồng FromBlob: kiểm tra canonical → kiểm tra blob → đổi về số thực.
/// </summary>
public static class EntityConverter
{
    private const double TwoPi = 6.283185307179586;
    private const double FullEllipseTolerance = 1e-9;

    /// <summary>Chuyển entity working tree thành body blob canonical + hash.</summary>
    public static (string Body, string Hash) ToBlob(JObject entity)
    {
        string type = Entities.RequireString(entity["type"], "type");
        if (Array.IndexOf(Entities.Types, type) < 0)
            throw new CoreException(CoreErrorCode.BadObject, "kiểu entity không hỗ trợ", new Dictionary<string, object?> { ["reason"] = "bad_schema" });

        JObject geom = Entities.RequireObject(entity["geom"], "geom");
        var (color, linetype, lineweight) = Entities.ReadWorkingTreeProps(entity["props"]);

        JObject blobGeom = type == Entities.BlockReference ? BlockGeom(geom) : SimpleGeomToBlob(type, geom);

        var blob = new JObject
        {
            ["geom"] = blobGeom,
            ["props"] = BlobProps(color, linetype, lineweight),
            ["type"] = type,
            ["v"] = 1L,
        };

        Entities.ValidateBlob(blob);

        string body = CanonicalJson.Canonicalize(blob);
        Entities.CheckBodySize(body);
        string hash = ObjectHash.Hash(ObjectKind.Blob, body);
        return (body, hash);
    }

    private static JObject BlobProps(string color, string linetype, string lineweight) => new JObject
    {
        ["color"] = color,
        ["linetype"] = FoldedName(linetype),
        ["lineweight"] = lineweight,
    };

    private static JObject SimpleGeomToBlob(string type, JObject geom)
    {
        return type switch
        {
            "Line" => LineGeom(geom),
            "Point" => PointGeom(geom),
            "Circle" => CircleGeom(geom),
            "Arc" => ArcGeom(geom),
            "Ellipse" => EllipseGeom(geom),
            "LWPolyline" => LwPolylineGeom(geom),
            "Polyline2d" => Polyline2dGeom(geom),
            "Polyline3d" => Polyline3dGeom(geom),
            "Text" => TextGeom(geom),
            "MText" => MTextGeom(geom),
            _ => throw new CoreException(CoreErrorCode.BadObject, "kiểu entity không hỗ trợ", new Dictionary<string, object?> { ["reason"] = "bad_schema" }),
        };
    }

    /// <summary>Đọc thân blob thành entity dạng working tree (số thực).</summary>
    public static JObject FromBlob(string body)
    {
        Entities.CheckBodySize(body);
        JToken parsed = CanonicalJson.ParseCanonical(body);
        if (parsed is not JObject blob)
            throw new CoreException(CoreErrorCode.BadObject, "blob phải là object", new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        Entities.ValidateBlob(blob);

        string type = (string)blob["type"]!;
        JObject geom = (JObject)blob["geom"]!;

        return new JObject
        {
            ["type"] = new JValue(type),
            ["geom"] = type == Entities.BlockReference ? FromBlock(geom) : SimpleGeomFromBlob(type, geom),
            ["props"] = blob["props"]!.DeepClone(),
        };
    }

    private static JObject SimpleGeomFromBlob(string type, JObject geom)
    {
        return type switch
        {
            "Line" => new JObject
            {
                ["start"] = D6Point((JArray)geom["start"]!),
                ["end"] = D6Point((JArray)geom["end"]!),
            },
            "Point" => new JObject
            {
                ["position"] = D6Point((JArray)geom["position"]!),
            },
            "Circle" => FromCircle(geom),
            "Arc" => FromArc(geom),
            "Ellipse" => FromEllipse(geom),
            "LWPolyline" => FromLwPolyline(geom),
            "Polyline2d" => FromPolyline2d(geom),
            "Polyline3d" => FromPolyline3d(geom),
            "Text" => FromText(geom),
            "MText" => FromMText(geom),
            _ => throw new CoreException(CoreErrorCode.BadObject, "kiểu entity không hỗ trợ", new Dictionary<string, object?> { ["reason"] = "bad_schema" }),
        };
    }

    // ---------------------------------------------------------------- FromBlob
    /// <summary>Khối chèn: phép đặt và từng phần về số thực; layer của phần giữ dạng KEY.</summary>
    private static JObject FromBlock(JObject geom)
    {
        var parts = new JArray();
        foreach (var token in (JArray)geom["parts"]!)
        {
            var part = (JArray)token;
            string type = (string)part[0]!;
            parts.Add(new JArray(type, (string)part[1]!, SimpleGeomFromBlob(type, (JObject)part[2]!), part[3]!.DeepClone()));
        }
        var result = new JObject
        {
            ["name"] = new JValue((string)geom["name"]!),
            ["position"] = D6Point((JArray)geom["position"]!),
            ["rotation"] = new JValue(D9(geom["rotation"]!)),
            ["parts"] = parts,
        };
        if (geom["scale"] != null) result["scale"] = D9Point((JArray)geom["scale"]!);
        if (geom["base"] != null) result["base"] = D6Point((JArray)geom["base"]!);
        if (geom["normal"] != null) result["normal"] = D9Point((JArray)geom["normal"]!);
        return result;
    }

    private static JArray Doubles(params double[] values)
    {
        var arr = new JArray();
        foreach (double v in values) arr.Add(new JValue(v));
        return arr;
    }

    private static JArray D6Point(JArray point)
    {
        return Doubles(
            ((JValue)point[0]!).Value<long>() / 1000000.0,
            ((JValue)point[1]!).Value<long>() / 1000000.0,
            ((JValue)point[2]!).Value<long>() / 1000000.0);
    }

    private static JArray D9Point(JArray point)
    {
        return Doubles(
            ((JValue)point[0]!).Value<long>() / 1000000000.0,
            ((JValue)point[1]!).Value<long>() / 1000000000.0,
            ((JValue)point[2]!).Value<long>() / 1000000000.0);
    }

    private static double D9(JToken token) => ((JValue)token).Value<long>() / 1000000000.0;
    private static double D6(JToken token) => ((JValue)token).Value<long>() / 1000000.0;

    private static JObject FromCircle(JObject geom)
    {
        var result = new JObject
        {
            ["center"] = D6Point((JArray)geom["center"]!),
            ["radius"] = new JValue(D6(geom["radius"]!)),
        };
        if (geom["normal"] != null) result["normal"] = D9Point((JArray)geom["normal"]!);
        return result;
    }

    private static JObject FromArc(JObject geom)
    {
        var result = new JObject
        {
            ["center"] = D6Point((JArray)geom["center"]!),
            ["radius"] = new JValue(D6(geom["radius"]!)),
            ["startAngle"] = new JValue(D9(geom["startAngle"]!)),
            ["endAngle"] = new JValue(D9(geom["endAngle"]!)),
        };
        if (geom["normal"] != null) result["normal"] = D9Point((JArray)geom["normal"]!);
        return result;
    }

    private static JObject FromEllipse(JObject geom)
    {
        var result = new JObject
        {
            ["center"] = D6Point((JArray)geom["center"]!),
            ["majorAxis"] = D6Point((JArray)geom["majorAxis"]!),
            ["radiusRatio"] = new JValue(D9(geom["radiusRatio"]!)),
        };
        if (geom["closed"] != null)
        {
            result["closed"] = new JValue(true);
        }
        else
        {
            result["startParam"] = new JValue(D9(geom["startParam"]!));
            result["endParam"] = new JValue(D9(geom["endParam"]!));
        }
        if (geom["normal"] != null) result["normal"] = D9Point((JArray)geom["normal"]!);
        return result;
    }

    private static JObject FromLwPolyline(JObject geom)
    {
        var vertices = new JArray();
        foreach (var v in (JArray)geom["vertices"]!)
        {
            var va = (JArray)v;
            vertices.Add(Doubles(
                ((JValue)va[0]!).Value<long>() / 1000000.0,
                ((JValue)va[1]!).Value<long>() / 1000000.0,
                ((JValue)va[2]!).Value<long>() / 1000000000.0,
                ((JValue)va[3]!).Value<long>() / 1000000.0,
                ((JValue)va[4]!).Value<long>() / 1000000.0));
        }
        var result = new JObject { ["vertices"] = vertices };
        if (geom["closed"] != null) result["closed"] = new JValue(true);
        if (geom["elevation"] != null) result["elevation"] = new JValue(D6(geom["elevation"]!));
        if (geom["normal"] != null) result["normal"] = D9Point((JArray)geom["normal"]!);
        return result;
    }

    private static JObject FromPolyline2d(JObject geom)
    {
        var vertices = new JArray();
        foreach (var v in (JArray)geom["vertices"]!)
        {
            var va = (JArray)v;
            vertices.Add(Doubles(
                ((JValue)va[0]!).Value<long>() / 1000000.0,
                ((JValue)va[1]!).Value<long>() / 1000000.0,
                ((JValue)va[2]!).Value<long>() / 1000000000.0));
        }
        var result = new JObject { ["vertices"] = vertices };
        if (geom["closed"] != null) result["closed"] = new JValue(true);
        if (geom["elevation"] != null) result["elevation"] = new JValue(D6(geom["elevation"]!));
        if (geom["normal"] != null) result["normal"] = D9Point((JArray)geom["normal"]!);
        return result;
    }

    private static JObject FromPolyline3d(JObject geom)
    {
        var vertices = new JArray();
        foreach (var v in (JArray)geom["vertices"]!)
            vertices.Add(D6Point((JArray)v));
        var result = new JObject { ["vertices"] = vertices };
        if (geom["closed"] != null) result["closed"] = new JValue(true);
        return result;
    }

    private static JObject FromText(JObject geom)
    {
        var result = new JObject
        {
            ["position"] = D6Point((JArray)geom["position"]!),
            ["height"] = new JValue(D6(geom["height"]!)),
            ["rotation"] = new JValue(D9(geom["rotation"]!)),
            ["contents"] = new JValue((string)geom["contents"]!),
            ["style"] = new JValue((string)geom["style"]!),
        };
        if (geom["widthFactor"] != null) result["widthFactor"] = new JValue(D9(geom["widthFactor"]!));
        if (geom["oblique"] != null) result["oblique"] = new JValue(D9(geom["oblique"]!));
        if (geom["hAlign"] != null) result["hAlign"] = new JValue(((JValue)geom["hAlign"]!).Value<long>());
        if (geom["vAlign"] != null) result["vAlign"] = new JValue(((JValue)geom["vAlign"]!).Value<long>());
        if (geom["alignPoint"] != null) result["alignPoint"] = D6Point((JArray)geom["alignPoint"]!);
        if (geom["mirrorX"] != null) result["mirrorX"] = new JValue(true);
        if (geom["mirrorY"] != null) result["mirrorY"] = new JValue(true);
        if (geom["normal"] != null) result["normal"] = D9Point((JArray)geom["normal"]!);
        return result;
    }

    private static JObject FromMText(JObject geom)
    {
        var result = new JObject
        {
            ["location"] = D6Point((JArray)geom["location"]!),
            ["height"] = new JValue(D6(geom["height"]!)),
            ["rotation"] = new JValue(D9(geom["rotation"]!)),
            ["contents"] = new JValue((string)geom["contents"]!),
            ["style"] = new JValue((string)geom["style"]!),
        };
        if (geom["width"] != null) result["width"] = new JValue(D6(geom["width"]!));
        if (geom["attachment"] != null) result["attachment"] = new JValue(((JValue)geom["attachment"]!).Value<long>());
        if (geom["normal"] != null) result["normal"] = D9Point((JArray)geom["normal"]!);
        return result;
    }

    // ---------------------------------------------------------------- ToBlob
    internal static string FoldedName(string name)
    {
        // Normalize nem ArgumentException khi gap surrogate le; loi do phai la not_canonical.
        CanonicalJson.CheckNoLoneSurrogates(name, "Tên chứa surrogate lẻ.");
        return Names.LowerAscii(name.Normalize(System.Text.NormalizationForm.FormC));
    }

    /// <summary>
    /// `geom` của khối chèn: lượng tử phép đặt và từng phần, rồi sắp các phần theo điểm mã
    /// của JSON chuẩn hóa (spec/format.md §6.1).
    /// </summary>
    private static JObject BlockGeom(JObject g)
    {
        Entities.AssertGeomLimits(g);
        var geom = new JObject
        {
            ["name"] = FoldedName(Entities.RequireString(g["name"], "geom.name")),
            ["position"] = Q6Point(g["position"], "geom.position"),
            ["rotation"] = Numbers.Angle(Entities.RequireNumber(g["rotation"], "geom.rotation")),
            ["parts"] = BlockParts(Entities.RequireArray(g["parts"], "geom.parts")),
        };
        if (g["scale"] != null)
        {
            var scale = Entities.RequirePoint(g["scale"], "geom.scale");
            long x = Numbers.Q9(Entities.RequireNumber(scale[0], "geom.scale[0]"));
            long y = Numbers.Q9(Entities.RequireNumber(scale[1], "geom.scale[1]"));
            long z = Numbers.Q9(Entities.RequireNumber(scale[2], "geom.scale[2]"));
            if (x != Numbers.Q9Scale || y != Numbers.Q9Scale || z != Numbers.Q9Scale) geom["scale"] = new JArray(x, y, z);
        }
        var origin = BlockBase(g["base"]);
        if (!JToken.DeepEquals(origin, new JArray(0L, 0L, 0L))) geom["base"] = origin;
        var normal = BlobNormalField(g["normal"]);
        if (normal != null) geom["normal"] = normal;
        return geom;
    }

    /// <summary>Điểm gốc của định nghĩa khối đã lượng tử; vắng nghĩa là `[0,0,0]`.</summary>
    internal static JArray BlockBase(JToken? token)
        => token == null ? new JArray(0L, 0L, 0L) : Q6Point(token, "geom.base");

    /// <summary>Các phần của khối đã lượng tử và sắp thứ tự.</summary>
    internal static JArray BlockParts(JArray source)
    {
        var parts = new List<KeyValuePair<string, JArray>>(source.Count);
        foreach (var token in source)
        {
            var part = Entities.RequirePart(token);
            string type = (string)part[0]!;
            string layer = Entities.RequireString(part[1], "geom.parts[][1]");
            if (!Names.IsLayerName(layer)) throw Entities.BadSchema("tên layer của phần không hợp lệ");
            CanonicalJson.CheckNoLoneSurrogates(layer, "Tên layer chứa surrogate lẻ.");
            var geom = SimpleGeomToBlob(type, Entities.RequireObject(part[2], "geom.parts[][2]"));
            var (color, linetype, lineweight) = Entities.ReadWorkingTreeProps(part[3]);
            var blobPart = new JArray(type, Names.LayerKey(layer), geom, BlobProps(color, linetype, lineweight));
            parts.Add(new KeyValuePair<string, JArray>(CanonicalJson.Canonicalize(blobPart), blobPart));
        }
        parts.Sort((a, b) => Names.CompareCodePoints(a.Key, b.Key));
        var sorted = new JArray();
        foreach (var part in parts) sorted.Add(part.Value);
        return sorted;
    }

    private static JArray Q6Point(JToken? token, string path)
    {
        var p = Entities.RequireArray(token, path);
        if (p.Count != 3) throw new CoreException(CoreErrorCode.BadObject, path + " phải có đúng 3 phần tử", new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        return new JArray(Numbers.Q6(Entities.RequireNumber(p[0], path + "[0]")), Numbers.Q6(Entities.RequireNumber(p[1], path + "[1]")), Numbers.Q6(Entities.RequireNumber(p[2], path + "[2]")));
    }

    private static JArray BlobNormalField(JToken? token)
    {
        if (token == null) return null!;
        var normal = Entities.RequireArray(token, "normal");
        if (normal.Count != 3) throw new CoreException(CoreErrorCode.BadObject, "normal phải có đúng 3 phần tử", new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        long[] q = Numbers.NormalVector(new[] { Entities.RequireNumber(normal[0], "normal[0]"), Entities.RequireNumber(normal[1], "normal[1]"), Entities.RequireNumber(normal[2], "normal[2]") });
        if (q[0] == 0 && q[1] == 0 && q[2] == Numbers.Q9Scale) return null!;
        return new JArray(q[0], q[1], q[2]);
    }

    private static JObject LineGeom(JObject g)
    {
        return new JObject
        {
            ["start"] = Q6Point(g["start"], "geom.start"),
            ["end"] = Q6Point(g["end"], "geom.end"),
        };
    }

    private static JObject PointGeom(JObject g)
    {
        return new JObject
        {
            ["position"] = Q6Point(g["position"], "geom.position"),
        };
    }

    private static JObject CircleGeom(JObject g)
    {
        var geom = new JObject
        {
            ["center"] = Q6Point(g["center"], "geom.center"),
            ["radius"] = Numbers.Q6(Entities.RequireNumber(g["radius"], "geom.radius")),
        };
        var normal = BlobNormalField(g["normal"]);
        if (normal != null) geom["normal"] = normal;
        return geom;
    }

    private static JObject ArcGeom(JObject g)
    {
        var geom = new JObject
        {
            ["center"] = Q6Point(g["center"], "geom.center"),
            ["radius"] = Numbers.Q6(Entities.RequireNumber(g["radius"], "geom.radius")),
            ["startAngle"] = Numbers.Angle(Entities.RequireNumber(g["startAngle"], "geom.startAngle")),
            ["endAngle"] = Numbers.Angle(Entities.RequireNumber(g["endAngle"], "geom.endAngle")),
        };
        var normal = BlobNormalField(g["normal"]);
        if (normal != null) geom["normal"] = normal;
        return geom;
    }

    private static JObject EllipseGeom(JObject g)
    {
        var geom = new JObject
        {
            ["center"] = Q6Point(g["center"], "geom.center"),
            ["majorAxis"] = Q6Point(g["majorAxis"], "geom.majorAxis"),
            ["radiusRatio"] = Numbers.Q9(Entities.RequireNumber(g["radiusRatio"], "geom.radiusRatio")),
        };
        bool closed = false;
        if (g["closed"] != null)
        {
            if (g["closed"] is not JValue closedValue || closedValue.Type != JTokenType.Boolean)
                throw new CoreException(CoreErrorCode.BadObject, "geom.closed phải là boolean", new Dictionary<string, object?> { ["reason"] = "bad_schema" });
            closed = closedValue.Value<bool>();
        }
        double startParam = g["startParam"] != null ? Entities.RequireNumber(g["startParam"], "geom.startParam") : 0.0;
        double endParam = g["endParam"] != null ? Entities.RequireNumber(g["endParam"], "geom.endParam") : 0.0;
        if (!closed)
        {
            // Ellipse đầy đủ nếu end − start nằm trong 1e-9 của 2π (spec §6):
            // ghi closed:true, bỏ hai tham số.
            if (Math.Abs((endParam - startParam) - TwoPi) <= FullEllipseTolerance)
            {
                closed = true;
            }
            else
            {
                geom["startParam"] = Numbers.Angle(startParam);
                geom["endParam"] = Numbers.Angle(endParam);
            }
        }
        if (closed) geom["closed"] = true;
        var normal = BlobNormalField(g["normal"]);
        if (normal != null) geom["normal"] = normal;
        return geom;
    }

    private static JObject LwPolylineGeom(JObject g)
    {
        var source = Entities.RequireArray(g["vertices"], "geom.vertices");
        if (source.Count > Entities.MaxVertices)
            throw new CoreException(CoreErrorCode.EntityTooLarge, "số đỉnh quá giới hạn", new Dictionary<string, object?> { ["limit"] = Entities.MaxVertices, ["actual"] = source.Count });
        var vertices = new JArray();
        foreach (var v in source)
        {
            var va = Entities.RequireArray(v, "geom.vertices[]");
            if (va.Count != 5) throw new CoreException(CoreErrorCode.BadObject, "geom.vertices[] phải có đúng 5 phần tử", new Dictionary<string, object?> { ["reason"] = "bad_schema" });
            vertices.Add(new JArray(
                Numbers.Q6(Entities.RequireNumber(va[0], "geom.vertices[][0]")),
                Numbers.Q6(Entities.RequireNumber(va[1], "geom.vertices[][1]")),
                Numbers.Q9(Entities.RequireNumber(va[2], "geom.vertices[][2]")),
                Numbers.Q6(Entities.RequireNumber(va[3], "geom.vertices[][3]")),
                Numbers.Q6(Entities.RequireNumber(va[4], "geom.vertices[][4]"))));
        }
        var geom = new JObject { ["vertices"] = vertices };
        if (IsTrueLiteral(g["closed"], "geom.closed")) geom["closed"] = true;
        if (g["elevation"] != null)
        {
            long elevation = Numbers.Q6(Entities.RequireNumber(g["elevation"], "geom.elevation"));
            if (elevation != 0) geom["elevation"] = elevation;
        }
        var normal = BlobNormalField(g["normal"]);
        if (normal != null) geom["normal"] = normal;
        return geom;
    }

    private static JObject Polyline2dGeom(JObject g)
    {
        var source = Entities.RequireArray(g["vertices"], "geom.vertices");
        if (source.Count > Entities.MaxVertices)
            throw new CoreException(CoreErrorCode.EntityTooLarge, "số đỉnh quá giới hạn", new Dictionary<string, object?> { ["limit"] = Entities.MaxVertices, ["actual"] = source.Count });
        var vertices = new JArray();
        foreach (var v in source)
        {
            var va = Entities.RequireArray(v, "geom.vertices[]");
            if (va.Count != 3) throw new CoreException(CoreErrorCode.BadObject, "geom.vertices[] phải có đúng 3 phần tử", new Dictionary<string, object?> { ["reason"] = "bad_schema" });
            vertices.Add(new JArray(
                Numbers.Q6(Entities.RequireNumber(va[0], "geom.vertices[][0]")),
                Numbers.Q6(Entities.RequireNumber(va[1], "geom.vertices[][1]")),
                Numbers.Q9(Entities.RequireNumber(va[2], "geom.vertices[][2]"))));
        }
        var geom = new JObject { ["vertices"] = vertices };
        if (IsTrueLiteral(g["closed"], "geom.closed")) geom["closed"] = true;
        if (g["elevation"] != null)
        {
            long elevation = Numbers.Q6(Entities.RequireNumber(g["elevation"], "geom.elevation"));
            if (elevation != 0) geom["elevation"] = elevation;
        }
        var normal = BlobNormalField(g["normal"]);
        if (normal != null) geom["normal"] = normal;
        return geom;
    }

    private static JObject Polyline3dGeom(JObject g)
    {
        var source = Entities.RequireArray(g["vertices"], "geom.vertices");
        if (source.Count > Entities.MaxVertices)
            throw new CoreException(CoreErrorCode.EntityTooLarge, "số đỉnh quá giới hạn", new Dictionary<string, object?> { ["limit"] = Entities.MaxVertices, ["actual"] = source.Count });
        var vertices = new JArray();
        foreach (var v in source)
            vertices.Add(Q6Point(v, "geom.vertices[]"));
        var geom = new JObject { ["vertices"] = vertices };
        if (IsTrueLiteral(g["closed"], "geom.closed")) geom["closed"] = true;
        return geom;
    }

    private static bool IsTrueLiteral(JToken? token, string path)
    {
        if (token == null) return false;
        if (token is JValue v && v.Type == JTokenType.Boolean) return v.Value<bool>();
        throw new CoreException(CoreErrorCode.BadObject, path + " phải là boolean", new Dictionary<string, object?> { ["reason"] = "bad_schema" });
    }

    private static JObject TextGeom(JObject g)
    {
        var geom = new JObject
        {
            ["position"] = Q6Point(g["position"], "geom.position"),
            ["height"] = Numbers.Q6(Entities.RequireNumber(g["height"], "geom.height")),
            ["rotation"] = Numbers.Angle(Entities.RequireNumber(g["rotation"], "geom.rotation")),
            ["contents"] = Entities.RequireString(g["contents"], "geom.contents"),
            ["style"] = FoldedName(RequireStyle(g["style"])),
        };
        Entities.AssertWorkingTreeLimits(new JObject { ["geom"] = geom });

        bool aligned = IsNonZero(g["hAlign"], "geom.hAlign") || IsNonZero(g["vAlign"], "geom.vAlign");

        if (g["widthFactor"] != null)
        {
            long wf = Numbers.Q9(Entities.RequireNumber(g["widthFactor"], "geom.widthFactor"));
            if (wf != Numbers.Q9Scale) geom["widthFactor"] = wf;
        }
        if (g["oblique"] != null)
        {
            long oblique = Numbers.Q9(Entities.RequireNumber(g["oblique"], "geom.oblique"));
            if (oblique != 0) geom["oblique"] = oblique;
        }
        if (IsNonZero(g["hAlign"], "geom.hAlign")) geom["hAlign"] = ToIntegerToken(g["hAlign"]!);
        if (IsNonZero(g["vAlign"], "geom.vAlign")) geom["vAlign"] = ToIntegerToken(g["vAlign"]!);
        if (aligned)
        {
            if (g["alignPoint"] == null)
                throw new CoreException(CoreErrorCode.BadObject, "alignPoint bắt buộc khi hAlign hoặc vAlign khác 0", new Dictionary<string, object?> { ["reason"] = "bad_schema" });
            geom["alignPoint"] = Q6Point(g["alignPoint"], "geom.alignPoint");
        }
        if (IsTrueLiteral(g["mirrorX"], "geom.mirrorX")) geom["mirrorX"] = true;
        if (IsTrueLiteral(g["mirrorY"], "geom.mirrorY")) geom["mirrorY"] = true;
        var normal = BlobNormalField(g["normal"]);
        if (normal != null) geom["normal"] = normal;
        return geom;
    }

    private static string RequireStyle(JToken? token)
    {
        string style = Entities.RequireString(token, "geom.style");
        if (!Names.IsLinetypeName(style)) throw new CoreException(CoreErrorCode.BadObject, "style không hợp lệ", new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        return style;
    }

    private static bool IsNonZero(JToken? token, string path)
    {
        if (token == null) return false;
        return Entities.RequireNumber(token, path) != 0;
    }

    private static JToken ToIntegerToken(JToken token)
    {
        double d = Entities.RequireNumber(token, "geom");
        if (d == Math.Truncate(d) && Math.Abs(d) <= Numbers.MaxSafeInteger)
            return new JValue((long)d);
        return new JValue(d);
    }

    private static JObject MTextGeom(JObject g)
    {
        var geom = new JObject
        {
            ["location"] = Q6Point(g["location"], "geom.location"),
            ["height"] = Numbers.Q6(Entities.RequireNumber(g["height"], "geom.height")),
            ["rotation"] = Numbers.Angle(Entities.RequireNumber(g["rotation"], "geom.rotation")),
            ["contents"] = Entities.RequireString(g["contents"], "geom.contents"),
            ["style"] = FoldedName(RequireStyle(g["style"])),
        };
        Entities.AssertWorkingTreeLimits(new JObject { ["geom"] = geom });
        if (g["width"] != null)
        {
            long width = Numbers.Q6(Entities.RequireNumber(g["width"], "geom.width"));
            if (width != 0) geom["width"] = width;
        }
        if (g["attachment"] != null)
        {
            JToken attachment = ToIntegerToken(g["attachment"]!);
            double value = attachment.Type == JTokenType.Integer ? ((JValue)attachment).Value<long>() : ((JValue)attachment).Value<double>();
            if (value != 1) geom["attachment"] = attachment;
        }
        var normal = BlobNormalField(g["normal"]);
        if (normal != null) geom["normal"] = normal;
        return geom;
    }
}
