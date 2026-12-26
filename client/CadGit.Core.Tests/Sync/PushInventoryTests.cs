#nullable enable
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

/// <summary>push chỉ hỏi server về object khác với commit cha; sau push server có đủ mọi object.</summary>
public class PushInventoryTests : RepoTestBase
{
    private static readonly CommitAuthor Author = new CommitAuthor(1, "a");
    private static readonly LayerProps Plain = new LayerProps("aci:7", "continuous", "default", null);
    private readonly FakeCadGitClient _fake = new FakeCadGitClient();
    private readonly LocalRepo _repo;
    private readonly Dictionary<string, LayerInfo> _layers = new();
    private readonly Dictionary<string, SnapshotObject> _objects = new();
    private int _clock;

    public PushInventoryTests()
    {
        var config = DefaultConfig();
        config.Remote = new RemoteConfig { Url = "http://fake", Owner = "a", Repo = "r" };
        _repo = LocalRepo.Init(RepoDir(), config);
        foreach (var name in new[] { "A", "B", "C" }) _layers[name] = new LayerInfo(name, Plain);
    }

    private SyncService Service => new SyncService(_fake, NullSyncUi.Instance);

    // Oid rải đều 32 bucket mỗi layer (mỗi bucket là một lần ghi đẩy xuống đĩa).
    private static string Oid(int i) => (i % 32).ToString("x2") + "2a9c10-7b1e-4d2a-9c55-" + i.ToString("x12");

    private void Put(int i, string layer, double x)
    {
        var line = MemoryWorkingTree.Line("1", layer, null, x);
        var (body, hash) = EntityConverter.ToBlob(new JObject { ["type"] = line.Type, ["geom"] = line.Geom, ["props"] = line.Props });
        _repo.Objects.Put(ObjectKind.Blob, body);
        _objects[Oid(i)] = new SnapshotObject(layer, hash);
    }

    private void Fill(int count)
    {
        for (int i = 0; i < count; i++) Put(i, i % 2 == 0 ? "A" : "B", 5 + i);
    }

    private string Commit(params string[] extraParents)
    {
        var snapshot = new Snapshot(new Dictionary<string, LayerInfo>(_layers), new Dictionary<string, SnapshotObject>(_objects));
        var time = new DateTime(2026, 12, 24).AddSeconds(_clock++).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        return _repo.CreateCommit(snapshot, extraParents.ToList(), Author, "m" + _clock, time, "commit");
    }

    /// <summary>Đưa trạng thái đang soạn về đúng snapshot của `commit`.</summary>
    private void Load(string commit)
    {
        var snapshot = _repo.LoadSnapshot(commit);
        _layers.Clear();
        _objects.Clear();
        foreach (var p in snapshot.Layers) _layers[p.Key] = p.Value;
        foreach (var p in snapshot.Objects) _objects[p.Key] = p.Value;
    }

    private async Task<string> SwitchTo(string branch, string commit)
    {
        await Service.BranchAsync(_repo, branch);
        _repo.Refs.WriteBranch(branch, commit, "test");
        _repo.Refs.SetHeadToBranch(branch, "test");
        Load(commit);
        return commit;
    }

    private static HashSet<string> TreeOf(LocalRepo repo, string commit)
    {
        var snapshot = repo.LoadSnapshot(commit);
        var all = new HashSet<string>(TreeBuilder.BuildTree(snapshot).Objects.Select(o => o.Hash));
        all.UnionWith(snapshot.Objects.Values.Select(o => o.Blob));
        return all;
    }

    private static string Text(LocalRepo repo, string commit) =>
        SnapshotValidator.ToJObject(repo.LoadSnapshot(commit)).ToString();

