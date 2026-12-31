using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace CadGit.Core.Wt;

/// <summary>
/// Tính danh sách thao tác để đưa working tree về một snapshot đích:
/// tạo/sửa tại chỗ (giữ handle), xóa, đổi layer.
/// Đổi kiểu entity thì xóa rồi tạo lại (gắn lại đúng `oid`).
///
/// Hàm thuần: không đụng bản vẽ. Kẻ gọi áp bằng `IWorkingTree.ApplyOperations`.
/// Entity không `oid` trong bản vẽ hiện tại được giữ nguyên (không xóa):
/// đó là thay đổi chưa commit, chỉ xóa khi revert tường minh.
/// </summary>
public static class ApplyPlanner
{
    /// <param name="current">Entity hiện tại trong bản vẽ.</param>
    /// <param name="currentLayers">Layer hiện tại trong bản vẽ, theo KEY.</param>
    /// <param name="target">Snapshot đích.</param>
    /// <param name="blobLoader">Nạp thân blob theo hash (null khi thiếu).</param>
    public static IReadOnlyList<WtOperation> Plan(
        IReadOnlyList<WtEntity> current,
        IReadOnlyDictionary<string, LayerInfo> currentLayers,
        Snapshot target,
        Func<string, string?> blobLoader)
    {
        var ops = new List<WtOperation>();

        // ---- layer trước: tạo mới, cập nhật props.
        var layerKeys = new List<string>(target.Layers.Keys);
        layerKeys.Sort(Names.CompareCodePoints);
        foreach (var key in layerKeys)
        {
            var info = target.Layers[key];
            if (!currentLayers.TryGetValue(key, out var currentInfo))
            {
                ops.Add(WtOperation.CreateLayer(key, info));
            }
            else if (!Diff.SameLayerInfo(currentInfo, info))
            {
                ops.Add(WtOperation.UpdateLayerProps(key, info));
            }
        }

        var byOid = new Dictionary<string, WtEntity>();
        foreach (var entity in current)
        {
            if (entity.Oid != null && !byOid.ContainsKey(entity.Oid))
                byOid[entity.Oid] = entity;
        }

        var deletes = new List<WtOperation>();
        var creates = new List<WtOperation>();
        var moves = new List<WtOperation>();
        var updates = new List<WtOperation>();

        var oids = new List<string>(target.Objects.Keys);
        oids.Sort(Names.CompareCodePoints);
        foreach (var oid in oids)
        {
            var state = target.Objects[oid];
            byOid.TryGetValue(oid, out var entity);
            // So mã băm trước: chỉ object phải tạo hoặc sửa mới đọc thân blob.
            if (entity != null && entity.BlobHash == state.Blob)
            {
                if (entity.LayerKey != state.Layer)
                    moves.Add(WtOperation.ChangeLayer(entity.Handle, oid, state.Layer));
                continue;
            }
            var body = blobLoader(state.Blob);
            if (body == null)
                throw TreeErrors.MissingObject(state.Blob);
            // Kiểu lạ hay blob hỏng dừng ở đây, trước khi bản vẽ bị chạm.
            var payload = EntityConverter.FromBlob(body);
            var type = (string)payload["type"]!;

            if (entity == null)
            {
                creates.Add(Write(null, oid, state.Layer, payload, body));
            }
            else if (entity.Unsupported || entity.Type != type)
            {
                // Đổi kiểu (hoặc trước đây không đọc được): xóa rồi tạo lại.
                deletes.Add(WtOperation.Delete(entity.Handle, oid));
                creates.Add(Write(null, oid, state.Layer, payload, body));
            }
            else
            {
                updates.Add(Write(entity.Handle, oid, state.Layer, payload, body));
            }
        }

        var targetOids = new HashSet<string>(target.Objects.Keys);
        foreach (var entity in current)
        {
            if (entity.Oid != null && !targetOids.Contains(entity.Oid))
                deletes.Add(WtOperation.Delete(entity.Handle, entity.Oid));
        }

        ops.AddRange(deletes);
        ops.AddRange(creates);
        ops.AddRange(moves);
        ops.AddRange(updates);
        return ops;
    }

    /// <summary>
    /// Tạo (`handle` null) hoặc sửa tại chỗ. Cây JSON của một khối nặng gấp nhiều lần thân
    /// blob nên thao tác chỉ giữ thân và dựng lại `geom` lúc áp; `props` phải chép riêng vì
    /// một JToken con giữ sống cả cây cha.
    /// </summary>
    private static WtOperation Write(string? handle, string oid, string layer, JObject payload, string body)
    {
        var type = (string)payload["type"]!;
        var props = (JObject)payload["props"]!;
        if (type == Entities.BlockReference)
        {
            var build = GeomOf(body);
            props = (JObject)props.DeepClone();
            return handle == null
                ? WtOperation.Create(oid, layer, type, build, props)
                : WtOperation.Update(handle, oid, layer, type, build, props);
        }
        var geom = payload["geom"]!;
        return handle == null
            ? WtOperation.Create(oid, layer, type, geom, props)
            : WtOperation.Update(handle, oid, layer, type, geom, props);
    }

    // Hàm riêng: viết lambda ngay trong `Write` thì nó giữ luôn mọi biến bị bắt ở đó.
    private static Func<JToken> GeomOf(string body) => () => EntityConverter.FromBlob(body)["geom"]!;
}
