#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Tests.Wt;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Sync;

/// <summary>
/// Khối chèn qua cả vòng commit, push, clone, pull; và client gặp kiểu entity nó
/// không biết thì dừng trước khi đụng bản vẽ và HEAD (spec/protocol.md §5). Fixture tự dựng.
/// </summary>
public class BlockSyncTests : WtTestBase
{
    private static readonly string[] Tracked = { "A" };
    private readonly FakeCadGitClient _fake = new();
    private readonly SyncService _service;

    public BlockSyncTests()
    {
        _service = new SyncService(_fake, NullSyncUi.Instance);
    }

    private sealed record Side(LocalRepo Repo, JsonWorkingTree Wt, string Path)
    {
        public string Head => Repo.Refs.ReadHead().Hash!;
        public IReadOnlyList<WtEntity> Entities => Wt.ListEntities(Tracked);
    }

    private Side NewSide(string name)
    {
        var config = ConfigWith("A");
        config.Remote = new RemoteConfig { Url = "http://fake", Owner = "a", Repo = "r" };
        var path = WtPath(name + ".json");
        return new Side(LocalRepo.Init(RepoPath(name + ".cadgit"), config), JsonWorkingTree.Create(path, "m"), path);
    }

    private Side Draw(Side side, params JObject[] entities)
    {
        var layers = new JObject
        {
            ["A"] = new JObject { ["name"] = "A", ["props"] = new JObject { ["color"] = "aci:7", ["linetype"] = "continuous", ["lineweight"] = "default" } },
        };
        WriteWtFile(side.Path, layers, new JArray(entities.Cast<object>().ToArray()), side.Wt.ReadSyncCommit());
        return side with { Wt = JsonWorkingTree.Open(side.Path) };
    }

    private static JObject BlockEntity(string handle, string? oid, double x, params double[] radii)
    {
        var entry = LineEntity(handle, "A", oid, 1);
        entry["type"] = "BlockReference";
        entry["geom"] = new JObject
        {
            ["name"] = "Cây",
            ["position"] = new JArray(x, 0.0, 0.0),
            ["rotation"] = 0.25,
            ["scale"] = new JArray(1.0, -2.0, 1.0),
            ["parts"] = new JArray(radii.Select(r => new JArray("Circle", "Tán lá",
                new JObject { ["center"] = new JArray(0.0, 0.0, 0.0), ["radius"] = r }, entry["props"]!.DeepClone())).Cast<object>().ToArray()),
        };
        return entry;
    }

    private Task<string> Commit(Side side, string message) => _service.CommitAsync(side.Repo, side.Wt, null, message, Author());

    [Fact]
    public async Task Khoi_CommitPushClonePull_CungMaBam_TrangThaiSach()
    {
        var a = Draw(NewSide("a"), BlockEntity("1", Oid1, 0, 2, 1), BlockEntity("2", Oid2, 10, 2, 1), LineEntity("3", "A", Oid3, 5));
        await Commit(a, "goc");
        Assert.Empty(StatusService.Compute(a.Repo, a.Wt).Items);
        Assert.NotEqual(a.Entities[0].BlobHash, a.Entities[1].BlobHash);
        await _service.PushAsync(a.Repo);

        var b = NewSide("b");
        await _service.CloneAsync(b.Repo, b.Wt, "a", "r");
        Assert.Empty(StatusService.Compute(b.Repo, b.Wt).Items);
        Assert.Equal(a.Entities.ToDictionary(e => e.Oid!, e => e.BlobHash), b.Entities.ToDictionary(e => e.Oid!, e => e.BlobHash));

        // Sửa định nghĩa: mọi lần chèn của nó thành modified, bên kia sửa tại chỗ và giữ handle.
        a = Draw(a, BlockEntity("1", Oid1, 0, 3, 1), BlockEntity("2", Oid2, 10, 3, 1), LineEntity("3", "A", Oid3, 5));
        Assert.Equal(new[] { StatusKind.Modified, StatusKind.Modified }, StatusService.Compute(a.Repo, a.Wt).Items.Select(i => i.Kind));
        await Commit(a, "sua dinh nghia");
        await _service.PushAsync(a.Repo);
        var handles = b.Entities.ToDictionary(e => e.Oid!, e => e.Handle);
        Assert.Equal(PullOutcome.FastForward, (await _service.PullAsync(b.Repo, b.Wt, Author())).Outcome);
        Assert.Empty(StatusService.Compute(b.Repo, b.Wt).Items);
        Assert.Equal(handles, b.Entities.ToDictionary(e => e.Oid!, e => e.Handle));
        Assert.Equal(a.Entities.ToDictionary(e => e.Oid!, e => e.BlobHash), b.Entities.ToDictionary(e => e.Oid!, e => e.BlobHash));
    }

    // ---------------------------------------------------------------- kiểu client không biết