    /// <summary>
    /// Push; trả các mã đã hỏi. Kiểm: mỗi lô không tham chiếu tới object server chưa có (server thật từ
    /// chối), và người khác clone được đúng snapshot của mọi commit.
    /// </summary>
    private async Task<List<string>> PushAndCheck(SyncService? service = null)
    {
        var stored = new HashSet<string>(_fake.Objects.Keys);
        _fake.Asked.Clear();
        _fake.Batches.Clear();
        var result = await (service ?? Service).PushAsync(_repo);
        var asked = _fake.Asked.ToList();
        foreach (var o in _fake.Batches.SelectMany(batch => batch))
        {
            var body = JObject.Parse(o.Body);
            var references = o.Kind == "commit" ? body["parents"]!.Select(p => (string)p!).Append((string)body["tree"]!)
                : o.Kind == "tree" ? (body["layers"] ?? body["buckets"] ?? body["objects"])!.Select(pair => (string)pair[1]!)
                : Array.Empty<string>();
            Assert.All(references, reference => Assert.Contains(reference, stored));
            stored.Add(o.Hash);
        }

        Assert.Equal(result.Head, _fake.Refs["refs/heads/" + _repo.Refs.ReadHead().Branch]);
        var other = LocalRepo.Init(RepoDir("clone " + Guid.NewGuid().ToString("N")), DefaultConfig());
        _fake.DefaultBranch = _repo.Refs.ReadHead().Branch!;
        await Service.CloneAsync(other, new MemoryWorkingTree(), "a", "r");
        foreach (var commit in other.Log(result.Head, null))
        {
            Assert.All(TreeOf(other, commit), hash => Assert.True(other.Objects.Has(hash)));
        }
        return asked;
    }

    private async Task<string> PushBase(int count = 300)
    {
        Fill(count);
        var head = Commit();
        await Service.PushAsync(_repo);
        return head;
    }

    private string ObjectPath(string hash) =>
        Path.Combine(RepoDir(), "objects", hash.Substring(0, 2), hash.Substring(2) + ".json");

    [Theory]
    [InlineData(300)]
    [InlineData(1500)]
    public async Task Sua1Object_ChiHoiPhanThayDoi(int count)
    {
        await PushBase(count);
        Put(4, "A", 9999);
        var head = Commit();

        var asked = await PushAndCheck();

        // Hỏi riêng 2 commit khi đi lùi, rồi blob, bucket, layer, root, commit.
        Assert.Equal(7, asked.Count);
        Assert.Equal(head, asked[^1]);
        Assert.Equal(_repo.ReadCommit(head).Tree, asked[^2]);
        Assert.Equal(_objects[Oid(4)].Blob, asked[2]);
        Assert.Equal(5, _fake.Batches.Sum(b => b.Count));
    }

    [Theory]
    [InlineData("them", 5)]
    [InlineData("xoa", 4)]
    [InlineData("chuyen layer", 6)]
    [InlineData("thuoc tinh layer", 3)]
    [InlineData("lam rong layer", 3)]
    [InlineData("xoa layer", 2)]
    [InlineData("doi ten layer", 3)]
    public async Task ThayDoi_NguoiKhacCloneDuoc(string change, int expected)
    {
        await PushBase();
        if (change == "them") Put(1024, "A", 9999);
        if (change == "xoa") _objects.Remove(Oid(4));
        if (change == "chuyen layer") _objects[Oid(4)] = new SnapshotObject("B", _objects[Oid(4)].Blob);
        if (change == "thuoc tinh layer") _layers["A"] = new LayerInfo("A", new LayerProps("aci:3", "continuous", "default", null));
        if (change == "lam rong layer" || change == "xoa layer")
        {
            foreach (var oid in _objects.Where(p => p.Value.Layer == "A").Select(p => p.Key).ToList()) _objects.Remove(oid);
        }
        if (change == "xoa layer") _layers.Remove("A");
        if (change == "doi ten layer")
        {
            _layers.Remove("A");
            _layers["D"] = new LayerInfo("D", Plain);
            foreach (var p in _objects.Where(p => p.Value.Layer == "A").ToList()) _objects[p.Key] = new SnapshotObject("D", p.Value.Blob);
        }
        Commit();

        var asked = await PushAndCheck();

        Assert.Equal(expected, asked.Count - 2);
    }

