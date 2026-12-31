using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CadGit.Core;
using CadGit.Core.Wt;
using netDxf;
using netDxf.Entities;
using netDxf.Header;
using netDxf.Tables;
using Newtonsoft.Json.Linq;

namespace CadGit.Dxf;

/// <summary>
/// Bản cài `IWorkingTree` bằng file DXF thật (không cần AutoCAD), dùng netDxf
/// 2023.11.10. "Handle" là handle DXF; `oid` trong XData ứng dụng
/// `CADGIT`; điểm đồng bộ trong XData `CADGIT` của layer `0`.
///
/// Mọi lần ghi đều qua rào `lossy_write`: ghi ra file tạm, đếm thô từng loại
/// trong `ENTITIES`/`BLOCKS`/`OBJECTS` của file gốc và file tạm; loại nào giảm
/// mà không phải do thao tác xóa có chủ đích thì hủy ghi, giữ nguyên file gốc.
/// </summary>
public sealed class DxfWorkingTree : IWorkingTree, IReadsBackEntities, IDisposable
{
    private readonly string _path;
    private readonly List<string> _written = new List<string>();
    private readonly DxfBlocks _blocks;
    private DxfDocument _doc;

    private DxfWorkingTree(string path, DxfDocument doc, DxfBlocks blocks)
    {
        _path = path;
        _doc = doc;
        _blocks = blocks;
    }

    /// <summary>Không giữ handle file (đọc/ghi xong là xong); có để dùng với `using`.</summary>
    public void Dispose()
    {
    }

    /// <summary>Tạo file DXF mới (AutoCAD 2007, `$INSUNITS` theo units).</summary>
    public static DxfWorkingTree Create(string path, string units)
    {
        var doc = new DxfDocument(DxfVersion.AutoCad2007);
        doc.DrawingVariables.InsUnits = DxfConvert.UnitsFromSpec(units);
        SavePlain(doc, path);
        return new DxfWorkingTree(path, doc, DxfBlocks.ForNew(doc));
    }

