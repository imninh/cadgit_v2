using System.Collections.Generic;
using CadGit.Core.Repo;

namespace CadGit.Core.Wt;

/// <summary>Theo dõi layer: thêm layer vào `trackedLayers`.</summary>
public static class AddService
{
    /// <summary>
    /// Thêm một layer vào danh sách theo dõi (nhận tên gốc hoặc KEY, so không
    /// phân biệt hoa thường như AutoCAD). Layer phải tồn tại trong bản vẽ.
    /// </summary>
    public static void AddLayer(LocalRepo repo, IWorkingTree wt, string layerNameOrKey)
    {
        AddLayers(repo, wt, new[] { layerNameOrKey });
    }

    /// <summary>
    /// Như `AddLayer` cho nhiều layer: đọc danh sách layer và ghi cấu hình một lần.
    /// Một layer không tồn tại thì không thêm layer nào.
    /// </summary>
    public static void AddLayers(LocalRepo repo, IWorkingTree wt, IEnumerable<string> layerNamesOrKeys)
    {
        var layers = wt.ListLayers();
        var added = new List<string>();
        foreach (var layer in layerNamesOrKeys)
        {
            var key = FindLayer(layers, layer);
            if (!repo.Config.TrackedLayers.Contains(key) && !added.Contains(key)) added.Add(key);
        }
        if (added.Count == 0) return;
        repo.Config.TrackedLayers.AddRange(added);
        repo.SaveConfig();
    }

    private static string FindLayer(IReadOnlyDictionary<string, LayerInfo> layers, string layerNameOrKey)
    {
        var wanted = Names.LayerKey(layerNameOrKey);
        string? found = null;
        foreach (var key in layers.Keys)
        {
            if (key == wanted)
            {
                found = key;
                break;
            }
        }
        if (found == null)
        {
            throw TreeErrors.InvalidSnapshot("layer không tồn tại trong bản vẽ: " + layerNameOrKey,
                new Dictionary<string, object?> { ["layer"] = layerNameOrKey });
        }
        return found;
    }
}
