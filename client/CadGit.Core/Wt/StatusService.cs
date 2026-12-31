using System;
using System.Collections.Generic;
using CadGit.Core.Repo;

namespace CadGit.Core.Wt;

/// <summary>Loại thay đổi trong working tree.</summary>
public static class StatusKind
{
    public const string New = "new";
    public const string Modified = "modified";
    public const string Moved = "moved";
    public const string Deleted = "deleted";
    public const string Unsupported = "unsupported";
    public const string LayerModified = "layer-modified";
    public const string Conflicted = "conflicted";
}

/// <summary>
/// Một mục thay đổi. `Id` là định danh chọn (`handle:{handle}` cho entity trong
/// bản vẽ, `oid:{oid}` cho mục đã xóa, `layer:{KEY}` cho layer).
/// </summary>
public sealed class StatusItem
{
    public string Id { get; }
    public string Kind { get; }
    public string? Oid { get; }
    public string? Handle { get; }

    /// <summary>Layer KEY hiện tại trong bản vẽ (null với mục đã xóa).</summary>
    public string? Layer { get; }

    public string? OldLayer { get; }

    /// <summary>Blob hiện tại trong bản vẽ (null với đã xóa/không hỗ trợ/layer).</summary>
    public string? Blob { get; }

    public string? OldBlob { get; }

    /// <summary>Thông tin layer cũ (null khi layer mới). Chỉ dùng cho layer-modified.</summary>
    public LayerInfo? OldLayerInfo { get; }

    /// <summary>Thông tin layer mới. Chỉ dùng cho layer-modified.</summary>
    public LayerInfo? NewLayerInfo { get; }

    /// <summary>Lý do entity không đưa vào kho được. Chỉ có ở mục unsupported do đọc/chuyển lỗi.</summary>
    public string? Reason { get; }

    public StatusItem(string id, string kind, string? oid, string? handle, string? layer, string? oldLayer, string? blob, string? oldBlob, LayerInfo? oldLayerInfo, LayerInfo? newLayerInfo, string? reason = null)
    {
        Id = id;
        Kind = kind;
        Oid = oid;
        Handle = handle;
        Layer = layer;
        OldLayer = oldLayer;
        Blob = blob;
        OldBlob = oldBlob;
        OldLayerInfo = oldLayerInfo;
        NewLayerInfo = newLayerInfo;
        Reason = reason;
    }
}

/// <summary>Kết quả `StatusService.Compute`: danh sách mục + cảnh báo (ví dụ COPY không rõ gốc).</summary>
public sealed class StatusResult
{
    public IReadOnlyList<StatusItem> Items { get; }
    public IReadOnlyList<string> Warnings { get; }

    public StatusResult(IReadOnlyList<StatusItem> items, IReadOnlyList<string> warnings)
    {
        Items = items;
        Warnings = warnings;
    }
}

/// <summary>Mục status ứng với các object đã chọn theo `oid`.</summary>
public sealed class ObjectSelection
{
    /// <summary>`StatusItem.Id` revert được.</summary>
    public IReadOnlyList<string> Ids { get; }

    /// <summary>Số object đã chọn mà bản vẽ không có thay đổi chưa commit.</summary>
    public int Unchanged { get; }

    /// <summary>Số object đã chọn đang không hỗ trợ hoặc xung đột (không revert được).</summary>
    public int Blocked { get; }

    private ObjectSelection(IReadOnlyList<string> ids, int unchanged, int blocked)
    {
        Ids = ids;
        Unchanged = unchanged;
        Blocked = blocked;
    }

    /// <summary>
    /// Danh sách thay đổi của một commit chỉ biết `oid`, còn mục status của object đang có
    /// trong bản vẽ có khóa `handle:`: ghép theo `oid`.
    /// </summary>
    public static ObjectSelection FromOids(StatusResult status, IEnumerable<string> oids)
    {
        var byOid = new Dictionary<string, StatusItem>();
        foreach (var item in status.Items)
        {
            if (item.Oid != null) byOid[item.Oid] = item;
        }
        var ids = new List<string>();
        int unchanged = 0, blocked = 0;
        foreach (var oid in new HashSet<string>(oids))
        {
            if (!byOid.TryGetValue(oid, out var item)) unchanged++;
            else if (item.Kind == StatusKind.Unsupported || item.Kind == StatusKind.Conflicted) blocked++;
            else ids.Add(item.Id);
        }
        return new ObjectSelection(ids, unchanged, blocked);
    }
}

