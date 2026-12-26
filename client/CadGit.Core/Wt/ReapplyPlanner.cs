using System;
using System.Collections.Generic;
using CadGit.Core.Repo;

namespace CadGit.Core.Wt;

/// <summary>Kế hoạch "Áp lại HEAD": việc sẽ làm và số thay đổi chưa commit sẽ mất.</summary>
public sealed class ReapplyPlan
{
    public string Head { get; }

    /// <summary>Entity chưa có `oid` nhưng trùng nội dung và layer với object của HEAD: (handle, oid) để gán lại.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Adopted { get; }

    public IReadOnlyList<WtOperation> Operations { get; }

    /// <summary>Số object và layer có thay đổi chưa commit mà việc áp sẽ ghi đè. Entity mới vẽ được giữ nên không tính.</summary>
    public int LostCount { get; }

    public ReapplyPlan(string head, IReadOnlyList<KeyValuePair<string, string>> adopted, IReadOnlyList<WtOperation> operations, int lostCount)
    {
        Head = head;
        Adopted = adopted;
        Operations = operations;
        LostCount = lostCount;
    }
}

/// <summary>
/// "Áp lại HEAD" khi điểm đồng bộ lệch (S14), dựng trên `ApplyPlanner`. Bản vẽ ở đây
/// thường vừa bị UNDO: `oid` ghi lúc commit cũng bị hoàn tác, nên phải nhận lại entity
/// theo nội dung trước khi tính, nếu không mỗi object đó bị vẽ thêm một bản.
/// </summary>
public static class ReapplyPlanner
{
    public static ReapplyPlan Build(LocalRepo repo, IWorkingTree wt, string head)
    {
        var target = repo.LoadSnapshot(head);
        // Layer của HEAD có thể vừa bị bỏ theo dõi (chưa commit): vẫn phải quét, nếu
        // không object của nó bị coi là thiếu và bị vẽ trùng.
        var keys = new HashSet<string>(repo.Config.TrackedLayers);
        keys.UnionWith(target.Layers.Keys);
        var layers = wt.ListLayers();
        var adopted = new List<KeyValuePair<string, string>>();
        var current = Adopt(wt.ListEntities(keys), target, adopted);
        var operations = ApplyPlanner.Plan(current, layers, target,
            hash => repo.Objects.Has(hash) ? repo.Objects.Get(hash).Body : null);
        var sync = wt.ReadSyncCommit();
        // Bản vẽ chưa đồng bộ lần nào thì gốc so sánh là rỗng; commit không còn trong
        // kho thì không biết gốc, mọi chỗ bị ghi đè đều tính là mất.
        var known = sync == null || repo.Objects.Has(sync);
        var origin = sync != null && known ? repo.LoadSnapshot(sync) : null;
        return new ReapplyPlan(head, adopted, operations, CountLost(operations, current, layers, origin, known));
    }

    /// <summary>Áp kế hoạch rồi ghi điểm đồng bộ. Kẻ gọi giữ khóa bản vẽ.</summary>
    public static void Apply(LocalRepo repo, IWorkingTree wt, ReapplyPlan plan)
    {
        if (plan.Adopted.Count > 0) wt.AssignOids(plan.Adopted);
        wt.ApplyOperations(plan.Operations);
        wt.WriteSyncCommit(plan.Head);
        repo.WriteSync(new SyncState { Commit = plan.Head });
    }

    private static List<WtEntity> Adopt(
        IReadOnlyList<WtEntity> entities, Snapshot target, List<KeyValuePair<string, string>> adopted)
    {
        var present = new HashSet<string>();
        foreach (var entity in entities)
        {
            if (entity.Oid != null) present.Add(entity.Oid);
        }
        var missing = new Dictionary<(string Layer, string Blob), Queue<string>>();
        foreach (var pair in target.Objects)
        {
            if (present.Contains(pair.Key)) continue;
            var content = (pair.Value.Layer, pair.Value.Blob);
            if (!missing.TryGetValue(content, out var queue))
            {
                queue = new Queue<string>();
                missing[content] = queue;
            }
            queue.Enqueue(pair.Key);
        }

        var result = new List<WtEntity>(entities.Count);
        foreach (var entity in entities)
        {
            string? blob = entity.Oid == null && missing.Count > 0 ? entity.BlobHash : null;
            if (blob == null || !missing.TryGetValue((entity.LayerKey, blob), out var queue) || queue.Count == 0)
            {
                result.Add(entity);
                continue;
            }
            var oid = queue.Dequeue();
            adopted.Add(new KeyValuePair<string, string>(entity.Handle, oid));
            result.Add(new WtEntity(entity.Handle, entity.LayerKey, oid, entity.Type, entity.Geom, entity.Props, false));
        }
        return result;
    }

    private static int CountLost(
        IReadOnlyList<WtOperation> operations, List<WtEntity> current,
        IReadOnlyDictionary<string, LayerInfo> layers, Snapshot? origin, bool known)
    {
        var byHandle = new Dictionary<string, WtEntity>();
        var present = new HashSet<string>();
        foreach (var entity in current)
        {
            byHandle[entity.Handle] = entity;
            if (entity.Oid != null) present.Add(entity.Oid);
        }
        // Đổi kiểu là một cặp xóa + tạo cùng `oid`: đếm theo object, không theo thao tác.
        var lost = new HashSet<string>();
        foreach (var op in operations)
        {
            switch (op.Kind)
            {
                case WtOperationKind.Update:
                case WtOperationKind.ChangeLayer:
                case WtOperationKind.Delete:
                    if (!known || op.Handle == null || !byHandle.TryGetValue(op.Handle, out var entity)
                        || !SameAsOrigin(entity, origin))
                        lost.Add("oid:" + op.Oid);
                    break;
                case WtOperationKind.Create:
                    // Có ở gốc mà không còn trong bản vẽ: người dùng đã xóa, nay bị vẽ lại.
                    if (origin != null && op.Oid != null && origin.Objects.ContainsKey(op.Oid)
                        && !present.Contains(op.Oid))
                        lost.Add("oid:" + op.Oid);
                    break;
                case WtOperationKind.UpdateLayerProps:
                    if (origin == null || !origin.Layers.TryGetValue(op.Key!, out var before)
                        || !Diff.SameLayerInfo(before, layers[op.Key!]))
                        lost.Add("layer:" + op.Key);
                    break;
            }
        }
        return lost.Count;
    }

    private static bool SameAsOrigin(WtEntity entity, Snapshot? origin)
    {
        if (origin == null || entity.Oid == null || !origin.Objects.TryGetValue(entity.Oid, out var before)) return false;
        return entity.LayerKey == before.Layer && entity.BlobHash == before.Blob;
    }
}
