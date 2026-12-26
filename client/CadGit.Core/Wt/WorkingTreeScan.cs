using System;
using System.Collections.Generic;

namespace CadGit.Core.Wt;

/// <summary>
/// Phần thêm (không bắt buộc) của `IWorkingTree` cho nơi đọc cả bản vẽ thì đắt
/// (AutoCAD): đọc lại đúng những entity vừa ghi. Không có nó thì `WorkingTreeScan`
/// quét lại toàn bộ sau mỗi lần ghi.
/// </summary>
public interface IReadsBackEntities
{
    /// <summary>Handle của entity được tạo hoặc sửa trong lần `ApplyOperations` gần nhất.</summary>
    IReadOnlyList<string> WrittenHandles { get; }

    /// <summary>Đọc entity theo handle; bỏ qua entity đã xóa. Nội dung như `ListEntities` trả về.</summary>
    IReadOnlyList<WtEntity> ReadEntities(IReadOnlyCollection<string> handles);
}

/// <summary>
/// Ảnh chụp bản vẽ dùng chung trong MỘT lệnh: quét một lần, mã băm nằm
/// sẵn trong từng `WtEntity`, sau khi ghi chỉ đọc lại entity bị chạm. Chỉ đúng khi
/// không ai khác sửa bản vẽ giữa chừng, nên không giữ qua hộp thoại hay việc bất đồng bộ.
/// </summary>
public sealed class WorkingTreeScan : IWorkingTree
{
    private readonly IWorkingTree _inner;
    private readonly HashSet<string> _covered = new HashSet<string>();
    private List<WtEntity> _entities = new List<WtEntity>();
    private IReadOnlyDictionary<string, LayerInfo>? _layers;

    private WorkingTreeScan(IWorkingTree inner)
    {
        _inner = inner;
    }

    /// <summary>Bọc `wt`; đã là ảnh chụp thì dùng lại chính nó.</summary>
    public static WorkingTreeScan Of(IWorkingTree wt) => wt as WorkingTreeScan ?? new WorkingTreeScan(wt);

    public string Units => _inner.Units;

    public IReadOnlyDictionary<string, LayerInfo> ListLayers() => _layers ??= _inner.ListLayers();

    public IReadOnlyList<WtEntity> ListEntities(IReadOnlyCollection<string> trackedLayerKeys)
    {
        var wanted = new HashSet<string>(trackedLayerKeys);
        var missing = new List<string>();
        foreach (var key in wanted)
        {
            if (!_covered.Contains(key)) missing.Add(key);
        }
        if (missing.Count > 0)
        {
            _entities.AddRange(_inner.ListEntities(missing));
            _covered.UnionWith(missing);
        }
        var result = new List<WtEntity>(_entities.Count);
        foreach (var entity in _entities)
        {
            if (wanted.Contains(entity.LayerKey)) result.Add(entity);
        }
        return result;
    }

    public void AssignOid(string handle, string oid) =>
        AssignOids(new[] { new KeyValuePair<string, string>(handle, oid) });

    public void AssignOids(IReadOnlyList<KeyValuePair<string, string>> assignments)
    {
        var assigned = new Dictionary<string, string>();
        foreach (var pair in assignments) assigned[pair.Key] = pair.Value;
        Write(() => _inner.AssignOids(assignments), (reader, entities) =>
        {
            // Entity chưa có oid thì chỉ đổi mỗi oid. Bản COPY mang oid cũ có thể mất
            // theo cả tên linetype/style gốc lưu cạnh oid, nên phải đọc lại.
            var reread = new HashSet<string>();
            for (var i = 0; i < entities.Count; i++)
            {
                if (!assigned.TryGetValue(entities[i].Handle, out var oid)) continue;
                if (entities[i].Oid == null) entities[i] = entities[i].WithOid(oid);
                else reread.Add(entities[i].Handle);
            }
            Refresh(reader, entities, reread);
            return true;
        });
    }

    public void ApplyOperations(IReadOnlyList<WtOperation> ops)
    {
        _layers = null;
        Write(() => _inner.ApplyOperations(ops), (reader, entities) =>
        {
            var touched = new HashSet<string>(reader.WrittenHandles);
            foreach (var op in ops)
            {
                if (op.Handle != null) touched.Add(op.Handle);
                else if (op.Kind == WtOperationKind.Delete) return false; // không biết đã xóa entity nào
            }
            Refresh(reader, entities, touched);
            return true;
        });
    }

    public string? ReadSyncCommit() => _inner.ReadSyncCommit();

    public void WriteSyncCommit(string? commit) => _inner.WriteSyncCommit(commit);

    /// <summary>
    /// Ghi rồi cập nhật ảnh chụp. Ghi lỗi, cập nhật lỗi hoặc bản vẽ không đọc lại
    /// được từng entity thì ảnh chụp bị bỏ, lần đọc sau quét lại từ đầu.
    /// </summary>
    private void Write(Action write, Func<IReadsBackEntities, List<WtEntity>, bool> update)
    {
        var entities = _entities;
        var covered = new HashSet<string>(_covered);
        _entities = new List<WtEntity>();
        _covered.Clear();
        write();
        if (covered.Count == 0 || !(_inner is IReadsBackEntities reader) || !update(reader, entities)) return;
        _entities = entities.FindAll(entity => covered.Contains(entity.LayerKey));
        _covered.UnionWith(covered);
    }

    private static void Refresh(IReadsBackEntities reader, List<WtEntity> entities, HashSet<string> handles)
    {
        if (handles.Count == 0) return;
        var fresh = new Dictionary<string, WtEntity>();
        var order = new List<string>();
        foreach (var entity in reader.ReadEntities(handles))
        {
            fresh[entity.Handle] = entity;
            order.Add(entity.Handle);
        }
        var kept = new HashSet<string>();
        var result = new List<WtEntity>(entities.Count + order.Count);
        foreach (var entity in entities)
        {
            if (!handles.Contains(entity.Handle)) result.Add(entity);
            else if (fresh.TryGetValue(entity.Handle, out var now) && kept.Add(entity.Handle)) result.Add(now);
        }
        foreach (var handle in order)
        {
            if (kept.Add(handle)) result.Add(fresh[handle]);
        }
        entities.Clear();
        entities.AddRange(result);
    }
}
