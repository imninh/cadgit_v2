using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace CadGit.Core;

/// <summary>Thuộc tính của một layer (spec/format.md §4.3 và §7.2).</summary>
public sealed class LayerProps
{
    public string Color { get; }
    public string Linetype { get; }
    public string Lineweight { get; }

    /// <summary>Mô tả, tối đa 255 ký tự. null nghĩa là không có (không ghi vào cây).</summary>
    public string? Description { get; }

    public LayerProps(string color, string linetype, string lineweight, string? description)
    {
        Color = color;
        Linetype = linetype;
        Lineweight = lineweight;
        Description = description;
    }
}

/// <summary>Thông tin của một layer: tên hiển thị gốc và thuộc tính.</summary>
public sealed class LayerInfo
{
    public string Name { get; }
    public LayerProps Props { get; }

    public LayerInfo(string name, LayerProps props)
    {
        Name = name;
        Props = props;
    }
}

/// <summary>Vị trí của một object trong snapshot: KEY của layer chứa và mã băm blob.</summary>
public sealed class SnapshotObject
{
    public string Layer { get; }
    public string Blob { get; }

    public SnapshotObject(string layer, string blob)
    {
        Layer = layer;
        Blob = blob;
    }
}

/// <summary>Ảnh chụp của bản vẽ (spec/format.md §7.5).</summary>
public sealed class Snapshot
{
    public IReadOnlyDictionary<string, LayerInfo> Layers { get; }
    public IReadOnlyDictionary<string, SnapshotObject> Objects { get; }

    public Snapshot(
        IReadOnlyDictionary<string, LayerInfo> layers,
        IReadOnlyDictionary<string, SnapshotObject> objects)
    {
        Layers = layers;
        Objects = objects;
    }
}

/// <summary>So sánh chuỗi theo byte UTF-8 (dùng cho mọi thứ tự sắp xếp trong cây).</summary>
public sealed class Utf8StringComparer : IComparer<string>
{
    public static readonly Utf8StringComparer Instance = new Utf8StringComparer();

    public int Compare(string? x, string? y)
    {
        if (x is null && y is null) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        return Names.CompareCodePoints(x, y);
    }
}

/// <summary>
/// Kiểm tra snapshot và trả về dạng đã chuẩn hóa (spec/format.md §7.5).
///
/// Ngoài schema còn kiểm tra hai điều không thể biểu đạt bằng schema:
/// khoá của `layers` phải đúng bằng `layerKey(name)`, và mọi object phải nằm
/// trong một layer có trong snapshot. Sai thì `invalid_snapshot`.
/// </summary>
public static class SnapshotValidator
{
    public static Snapshot Validate(JToken? snapshot)
    {
        if (!(snapshot is JObject root))
            throw Invalid("snapshot phải là object");
        var layersToken = root["layers"];
        var objectsToken = root["objects"];
        if (!(layersToken is JObject layersObj))
            throw Invalid("snapshot.layers phải là object");
        if (!(objectsToken is JObject objectsObj))
            throw Invalid("snapshot.objects phải là object");

        var layers = new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance);
        foreach (var prop in layersObj.Properties())
        {
            var info = ReadLayerInfo(prop.Value, prop.Name);
            CheckLayerKey(prop.Name, info.Name);
            layers[prop.Name] = info;
        }