    /// <summary>Mở file DXF có sẵn (kiểm tra nghiêm ngặt).</summary>
    public static DxfWorkingTree Open(string path)
    {
        DxfDocument? doc;
        try
        {
            doc = DxfDocument.Load(path);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException)
        {
            throw new CoreException(CoreErrorCode.BadObject, "không đọc được file DXF: " + ex.Message,
                new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        }
        if (doc == null)
            throw new CoreException(CoreErrorCode.BadObject, "file DXF không đọc được",
                new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        var tree = new DxfWorkingTree(path, doc, DxfBlocks.ForFile(doc, path));
        // Kiểm tra sớm để lỗi lộ ngay khi mở, giống JsonWorkingTree.Validate.
        tree.ListLayers();
        return tree;
    }

    public string Units => DxfConvert.UnitsToSpec(_doc.DrawingVariables.InsUnits);

    public IReadOnlyDictionary<string, LayerInfo> ListLayers()
    {
        var layers = new JObject();
        var seen = new HashSet<string>();
        foreach (var layer in _doc.Layers)
        {
            string key = Names.LayerKey(layer.Name);
            if (!seen.Add(key))
                throw new CoreException(CoreErrorCode.BadObject, "layer key trung nhau: " + key,
                    new Dictionary<string, object?> { ["reason"] = "bad_schema" });
            layers[key] = new JObject
            {
                ["name"] = layer.Name,
                ["props"] = new JObject
                {
                    ["color"] = LayerColorToSpec(layer),
                    ["linetype"] = LayerLinetypeToSpec(layer),
                    ["lineweight"] = DxfConvert.LineweightToSpec(layer.Lineweight),
                },
            };
            if (!string.IsNullOrEmpty(layer.Description))
                ((JObject)layers[key]!["props"]!)["description"] = layer.Description;
        }
        // Tái dùng kiểm tra snapshot (KEY, tên, props) như JsonWorkingTree.
        var snapshot = SnapshotValidator.Validate(new JObject
        {
            ["layers"] = layers,
            ["objects"] = new JObject(),
        });
        return snapshot.Layers;
    }

    public IReadOnlyList<WtEntity> ListEntities(IReadOnlyCollection<string> trackedLayerKeys)
    {
        var tracked = new HashSet<string>(trackedLayerKeys);
        var result = new List<WtEntity>();
        foreach (var entity in _doc.Entities.All)
        {
            if (!InModelSpace(entity)) continue;
            string key = Names.LayerKey(entity.Layer.Name);
            if (!tracked.Contains(key)) continue;
            result.Add(DxfConvert.ToWtEntity(entity, key, _blocks));
        }
        return result;
    }

    /// <summary>Chỉ làm việc trên không gian mẫu (model space), giống plugin.</summary>
    private static bool InModelSpace(EntityObject entity) =>
        entity.Owner != null && entity.Owner.Name == "*Model_Space";

    public IReadOnlyList<string> WrittenHandles => _written;

    public IReadOnlyList<WtEntity> ReadEntities(IReadOnlyCollection<string> handles)
    {
        var result = new List<WtEntity>();
        foreach (var handle in handles)
        {
            if (_doc.GetObjectByHandle(handle) is EntityObject entity && InModelSpace(entity))
                result.Add(DxfConvert.ToWtEntity(entity, Names.LayerKey(entity.Layer.Name), _blocks));
        }
        return result;
    }

    /// <summary>Đọc đơn vị (`$INSUNITS`) của file DXF ngoài mà không ghi gì vào đó.</summary>
    public static string ReadUnits(string path)
    {
        DxfDocument? doc;
        try
        {
            doc = DxfDocument.Load(path);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException)
        {
            throw new CoreException(CoreErrorCode.BadObject, "không đọc được file DXF ngoài: " + ex.Message,
                new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        }
        if (doc == null)
            throw new CoreException(CoreErrorCode.BadObject, "file DXF ngoài không đọc được",
                new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        return DxfConvert.UnitsToSpec(doc.DrawingVariables.InsUnits);
    }

    public void AssignOid(string handle, string oid)
    {
        AssignOids(new[] { new KeyValuePair<string, string>(handle, oid) });
    }

    /// <summary>
    /// Gán nhiều `oid` một lần rồi ghi file một lần: commit đầu tiên
    /// của bản vẽ lớn không còn ghi lại cả file cho từng object.
    /// </summary>
    public void AssignOids(IReadOnlyList<KeyValuePair<string, string>> assignments)
    {
        foreach (var pair in assignments)
        {
            if (!Names.OidPattern.IsMatch(pair.Value))
                throw new CoreException(CoreErrorCode.BadObject, "oid không hợp lệ",
                    new Dictionary<string, object?> { ["reason"] = "bad_schema" });
            var entity = FindByHandle(pair.Key);
            if (entity == null)
                throw new CoreException(CoreErrorCode.InvalidSnapshot, "không tìm thấy entity có handle: " + pair.Key);
            DxfConvert.WriteOid(_doc, entity.XData, pair.Value);
        }
        SaveGuarded(new Dictionary<(string Section, string Type), int>());
    }

    /// <summary>
    /// Nhập DXF ngoài: đọc file nguồn (không bao giờ ghi vào đó), chép
    /// object thuộc kiểu được hỗ trợ ở model space sang bản vẽ này.
    ///
    /// - `--layers A,B`: chỉ chép các layer đó (so theo KEY, không phân biệt
    ///   hoa ASCII); để trống thì chép mọi layer có object chép được.
    /// - INSERT hỗ trợ được chép thành một `BlockReference`; layer của từng
    ///   phần khối cũng được tạo, với thuộc tính của nguồn, nhưng không tính là
    ///   layer đã chép vì không có object nào nằm trên đó.
    /// - `--explode-blocks`: tách INSERT thành hình học con (giữ layer của
    ///   INSERT khi object con ở layer `0`). MINSERT và INSERT tỉ lệ 0 thì bỏ qua và đếm
    ///   (netDxf chỉ tách ra một bản, tỉ lệ 1).
    /// - XData `oid` cũ của nguồn không chép theo: commit đầu sẽ cấp oid mới.
    /// - Bản vẽ đích phải mới tạo (chưa có object và chưa có layer riêng):
    ///   từ chối khi đã có nội dung.
    /// </summary>
    public DxfImportResult ImportFrom(string sourcePath, DxfImportOptions options)
    {
        if (_doc.Entities.All.Any() || HasCustomLayers())
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "bản vẽ đích đã có dữ liệu, chỉ nhập vào bản vẽ mới");
        DxfDocument source;
        try
        {
            source = DxfDocument.Load(sourcePath);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException)
        {
            throw new CoreException(CoreErrorCode.BadObject, "không đọc được file DXF ngoài: " + ex.Message,
                new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        }
        if (source == null)
            throw new CoreException(CoreErrorCode.BadObject, "file DXF ngoài không đọc được",
                new Dictionary<string, object?> { ["reason"] = "bad_schema" });

        var layerFilter = options.Layers == null
            ? null
            : new HashSet<string>(options.Layers.Select(Names.LayerKey));
        var copiedLayers = new SortedSet<string>(StringComparer.Ordinal);
        var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var sourceBlocks = DxfBlocks.ForFile(source, sourcePath);
        int copied = 0;
        foreach (var entity in source.Entities.All)
        {
            if (entity.Owner == null || entity.Owner.Name != "*Model_Space") continue;
            copied += ImportEntity(entity, sourceBlocks, options.ExplodeBlocks, layerFilter, copiedLayers, skipped, 0);
        }
        SaveGuarded(new Dictionary<(string Section, string Type), int>());
        return new DxfImportResult(copied, copiedLayers.ToList(), skipped);
    }

    private int ImportEntity(
        EntityObject entity,
        DxfBlocks sourceBlocks,
        bool explodeBlocks,
        HashSet<string>? layerFilter,
        SortedSet<string> copiedLayers,
        SortedDictionary<string, int> skipped,
        int depth,
        Insert? origin = null)
    {
        if (explodeBlocks && entity is Insert insert)
        {
            // Bản nổ ra từ khối không còn handle: tra MINSERT, tỉ lệ 0 theo INSERT gốc trong tệp.
            var inFile = origin ?? insert;
            string? lost = sourceBlocks.IsGrid(inFile) ? DxfSections.GridInsert
                : sourceBlocks.HasZeroScale(inFile) ? "INSERT" : null;
            if (lost != null)
            {
                if (layerFilter == null || layerFilter.Contains(Names.LayerKey(inFile.Layer.Name))
                    || inFile.Block.Entities.Any(part => layerFilter.Contains(Names.LayerKey(part.Layer.Name))))
                    Skip(skipped, lost);
                return 0;
            }
            // `Explode` giữ thứ tự định nghĩa, mỗi INSERT lồng ra đúng một INSERT.
            var nested = new Queue<Insert>(inFile.Block.Entities.OfType<Insert>());
            int total = 0;
            foreach (var child in insert.Explode())
                total += ImportExploded(child, insert, child is Insert ? nested.Dequeue() : null,
                    sourceBlocks, explodeBlocks, layerFilter, copiedLayers, skipped, depth);
            return total;
        }
        string key = Names.LayerKey(entity.Layer.Name);
        if (layerFilter != null && !layerFilter.Contains(key)) return 0;
        var wire = DxfConvert.ToWtEntity(entity, key, sourceBlocks);
        if (wire.Unsupported || !(wire.Geom is JObject geom) || wire.Type == null || !(wire.Props is JObject props))
        {
            Skip(skipped, DxfTypeName(entity));
            return 0;
        }
        var layer = EnsureLayer(entity.Layer);
        if (entity is Insert reference)
        {
            foreach (var part in reference.Block.Entities) EnsureLayer(part.Layer);
        }
        var created = NewEntity(layer, wire.Type, geom, props);
        _doc.Entities.Add(created);
        copiedLayers.Add(key);
        return 1;
    }

    private int ImportExploded(
        EntityObject child,
        Insert parent,
        Insert? origin,
        DxfBlocks sourceBlocks,
        bool explodeBlocks,
        HashSet<string>? layerFilter,
        SortedSet<string> copiedLayers,
        SortedDictionary<string, int> skipped,
        int depth)
    {
        if (depth >= 8) { Skip(skipped, "INSERT"); return 0; }
        if (child is Insert)
            return ImportEntity(child, sourceBlocks, explodeBlocks, layerFilter, copiedLayers, skipped, depth + 1, origin);
        string childKey = string.Equals(child.Layer.Name, "0", StringComparison.OrdinalIgnoreCase)
            ? Names.LayerKey(parent.Layer.Name)
            : Names.LayerKey(child.Layer.Name);
        if (layerFilter != null && !layerFilter.Contains(childKey)) return 0;
        var wire = DxfConvert.ToWtEntity(child, childKey, sourceBlocks);
        if (wire.Unsupported || !(wire.Geom is JObject childGeom) || wire.Type == null || !(wire.Props is JObject childProps))
        {
            Skip(skipped, DxfTypeName(child));
            return 0;
        }
        var parentSourceLayer = string.Equals(child.Layer.Name, "0", StringComparison.OrdinalIgnoreCase)
            ? parent.Layer
            : child.Layer;
        var layer = EnsureLayer(parentSourceLayer);
        var created = DxfConvert.CreateEntity(_doc, layer, wire.Type, childGeom, childProps);
        _doc.Entities.Add(created);
        copiedLayers.Add(childKey);
        return 1;
    }

    private static void Skip(SortedDictionary<string, int> skipped, string type)
    {
        skipped[type] = skipped.TryGetValue(type, out var n) ? n + 1 : 1;
    }

    private bool HasCustomLayers()
    {
        foreach (var layer in _doc.Layers)
        {
            if (!string.Equals(layer.Name, "0", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(layer.Name, "Defpoints", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private EntityObject NewEntity(Layer layer, string type, JObject geom, JObject props)
    {
        if (type != Entities.BlockReference) return DxfConvert.CreateEntity(_doc, layer, type, geom, props);
        var insert = _blocks.Create(geom);
        insert.Layer = layer;
        DxfConvert.ApplyProps(_doc, insert, props);
        return insert;
    }

    private Layer EnsureLayer(netDxf.Tables.Layer sourceLayer)
    {
        var found = FindLayer(sourceLayer.Name);
        if (found != null) return found;
        var layer = new netDxf.Tables.Layer(sourceLayer.Name)
        {
            Color = DxfConvert.ColorFromSpec(DxfConvert.ColorToSpec(sourceLayer.Color)),
            Description = sourceLayer.Description ?? string.Empty,
        };
        _doc.Layers.Add(layer);
        layer.Linetype = DxfConvert.LinetypeFromSpec(_doc, DxfConvert.LinetypeToSpec(sourceLayer.Linetype), false);
        layer.Lineweight = DxfConvert.LineweightFromSpec(DxfConvert.LineweightToSpec(sourceLayer.Lineweight), false);
        return layer;
    }

    public void ApplyOperations(IReadOnlyList<WtOperation> ops)
    {
        var allowed = new Dictionary<(string Section, string Type), int>();
        _written.Clear();
        foreach (var op in ops)
        {
            switch (op.Kind)
            {
                case WtOperationKind.CreateLayer:
                    ApplyCreateLayer(op);
                    break;
                case WtOperationKind.UpdateLayerProps:
                    ApplyUpdateLayerProps(op);
                    break;
                case WtOperationKind.Create:
                    ApplyCreate(op);
                    break;
                case WtOperationKind.Update:
                    ApplyUpdate(op, allowed);
                    break;
                case WtOperationKind.ChangeLayer:
                    ApplyChangeLayer(op);
                    break;
                case WtOperationKind.Delete:
                    ApplyDelete(op, allowed);
                    break;
                default:
                    throw new CoreException(CoreErrorCode.BadObject, "thao tac la: " + op.Kind,
                        new Dictionary<string, object?> { ["reason"] = "bad_schema" });
            }
        }
        SaveGuarded(allowed);
    }

    public string? ReadSyncCommit()
    {
        var zero = FindLayer("0");
        if (zero == null) return null;
        return DxfConvert.ReadSyncCommit(zero);
    }

    public void WriteSyncCommit(string? commit)
    {
        var zero = FindLayer("0");
        if (zero == null)
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "bản vẽ thiếu layer 0");
        DxfConvert.WriteSyncCommit(_doc, zero, commit);
        SaveGuarded(new Dictionary<(string Section, string Type), int>());
    }

    // ---------------------------------------------------------------- lớp

    private Layer? FindLayer(string name)
    {
        foreach (var layer in _doc.Layers)
        {
            if (string.Equals(layer.Name, name, StringComparison.OrdinalIgnoreCase)) return layer;
        }
        return null;
    }

    private static string LayerColorToSpec(Layer layer)
    {
        var value = DxfConvert.ColorToSpec(layer.Color);
        if (!Names.IsLayerColor(value))
            throw new CoreException(CoreErrorCode.BadObject, "màu layer không hợp lệ: " + value,
                new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        return value;
    }

    private static string LayerLinetypeToSpec(Layer layer)
    {
        var value = DxfConvert.LinetypeToSpec(layer.Linetype);
        if (!Names.IsLayerLinetype(value))
            throw new CoreException(CoreErrorCode.BadObject, "linetype layer không hợp lệ: " + value,
                new Dictionary<string, object?> { ["reason"] = "bad_schema" });
        return value;
    }

    private LayerInfo LayerToInfo(Layer layer)
    {
        return new LayerInfo(layer.Name, new LayerProps(
            LayerColorToSpec(layer),
            LayerLinetypeToSpec(layer),
            DxfConvert.LineweightToSpec(layer.Lineweight),
            string.IsNullOrEmpty(layer.Description) ? null : layer.Description));
    }

    private void ApplyCreateLayer(WtOperation op)
    {
        if (FindLayer(op.Info!.Name) != null)
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "layer đã tồn tại: " + op.Key);
        var layer = new Layer(op.Info!.Name)
        {
            Color = DxfConvert.ColorFromSpec(op.Info!.Props.Color),
            Description = op.Info!.Props.Description ?? string.Empty,
        };
        _doc.Layers.Add(layer);
        layer.Linetype = DxfConvert.LinetypeFromSpec(_doc, op.Info!.Props.Linetype, false);
        layer.Lineweight = DxfConvert.LineweightFromSpec(op.Info!.Props.Lineweight, false);
    }

    private void ApplyUpdateLayerProps(WtOperation op)
    {
        var layer = FindLayer(op.Info!.Name);
        if (layer == null)
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "layer không tồn tại: " + op.Key);
        Rename(layer, op.Info!.Name);
        layer.Color = DxfConvert.ColorFromSpec(op.Info!.Props.Color);
        layer.Linetype = DxfConvert.LinetypeFromSpec(_doc, op.Info!.Props.Linetype, false);
        layer.Lineweight = DxfConvert.LineweightFromSpec(op.Info!.Props.Lineweight, false);
        layer.Description = op.Info!.Props.Description ?? string.Empty;
    }

    /// <summary>
    /// Đổi chữ hoa/thường của tên layer: layer của phần khối được tạo theo KEY, tên thật tới sau
    /// khi chính layer đó được theo dõi. netDxf lặng lẽ bỏ qua tên chỉ khác chữ hoa/thường nên
    /// phải đi qua một tên tạm. Layer `0` không đổi tên được.
    /// </summary>
    private void Rename(Layer layer, string name)
    {
        if (layer.IsReserved || string.Equals(layer.Name, name, StringComparison.Ordinal)) return;
        layer.Name = "cadgit-" + Guid.NewGuid().ToString("N");
        layer.Name = name;
    }

    // ---------------------------------------------------------------- entity

    private EntityObject? FindByHandle(string handle)
    {
        var found = _doc.GetObjectByHandle(handle);
        if (found is EntityObject entity) return entity;
        foreach (var candidate in _doc.Entities.All)
        {
            if (candidate.Handle == handle) return candidate;
        }
        return null;
    }

    private Layer RequireLayer(string name)
    {
        var layer = FindLayer(name);
        if (layer == null)
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "layer không tồn tại trong bản vẽ: " + name);
        return layer;
    }

    private void ApplyCreate(WtOperation op)
    {
        var layer = RequireLayer(op.Layer!);
        var entity = NewEntity(layer, op.Type!, (JObject)op.Geom!, op.Props!);
        _doc.Entities.Add(entity);
        _written.Add(entity.Handle);
        if (op.Oid != null)
            DxfConvert.WriteOid(_doc, entity.XData, op.Oid);
    }

    private void ApplyUpdate(WtOperation op, Dictionary<(string Section, string Type), int> allowed)
    {
        var entity = FindByHandle(op.Handle!);
        if (entity == null)
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "không tìm thấy entity có handle: " + op.Handle);
        int vertices = VertexRecords(entity);
        if (entity is Insert insert && op.Type == Entities.BlockReference)
        {
            entity = _blocks.Update(insert, (JObject)op.Geom!);
            DxfConvert.ApplyProps(_doc, entity, op.Props!);
        }
        else
        {
            DxfConvert.UpdateEntity(_doc, entity, op.Type!, (JObject)op.Geom!, op.Props!);
        }
        // Một thao tác sửa có thể kèm đổi layer (WtOperation.Layer là layer đích).
        entity.Layer = RequireLayer(op.Layer!);
        Allow(allowed, "VERTEX", vertices - VertexRecords(entity));
        _written.Add(entity.Handle);
        if (op.Oid != null)
            DxfConvert.WriteOid(_doc, entity.XData, op.Oid);
    }

    private void ApplyChangeLayer(WtOperation op)
    {
        var entity = FindByHandle(op.Handle!);
        if (entity == null)
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "không tìm thấy entity có handle: " + op.Handle);
        entity.Layer = RequireLayer(op.Layer!);
        _written.Add(entity.Handle);
    }

    private void ApplyDelete(WtOperation op, Dictionary<(string Section, string Type), int> allowed)
    {
        EntityObject? entity = null;
        if (op.Handle != null) entity = FindByHandle(op.Handle);
        if (entity == null && op.Oid != null)
        {
            foreach (var candidate in _doc.Entities.All)
            {
                if (DxfConvert.ReadOid(candidate.XData) == op.Oid) { entity = candidate; break; }
            }
        }
        if (entity == null)
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "không tìm thấy entity để xóa");
        string dxfType = DxfTypeName(entity);
        int vertices = VertexRecords(entity);
        if (entity is Insert insert)
        {
            if (_blocks.IsGrid(insert)) Allow(allowed, DxfSections.GridInsert, 1);
            if (_blocks.HasZeroScale(insert)) Allow(allowed, DxfSections.ZeroScaleInsert, 1);
            Allow(allowed, "ATTRIB", insert.Attributes.Count);
            if (insert.Attributes.Count > 0) Allow(allowed, "SEQEND", 1);
        }
        // netDxf từ chối xóa entity còn nằm trong nhóm.
        foreach (var group in _doc.Groups.Where(group => group.Entities.Contains(entity)).ToList())
            group.Entities.Remove(entity);
        string handle = entity.Handle;
        if (!_doc.Entities.Remove(entity))
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "không xóa được entity có handle: " + handle);
        Allow(allowed, dxfType, 1);
        Allow(allowed, "VERTEX", vertices);
        if (vertices > 0) Allow(allowed, "SEQEND", 1);
    }

    /// <summary>Cho phép loại `dxfType` giảm thêm `count` bản ghi ở ENTITIES và ở BLOCKS (*Model_Space).</summary>
    private static void Allow(Dictionary<(string Section, string Type), int> allowed, string dxfType, int count)
    {
        if (count <= 0) return;
        foreach (var section in new[] { "ENTITIES", "BLOCKS" })
        {
            var key = (section, dxfType);
            allowed[key] = allowed.TryGetValue(key, out var before) ? before + count : count;
        }
    }

    /// <summary>Số bản ghi VERTEX riêng của entity: polyline 3D ghi mỗi đỉnh một bản ghi, kèm một SEQEND.</summary>
    private static int VertexRecords(EntityObject entity) => entity is Polyline3D polyline ? polyline.Vertexes.Count : 0;

    /// <summary>Tên loại DXF đúng như netDxf ghi ra file (để đối chiếu bộ đếm lossy).</summary>
    internal static string DxfTypeName(EntityObject entity) => entity switch
    {
        Polyline2D => "LWPOLYLINE",
        Polyline3D => "POLYLINE",
        _ => entity.Type.ToString().ToUpperInvariant(),
    };

    // ---------------------------------------------------------------- ghi an toàn

    private static void SavePlain(DxfDocument doc, string path)
    {
        if (!doc.Save(path))
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "không ghi được file DXF: " + path);
    }

    /// <summary>
    /// Ghi ra file tạm, đếm thô từng loại trong ENTITIES/BLOCKS/OBJECTS của file
    /// gốc và file tạm; loại nào giảm quá số lượng xóa có chủ đích thì hủy ghi,
    /// giữ nguyên file gốc, ném `lossy_write`. Xong mới thay file gốc (nguyên tử).
    /// </summary>
    private void SaveGuarded(Dictionary<(string Section, string Type), int> allowedDecrease)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (string.IsNullOrEmpty(directory)) directory = ".";
        string temp = Path.Combine(directory, Path.GetFileName(_path) + ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            SavePlain(_doc, temp);
            if (File.Exists(_path))
            {
                var before = DxfSections.CountFile(_path);
                var after = DxfSections.CountFile(temp);
                var lost = new SortedDictionary<string, SortedDictionary<string, long>>(StringComparer.Ordinal);
                foreach (var pair in before)
                {
                    after.TryGetValue(pair.Key, out var have);
                    allowedDecrease.TryGetValue(pair.Key, out var allow);
                    if (have < pair.Value - allow)
                    {
                        if (!lost.TryGetValue(pair.Key.Section, out var inner))
                        {
                            inner = new SortedDictionary<string, long>(StringComparer.Ordinal);
                            lost[pair.Key.Section] = inner;
                        }
                        inner[pair.Key.Type] = pair.Value - have;
                    }
                }
                if (lost.Count > 0)
                {
                    var details = new Dictionary<string, object?>();
                    var parts = new List<string>();
                    foreach (var section in lost)
                    {
                        foreach (var type in section.Value)
                        {
                            details[section.Key + "/" + type.Key] = (long)type.Value;
                            parts.Add(section.Key + "/" + type.Key + " mat " + type.Value);
                        }
                    }
                    throw new CoreException(CoreErrorCode.LossyWrite,
                        "ghi DXF se lam mat du lieu: " + string.Join(", ", parts), details);
                }
            }
            File.Replace(temp, _path, null);
            temp = string.Empty;
        }
        finally
        {
            if (temp.Length > 0)
            {
                try { File.Delete(temp); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
        }
    }
}

/// <summary>
/// Đếm thô từng loại entity/object trong text DXF, độc lập với netDxf:
/// trong các section ENTITIES, BLOCKS, OBJECTS, mỗi cặp dòng `0` + tên là một
/// occurrence của loại đó. Dùng để phát hiện ghi mất dữ liệu.
/// </summary>
internal static class DxfSections
{
    private static readonly HashSet<string> TrackedSections = new HashSet<string>(StringComparer.Ordinal)
    {
        "ENTITIES", "BLOCKS", "OBJECTS",
    };

    /// <summary>
    /// Đếm theo luồng: đọc cả tệp 300 MB thành chuỗi rồi cắt dòng thì tốn hơn 2 GB.
    /// </summary>
    public static Dictionary<(string Section, string Type), long> CountFile(string path)
    {
        using var reader = new StreamReader(path);
        return CountTypes(reader);
    }

    /// <summary>
    /// Loại riêng cho INSERT chèn theo lưới, đếm thêm ngoài `INSERT`: netDxf bỏ số hàng, cột khi
    /// ghi, nên rào phải thấy nó mất chứ không coi là vẫn còn đủ INSERT.
    /// </summary>
    public const string GridInsert = "MINSERT";

    /// <summary>Như `GridInsert`, cho INSERT có tỉ lệ 0: netDxf nạp 0 thành 1 rồi ghi 1.</summary>
    public const string ZeroScaleInsert = "INSERT_SCALE_0";

    /// <summary>Nhóm 41, 42, 43 (tỉ lệ) mà netDxf coi là 0.</summary>
    public static bool IsZeroScaleCode(string code, string value)
        => (code == "41" || code == "42" || code == "43")
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) && Math.Abs(scale) <= 1e-12;

    /// <summary>Nhóm 70 (số cột) hay 71 (số hàng) lớn hơn 1 của một INSERT.</summary>
    public static bool IsGridCode(string code, string value)
        => (code == "70" || code == "71")
            && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) && count > 1;

