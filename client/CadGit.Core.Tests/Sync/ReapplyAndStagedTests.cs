using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Sync;

/// <summary>
/// "Áp lại HEAD" không vẽ trùng và đếm đúng thay đổi sẽ mất;
/// clone, init bỏ dở không để lại kho. Dữ liệu là fixture tự dựng.
/// </summary>
public class ReapplyAndStagedTests : IDisposable
{
    private const string Oid1 = "00000001-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private const string Oid2 = "00000002-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private const string Oid3 = "00000003-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private static readonly CommitAuthor Author = new CommitAuthor(1, "a");
    private static readonly string[] All = { "A", "B" };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cadgit sync", "áp lại " + Guid.NewGuid().ToString("N"));
    private readonly FakeCadGitClient _fake = new FakeCadGitClient();
    private readonly CadGit.Core.Sync.SyncService _service;
    private readonly string _drawing;
    private readonly LocalRepo _repo;
    private JsonWorkingTree _wt;

    public ReapplyAndStagedTests()
    {
        Directory.CreateDirectory(_dir);
        _service = new CadGit.Core.Sync.SyncService(_fake, NullSyncUi.Instance);
        _drawing = Path.Combine(_dir, "bản vẽ.json");
        _repo = LocalRepo.Init(Path.Combine(_dir, "kho.cadgit"), Config());
        _wt = JsonWorkingTree.Create(_drawing, "m");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static RepoConfig Config() => new RepoConfig
    {
        Remote = new RemoteConfig { Url = "http://fake", Owner = "a", Repo = "r" },
        TrackedLayers = new List<string>(All),
        Units = "m",
        AutoSave = true,
        Format = 1,
    };

    private static JObject Line(string handle, string? oid, double x2, string layer = "A")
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

    /// <summary>Đặt lại toàn bộ bản vẽ (như người dùng sửa, hay như UNDO): điểm đồng bộ do test chọn.</summary>
    private void Draw(string? sync, string colorB, params JObject[] entities)
    {
        JObject Layer(string name, string color) => new JObject
        {
            ["name"] = name,
            ["props"] = new JObject { ["color"] = color, ["linetype"] = "continuous", ["lineweight"] = "default" },
        };
        File.WriteAllText(_drawing, new JObject
        {
            ["format"] = JsonWorkingTree.FormatTag,
            ["units"] = "m",
            ["syncCommit"] = sync == null ? JValue.CreateNull() : new JValue(sync),
            ["layers"] = new JObject { ["A"] = Layer("A", "aci:7"), ["B"] = Layer("B", colorB) },
            ["entities"] = new JArray(entities),
        }.ToString(Formatting.None) + "\n");
        _wt = JsonWorkingTree.Open(_drawing);
    }

    private Task<string> Commit(string message) => _service.CommitAsync(_repo, _wt, null, message, Author);

    private int Reapply()
    {
        var plan = ReapplyPlanner.Build(_repo, _wt, _repo.Refs.ReadHead().Hash!);
        ReapplyPlanner.Apply(_repo, _wt, plan);
        return plan.LostCount;
    }

    private void RequireClean(int entities)
    {
        Assert.Equal(entities, _wt.ListEntities(All).Count);
        Assert.Empty(StatusService.Compute(_repo, _wt).Items);
    }


    [Fact]
    public async Task HoanTacCommit_EntityMatOid_GhepLai_KhongVeTrung()
    {
        Draw(null, "aci:7", Line("101", Oid1, 5));
        var first = await Commit("goc");
        Draw(first, "aci:7", Line("101", Oid1, 5), Line("102", null, 6), Line("103", null, 9, "B"), Line("104", null, 9, "B"));
        await Commit("them ba duong");
        // U: oid và điểm đồng bộ của lần commit thứ hai mất, hình còn nguyên.
        Draw(first, "aci:7", Line("101", Oid1, 5), Line("102", null, 6), Line("103", null, 9, "B"), Line("104", null, 9, "B"));

        Assert.Equal(0, Reapply());

        RequireClean(4);
        Assert.Equal(4, _wt.ListEntities(All).Select(e => e.Oid).Distinct().Count());
        Assert.Equal("102", _wt.ListEntities(All).Single(e => e.LayerKey == "A" && e.Oid != Oid1).Handle);
    }

    [Fact]
    public async Task CungNoiDungKhacLayer_KhongGhep()
    {
        Draw(null, "aci:7", Line("101", Oid1, 5));
        await Commit("goc");
        Draw(null, "aci:7", Line("201", null, 5, "B"));
        Assert.Equal(0, Reapply());
        var now = _wt.ListEntities(All);
        Assert.Equal(2, now.Count);
        Assert.Null(now.Single(e => e.Handle == "201").Oid);
    }

    [Fact]
    public async Task DemThayDoiSeMat_SuaXoaVaLayer_KhongTinhEntityMoi()
    {
        Draw(null, "aci:7", Line("101", Oid1, 5), Line("102", Oid2, 6), Line("103", Oid3, 7));
        var first = await Commit("goc");
        Draw(first, "aci:7", Line("101", Oid1, 5), Line("102", Oid2, 6), Line("103", Oid3, 70));
        await Commit("sua 3");
        // Bản vẽ ở commit đầu; sửa 1, xóa 2, đổi màu layer B, vẽ thêm một đường. Oid3 chỉ là bản cũ: không phải mất.
        Draw(first, "aci:1", Line("101", Oid1, 55), Line("103", Oid3, 7), Line("200", null, 9));

        Assert.Equal(3, Reapply());

        var status = StatusService.Compute(_repo, _wt).Items;
        Assert.Equal(StatusKind.New, Assert.Single(status).Kind);
        Assert.Equal("200", status[0].Handle);
    }

    [Fact]
    public async Task KhongBietGoc_MoiChoGhiDeDeuTinhLaMat()
    {
        Draw(null, "aci:7", Line("101", Oid1, 5));
        await Commit("goc");
        Draw(new string('a', 64), "aci:7", Line("101", Oid1, 6));
        Assert.Equal(1, Reapply());
        RequireClean(1);
    }

    [Fact]
    public async Task LayerVuaBoTheoDoi_KhongVeTrungObjectCuaNo()
    {
        Draw(null, "aci:7", Line("101", Oid1, 5), Line("102", Oid2, 6, "B"));
        await Commit("goc");
        _repo.Config.TrackedLayers.Remove("B");
        Draw(null, "aci:7", Line("101", Oid1, 5), Line("102", Oid2, 6, "B"));
        Assert.Equal(0, Reapply());
        Assert.Equal(2, _wt.ListEntities(All).Count);
    }

    [Fact]
    public async Task GhepLaiEntityDungMuon_KhongDungThemCayHinh()
    {
        Draw(null, "aci:7", Line("101", null, 5), Line("102", null, 6));
        var head = await Commit("goc");
        Draw(null, "aci:7", Line("101", null, 5), Line("102", null, 6));
        var lazy = new LazyWt(_wt);

        var plan = ReapplyPlanner.Build(_repo, lazy, head);

        Assert.Equal(2, plan.Adopted.Count);
        Assert.Empty(plan.Operations);
        // Mỗi entity một lần, để tính mã băm: cây hình của khối nặng nên không được giữ.
        Assert.Equal(2, lazy.GeomBuilds);
    }

    /// <summary>Bọc working tree, trả entity dựng hình muộn và đếm số lần dựng.</summary>
    private sealed class LazyWt : IWorkingTree
    {
        private readonly IWorkingTree _inner;
        public int GeomBuilds;
        public LazyWt(IWorkingTree inner) { _inner = inner; }
        public string Units => _inner.Units;
        public IReadOnlyDictionary<string, LayerInfo> ListLayers() => _inner.ListLayers();
        public IReadOnlyList<WtEntity> ListEntities(IReadOnlyCollection<string> trackedLayerKeys) =>
            _inner.ListEntities(trackedLayerKeys).Select(e => new WtEntity(e.Handle, e.LayerKey, e.Oid, e.Type,
                () =>
                {
                    GeomBuilds++;
                    return (JObject)e.Geom!.DeepClone();
                },
                () => (JObject)e.Props!.DeepClone())).ToList();
        public void AssignOid(string handle, string oid) => _inner.AssignOid(handle, oid);
        public void AssignOids(IReadOnlyList<KeyValuePair<string, string>> assignments) => _inner.AssignOids(assignments);
        public void ApplyOperations(IReadOnlyList<WtOperation> ops) => _inner.ApplyOperations(ops);
        public string? ReadSyncCommit() => _inner.ReadSyncCommit();
        public void WriteSyncCommit(string? commit) => _inner.WriteSyncCommit(commit);
    }


    private string Target => Path.Combine(_dir, "moi.dwg.cadgit");

    private string[] Leftovers() => Directory.GetFileSystemEntries(_dir, "moi.dwg.cadgit*");

    [Fact]
    public async Task CloneKhoTrong_KhongDeLaiThuMuc()
    {
        await Assert.ThrowsAsync<CoreException>(async () =>
        {
            using (var staged = StagedRepo.Create(Target, Config()))
            {
                Assert.False(Directory.Exists(Target));
                await _service.CloneFetchAsync(staged.Repo, "a", "r", await _fake.GetRepoAsync("a", "r"));
                staged.Publish();
                staged.Complete();
            }
        });
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task CloneXong_ThanhKhoDungDuoc()
    {
        Draw(null, "aci:7", Line("101", Oid1, 5));
        var head = await Commit("goc");
        await _service.PushAsync(_repo);
        LocalRepo cloned;
        using (var staged = StagedRepo.Create(Target, Config()))
        {
            await _service.CloneFetchAsync(staged.Repo, "a", "r", await _fake.GetRepoAsync("a", "r"));
            cloned = staged.Publish();
            staged.Complete();
        }
        Assert.Equal(new[] { Target }, Leftovers());
        Assert.Equal(Path.GetFullPath(Target), cloned.RepoDir);
        Assert.Equal(head, cloned.Refs.ReadHead().Hash);
        Assert.Single(cloned.LoadSnapshot(head).Objects);
    }

    [Fact]
    public void ApLoiSauKhiDaDoiTen_CungXoa()
    {
        using (var staged = StagedRepo.Create(Target, Config()))
        {
            staged.Publish();
            Assert.True(Directory.Exists(Target));
        }
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void DichDaCoKho_TuChoi_KhongDungToiKhoCu()
    {
        LocalRepo.Init(Target, Config());
        File.WriteAllText(Path.Combine(Target, "dau"), "x");
        using (var staged = StagedRepo.Create(Target, Config()))
            Assert.Throws<CoreException>(() => staged.Publish());
        Assert.Equal(new[] { Target }, Leftovers());
        Assert.True(File.Exists(Path.Combine(Target, "dau")));
    }
}
