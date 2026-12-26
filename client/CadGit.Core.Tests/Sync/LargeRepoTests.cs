using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Tests.Repo;
using CadGit.Core.Tests.Wt;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Sync;

/// <summary>ghi object không băm lại, đọc và gửi theo lô, đúng thứ tự phụ thuộc.</summary>
public class LargeRepoTests : RepoTestBase
{
    private static readonly CommitAuthor Author = new CommitAuthor(1, "a");
    private readonly FakeCadGitClient _fake = new FakeCadGitClient();
    private readonly MemoryWorkingTree _wt = new MemoryWorkingTree();
    private LocalRepo _repo = null!;

    private sealed class RecordingUi : ISyncUi, IProgress<SyncProgress>
    {
        public readonly List<SyncProgress> Seen = new List<SyncProgress>();
        public IProgress<SyncProgress> Progress => this;
        public void Report(SyncProgress value) => Seen.Add(value);
        public void Warn(string message) { }
    }

    private SyncService Setup(int count, ISyncUi? ui = null)
    {
        var config = DefaultConfig();
        config.Remote = new RemoteConfig { Url = "http://fake", Owner = "a", Repo = "r" };
        _repo = LocalRepo.Init(RepoDir(), config);
        _wt.AddLayer(new LayerInfo("A", new LayerProps("aci:7", "continuous", "default", null)));
        for (int i = 0; i < count; i++) _wt.Add("A", null, 5.0 + i * 0.001);
        return new SyncService(_fake, ui ?? NullSyncUi.Instance);
    }

    private string ObjectPath(string hash) =>
        Path.Combine(RepoDir(), "objects", hash.Substring(0, 2), hash.Substring(2) + ".json");

    /// <summary>Mọi mã băm phải có trên máy chủ để dùng được `head` (đi theo cây, không dùng code của push).</summary>
    private HashSet<string> Reachable(string head)
    {
        var all = new HashSet<string>();
        var commits = new Stack<string>(new[] { head });
        while (commits.Count > 0)
        {
            var hash = commits.Pop();
            if (!all.Add(hash)) continue;
            var snapshot = _repo.LoadSnapshot(hash);
            foreach (var tree in TreeBuilder.BuildTree(snapshot).Objects) all.Add(tree.Hash);
            foreach (var entry in snapshot.Objects) all.Add(entry.Value.Blob);
            foreach (var parent in _repo.ReadCommit(hash).Parents) commits.Push(parent);
        }
        return all;
    }

    private static IEnumerable<string> ReferencesOf(WireObject o)
    {
        var body = JObject.Parse(o.Body);
        if (o.Kind == "commit") return body["parents"]!.Select(p => (string)p!).Append((string)body["tree"]!);
        if (o.Kind != "tree") return Array.Empty<string>();
        return (body["layers"] ?? body["buckets"] ?? body["objects"])!.Select(pair => (string)pair[1]!);
    }