    public static Dictionary<(string Section, string Type), long> CountTypes(TextReader reader)
    {
        var counts = new Dictionary<(string Section, string Type), long>();
        bool grid = false, zeroScale = false;
        foreach (var (section, record, code, value) in Records(reader))
        {
            if (code == "0")
            {
                grid = zeroScale = false;
                Count(counts, (section, value));
            }
            else if (!grid && record == "INSERT" && IsGridCode(code, value))
            {
                grid = true;
                Count(counts, (section, GridInsert));
            }
            else if (!zeroScale && record == "INSERT" && IsZeroScaleCode(code, value))
            {
                zeroScale = true;
                Count(counts, (section, ZeroScaleInsert));
            }
        }
        return counts;
    }

    private static void Count(Dictionary<(string Section, string Type), long> counts, (string Section, string Type) key)
        => counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;

    /// <summary>
    /// Mọi cặp nhóm của ba section theo dõi, kèm loại bản ghi đang đứng. Cặp mở bản ghi có
    /// `Code` là `0` và `Value` là loại đó.
    /// </summary>
    public static IEnumerable<(string Section, string Record, string Code, string Value)> Records(TextReader reader)
    {
        string? section = null;
        string record = string.Empty;
        bool expectSectionName = false;
        string? pending = null;
        foreach (var rawLine in Lines(reader))
        {
            string value = rawLine.Trim();
            if (pending == null)
            {
                pending = value;
                continue;
            }
            string code = pending;
            pending = null;
            if (code == "0" && value == "SECTION")
            {
                expectSectionName = true;
                continue;
            }
            if (code == "0" && value == "ENDSEC")
            {
                section = null;
                expectSectionName = false;
                continue;
            }
            if (expectSectionName)
            {
                expectSectionName = false;
                section = code == "2" && TrackedSections.Contains(value) ? value : null;
                record = string.Empty;
                continue;
            }
            if (section == null) continue;
            if (code == "0") record = value;
            yield return (section, record, code, value);
        }
    }

    /// <summary>
    /// Cắt dòng đúng ở `\n`. Không dùng `ReadLine`: nó cắt cả ở `\r` đứng một mình, làm lệch
    /// các cặp mã và giá trị.
    /// </summary>
    private static IEnumerable<string> Lines(TextReader reader)
    {
        var buffer = new char[64 * 1024];
        var line = new System.Text.StringBuilder();
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            int start = 0;
            for (int i = 0; i < read; i++)
            {
                if (buffer[i] != '\n') continue;
                line.Append(buffer, start, i - start);
                yield return line.ToString();
                line.Clear();
                start = i + 1;
            }
            line.Append(buffer, start, read - start);
        }
        yield return line.ToString();
    }
}