    private const string FutureBody =
        "{\"geom\":{},\"props\":{\"color\":\"bylayer\",\"linetype\":\"bylayer\",\"lineweight\":\"bylayer\"},\"type\":\"KieuTuongLai\",\"v\":1}";

    /// <summary>Client mới hơn đẩy lên một object `Oid2` mang kiểu mà client này không biết; server nhận.</summary>
    private async Task PushFutureType(Side a)
    {
        var head = a.Repo.LoadSnapshot(a.Head);
        a.Repo.Objects.Put(ObjectKind.Blob, FutureBody);
        var objects = head.Objects.ToDictionary(p => p.Key, p => p.Value);
        objects[Oid1] = new SnapshotObject("A", PutBlob(a.Repo, LineEntity("x", "A", null, 77)));
        objects[Oid2] = new SnapshotObject("A", ObjectHash.Hash(ObjectKind.Blob, FutureBody));
        var commit = a.Repo.WriteCommitObject(new Snapshot(head.Layers, objects), new List<string>(), Author(), "kieu moi", Time1);
        a.Repo.Refs.WriteBranch("main", commit, "commit");
        await _service.PushAsync(a.Repo);
    }

    /// <summary>Mọi tệp của kho trừ kho object và `origin/*`: hai chỗ đó fetch được phép ghi.</summary>
    private static Dictionary<string, string> RepoState(LocalRepo repo, string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(dir, file).Replace('\\', '/'))
            .Where(file => !file.StartsWith("objects/") && !file.Contains("remotes/"))
            .OrderBy(file => file, StringComparer.Ordinal)
            .ToDictionary(file => file, file => File.ReadAllText(Path.Combine(dir, file)));

    private async Task RequireStopped(Side b, string repoName, Func<Task> run)
    {
        var state = RepoState(b.Repo, RepoPath(repoName));
        var drawing = File.ReadAllText(b.Path);
        var error = await Assert.ThrowsAsync<CoreException>(run);
        Assert.Equal(CoreErrorCode.BadObject, error.Code);
        Assert.Contains("kiểu entity không hỗ trợ", error.Message);
        Assert.Equal(drawing, File.ReadAllText(b.Path));
        Assert.Equal(state, RepoState(b.Repo, RepoPath(repoName)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // hai bên cùng có commit mới: pull phải gộp
    public async Task Pull_KieuLa_DungTruocKhiDoiHeadVaBanVe(bool diverged)
    {
        var a = Draw(NewSide("a"), LineEntity("1", "A", Oid1, 5), LineEntity("3", "A", Oid3, 7));
        await Commit(a, "goc");
        await _service.PushAsync(a.Repo);
        var b = NewSide("b");
        await _service.CloneAsync(b.Repo, b.Wt, "a", "r");
        await PushFutureType(a);
        if (diverged)
        {
            b = Draw(b, LineEntity("1", "A", Oid1, 5), LineEntity("2", "A", Oid3, 70));
            await Commit(b, "cua b");
        }

        await RequireStopped(b, "b.cadgit", () => _service.PullAsync(b.Repo, b.Wt, Author()));
        Assert.Empty(StatusService.Compute(b.Repo, b.Wt).Items);
    }

    [Fact]
    public async Task ChuyenNhanh_KieuLa_DungTruocKhiDoiHeadVaBanVe()
    {
        var a = Draw(NewSide("a"), LineEntity("1", "A", Oid1, 5));
        await Commit(a, "goc");
        await _service.BranchAsync(a.Repo, "phu");
        await PushFutureType(a);
        a.Repo.Refs.WriteBranch("moi", a.Repo.Refs.ReadBranch("main")!, "branch");
        a.Repo.Refs.WriteBranch("main", a.Repo.Refs.ReadBranch("phu")!, "reset");

        await RequireStopped(a, "a.cadgit", () => _service.SwitchAsync(a.Repo, a.Wt, "moi"));
    }

    [Fact]
    public async Task Clone_KieuLa_BanVeKhongDoi_KhoTamBiXoa()
    {
        var a = Draw(NewSide("a"), LineEntity("1", "A", Oid1, 5));
        await Commit(a, "goc");
        await PushFutureType(a);

        var path = WtPath("b.json");
        var wt = JsonWorkingTree.Create(path, "m");
        var before = File.ReadAllText(path);
        using (var staged = StagedRepo.Create(RepoPath("b.cadgit"), ConfigWith()))
        {
            var error = await Assert.ThrowsAsync<CoreException>(() => _service.CloneAsync(staged.Repo, wt, "a", "r"));
            Assert.Contains("kiểu entity không hỗ trợ", error.Message);
        }

        Assert.Equal(before, File.ReadAllText(path));
        Assert.Empty(Directory.GetDirectories(WorkDir, "b.cadgit*"));
    }
}