        var objects = new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance);
        foreach (var prop in objectsObj.Properties())
        {
            CheckOid(prop.Name);
            if (!(prop.Value is JObject entry))
                throw Invalid("object phải là object", prop.Name);
            var layer = RequireString(entry["layer"], "object.layer");
            var blob = RequireString(entry["blob"], "object.blob");
            CheckObjectState(prop.Name, layer, blob, layers);
            objects[prop.Name] = new SnapshotObject(layer, blob);
        }

        return new Snapshot(layers, objects);
    }

    /// <summary>
    /// Kiểm như `Validate` (cùng luật, cùng lỗi, cùng thứ tự) nhưng đọc thẳng `Snapshot`,
    /// không đổi qua JSON và không chép.
    /// </summary>
    public static void Check(Snapshot snapshot)
    {
        foreach (var entry in snapshot.Layers)
            CheckLayer(entry.Key, entry.Value);
        foreach (var entry in snapshot.Objects)
            CheckObject(entry.Key, entry.Value, snapshot.Layers);
    }

    /// <summary>Phần kiểm một layer của `Check`.</summary>
    internal static void CheckLayer(string key, LayerInfo info)
    {
        if (!Names.IsLayerName(info.Name))
            throw Invalid("tên layer không hợp lệ", key);
        CheckLayerProps(info.Props.Color, info.Props.Linetype, info.Props.Lineweight, key);
        CheckDescription(info.Props.Description, key);
        CheckLayerKey(key, info.Name);
    }

    /// <summary>Phần kiểm một object của `Check`.</summary>
    internal static void CheckObject(string oid, SnapshotObject state, IReadOnlyDictionary<string, LayerInfo> layers)
    {
        CheckOid(oid);
        CheckObjectState(oid, state.Layer, state.Blob, layers);
    }

    private static void CheckLayerKey(string key, string name)
    {
        var expected = Names.LayerKey(name);
        if (key == expected) return;
        throw new CoreException(
            CoreErrorCode.InvalidSnapshot,
            "khóa layer phải bằng layerKey(tên)",
            new Dictionary<string, object?> { ["key"] = key, ["expected"] = expected });
    }

    private static void CheckLayerProps(string color, string linetype, string lineweight, string key)
    {
        if (!Names.IsLayerColor(color))
            throw Invalid("màu của layer không hợp lệ", key);
        if (!Names.IsLayerLinetype(linetype))
            throw Invalid("linetype của layer không hợp lệ", key);
        if (!Names.IsLayerLineweight(lineweight))
            throw Invalid("lineweight của layer không hợp lệ", key);
    }

    private static void CheckDescription(string? description, string key)
    {
        if (description != null && description.Length > 255)
            throw Invalid("description quá 255 ký tự", key);
    }

    private static void CheckOid(string oid)
    {
        if (Names.OidPattern.IsMatch(oid)) return;
        throw new CoreException(
            CoreErrorCode.InvalidSnapshot,
            "oid không hợp lệ",
            new Dictionary<string, object?> { ["oid"] = oid });
    }

    private static void CheckObjectState(string oid, string layer, string blob, IReadOnlyDictionary<string, LayerInfo> layers)
    {
        if (!Names.HashPattern.IsMatch(blob))
            throw Invalid("mã băm blob không hợp lệ", oid);
        if (layers.ContainsKey(layer)) return;
        throw new CoreException(
            CoreErrorCode.InvalidSnapshot,
            "object nằm ở layer không tồn tại",
            new Dictionary<string, object?> { ["oid"] = oid, ["layer"] = layer });
    }

    private static LayerInfo ReadLayerInfo(JToken? token, string key)
    {
        if (!(token is JObject obj))
            throw Invalid("layer phải là object", key);
        var name = RequireString(obj["name"], "layer.name");
        if (!Names.IsLayerName(name))
            throw Invalid("tên layer không hợp lệ", key);
        if (!(obj["props"] is JObject propsObj))
            throw Invalid("layer.props phải là object", key);
        var color = RequireString(propsObj["color"], "layer.props.color");
        var linetype = RequireString(propsObj["linetype"], "layer.props.linetype");
        var lineweight = RequireString(propsObj["lineweight"], "layer.props.lineweight");
        CheckLayerProps(color, linetype, lineweight, key);
        string? description = null;
        var descriptionToken = propsObj["description"];
        if (descriptionToken != null)
        {
            description = RequireString(descriptionToken, "layer.props.description");
            CheckDescription(description, key);
        }
        return new LayerInfo(name, new LayerProps(color, linetype, lineweight, description));
    }

    private static string RequireString(JToken? token, string path)
    {
        if (token is JValue v && v.Type == JTokenType.String)
            return v.Value<string>()!;
        throw Invalid(path + " phải là chuỗi");
    }

    private static CoreException Invalid(string message, string? path = null)
    {
        var details = new Dictionary<string, object?>();
        if (path != null) details["path"] = path;
        return new CoreException(CoreErrorCode.InvalidSnapshot, message, details);
    }

    /// <summary>Chuyển snapshot đã kiểm thành JObject (để kiểm lại hoặc so sánh).</summary>
    public static JObject ToJObject(Snapshot snapshot)
    {
        var layers = new JObject();
        foreach (var entry in snapshot.Layers)
        {
            var props = new JObject
            {
                ["color"] = entry.Value.Props.Color,
                ["linetype"] = entry.Value.Props.Linetype,
                ["lineweight"] = entry.Value.Props.Lineweight,
            };
            if (entry.Value.Props.Description != null)
                props["description"] = entry.Value.Props.Description;
            layers[entry.Key] = new JObject
            {
                ["name"] = entry.Value.Name,
                ["props"] = props,
            };
        }
        var objects = new JObject();
        foreach (var entry in snapshot.Objects)
        {
            objects[entry.Key] = new JObject
            {
                ["layer"] = entry.Value.Layer,
                ["blob"] = entry.Value.Blob,
            };
        }
        return new JObject { ["layers"] = layers, ["objects"] = objects };
    }

    /// <summary>Thuộc tính layer khi ghi vào layer tree: bỏ `description` nếu rỗng.</summary>
    public static Dictionary<string, string> LayerPropsBody(LayerProps props)
    {
        var body = new Dictionary<string, string>
        {
            ["color"] = props.Color,
            ["linetype"] = props.Linetype,
            ["lineweight"] = props.Lineweight,
        };
        if (props.Description != null && props.Description.Length > 0)
            body["description"] = props.Description;
        return body;
    }
}