/// <summary>So sánh working tree với cây của HEAD.</summary>
public static class StatusService
{
    /// <summary>
    /// Tính trạng thái. Ném `units_mismatch` khi đơn vị bản vẽ khác repo, ném
    /// `sync_mismatch` khi điểm đồng bộ lệch HEAD (kịch bản S14: commit sau đó
    /// sẽ bị từ chối vì không có trạng thái đáng tin).
    /// </summary>
    public static StatusResult Compute(LocalRepo repo, IWorkingTree wt) =>
        Compare(repo, wt, repo.Refs.ReadHead().Hash);

    /// <summary>
    /// Như `Compute` nhưng so bản vẽ với cây của commit `baseHash` thay cho HEAD (dùng cho
    /// CG_LOG so với commit đang chọn). Điểm đồng bộ vẫn phải khớp HEAD: bản vẽ lệch HEAD thì
    /// `oid` trong bản vẽ không đáng tin với commit nào.
    /// </summary>
    public static StatusResult Compare(LocalRepo repo, IWorkingTree wt, string? baseHash)
    {
        if (wt.Units != repo.Config.Units)
        {
            throw new CoreException(CoreErrorCode.UnitsMismatch,
                "đơn vị bản vẽ (" + wt.Units + ") khác kho bản vẽ (" + repo.Config.Units + ")",
                new Dictionary<string, object?> { ["working"] = wt.Units, ["repo"] = repo.Config.Units });
        }

        var headHash = repo.Refs.ReadHead().Hash;
        var sync = wt.ReadSyncCommit();
        if (sync != headHash)
        {
            throw new CoreException(CoreErrorCode.SyncMismatch,
                "điểm đồng bộ lệch HEAD: bản vẽ phản ánh " + (sync ?? "null") + ", HEAD là " + (headHash ?? "null"),
                new Dictionary<string, object?> { ["sync"] = sync, ["head"] = headHash });
        }

        var head = baseHash == null ? EmptySnapshot() : repo.LoadSnapshot(baseHash);
        var tracked = new HashSet<string>(repo.Config.TrackedLayers);
        var index = repo.ReadIndex();

        var items = new List<StatusItem>();
        var warnings = new List<string>();

        // ---- entity: nhóm theo oid để xử lý COPY.
        var entities = wt.ListEntities(tracked);
        var byOid = new Dictionary<string, List<WtEntity>>();
        var noOid = new List<WtEntity>();
        foreach (var entity in entities)
        {
            if (entity.Oid == null) noOid.Add(entity);
            else
            {
                if (!byOid.TryGetValue(entity.Oid, out var group))
                {
                    group = new List<WtEntity>();
                    byOid[entity.Oid] = group;
                }
                group.Add(entity);
            }
        }

        var observed = new HashSet<string>();
        Dictionary<long, string>? oidByHandle = null;
        foreach (var single in noOid)
        {
            // Entity đọc lỗi tới mức không ra cả `oid`: tra handle trong index,
            // để object của nó không bị coi là deleted khi còn trong bản vẽ.
            if (single.Unsupported && TryParseHandle(single.Handle, out var handle))
            {
                oidByHandle ??= OidByHandle(index);
                if (oidByHandle.TryGetValue(handle, out var known)
                    && head.Objects.ContainsKey(known) && !byOid.ContainsKey(known))
                {
                    observed.Add(known);
                    items.Add(UnsupportedItem(single, known, single.UnsupportedReason));
                    continue;
                }
            }
            items.Add(NewItem(single, null));
        }

        foreach (var pair in byOid)
        {
            var oid = pair.Key;
            var group = pair.Value;
            WtEntity winner;
            var losers = new List<WtEntity>();
            if (group.Count == 1)
            {
                winner = group[0];
            }
            else
            {
                winner = ResolveCopy(oid, group, index, warnings);
                foreach (var loser in group)
                {
                    if (!ReferenceEquals(loser, winner)) losers.Add(loser);
                }
            }
            observed.Add(oid);

            var winnerItem = WinnerItem(winner, oid, head);
            if (winnerItem != null) items.Add(winnerItem);
            foreach (var loser in losers)
                items.Add(NewItem(loser, null));
        }

        // ---- deleted: oid trong HEAD mà không còn thấy trên layer được theo dõi.
        // Object của HEAD nằm trên layer vừa CG_UNTRACK cũng là deleted:
        // entity vẫn ở lại bản vẽ nhưng commit sau bỏ nó khỏi kho bản vẽ. Chỉ
        // object có trong HEAD mới tính, nên layer chưa từng vào kho không sinh
        // deleted.
        var deleted = new List<string>();
        foreach (var pair in head.Objects)
        {
            if (!observed.Contains(pair.Key)) deleted.Add(pair.Key);
        }
        deleted.Sort(Names.CompareCodePoints);
        foreach (var oid in deleted)
        {
            var headObject = head.Objects[oid];
            items.Add(new StatusItem("oid:" + oid, StatusKind.Deleted, oid, null,
                null, headObject.Layer, null, headObject.Blob, null, null));
        }

        // ---- layer: layer mới hoặc đổi props (chỉ layer được theo dõi).
        var wtLayers = wt.ListLayers();
        var layerKeys = new List<string>();
        foreach (var key in wtLayers.Keys)
        {
            if (tracked.Contains(key)) layerKeys.Add(key);
        }
        layerKeys.Sort(Names.CompareCodePoints);
        foreach (var key in layerKeys)
        {
            var info = wtLayers[key];
            if (!head.Layers.TryGetValue(key, out var headInfo))
            {
                items.Add(new StatusItem("layer:" + key, StatusKind.LayerModified, null, null,
                    key, null, null, null, null, info));
            }
            else if (!Diff.SameLayerInfo(headInfo, info))
            {
                items.Add(new StatusItem("layer:" + key, StatusKind.LayerModified, null, null,
                    key, null, null, null, headInfo, info));
            }
        }

        AddUnsupportedWarnings(items, warnings);

        // ---- conflicted: oid trong conflicts.json lấn át mục thường.
        var conflicts = repo.ReadConflicts();
        var conflictedOids = new HashSet<string>();
        foreach (var conflict in conflicts)
        {
            if (conflict.Oid != null) conflictedOids.Add(conflict.Oid);
        }
        if (conflictedOids.Count > 0)
        {
            var kept = new List<StatusItem>();
            var handled = new HashSet<string>();
            foreach (var item in items)
            {
                if (item.Oid != null && conflictedOids.Contains(item.Oid) && item.Kind != StatusKind.Deleted)
                {
                    kept.Add(new StatusItem(item.Id, StatusKind.Conflicted, item.Oid, item.Handle,
                        item.Layer, item.OldLayer, item.Blob, item.OldBlob, null, null));
                    handled.Add(item.Oid);
                }
                else
                {
                    kept.Add(item);
                }
            }
            foreach (var oid in conflictedOids)
            {
                if (handled.Contains(oid)) continue;
                string? layer = null;
                string? blob = null;
                if (head.Objects.TryGetValue(oid, out var headObject))
                {
                    layer = headObject.Layer;
                    blob = headObject.Blob;
                }
                kept.Add(new StatusItem("oid:" + oid, StatusKind.Conflicted, oid, null,
                    layer, layer, blob, blob, null, null));
            }
            items = kept;
        }

        return new StatusResult(items, warnings);
    }

