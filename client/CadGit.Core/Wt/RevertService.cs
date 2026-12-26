using System;
using System.Collections.Generic;
using CadGit.Core.Repo;

namespace CadGit.Core.Wt;

/// <summary>
/// Đưa các mục được chọn về trạng thái của HEAD: trả về danh sách thao tác
/// (kẻ gọi áp bằng `IWorkingTree.ApplyOperations`).
///
/// Quy tắc: mục `new` được chọn → xóa entity; các mục còn lại → lọc thao tác
/// của `ApplyPlanner` về đích HEAD. Mục `unsupported`/`conflicted` được chọn
/// thì từ chối (không tự đoán ý người dùng).
/// </summary>
public static class RevertService
{
    public static IReadOnlyList<WtOperation> Revert(
        LocalRepo repo,
        IWorkingTree wt,
        IReadOnlyList<StatusItem> items,
        IReadOnlyCollection<string> selectedIds)
    {
        var selected = new HashSet<string>(selectedIds);
        var byId = new Dictionary<string, StatusItem>();
        foreach (var item in items)
            byId[item.Id] = item;
        foreach (var id in selected)
        {
            if (!byId.ContainsKey(id))
                throw TreeErrors.InvalidSnapshot("mục được chọn không tồn tại: " + id);
        }

        // Chỉ tính thao tác cho mục được chọn, không cho cả bản vẽ.
        var oids = new HashSet<string>();
        var layerKeys = new HashSet<string>();
        foreach (var item in items)
        {
            if (!selected.Contains(item.Id)) continue;
            if (item.Kind == StatusKind.LayerModified) layerKeys.Add(item.Layer!);
            else if (item.Kind != StatusKind.New && item.Oid != null) oids.Add(item.Oid);
        }

        var plan = PlanFor(repo, wt, oids, layerKeys);
        var ops = new List<WtOperation>();
        foreach (var item in items)
        {
            if (!selected.Contains(item.Id)) continue;
            switch (item.Kind)
            {
                case StatusKind.New:
                    ops.Add(WtOperation.Delete(item.Handle, null));
                    break;
                case StatusKind.Modified:
                case StatusKind.Moved:
                case StatusKind.Deleted:
                    if (plan.TryGetValue("oid:" + item.Oid, out var entityOps)) ops.AddRange(entityOps);
                    break;
                case StatusKind.LayerModified:
                    if (plan.TryGetValue("layer:" + item.Layer, out var layerOps)) ops.AddRange(layerOps);
                    break;
                default:
                    throw TreeErrors.InvalidSnapshot("không thể revert mục " + item.Kind + ": " + item.Id);
            }
        }

        return ops;
    }

    /// <summary>Thao tác đưa các object và layer này về HEAD, theo khóa `oid:…` hoặc `layer:…`.</summary>
    private static Dictionary<string, List<WtOperation>> PlanFor(
        LocalRepo repo, IWorkingTree wt, HashSet<string> oids, HashSet<string> layerKeys)
    {
        var plan = new Dictionary<string, List<WtOperation>>();
        if (oids.Count == 0 && layerKeys.Count == 0) return plan;

        var headHash = repo.Refs.ReadHead().Hash;
        var head = headHash == null ? EmptyHead() : repo.LoadSnapshot(headHash);
        var layers = new Dictionary<string, LayerInfo>();
        foreach (var key in layerKeys)
        {
            if (head.Layers.TryGetValue(key, out var info)) layers[key] = info;
        }
        var objects = new Dictionary<string, SnapshotObject>();
        foreach (var oid in oids)
        {
            if (head.Objects.TryGetValue(oid, out var state)) objects[oid] = state;
        }
        var current = new List<WtEntity>();
        foreach (var entity in wt.ListEntities(repo.Config.TrackedLayers))
        {
            if (entity.Oid != null && oids.Contains(entity.Oid)) current.Add(entity);
        }

        foreach (var op in ApplyPlanner.Plan(current, wt.ListLayers(), new Snapshot(layers, objects),
            hash => repo.Objects.Has(hash) ? repo.Objects.Get(hash).Body : null))
        {
            var key = op.Key != null ? "layer:" + op.Key : "oid:" + op.Oid;
            if (!plan.TryGetValue(key, out var group))
            {
                group = new List<WtOperation>();
                plan[key] = group;
            }
            group.Add(op);
        }
        return plan;
    }

    private static Snapshot EmptyHead()
    {
        return new Snapshot(
            new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance),
            new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance));
    }
}
