using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Sync;

/// <summary>
/// lời từ chối switch liệt kê đủ object chặn; object của layer vừa
/// bỏ theo dõi là deleted (plan §4); pull layer mới không bị coi là deleted.
/// Dữ liệu là fixture tự dựng (Line trên layer A, B).
/// </summary>
public class SwitchUntrackTests : IDisposable
{
    private const string Oid1 = "3f2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private const string Oid2 = "bf2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private static readonly CommitAuthor Author = new CommitAuthor(1, "a");

    private readonly string _workDir;

    public SwitchUntrackTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "cadgit sync", "bỏ theo dõi " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_workDir)) Directory.Delete(_workDir, true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class Side
    {
        public LocalRepo Repo;
        public JsonWorkingTree Wt;
        public string Path;
        public Side(LocalRepo repo, JsonWorkingTree wt, string path) { Repo = repo; Wt = wt; Path = path; }
        public void Reload() { Wt = JsonWorkingTree.Open(Path); }
    }

    private static JObject Layers(params string[] names)
    {
        var layers = new JObject();
        foreach (var name in names)
        {
            layers[name] = new JObject
            {
                ["name"] = name,
                ["props"] = new JObject { ["color"] = "aci:7", ["linetype"] = "continuous", ["lineweight"] = "default" },
            };
        }
        return layers;
    }

    private static JObject Line(string handle, string layer, string? oid, double x2)
    {
        var entry = new JObject
        {
            ["handle"] = handle,
            ["layer"] = layer,
            ["type"] = "Line",
            ["geom"] = new JObject { ["start"] = new JArray(1.0, 2.0, 0.0), ["end"] = new JArray(x2, 2.0, 0.0) },
            ["props"] = new JObject { ["color"] = "bylayer", ["linetype"] = "bylayer", ["lineweight"] = "bylayer" },
        };
        if (oid != null) entry["xdata"] = new JObject { ["oid"] = oid };
        return entry;
    }

    private static void Write(Side side, JObject layers, params JObject[] entities)
    {
        var doc = new JObject
        {
            ["format"] = JsonWorkingTree.FormatTag,
            ["units"] = "m",
            ["syncCommit"] = side.Wt.ReadSyncCommit() == null ? JValue.CreateNull() : new JValue(side.Wt.ReadSyncCommit()),
            ["layers"] = layers,
            ["entities"] = new JArray(entities),
        };
        File.WriteAllText(side.Path, doc.ToString(Formatting.None) + "\n");
        side.Reload();
    }

    private Side NewSide(string name, params string[] tracked)
    {
        var repo = LocalRepo.Init(Path.Combine(_workDir, name + ".cadgit"), new RepoConfig
        {
            Remote = new RemoteConfig { Url = "http://fake", Owner = "a", Repo = "r" },
            TrackedLayers = new List<string>(tracked),
            Units = "m",
            AutoSave = true,
            Format = 1,
        });
        var path = Path.Combine(_workDir, name + ".json");
        var wt = JsonWorkingTree.Create(path, "m");
        return new Side(repo, wt, path);
    }

    private static string OidOf(int i) => i.ToString("x8") + "-7b1e-4d2a-9c55-0a1b2c3d4e5f";

    private static Task<string> CommitAll(CadGit.Core.Sync.SyncService service, Side side, string message) =>
        service.CommitAsync(side.Repo, side.Wt, null, message, Author);

    /// <summary>
    /// Dựng hai nhánh: main có <paramref name="count"/> Line ở x2 = 5, nhánh
    /// "phu" sửa tất cả thành x2 = 50; rồi về main và sửa tất cả thành x2 = 70
    /// mà chưa commit (mọi object đều chặn switch sang "phu").
    /// </summary>
    private async Task<(Side Side, CadGit.Core.Sync.SyncService Service, List<string> Oids)> DirtyAgainstBranch(int count)
    {
        var service = new CadGit.Core.Sync.SyncService(new FakeCadGitClient(), NullSyncUi.Instance);
        var a = NewSide("a", "A");
        var oids = Enumerable.Range(1, count).Select(OidOf).ToList();
        JObject[] Lines(double x2) => oids.Select((oid, i) => Line((0x100 + i).ToString("X"), "A", oid, x2 + i)).ToArray();

        Write(a, Layers("A"), Lines(5.0));
        await CommitAll(service, a, "goc");
        await service.BranchAsync(a.Repo, "phu");
        await service.SwitchAsync(a.Repo, a.Wt, "phu");
        Write(a, Layers("A"), Lines(50.0));
        await CommitAll(service, a, "sua tren phu");
        await service.SwitchAsync(a.Repo, a.Wt, "main");
        a.Reload();
        Write(a, Layers("A"), Lines(70.0));
        return (a, service, oids);
    }

    [Fact]
    public async Task Switch_HaiObjectChan_LoiTuChoiNeuCaHai()
    {
        var (a, service, oids) = await DirtyAgainstBranch(2);

        var error = await Assert.ThrowsAsync<CoreException>(() => service.SwitchAsync(a.Repo, a.Wt, "phu"));

        Assert.Equal(CoreErrorCode.DirtyConflict, error.Code);
        Assert.Contains(oids[0], error.Message);
        Assert.Contains(oids[1], error.Message);
        Assert.Equal(2, error.Details["count"]);
        Assert.Equal("main", a.Repo.Refs.ReadHead().Branch);
    }

    [Fact]
    public async Task Switch_MuoiHaiObjectChan_NeuMuoiDauVaTongSo()
    {
        var (a, service, oids) = await DirtyAgainstBranch(12);

        var error = await Assert.ThrowsAsync<CoreException>(() => service.SwitchAsync(a.Repo, a.Wt, "phu"));

        Assert.Equal(CoreErrorCode.DirtyConflict, error.Code);
        Assert.Equal(12, error.Details["count"]);
        Assert.Contains("12 mục", error.Message);
        Assert.Contains("và 2 mục khác", error.Message);
        var sorted = oids.OrderBy(x => x, StringComparer.Ordinal).ToList();
        foreach (var oid in sorted.Take(10)) Assert.Contains(oid, error.Message);
        foreach (var oid in sorted.Skip(10)) Assert.DoesNotContain(oid, error.Message);
        Assert.Equal("main", a.Repo.Refs.ReadHead().Branch);
    }

    /// <summary>Kho có Line Oid1 trên A và Line Oid2 trên B, cả hai layer được theo dõi, đã commit.</summary>
    private async Task<(Side Side, CadGit.Core.Sync.SyncService Service, string Head)> CommittedAB()
    {
        var service = new CadGit.Core.Sync.SyncService(new FakeCadGitClient(), NullSyncUi.Instance);
        var a = NewSide("a", "A", "B");
        Write(a, Layers("A", "B"), Line("101", "A", Oid1, 5.0), Line("102", "B", Oid2, 6.0));
        var head = await CommitAll(service, a, "goc");
        return (a, service, head);
    }

    private static void Untrack(Side side, string key)
    {
        side.Repo.Config.TrackedLayers.Remove(key);
        side.Repo.SaveConfig();
    }

    [Fact]
    public async Task Untrack_StatusGhiDeleted_EntityVanConTrongBanVe()
    {
        var (a, _, _) = await CommittedAB();
        Untrack(a, "B");

        var status = StatusService.Compute(a.Repo, a.Wt);

        var item = Assert.Single(status.Items);
        Assert.Equal(StatusKind.Deleted, item.Kind);
        Assert.Equal(Oid2, item.Oid);
        Assert.Equal("B", item.OldLayer);
        var all = a.Wt.ListEntities(new List<string> { "A", "B" });
        Assert.Contains(all, e => e.Oid == Oid2 && e.LayerKey == "B");
    }

    [Fact]
    public async Task Untrack_CommitSauGhiXoa_StatusSach()
    {
        var (a, service, before) = await CommittedAB();
        Untrack(a, "B");

        var after = await CommitAll(service, a, "bo theo doi B");

        var snapshot = a.Repo.LoadSnapshot(after);
        Assert.True(snapshot.Objects.ContainsKey(Oid1));
        Assert.False(snapshot.Objects.ContainsKey(Oid2));
        var diff = Diff.DiffSnapshots(a.Repo.LoadSnapshot(before), snapshot);
        var change = Assert.Single(diff.Changes);
        Assert.Equal(ChangeKind.Delete, change.Kind);
        Assert.Equal(Oid2, change.Oid);
        a.Reload();
        Assert.Empty(StatusService.Compute(a.Repo, a.Wt).Items);
        var all = a.Wt.ListEntities(new List<string> { "A", "B" });
        Assert.Contains(all, e => e.Oid == Oid2 && e.LayerKey == "B");
    }

    [Fact]
    public async Task Untrack_Commit_TheoDoiLai_ObjectHienAddedGiuOid()
    {
        var (a, service, _) = await CommittedAB();
        Untrack(a, "B");
        await CommitAll(service, a, "bo theo doi B");
        a.Reload();

        AddService.AddLayer(a.Repo, a.Wt, "B");
        var status = StatusService.Compute(a.Repo, a.Wt);

        var item = Assert.Single(status.Items);
        Assert.Equal(StatusKind.New, item.Kind);
        Assert.Equal(Oid2, item.Oid);
        Assert.Equal("B", item.Layer);
        var again = await CommitAll(service, a, "theo doi lai B");
        var snapshot = a.Repo.LoadSnapshot(again);
        Assert.Equal("B", snapshot.Objects[Oid2].Layer);
        a.Reload();
        Assert.Empty(StatusService.Compute(a.Repo, a.Wt).Items);
    }

    [Fact]
    public async Task LayerChuaTungVaoKho_KhongSinhDeleted()
    {
        var service = new CadGit.Core.Sync.SyncService(new FakeCadGitClient(), NullSyncUi.Instance);
        var a = NewSide("a", "A");
        Write(a, Layers("A", "LA"), Line("101", "A", Oid1, 5.0), Line("102", "LA", Oid2, 6.0));
        await CommitAll(service, a, "goc");
        a.Reload();

        Assert.Empty(StatusService.Compute(a.Repo, a.Wt).Items);
        Assert.False(a.Repo.LoadSnapshot(a.Repo.Refs.ReadHead().Hash!).Objects.ContainsKey(Oid2));
    }

    [Fact]
    public async Task PullLayerMoi_TuTheoDoi_KhongSinhDeleted()
    {
        var fake = new FakeCadGitClient();
        var service = new CadGit.Core.Sync.SyncService(fake, NullSyncUi.Instance);
        var a = NewSide("a", "A");
        Write(a, Layers("A"), Line("101", "A", Oid1, 5.0));
        await CommitAll(service, a, "goc");
        await service.PushAsync(a.Repo);

        var b = NewSide("b", "A");
        await service.CloneAsync(b.Repo, b.Wt, "a", "r");
        b.Reload();
        Assert.Equal(new List<string> { "A" }, b.Repo.Config.TrackedLayers);

        a.Reload();
        a.Repo.Config.TrackedLayers.Add("B");
        a.Repo.SaveConfig();
        Write(a, Layers("A", "B"), Line("101", "A", Oid1, 5.0), Line("102", "B", Oid2, 6.0));
        await CommitAll(service, a, "them layer B");
        await service.PushAsync(a.Repo);

        var pulled = await service.PullAsync(b.Repo, b.Wt, Author);
        Assert.Equal(PullOutcome.FastForward, pulled.Outcome);
        b.Reload();

        Assert.Contains("B", b.Repo.Config.TrackedLayers);
        Assert.Empty(StatusService.Compute(b.Repo, b.Wt).Items);
        Assert.Contains(b.Wt.ListEntities(new List<string> { "B" }), e => e.Oid == Oid2);
    }

    [Fact]
    public async Task Untrack_GiuNguyenSauPull_LayerDaCoTrongHeadCu()
    {
        var fake = new FakeCadGitClient();
        var service = new CadGit.Core.Sync.SyncService(fake, NullSyncUi.Instance);
        var a = NewSide("a", "A", "B");
        Write(a, Layers("A", "B"), Line("101", "A", Oid1, 5.0), Line("102", "B", Oid2, 6.0));
        await CommitAll(service, a, "goc");
        await service.PushAsync(a.Repo);
        Untrack(a, "B");
        await CommitAll(service, a, "bo theo doi B");
        await service.PushAsync(a.Repo);

        // Pull một thay đổi khác về: B vẫn không được theo dõi lại.
        var b = NewSide("b", "A");
        await service.CloneAsync(b.Repo, b.Wt, "a", "r");
        b.Reload();
        Write(b, Layers("A", "B"), Line("101", "A", Oid1, 9.0));
        await CommitAll(service, b, "sua A");
        await service.PushAsync(b.Repo);

        a.Reload();
        var pulled = await service.PullAsync(a.Repo, a.Wt, Author);
        Assert.Equal(PullOutcome.FastForward, pulled.Outcome);
        a.Reload();
        Assert.DoesNotContain("B", a.Repo.Config.TrackedLayers);
        Assert.Empty(StatusService.Compute(a.Repo, a.Wt).Items);
    }
}