    /// <summary>
    /// Một cảnh báo cho mỗi lý do: một định nghĩa khối không ghi được có thể có hàng nghìn lần chèn.
    /// </summary>
    private static void AddUnsupportedWarnings(List<StatusItem> items, List<string> warnings)
    {
        var reasons = new List<string>();
        var groups = new Dictionary<string, (string? First, int Count)>();
        foreach (var item in items)
        {
            if (item.Kind != StatusKind.Unsupported || item.Reason == null) continue;
            if (groups.TryGetValue(item.Reason, out var group))
            {
                groups[item.Reason] = (group.First, group.Count + 1);
                continue;
            }
            groups[item.Reason] = (item.Handle, 1);
            reasons.Add(item.Reason);
        }
        foreach (var reason in reasons)
        {
            var (first, count) = groups[reason];
            var others = count == 1 ? "" : " (và " + (count - 1) + " mục khác)";
            warnings.Add("unsupported handle " + first + others + ": " + reason);
        }
    }

    private static StatusItem? WinnerItem(WtEntity winner, string oid, Snapshot head)
    {
        if (!head.Objects.TryGetValue(oid, out var headObject))
            return NewItem(winner, oid);
        var blob = BlobOf(winner, out var reason);
        if (blob == null)
            return UnsupportedItem(winner, oid, reason);
        if (blob != headObject.Blob)
        {
            // Đổi nội dung (kể cả đổi cả layer): "modified" (như Diff.classify).
            return new StatusItem("handle:" + winner.Handle, StatusKind.Modified, oid, winner.Handle,
                winner.LayerKey, headObject.Layer, blob, headObject.Blob, null, null);
        }
        if (winner.LayerKey != headObject.Layer)
        {
            return new StatusItem("handle:" + winner.Handle, StatusKind.Moved, oid, winner.Handle,
                winner.LayerKey, headObject.Layer, blob, headObject.Blob, null, null);
        }
        return null;
    }

