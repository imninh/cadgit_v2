#nullable enable
using System.Collections.Generic;
using System.Linq;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;

namespace CadGit.Core.Tests.Wt;

/// <summary>
/// Bản vẽ giả trong bộ nhớ cho test P5-26, bắt chước `AcadWorkingTree`: mỗi lần đọc trả
/// `WtEntity` mới, sửa tại chỗ giữ vị trí, tạo mới thì nối cuối, đọc lại được theo handle.
/// Đếm số lần quét cả bản vẽ và số entity đã đọc.
/// </summary>
internal sealed class MemoryWorkingTree : IWorkingTree, IReadsBackEntities
{
    private readonly Dictionary<string, LayerInfo> _layers = new();
    private readonly List<WtEntity> _entities = new();
    private readonly List<string> _written = new();
    private string? _sync;
    private int _nextHandle = 0x100;

    public int Scans { get; set; }
    public int LayerScans { get; set; }
    public int EntitiesRead { get; set; }

    public string Units => "m";

    public void AddLayer(LayerInfo info) => _layers[Names.LayerKey(info.Name)] = info;

    public string Add(string layer, string? oid, double x2)
    {
        var handle = (_nextHandle++).ToString("X");
        _entities.Add(Line(handle, layer, oid, x2));
        return handle;
    }

    public void Edit(string handle, double x2)
    {
        var at = At(handle);
        _entities[at] = Line(handle, _entities[at].LayerKey, _entities[at].Oid, x2);
    }

    public WtEntity Get(string handle) => _entities[At(handle)];

    public static WtEntity Line(string handle, string layer, string? oid, double x2)
    {
        return new WtEntity(handle, layer, oid, "Line",
            new JObject { ["start"] = new JArray(1.0, 2.0, 0.0), ["end"] = new JArray(x2, 2.0, 0.0) },
            new JObject { ["color"] = "bylayer", ["linetype"] = "bylayer", ["lineweight"] = "bylayer" }, false);
    }

    public IReadOnlyDictionary<string, LayerInfo> ListLayers()
    {
        LayerScans++;
        return new Dictionary<string, LayerInfo>(_layers);
    }

    public IReadOnlyList<WtEntity> ListEntities(IReadOnlyCollection<string> trackedLayerKeys)
    {
        Scans++;
        var result = _entities.Where(e => trackedLayerKeys.Contains(e.LayerKey)).Select(Copy).ToList();
        EntitiesRead += result.Count;
        return result;
    }

    public IReadOnlyList<string> WrittenHandles => _written;

    public IReadOnlyList<WtEntity> ReadEntities(IReadOnlyCollection<string> handles)
    {
        var result = _entities.Where(e => handles.Contains(e.Handle)).Select(Copy).ToList();
        EntitiesRead += result.Count;
        return result;
    }

    public void AssignOid(string handle, string oid) => Replace(handle, oid, null);

    public void AssignOids(IReadOnlyList<KeyValuePair<string, string>> assignments)
    {
        foreach (var pair in assignments) AssignOid(pair.Key, pair.Value);
    }

    public void ApplyOperations(IReadOnlyList<WtOperation> ops)
    {
        _written.Clear();
        foreach (var op in ops)
        {
            switch (op.Kind)
            {
                case WtOperationKind.CreateLayer:
                case WtOperationKind.UpdateLayerProps:
                    _layers[op.Key!] = op.Info!;
                    break;
                case WtOperationKind.Create:
                    var created = (_nextHandle++).ToString("X");
                    _entities.Add(new WtEntity(created, op.Layer!, op.Oid, op.Type!, op.Geom, op.Props, false));
                    _written.Add(created);
                    break;
                case WtOperationKind.Update:
                    _entities[At(op.Handle!)] = new WtEntity(op.Handle!, op.Layer!, op.Oid, op.Type!, op.Geom, op.Props, false);
                    break;
                case WtOperationKind.ChangeLayer:
                    Replace(op.Handle!, op.Oid, op.Layer);
                    break;
                case WtOperationKind.Delete:
                    _entities.RemoveAll(e => op.Handle != null ? e.Handle == op.Handle : e.Oid == op.Oid);
                    break;
            }
        }
    }

    public string? ReadSyncCommit() => _sync;

    public void WriteSyncCommit(string? commit) => _sync = commit;

    private int At(string handle) => _entities.FindIndex(e => e.Handle == handle);

    private void Replace(string handle, string? oid, string? layer)
    {
        var e = Get(handle);
        _entities[At(handle)] = new WtEntity(handle, layer ?? e.LayerKey, oid, e.Type, e.Geom, e.Props, e.Unsupported);
    }

    private static WtEntity Copy(WtEntity e) =>
        new(e.Handle, e.LayerKey, e.Oid, e.Type, e.Geom, e.Props, e.Unsupported, e.UnsupportedReason);
}