    [Fact]
    public async Task Commit_KhongBamLai_TepGiongHetPut()
    {
        var service = Setup(300);
        _wt.Add("A", null, 5.0); // trùng nội dung: hai object cùng một blob, một tệp
        var head = await service.CommitAsync(_repo, _wt, null, "goc", Author);

        var snapshot = _repo.LoadSnapshot(head);
        Assert.Equal(301, snapshot.Objects.Count);
        var other = LocalRepo.Init(RepoDir("khac.cadgit"), DefaultConfig());
        foreach (var pair in _repo.Objects.Enumerate())
        {
            // `Put` kiểm chuẩn hóa và tự băm lại: phải ra cùng mã băm và cùng từng byte.
            Assert.Equal(pair.Key, other.Objects.Put(pair.Value, _repo.Objects.Get(pair.Key).Body));
            var relative = Path.Combine("objects", pair.Key.Substring(0, 2), pair.Key.Substring(2) + ".json");
            Assert.Equal(File.ReadAllBytes(Path.Combine(other.RepoDir, relative)), File.ReadAllBytes(ObjectPath(pair.Key)));
        }
        Assert.Equal(300, _repo.Objects.Enumerate().Count(p => p.Value == ObjectKind.Blob));
        Assert.Empty(Directory.GetFiles(Path.Combine(RepoDir(), "objects"), "*.tmp-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Push_ChiaLo_DuObject_DungThuTu_TienDoCuaCaLanPush()
    {
        var ui = new RecordingUi();
        var service = Setup(6000, ui);
        var head = await service.CommitAsync(_repo, _wt, null, "goc", Author);

        var result = await service.PushAsync(_repo);

        var expected = Reachable(head);
        Assert.Equal(expected.Count, result.SentObjects);
        Assert.True(expected.SetEquals(_fake.Objects.Keys));
        Assert.True(_fake.Batches.Count >= 2, "phải chia lô: " + _fake.Batches.Count);
        Assert.All(_fake.Batches, batch => Assert.True(batch.Count <= 5000));
        // Tham chiếu tới object của lô sau thì máy chủ thật từ chối.
        var stored = new HashSet<string>();
        foreach (var batch in _fake.Batches)
        {
            foreach (var o in batch) stored.Add(o.Hash);
            foreach (var o in batch) Assert.All(ReferencesOf(o), reference => Assert.Contains(reference, stored));
        }
        var upload = ui.Seen.Where(p => p.Phase == "upload").ToList();
        Assert.All(upload, p => Assert.Equal(expected.Count, p.Total));
        Assert.Equal(upload.Select(p => p.Done).OrderBy(d => d), upload.Select(p => p.Done));
        Assert.Equal(expected.Count, upload.Last().Done);
    }

    [Fact]
    public async Task Push_DutGiuaChung_LanSauChiGuiPhanConLai()
    {
        var service = Setup(6000);
        var head = await service.CommitAsync(_repo, _wt, null, "goc", Author);
        _fake.BeforePut = call => { if (call == 2) throw new CadGitApiException(0, "network_error", "rot mang"); };

        await Assert.ThrowsAsync<CadGitApiException>(() => service.PushAsync(_repo));
        Assert.Empty(_fake.Refs);
        Assert.Null(_repo.Refs.ReadRemote("main"));
        int already = _fake.Objects.Count;
        Assert.True(already > 0);

        _fake.BeforePut = null;
        var result = await service.PushAsync(_repo);
        Assert.Equal(Reachable(head).Count - already, result.SentObjects);
        Assert.Equal(head, _fake.Refs["refs/heads/main"]);
    }

    [Theory]
    [InlineData(false, "missing_reference")]
    [InlineData(true, "hash_mismatch")]
    public async Task Push_ObjectThieuHoacHong_BaoLoiNhuCu(bool corrupt, string reason)
    {
        var service = Setup(50);
        var head = await service.CommitAsync(_repo, _wt, null, "goc", Author);
        var blob = _repo.LoadSnapshot(head).Objects.Values.First().Blob;
        if (corrupt) File.WriteAllText(ObjectPath(blob), "blob\n{}");
        else File.Delete(ObjectPath(blob));

        var error = await Assert.ThrowsAsync<CoreException>(() => service.PushAsync(_repo));
        Assert.Equal(CoreErrorCode.BadObject, error.Code);
        Assert.Equal(reason, error.Details["reason"] as string);
        Assert.Empty(_fake.Refs);
    }

    [Fact]
    public async Task Push_LichSuCoMerge_CommitChaTruocCommitCon()
    {
        var service = Setup(5);
        var root = await service.CommitAsync(_repo, _wt, null, "goc", Author);
        // head = merge(a, b) và b cũng là cha của a: đảo ngược thứ tự duyệt thì a đứng trước b.
        var snapshot = _repo.LoadSnapshot(root);
        string Next(string blobOid, string time, params string[] extra)
        {
            var objects = snapshot.Objects.Where(p => p.Key != blobOid).ToDictionary(p => p.Key, p => p.Value);
            snapshot = new Snapshot(snapshot.Layers, objects);
            return _repo.CreateCommit(snapshot, extra.ToList(), Author, "m", time, "commit");
        }
        var oids = snapshot.Objects.Keys.ToList();
        var b = Next(oids[0], "2026-12-23T00:00:01Z");
        var a = Next(oids[1], "2026-12-23T00:00:02Z");
        var head = Next(oids[2], "2026-12-23T00:00:03Z", b);

        var result = await service.PushAsync(_repo);

        Assert.True(Reachable(head).SetEquals(_fake.Objects.Keys));
        Assert.Equal(head, result.Head);
        Assert.Equal(new[] { root, b, a, head },
            _fake.Batches.SelectMany(batch => batch).Where(o => o.Kind == "commit").Select(o => o.Hash));
    }

    [Fact]
    public async Task Push_Huy_KhongDoiRef()
    {
        var service = Setup(6000);
        await service.CommitAsync(_repo, _wt, null, "goc", Author);
        using var cancel = new CancellationTokenSource();
        _fake.BeforePut = _ => cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PushAsync(_repo, cancel.Token));
        Assert.Empty(_fake.Refs);
    }
}
