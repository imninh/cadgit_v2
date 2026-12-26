using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Tests.Wt;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Sync;

/// <summary>hủy trong lúc ghi object, kho nhớ máy chủ (C2), CG_ADD nhiều layer.</summary>
public class SmallFixTests : WtTestBase
{
    private readonly FakeCadGitClient _fake = new FakeCadGitClient();

    private static RepoConfig Config(bool remote, params string[] tracked)
    {
        var config = ConfigWith(tracked);
        if (remote) config.Remote = new RemoteConfig { Url = string.Empty, Owner = "a", Repo = "r" };
        return config;
    }

    /// <summary>Đưa một commit một đường lên server giả; trả hash.</summary>
    private async Task<string> PushOne()
    {
        var path = WtPath("goc.json");
        WriteWtFile(path, new JObject
        {
            ["A"] = new JObject
            {
                ["name"] = "A",
                ["props"] = new JObject { ["color"] = "aci:7", ["linetype"] = "continuous", ["lineweight"] = "default" },
            },
        }, new JArray(LineEntity("101", "A", Oid1, 5)));
        var repo = LocalRepo.Init(RepoPath("goc.cadgit"), Config(true, "A"));
        var service = new CadGit.Core.Sync.SyncService(_fake, NullSyncUi.Instance);
        var head = await service.CommitAsync(repo, JsonWorkingTree.Open(path), null, "goc", Author());
        await service.PushAsync(repo);
        return head;
    }

    [Fact]
    public async Task C1_HuyKhiDangGhiObject_Fetch_KhongBaoXong()
    {
        var head = await PushOne();
        var repo = LocalRepo.Init(RepoPath("b.cadgit"), Config(true, "A"));
        var service = new CadGit.Core.Sync.SyncService(_fake, NullSyncUi.Instance);

        // Server giả không nhìn token, nên token đã hủy chỉ có thể được thấy ở phần ghi của Core.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.FetchAsync(repo, "a", "r", new CancellationToken(true)));

        Assert.Null(repo.Refs.ReadRemote("main"));
        await service.FetchAsync(repo, "a", "r");
        Assert.Equal(head, repo.Refs.ReadRemote("main"));
    }

    [Fact]
    public async Task C1_HuyKhiDangGhiObject_Clone_KhongDatHead()
    {
        await PushOne();
        var repo = LocalRepo.Init(RepoPath("b.cadgit"), Config(false));
        var service = new CadGit.Core.Sync.SyncService(_fake, NullSyncUi.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await service.CloneFetchAsync(repo, "a", "r", await _fake.GetRepoAsync("a", "r"), new CancellationToken(true)));

        Assert.Null(repo.Refs.ReadHead().Hash);
    }

    [Fact]
    public async Task C2_Clone_GhiMayChuVaoKho()
    {
        await PushOne();
        var dir = RepoPath("b.cadgit");
        var repo = LocalRepo.Init(dir, Config(false));
        await new CadGit.Core.Sync.SyncService(_fake, NullSyncUi.Instance).CloneFetchAsync(repo, "a", "r", await _fake.GetRepoAsync("a", "r"));

        Assert.Equal("http://fake", LocalRepo.Open(dir).Config.Remote!.Url);
    }

    /// <summary>B9: danh sách của một commit chỉ biết `oid`; mục status của object đã sửa có khóa `handle:`.</summary>
    [Fact]
    public async Task B9_GhepTheoOid_RevertDuocObjectDaSua_SoVoiCommitCu()
    {
        var (repo, tree, x, y) = MemoryRepo();
        var service = new CadGit.Core.Sync.SyncService(_fake, NullSyncUi.Instance);
        var first = await service.CommitAsync(repo, tree, null, "goc", Author());
        tree.Edit(x, 6);
        await service.CommitAsync(repo, tree, null, "sua X", Author());

        // So với commit gốc: X khác dù bản vẽ trùng HEAD.
        Assert.Empty(StatusService.Compute(repo, tree).Items);
        var older = Assert.Single(StatusService.Compare(repo, tree, first).Items);
        Assert.Equal((StatusKind.Modified, Oid1, "handle:" + x), (older.Kind, older.Oid, older.Id));

        tree.Edit(x, 7);
        tree.Edit(y, 7);
        var status = StatusService.Compute(repo, tree);
        await Assert.ThrowsAsync<CoreException>(() => service.RevertAsync(repo, tree, new[] { "oid:" + Oid1 }));

        var picked = ObjectSelection.FromOids(status, new[] { Oid1, Oid3 });
        Assert.Equal(new[] { "handle:" + x }, picked.Ids);
        Assert.Equal((1, 0), (picked.Unchanged, picked.Blocked));
        await service.RevertAsync(repo, tree, picked.Ids);

        Assert.Equal(Oid2, Assert.Single(StatusService.Compute(repo, tree).Items).Oid);
    }

    [Fact]
    public async Task D2_BoTickLayerMoi_NoiRoLayerNao()
    {
        var (repo, tree, _, _) = MemoryRepo();
        var items = StatusService.Compute(repo, tree).Items;
        var objects = items.Where(i => i.Kind != StatusKind.LayerModified).Select(i => i.Id).ToList();
        var service = new CadGit.Core.Sync.SyncService(_fake, NullSyncUi.Instance);

        Assert.Contains("layer mới Tường nhà", CommitSelector.UntickedNewLayers(items, objects));
        var error = await Assert.ThrowsAsync<CoreException>(() => service.CommitAsync(repo, tree, objects, "x", Author()));
        Assert.Contains("layer mới Tường nhà", error.Message);

        Assert.Null(CommitSelector.UntickedNewLayers(items, items.Select(i => i.Id).ToList()));
        Assert.Null(CommitSelector.UntickedNewLayers(items, new List<string>()));
        await service.CommitAsync(repo, tree, null, "x", Author());
        tree.AddLayer(new LayerInfo("Tường nhà", new LayerProps("aci:1", "continuous", "default", null)));
        tree.Add(Names.LayerKey("Tường nhà"), null, 20);
        items = StatusService.Compute(repo, tree).Items;
        // Layer đã có trong HEAD, chỉ đổi màu: bỏ tick được.
        Assert.Null(CommitSelector.UntickedNewLayers(items, items.Where(i => i.Kind == StatusKind.New).Select(i => i.Id).ToList()));
    }

    /// <summary>Hai đường (Oid1, Oid2) trên một layer mới, kho chưa có commit.</summary>
    private (LocalRepo, MemoryWorkingTree, string, string) MemoryRepo()
    {
        var tree = new MemoryWorkingTree();
        var key = Names.LayerKey("Tường nhà");
        tree.AddLayer(new LayerInfo("Tường nhà", new LayerProps("aci:7", "continuous", "default", null)));
        var x = tree.Add(key, Oid1, 5);
        var y = tree.Add(key, Oid2, 5);
        return (LocalRepo.Init(RepoPath(), Config(false, key)), tree, x, y);
    }

    [Fact]
    public void D6_ThemNhieuLayer_DocLayerMotLan()
    {
        var tree = new MemoryWorkingTree();
        var keys = Enumerable.Range(0, 20).Select(i => "L" + i.ToString("00")).ToList();
        foreach (var key in keys) tree.AddLayer(new LayerInfo(key, new LayerProps("aci:7", "continuous", "default", null)));
        var repo = LocalRepo.Init(RepoPath(), Config(false));

        AddService.AddLayers(repo, tree, keys);

        Assert.Equal(keys, LocalRepo.Open(RepoPath()).Config.TrackedLayers);
        Assert.Equal(1, tree.LayerScans);
    }
}
