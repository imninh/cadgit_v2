using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Sync;

/// <summary>Test SyncService với server giả (S1–S8, S10, S11; S9/S14/S15 đã có ở P2-04).</summary>
public class SyncServiceTests : IDisposable
{
    private const string Oid1 = "3f2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private const string Oid2 = "bf2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private const string Time1 = "2026-10-26T10:00:00Z";

    private readonly string _workDir;
    private static readonly CommitAuthor Author = new CommitAuthor(1, "a");

    public SyncServiceTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "cadgit sync", "kho kiem thu " + Guid.NewGuid().ToString("N"));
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

    private string RepoDir(string name) => Path.Combine(_workDir, name + ".cadgit");
    private string WtPath(string name) => Path.Combine(_workDir, name + ".json");

    private static JObject LayerDoc()
    {
        return new JObject
        {
            ["A"] = new JObject { ["name"] = "A", ["props"] = new JObject { ["color"] = "aci:7", ["linetype"] = "continuous", ["lineweight"] = "default" } },
        };
    }

    private static JObject LineEntity(string handle, string layer, string? oid, double x2)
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

    private void WriteWt(string path, JArray entities, string? sync)
    {
        var doc = new JObject
        {
            ["format"] = JsonWorkingTree.FormatTag,
            ["units"] = "m",
            ["syncCommit"] = sync == null ? JValue.CreateNull() : new JValue(sync),
            ["layers"] = LayerDoc(),
            ["entities"] = entities,
        };
        File.WriteAllText(path, doc.ToString(Formatting.None) + "\n");
    }

    private static LocalRepo NewRepo(string dir)
    {
        var config = new RepoConfig
        {
            Remote = new RemoteConfig { Url = "http://fake", Owner = "a", Repo = "r" },
            TrackedLayers = new List<string> { "A" },
            Units = "m",
            AutoSave = true,
            Format = 1,
        };
        return LocalRepo.Init(dir, config);
    }

    private static CadGit.Core.Sync.SyncService Service(FakeCadGitClient fake)
    {
        return new CadGit.Core.Sync.SyncService(fake, NullSyncUi.Instance);
    }

    private static string LineBlob(JObject entity)
    {
        return EntityConverter.ToBlob(new JObject
        {
            ["type"] = entity["type"]!.DeepClone(),
            ["geom"] = entity["geom"]!.DeepClone(),
            ["props"] = entity["props"]!.DeepClone(),
        }).Hash;
    }

    private sealed class Side
    {
        public LocalRepo Repo;
        public JsonWorkingTree Wt;
        public string Path;
        public Side(LocalRepo repo, JsonWorkingTree wt, string path) { Repo = repo; Wt = wt; Path = path; }
    }

    private Side SetupSide(string name)
    {
        var repo = NewRepo(RepoDir(name));
        var path = WtPath(name);
        WriteWt(path, new JArray(), null);
        var wt = JsonWorkingTree.Open(path);
        return new Side(repo, wt, path);
    }

    private async Task<string> CommitAll(CadGit.Core.Sync.SyncService service, Side side, string message)
    {
        return await service.CommitAsync(side.Repo, side.Wt, null, message, Author);
    }

    private async Task<Side> CloneAs(FakeCadGitClient fake, string name)
    {
        var service = Service(fake);
        var repo = NewRepo(RepoDir(name));
        var path = WtPath(name);
        WriteWt(path, new JArray(), null);
        var wt = JsonWorkingTree.Open(path);
        await service.CloneAsync(repo, wt, "a", "r");
        return new Side(repo, JsonWorkingTree.Open(path), path);
    }

    [Fact]
    public async Task S1_Clone_CoDungCayCuaA()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0), LineEntity("102", "A", Oid2, 6.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");
        var pushed = await service.PushAsync(a.Repo);
        Assert.True(pushed.Pushed);

        var b = await CloneAs(fake, "b");
        var snapA = a.Repo.LoadSnapshot(a.Repo.Refs.ReadHead().Hash!);
        var snapB = b.Repo.LoadSnapshot(b.Repo.Refs.ReadHead().Hash!);
        Assert.Equal(SnapshotValidator.ToJObject(snapA).ToString(Formatting.None),
            SnapshotValidator.ToJObject(snapB).ToString(Formatting.None));
    }

    [Fact]
    public async Task S2_DoiObjectKhacNhau_Push409_PullTuGop()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0), LineEntity("102", "A", Oid2, 6.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");
        await service.PushAsync(a.Repo);
        var b = await CloneAs(fake, "b");

        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 50.0), LineEntity("102", "A", Oid2, 6.0)), b.Wt.ReadSyncCommit());
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "sua 1");
        await service.PushAsync(a.Repo);

        WriteWt(b.Path, new JArray(LineEntity("101", "A", Oid1, 5.0), LineEntity("102", "A", Oid2, 60.0)), b.Wt.ReadSyncCommit());
        b.Wt = JsonWorkingTree.Open(b.Path);
        await CommitAll(service, b, "sua 2");
        await Assert.ThrowsAsync<CadGit.Core.Net.NonFastForwardException>(() => service.PushAsync(b.Repo));

        var pulled = await service.PullAsync(b.Repo, b.Wt, Author);
        Assert.Equal(PullOutcome.Merged, pulled.Outcome);
        var push2 = await service.PushAsync(b.Repo);
        Assert.True(push2.Pushed);

        var c = await CloneAs(fake, "c");
        var snap = c.Repo.LoadSnapshot(c.Repo.Refs.ReadHead().Hash!);
        Assert.Equal(LineBlob(LineEntity("x", "A", null, 50.0)), snap.Objects[Oid1].Blob);
        Assert.Equal(LineBlob(LineEntity("x", "A", null, 60.0)), snap.Objects[Oid2].Blob);
    }

    [Fact]
    public async Task S3_SuaCungObject_BaoXungDot_GiuCuaToi()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");
        await service.PushAsync(a.Repo);
        var headA0 = a.Repo.Refs.ReadHead().Hash!;
        var b = await CloneAs(fake, "b");

        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 50.0)), a.Wt.ReadSyncCommit());
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "sua A");
        var headA = (await service.PushAsync(a.Repo)).Head;

        WriteWt(b.Path, new JArray(LineEntity("101", "A", Oid1, 70.0)), b.Wt.ReadSyncCommit());
        b.Wt = JsonWorkingTree.Open(b.Path);
        await CommitAll(service, b, "sua B");
        await Assert.ThrowsAsync<CadGit.Core.Net.NonFastForwardException>(() => service.PushAsync(b.Repo));

        var pulled = await service.PullAsync(b.Repo, b.Wt, Author);
        Assert.Equal(PullOutcome.Conflicts, pulled.Outcome);
        Assert.NotNull(pulled.Session);
        Assert.Equal("edit-edit", pulled.Session!.Conflicts[0].Kind);

        var resolved = await service.ResolveAsync(b.Repo, b.Wt,
            new Dictionary<string, ConflictChoice> { [Oid1] = ConflictChoice.KeepOurs });
        Assert.Equal(LineBlob(LineEntity("x", "A", null, 70.0)), resolved.Objects[Oid1].Blob);
        var merged = await service.FinishMergeAsync(b.Repo, b.Wt, "gop", Author);
        var parents = b.Repo.ReadCommit(merged).Parents;
        Assert.Equal(2, parents.Count);
        var log = b.Repo.Log(merged, null);
        Assert.Contains(headA, log);
        Assert.Contains(headA0, log);
    }

    [Fact]
    public async Task S4_XoaSua_BaoXungDot()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");
        await service.PushAsync(a.Repo);
        var b = await CloneAs(fake, "b");

        WriteWt(a.Path, new JArray(), a.Wt.ReadSyncCommit());
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "xoa");
        await service.PushAsync(a.Repo);

        WriteWt(b.Path, new JArray(LineEntity("101", "A", Oid1, 70.0)), b.Wt.ReadSyncCommit());
        b.Wt = JsonWorkingTree.Open(b.Path);
        await CommitAll(service, b, "sua");
        await Assert.ThrowsAsync<CadGit.Core.Net.NonFastForwardException>(() => service.PushAsync(b.Repo));

        var pulled = await service.PullAsync(b.Repo, b.Wt, Author);
        Assert.Equal(PullOutcome.Conflicts, pulled.Outcome);
        Assert.Equal("edit-delete", pulled.Session!.Conflicts[0].Kind);
    }

    [Fact]
    public async Task S5_ThemKhacNhau_GopDuCaHai()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");
        await service.PushAsync(a.Repo);
        var b = await CloneAs(fake, "b");

        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0), LineEntity("103", "A", null, 9.0)), a.Wt.ReadSyncCommit());
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "them X");
        await service.PushAsync(a.Repo);

        WriteWt(b.Path, new JArray(LineEntity("101", "A", Oid1, 5.0), LineEntity("104", "A", null, 8.0)), b.Wt.ReadSyncCommit());
        b.Wt = JsonWorkingTree.Open(b.Path);
        await CommitAll(service, b, "them Y");
        await Assert.ThrowsAsync<CadGit.Core.Net.NonFastForwardException>(() => service.PushAsync(b.Repo));

        var pulled = await service.PullAsync(b.Repo, b.Wt, Author);
        Assert.Equal(PullOutcome.Merged, pulled.Outcome);
        var snap = b.Repo.LoadSnapshot(pulled.Head);
        Assert.Equal(3, snap.Objects.Count);
    }

    [Fact]
    public async Task S7_PushThuHai_StaleOld_Bi409()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        var head0 = await CommitAll(service, a, "goc");
        await service.PushAsync(a.Repo);

        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 50.0)), a.Wt.ReadSyncCommit());
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "sua A");
        var headA = (await service.PushAsync(a.Repo)).Head;

        var ex = await Assert.ThrowsAsync<CadGit.Core.Net.NonFastForwardException>(() =>
            fake.UpdateRefAsync("a", "r", "refs/heads/main", head0, head0));
        Assert.Equal(headA, ex.Current);
    }

    [Fact]
    public async Task S8_GuiLaiLo_KhongTrungKhongHong()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");
        var first = await service.PushAsync(a.Repo);
        Assert.True(first.Pushed);
        Assert.True(first.SentObjects > 0);
        int callsAfterFirst = fake.PutCalls;

        var second = await service.PushAsync(a.Repo);
        Assert.False(second.Pushed);
        Assert.Equal(0, second.SentObjects);
        Assert.Equal(callsAfterFirst, fake.PutCalls);
    }

    [Fact]
    public async Task S21_PushNhanhMoi_KhongCoObjectMoi_KhongSap()
    {
        // P4-04b: nhánh mới trỏ vào commit đã có trên server → `needed` rỗng.
        // Trước khi sửa, `timings["has"]`/`["upload"]` thiếu nên push ném
        // KeyNotFoundException SAU khi ref đã đổi.
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");
        await service.PushAsync(a.Repo);
        var head = a.Repo.Refs.ReadHead().Hash!;

        await service.BranchAsync(a.Repo, "thu-push-rong");
        await service.SwitchAsync(a.Repo, a.Wt, "thu-push-rong");
        var result = await service.PushAsync(a.Repo);

        Assert.True(result.Pushed);
        Assert.Equal(0, result.SentObjects);
        Assert.Equal(head, result.Head);
        Assert.Equal(head, fake.Refs["refs/heads/thu-push-rong"]);
        Assert.True(result.Timings.ContainsKey("has"));
        Assert.True(result.Timings.ContainsKey("upload"));
        Assert.Equal(0, result.Timings["has"]);
        Assert.Equal(0, result.Timings["upload"]);
    }

    [Fact]
    public async Task S10_DoiLayer_LichSuLienMach()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        var config = a.Repo.Config;
        config.TrackedLayers.Add("B");
        a.Repo.SaveConfig();
        var layers = new JObject
        {
            ["A"] = new JObject { ["name"] = "A", ["props"] = new JObject { ["color"] = "aci:7", ["linetype"] = "continuous", ["lineweight"] = "default" } },
            ["B"] = new JObject { ["name"] = "B", ["props"] = new JObject { ["color"] = "aci:3", ["linetype"] = "dashed", ["lineweight"] = "lw:25" } },
        };
        var doc = new JObject
        {
            ["format"] = JsonWorkingTree.FormatTag,
            ["units"] = "m",
            ["syncCommit"] = JValue.CreateNull(),
            ["layers"] = layers,
            ["entities"] = new JArray(LineEntity("101", "A", Oid1, 5.0)),
        };
        File.WriteAllText(a.Path, doc.ToString(Formatting.None) + "\n");
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");
        var oldBlob = LineBlob(LineEntity("x", "A", null, 5.0));
        await service.PushAsync(a.Repo);

        var moved = new JObject
        {
            ["format"] = JsonWorkingTree.FormatTag,
            ["units"] = "m",
            ["syncCommit"] = a.Wt.ReadSyncCommit(),
            ["layers"] = layers,
            ["entities"] = new JArray(LineEntity("101", "B", Oid1, 5.0)),
        };
        File.WriteAllText(a.Path, moved.ToString(Formatting.None) + "\n");
        a.Wt = JsonWorkingTree.Open(a.Path);
        var status = StatusService.Compute(a.Repo, a.Wt);
        Assert.Single(status.Items);
        Assert.Equal(StatusKind.Moved, status.Items[0].Kind);
        await CommitAll(service, a, "doi layer");
        await service.PushAsync(a.Repo);

        var log = a.Repo.Log(a.Repo.Refs.ReadHead().Hash!, 2);
        Assert.Equal(2, log.Count);
        var c = await CloneAs(fake, "c");
        var snap = c.Repo.LoadSnapshot(c.Repo.Refs.ReadHead().Hash!);
        Assert.Equal("B", snap.Objects[Oid1].Layer);
        Assert.Equal(oldBlob, snap.Objects[Oid1].Blob);
    }

    [Fact]
    public async Task S11_NhanhMerge_HaiChaDungThuTu()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");

        await service.BranchAsync(a.Repo, "thiet-ke");
        await service.SwitchAsync(a.Repo, a.Wt, "thiet-ke");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 50.0)), a.Wt.ReadSyncCommit());
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "sua tren nhanh");
        var branchHead = a.Repo.Refs.ReadHead().Hash!;

        await service.SwitchAsync(a.Repo, a.Wt, "main");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0), LineEntity("102", "A", Oid2, 6.0)), a.Wt.ReadSyncCommit());
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "sua tren main");
        var mainHead = a.Repo.Refs.ReadHead().Hash!;
        var result = await service.MergeAsync(a.Repo, a.Wt, "thiet-ke", Author);
        Assert.Equal(PullOutcome.Merged, result.Outcome);
        var parents = a.Repo.ReadCommit(result.Head).Parents;
        Assert.Equal(new List<string> { mainHead, branchHead }, parents);
    }

    [Fact]
    public async Task Switch_TuChoiKhiBan_ChuyenDuocKhiSach()
    {
        var fake = new FakeCadGitClient();
        var service = Service(fake);
        var a = SetupSide("a");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 5.0)), null);
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "goc");
        await service.BranchAsync(a.Repo, "phu");
        await service.SwitchAsync(a.Repo, a.Wt, "phu");
        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 50.0)), a.Wt.ReadSyncCommit());
        a.Wt = JsonWorkingTree.Open(a.Path);
        await CommitAll(service, a, "sua tren phu");
        await service.SwitchAsync(a.Repo, a.Wt, "main");

        WriteWt(a.Path, new JArray(LineEntity("101", "A", Oid1, 70.0)), a.Wt.ReadSyncCommit());
        a.Wt = JsonWorkingTree.Open(a.Path);
        await Assert.ThrowsAsync<CoreException>(() => service.SwitchAsync(a.Repo, a.Wt, "phu"));
    }
}