    [Fact]
    public async Task NhieuCommitChuaGui_QuayLaiNoiDungCuHonBien()
    {
        await PushBase();
        var oldBlob = _objects[Oid(4)].Blob;
        Put(4, "A", 7777);
        Commit();
        await PushAndCheck();

        Put(5, "B", 8888); // layer A giữ nguyên ở commit này, đổi ở commit sau
        Commit();
        Put(4, "A", 9);
        Assert.Equal(oldBlob, _objects[Oid(4)].Blob);
        Put(6, "A", 6666);
        Commit();
        Put(5, "B", 10); // về đúng cây layer B của biên
        Commit();

        var asked = await PushAndCheck();

        // 4 mã khi đi lùi; 3 commit và 3 root; commit 1 và 3 mỗi cái layer + bucket + blob; commit 2
        // layer + 2 bucket + 2 blob. Commit 3 về cây của biên nên hỏi thừa 3 mã, vô hại.
        Assert.Equal(4 + 6 + 3 + 5 + 3, asked.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MergeHaiCha(bool bothOnServer)
    {
        var root = await PushBase();
        await SwitchTo("phu", root);
        Put(5, "B", 8888);
        Put(1025, "C", 1);
        var side = Commit();
        if (bothOnServer) await PushAndCheck();

        _repo.Refs.SetHeadToBranch("main", "test");
        Load(root);
        Put(4, "A", 9999);
        Commit();
        await PushAndCheck();
        Put(5, "B", 8888);
        Put(1025, "C", 1);
        var merge = Commit(side);

        var asked = await PushAndCheck();

        Assert.Equal(2, _repo.ReadCommit(merge).Parents.Count);
        if (bothOnServer)
        {
            // Hai phía sửa layer khác nhau: chỉ root và commit là mới.
            Assert.Equal(new[] { _repo.ReadCommit(merge).Tree, merge }, asked.Skip(3));
        }
        else Assert.True(asked.Count <= 15, "đã hỏi " + asked.Count);
    }

    [Fact]
    public async Task NhanhMoiTuCommitServerDaCo()
    {
        var root = await PushBase();
        await SwitchTo("moi", root);
        Put(4, "A", 9999);
        Commit();
        Assert.Equal(7, (await PushAndCheck()).Count);
    }

    [Fact]
    public async Task PushLanDau_LietKeDu()
    {
        Fill(300);
        var head = Commit();
        var asked = await PushAndCheck();
        Assert.True(TreeOf(_repo, head).Append(head).ToHashSet().SetEquals(asked));
    }

    [Fact]
    public async Task DutGiuaChung_PushLaiDu()
    {
        await PushBase();
        Put(4, "A", 9999);
        Commit();
        Put(5, "B", 8888);
        Commit();
        // Object đã tới nơi nhưng đứt trước khi đổi ref: commit đã có trên server mà chưa ref nào trỏ tới.
        var head = _repo.Refs.ReadHead().Hash!;
        await Service.PushAsync(_repo);
        _fake.Refs["refs/heads/main"] = _repo.ReadCommit(_repo.ReadCommit(head).Parents[0]).Parents[0];
        Put(6, "A", 7777);
        Commit();
        Assert.Equal(7, (await PushAndCheck()).Count);
    }

    private sealed class PromptUi : ISyncUi, IForeignLayerPrompt
    {
        public readonly List<string> Warnings = new List<string>();
        public IProgress<SyncProgress> Progress => NullSyncUi.Instance.Progress;
        public void Warn(string message) => Warnings.Add(message);
        public Task<bool> ConfirmForeignLayersAsync(IReadOnlyList<ForeignLayerInfo> layers, CancellationToken ct) => Task.FromResult(true);
    }

    [Theory]
    [InlineData("root", false)]
    [InlineData("root", true)]
    [InlineData("layer", false)]
    [InlineData("bucket", false)]
    [InlineData("commit", false)]
    [InlineData("hong", false)]
    public async Task KhoCucBoThieuCayBien_VanPushDung(string missing, bool prompt)
    {
        var root = await PushBase();
        var tree = _repo.ReadCommit(root).Tree;
        var layer = (string)JObject.Parse(_repo.Objects.Get(tree).Body)["layers"]!.First(p => (string)p[0]! == "A")[1]!;
        var bucket = (string)JObject.Parse(_repo.Objects.Get(layer).Body)["buckets"]!.First(p => (string)p[0]! == "04")[1]!;
        Put(4, "A", 9999);
        Commit();
        if (missing == "hong") File.WriteAllText(ObjectPath(layer), "tree\n{}");
        else File.Delete(ObjectPath(missing == "root" ? tree : missing == "layer" ? layer : missing == "bucket" ? bucket : root));

        var ui = new PromptUi();
        var asked = await PushAndCheck(prompt ? new SyncService(_fake, ui) : null);

        if (missing == "root") Assert.True(TreeOf(_repo, _repo.Refs.ReadHead().Hash!).IsSubsetOf(asked));
        Assert.Equal(prompt ? 1 : 0, ui.Warnings.Count);
    }
}
