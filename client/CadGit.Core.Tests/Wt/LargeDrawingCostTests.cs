#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Xunit;

namespace CadGit.Core.Tests.Wt;

/// <summary>
/// Công việc của một lệnh không được tăng theo cả bản vẽ khi chỉ vài object đổi.
/// Đếm số thân blob đã đọc và số lần quét bản vẽ (fixture tự dựng, không đo giờ).
/// </summary>
public class LargeDrawingCostTests : WtTestBase
{
    private const int Count = 200;

    private static SyncService Service() => new SyncService(null!, NullSyncUi.Instance);

    private async Task<(LocalRepo Repo, MemoryWorkingTree Wt, List<string> Handles, string Head)> Committed()
    {
        var repo = LocalRepo.Init(RepoPath(), ConfigWith("A", "B"));
        var wt = new MemoryWorkingTree();
        wt.AddLayer(LayerA());
        wt.AddLayer(LayerB());
        var handles = Enumerable.Range(0, Count).Select(i => wt.Add(i % 2 == 0 ? "A" : "B", null, 10 + i)).ToList();
        var head = await Service().CommitAsync(repo, wt, null, "goc", Author());
        wt.Scans = 0;
        wt.EntitiesRead = 0;
        return (repo, wt, handles, head);
    }

    /// <summary>Commit con của `head` sửa đúng các oid này (người khác làm), chưa vào nhánh nào.</summary>
    private static string Other(LocalRepo repo, string head, double x2, params string[] oids)
    {
        var before = repo.LoadSnapshot(head);
        var objects = before.Objects.ToDictionary(p => p.Key, p => p.Value);
        var blob = PutBlob(repo, MemoryWorkingTree.Line("0", "A", null, x2).ToWorkingTreeObject());
        foreach (var oid in oids) objects[oid] = new SnapshotObject(objects[oid].Layer, blob);
        return repo.WriteCommitObject(new Snapshot(before.Layers, objects), new List<string>(), Author(), "khac", Time1);
    }

    private void DeleteBlob(string hash) =>
        File.Delete(Path.Combine(RepoPath(), "objects", hash.Substring(0, 2), hash.Substring(2) + ".json"));

    [Fact]
    public async Task ApplyPlanner_ChiDocBlobCuaObjectPhaiSua()
    {
        var (repo, wt, handles, head) = await Committed();
        var oid = wt.Get(handles[7]).Oid!;
        var target = repo.LoadSnapshot(Other(repo, head, 999, oid));
        var loads = 0;
        var ops = CadGit.Core.Wt.ApplyPlanner.Plan(wt.ListEntities(new[] { "A", "B" }), wt.ListLayers(), target, hash =>
        {
            loads++;
            return repo.Objects.Get(hash).Body;
        });
        Assert.Equal(oid, Assert.Single(ops).Oid);
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task Commit_QuetBanVeMotLan()
    {
        var (repo, wt, handles, _) = await Committed();
        wt.Edit(handles[3], 777);
        wt.Add("A", null, 888);
        await Service().CommitAsync(repo, wt, null, "sua", Author());
        Assert.Equal(1, wt.Scans);
        Assert.Empty(StatusService.Compute(repo, wt).Items);
    }

    [Fact]
    public async Task Pull_QuetBanVeMotLan_VaIndexDungVoiBanVe()
    {
        var (repo, wt, handles, head) = await Committed();
        var oid = wt.Get(handles[8]).Oid!;
        repo.Refs.WriteRemote("main", Other(repo, head, 999, oid));
        var pulled = Service().PullApply(repo, wt, Author());
        Assert.Equal(PullOutcome.FastForward, pulled.Outcome);
        Assert.Equal(1, wt.Scans);
        Assert.Equal(Count + 1, wt.EntitiesRead);

        var index = repo.ReadIndex();
        Assert.Equal(Count, index.Count);
        foreach (var entity in wt.ListEntities(new[] { "A", "B" }))
        {
            Assert.Equal(BlobOf(entity.ToWorkingTreeObject()), index[entity.Oid!].Blob);
            Assert.Equal(entity.Handle, index[entity.Oid!].Handle!.Value.ToString("X"));
        }
    }

    [Fact]
    public async Task Merge_GiaiVaKetThuc_MoiLenhQuetMotLan()
    {
        var (repo, wt, handles, head) = await Committed();
        var oid = wt.Get(handles[8]).Oid!;
        var theirs = Other(repo, head, 999, oid);
        wt.Edit(handles[8], 555);
        await Service().CommitAsync(repo, wt, null, "cua toi", Author());
        repo.Refs.WriteRemote("main", theirs);

        wt.Scans = 0;
        Assert.Equal(PullOutcome.Conflicts, Service().PullApply(repo, wt, Author()).Outcome);
        Assert.Equal(1, wt.Scans);
        wt.Scans = 0;
        await Service().ResolveAsync(repo, wt, new Dictionary<string, ConflictChoice> { [oid] = ConflictChoice.TakeTheirs });
        Assert.Equal(1, wt.Scans);
        wt.Scans = 0;
        await Service().FinishMergeAsync(repo, wt, "gop", Author());
        Assert.Equal(1, wt.Scans);
        Assert.Empty(StatusService.Compute(repo, wt).Items);
    }

    [Fact]
    public async Task Revert_ChiCanBlobCuaMucDuocChon_VaQuetMotLan()
    {
        var (repo, wt, handles, head) = await Committed();
        var snapshot = repo.LoadSnapshot(head);
        wt.Edit(handles[4], 444);
        wt.Edit(handles[5], 555);
        // Object đang sửa nhưng không được chọn: blob ở HEAD của nó không được đụng tới.
        DeleteBlob(snapshot.Objects[wt.Get(handles[5]).Oid!].Blob);

        var ops = await Service().RevertAsync(repo, wt, new[] { "handle:" + handles[4] });
        Assert.Equal(handles[4], Assert.Single(ops).Handle);
        Assert.Equal(1, wt.Scans);
        var left = Assert.Single(StatusService.Compute(repo, wt).Items);
        Assert.Equal(handles[5], left.Handle);
    }
}
