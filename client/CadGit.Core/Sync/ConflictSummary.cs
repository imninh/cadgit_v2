using System.Collections.Generic;
using CadGit.Core.Repo;
using Newtonsoft.Json.Linq;

namespace CadGit.Core.Sync;

/// <summary>
/// Một chỗ khác nhau giữa bản của mình và bản của họ. `Ours`/`Theirs` null khi giá trị không viết gọn
/// được (hình dạng) hoặc không có (mô tả layer).
/// </summary>
public sealed class ConflictDifference
{
    /// <summary>`object` (một bên xóa), `type`, `layer`, `geom`, hoặc tên thuộc tính (`color`, `name`…).</summary>
    public string Part { get; }
    public string? Ours { get; }
    public string? Theirs { get; }

    public ConflictDifference(string part, string? ours, string? theirs)
    {
        Part = part;
        Ours = ours;
        Theirs = theirs;
    }
}

/// <summary>Mô tả một xung đột để người dùng chọn cách giải mà không cần mở bản vẽ.</summary>
public sealed class ConflictSummary
{
    /// <summary>Khóa dùng để chọn: `oid`, hoặc `layer:KEY`.</summary>
    public string Key { get; }
    public string Kind { get; }
    public string? Oid { get; }

    /// <summary>Layer của bản mình (của bản họ khi mình đã xóa object).</summary>
    public string? Layer { get; }

    /// <summary>Kiểu entity; null với xung đột thuộc tính layer.</summary>
    public string? EntityType { get; }

    public IReadOnlyList<ConflictDifference> Differences { get; }

    private ConflictSummary(Conflict conflict, string? layer, string? entityType, List<ConflictDifference> differences)
    {
        Key = MergeSession.KeyOf(conflict);
        Kind = conflict.Kind;
        Oid = conflict.Oid;
        Layer = layer;
        EntityType = entityType;
        Differences = differences;
    }

    public static ConflictSummary Of(LocalRepo repo, Conflict conflict)
    {
        var differences = new List<ConflictDifference>();
        void Compare(string part, string? ours, string? theirs)
        {
            if (ours != theirs) differences.Add(new ConflictDifference(part, ours, theirs));
        }

        if (conflict.Kind == ConflictKind.LayerProps)
        {
            var ourInfo = conflict.Ours as LayerInfo;
            var theirInfo = conflict.Theirs as LayerInfo;
            Compare("name", ourInfo?.Name, theirInfo?.Name);
            Compare("color", ourInfo?.Props.Color, theirInfo?.Props.Color);
            Compare("linetype", ourInfo?.Props.Linetype, theirInfo?.Props.Linetype);
            Compare("lineweight", ourInfo?.Props.Lineweight, theirInfo?.Props.Lineweight);
            Compare("description", ourInfo?.Props.Description, theirInfo?.Props.Description);
            return new ConflictSummary(conflict, conflict.Layer, null, differences);
        }

        var ours = conflict.Ours as ObjectState;
        var theirs = conflict.Theirs as ObjectState;
        var ourBlob = ours == null ? null : ReadBlob(repo, ours.Blob);
        var theirBlob = theirs == null ? null : ReadBlob(repo, theirs.Blob);
        if (ourBlob == null || theirBlob == null)
        {
            Compare("object", ourBlob == null ? "deleted" : "edited", theirBlob == null ? "deleted" : "edited");
        }
        else
        {
            Compare("type", (string?)ourBlob["type"], (string?)theirBlob["type"]);
            Compare("layer", ours!.Layer, theirs!.Layer);
            if (CanonicalJson.Canonicalize(ourBlob["geom"]!) != CanonicalJson.Canonicalize(theirBlob["geom"]!))
                differences.Add(new ConflictDifference("geom", null, null));
            foreach (var name in new[] { "color", "linetype", "lineweight" })
                Compare(name, (string?)ourBlob["props"]![name], (string?)theirBlob["props"]![name]);
        }
        return new ConflictSummary(conflict, (ours ?? theirs)?.Layer, (string?)(ourBlob ?? theirBlob)?["type"], differences);
    }

    private static JObject ReadBlob(LocalRepo repo, string hash) =>
        Entities.RequireObject(CanonicalJson.ParseCanonical(repo.Objects.Get(hash).Body), "blob");
}