    private static StatusItem NewItem(WtEntity entity, string? keepOid)
    {
        var blob = BlobOf(entity, out var reason);
        if (blob == null)
            return UnsupportedItem(entity, entity.Oid, reason);
        return new StatusItem("handle:" + entity.Handle, StatusKind.New, keepOid, entity.Handle,
            entity.LayerKey, null, blob, null, null, null);
    }

    private static StatusItem UnsupportedItem(WtEntity entity, string? oid, string? reason)
    {
        return new StatusItem("handle:" + entity.Handle, StatusKind.Unsupported, oid, entity.Handle,
            entity.LayerKey, null, null, null, null, null, reason);
    }

    /// <summary>Null khi entity không đưa vào kho được (kiểu chưa hỗ trợ, đọc lỗi, quá giới hạn).</summary>
    private static string? BlobOf(WtEntity entity, out string? reason)
    {
        if (entity.TryGetBlob(out _, out var hash, out var error))
        {
            reason = entity.UnsupportedReason;
            return hash;
        }
        reason = error ?? entity.UnsupportedReason;
        return null;
    }

    private static bool TryParseHandle(string text, out long handle)
    {
        return long.TryParse(text, System.Globalization.NumberStyles.AllowHexSpecifier,
            System.Globalization.CultureInfo.InvariantCulture, out handle);
    }

    private static Dictionary<long, string> OidByHandle(Dictionary<string, IndexEntry> index)
    {
        var result = new Dictionary<long, string>();
        foreach (var pair in index)
        {
            if (pair.Value.Handle != null) result[pair.Value.Handle.Value] = pair.Key;
        }
        return result;
    }

    /// <summary>Thứ tự handle theo giá trị số (hex); chuỗi không phải hex xếp sau, so byte.</summary>
    private static int CompareHandles(string a, string b)
    {
        var isA = TryParseHandle(a, out var numberA);
        var isB = TryParseHandle(b, out var numberB);
        if (isA && isB) return numberA.CompareTo(numberB);
        if (isA != isB) return isA ? -1 : 1;
        return Names.CompareCodePoints(a, b);
    }

    /// <summary>
    /// Chọn entity giữ `oid` khi COPY: entity có handle khớp `index`
    /// giữ; các entity còn lại là mới. Không xác định được thì giữ handle nhỏ
    /// nhất (so theo số) và ghi cảnh báo.
    /// </summary>
    private static WtEntity ResolveCopy(string oid, List<WtEntity> group, Dictionary<string, IndexEntry> index, List<string> warnings)
    {
        if (index.TryGetValue(oid, out var entry) && entry.Handle != null)
        {
            foreach (var entity in group)
            {
                if (TryParseHandle(entity.Handle, out var handle) && handle == entry.Handle.Value) return entity;
            }
        }
        var winner = group[0];
        foreach (var entity in group)
        {
            if (CompareHandles(entity.Handle, winner.Handle) < 0) winner = entity;
        }
        warnings.Add("COPY trùng oid " + oid + ": giữ handle " + winner.Handle);
        return winner;
    }

    private static Snapshot EmptySnapshot()
    {
        return new Snapshot(
            new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance),
            new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance));
    }
}
