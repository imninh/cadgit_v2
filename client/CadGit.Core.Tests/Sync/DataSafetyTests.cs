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
/// không làm mất việc đang làm.
/// Dữ liệu là fixture tự dựng (Line, LWPolyline trên layer A, B).
/// </summary>
public class DataSafetyTests : IDisposable
{
    private const string Suffix = "-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private const string Oid1 = "00000001" + Suffix;
    private const string Oid2 = "00000002" + Suffix;
    private const string Oid3 = "00000003" + Suffix;
    private const string Oid4 = "00000004" + Suffix;
    private static readonly CommitAuthor Author = new CommitAuthor(1, "a");
    private static readonly string[] All = { "A", "B" };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cadgit sync", "an toàn " + Guid.NewGuid().ToString("N"));
    private readonly FakeCadGitClient _fake = new FakeCadGitClient();
    private readonly CadGit.Core.Sync.SyncService _service;

    public DataSafetyTests()
    {
        Directory.CreateDirectory(_dir);
        _service = new CadGit.Core.Sync.SyncService(_fake, NullSyncUi.Instance);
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

    private sealed class Side
    {
        public LocalRepo Repo = null!;
        public JsonWorkingTree Wt = null!;
        public string Path = string.Empty;
        public string Head => Repo.Refs.ReadHead().Hash!;
        public string Text => File.ReadAllText(Path);
        public StatusResult Status() => StatusService.Compute(Repo, Wt);
        public WtEntity? ByOid(string oid) => Wt.ListEntities(All).FirstOrDefault(e => e.Oid == oid);
        public WtEntity? ByHandle(string handle) => Wt.ListEntities(All).FirstOrDefault(e => e.Handle == handle);
    }

    private Side NewSide(string name)
    {
        var path = Path.Combine(_dir, name + ".json");
        return new Side
        {
            Repo = LocalRepo.Init(Path.Combine(_dir, name + ".cadgit"), new RepoConfig
            {
                Remote = new RemoteConfig { Url = "http://fake", Owner = "a", Repo = "r" },
                TrackedLayers = new List<string>(All),
                Units = "m",
                AutoSave = true,
                Format = 1,
            }),
            Wt = JsonWorkingTree.Create(path, "m"),
            Path = path,
        };
    }

    private static JObject Entity(string handle, string layer, string? oid, string type, JObject geom)
    {
        var entry = new JObject
        {
            ["handle"] = handle,
            ["layer"] = layer,
            ["type"] = type,
            ["geom"] = geom,
            ["props"] = new JObject { ["color"] = "bylayer", ["linetype"] = "bylayer", ["lineweight"] = "bylayer" },
        };
        if (oid != null) entry["xdata"] = new JObject { ["oid"] = oid };
        return entry;
    }

    private static JObject Line(string handle, string? oid, double x2, string layer = "A") =>
        Entity(handle, layer, oid, "Line", new JObject { ["start"] = new JArray(1.0, 2.0, 0.0), ["end"] = new JArray(x2, 2.0, 0.0) });

    private static JObject BigPolyline(string handle, string? oid, int vertices) =>
        Entity(handle, "A", oid, "LWPolyline", new JObject
        {
            ["vertices"] = new JArray(Enumerable.Range(0, vertices).Select(i => new JArray((double)i, 0.0, 0.0, 0.0, 0.0))),
        });

    private static string BlobAt(double x2)
    {
        var line = Line("x", null, x2);
        line.Remove("handle");
        line.Remove("layer");
        return EntityConverter.ToBlob(line).Hash;
    }

    private static string BlobOf(WtEntity? entity)
    {
        Assert.NotNull(entity);
        return EntityConverter.ToBlob(entity!.ToWorkingTreeObject()).Hash;
    }

    private static void Draw(Side side, params JObject[] entities) => DrawWithColors(side, "aci:7", "aci:7", entities);

    private static void DrawWithColors(Side side, string colorA, string colorB, params JObject[] entities)
    {
        JObject Layer(string name, string color) => new JObject
        {
            ["name"] = name,
            ["props"] = new JObject { ["color"] = color, ["linetype"] = "continuous", ["lineweight"] = "default" },
        };
        var sync = side.Wt.ReadSyncCommit();
        var doc = new JObject
        {
            ["format"] = JsonWorkingTree.FormatTag,
            ["units"] = "m",
            ["syncCommit"] = sync == null ? JValue.CreateNull() : new JValue(sync),
            ["layers"] = new JObject { ["A"] = Layer("A", colorA), ["B"] = Layer("B", colorB) },
            ["entities"] = new JArray(entities),
        };
        File.WriteAllText(side.Path, doc.ToString(Formatting.None) + "\n");
        side.Wt = JsonWorkingTree.Open(side.Path);
    }

    private Task<string> Commit(Side side, string message) =>
        _service.CommitAsync(side.Repo, side.Wt, null, message, Author);

    /// <summary>
    /// Kho chung có 4 Line (x2 = 5, 6, 7, 8). A sửa Oid1 thành 50 và đẩy lên;
    /// B sửa Oid2 thành 60 và commit (chưa push). Pull ở B phải gộp ba chiều.
    /// </summary>
    private async Task<Side> Diverged(double theirs1 = 50.0)
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 6), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await Commit(a, "goc");
        await _service.PushAsync(a.Repo);
        var b = NewSide("b");
        await _service.CloneAsync(b.Repo, b.Wt, "a", "r");
        Draw(a, Line("101", Oid1, theirs1), Line("102", Oid2, 6), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await Commit(a, "A sua 1");
        await _service.PushAsync(a.Repo);
        Draw(b, Line("101", Oid1, 5), Line("102", Oid2, 60), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await Commit(b, "B sua 2");
        return b;
    }

    private async Task RequirePullRejected(Side b, string mentions)
    {
        var head = b.Head;
        var drawing = b.Text;
        var error = await Assert.ThrowsAsync<CoreException>(() => _service.PullAsync(b.Repo, b.Wt, Author));
        Assert.Equal(CoreErrorCode.DirtyConflict, error.Code);
        Assert.Contains(mentions, error.Message);
        Assert.Equal(head, b.Head);
        Assert.Null(b.Repo.ReadMergeHead());
        Assert.Empty(b.Repo.ReadConflicts());
        Assert.Equal(drawing, b.Text);
    }

    // ---------------------------------------------------------------- A1

    [Fact]
    public async Task A1_PullGop_SuaDoTrungObjectCuaHo_TuChoi_KhongGhiGi()
    {
        var b = await Diverged();
        Draw(b, Line("101", Oid1, 99), Line("102", Oid2, 60), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await RequirePullRejected(b, Oid1);
    }

    [Fact]
    public async Task A1_PullGop_XoaDoTrungObjectCuaHo_TuChoi()
    {
        var b = await Diverged();
        Draw(b, Line("102", Oid2, 60), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await RequirePullRejected(b, Oid1);
    }

    [Fact]
    public async Task A1_PullGop_SuaDoObjectKhac_GiuNguyen_KhongVaoCommitGop()
    {
        var b = await Diverged();
        // Sửa Oid3, xóa Oid4, vẽ thêm một Line, đổi màu layer B: đều chưa commit.
        DrawWithColors(b, "aci:7", "aci:1", Line("101", Oid1, 5), Line("102", Oid2, 60), Line("103", Oid3, 77), Line("200", null, 9));

        var pulled = await _service.PullAsync(b.Repo, b.Wt, Author);

        Assert.Equal(PullOutcome.Merged, pulled.Outcome);
        Assert.Equal(BlobAt(50), BlobOf(b.ByOid(Oid1)));
        Assert.Equal(BlobAt(60), BlobOf(b.ByOid(Oid2)));
        Assert.Equal(BlobAt(77), BlobOf(b.ByOid(Oid3)));
        Assert.Null(b.ByOid(Oid4));
        Assert.Equal(BlobAt(9), BlobOf(b.ByHandle("200")));
        Assert.Equal("aci:1", b.Wt.ListLayers()["B"].Props.Color);

        var merged = b.Repo.LoadSnapshot(pulled.Head);
        Assert.Equal(BlobAt(7), merged.Objects[Oid3].Blob);
        Assert.Equal(BlobAt(8), merged.Objects[Oid4].Blob);
        Assert.Equal(4, merged.Objects.Count);
        Assert.Equal(
            new[] { "deleted", "layer-modified", "modified", "new" },
            b.Status().Items.Select(i => i.Kind).OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task A1_PullGop_BanCopyDungTruoc_BanGocVanNhanSuaCuaHo()
    {
        var b = await Diverged();
        // Bản copy (cùng oid, handle khác) đứng trước bản gốc trong danh sách.
        Draw(b, Line("1FF", Oid1, 55), Line("101", Oid1, 5), Line("102", Oid2, 60), Line("103", Oid3, 7), Line("104", Oid4, 8));
        b.Repo.WriteIndex(new Dictionary<string, IndexEntry>
        {
            [Oid1] = new IndexEntry { Handle = 0x101, Layer = "A", Blob = BlobAt(5) },
        });

        var pulled = await _service.PullAsync(b.Repo, b.Wt, Author);

        Assert.Equal(PullOutcome.Merged, pulled.Outcome);
        Assert.Equal(BlobAt(50), BlobOf(b.ByHandle("101")));
        Assert.Equal(BlobAt(55), BlobOf(b.ByHandle("1FF")));
    }

    [Fact]
    public async Task A1_PullGopCoXungDot_SuaDoTrungXungDot_TuChoi()
    {
        var b = await Diverged();
        Draw(b, Line("101", Oid1, 51), Line("102", Oid2, 60), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await Commit(b, "B cung sua 1");
        Draw(b, Line("101", Oid1, 52), Line("102", Oid2, 60), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await RequirePullRejected(b, Oid1);
    }

    /// <summary>
    /// Merge có xung đột: việc dở ở object khác được giữ qua cả bước giải và commit
    /// merge (plan §6.8). P5-22 phải từ chối từ đầu vì CG_RESOLVE khi đó ghi đè cả
    /// bản vẽ; P5-23 bỏ việc ghi đè nên không cần từ chối nữa.
    /// </summary>
    [Fact]
    public async Task A1_PullGopCoXungDot_SuaDoObjectKhac_GiuNguyen_KhongMat()
    {
        var b = await Diverged();
        Draw(b, Line("101", Oid1, 51), Line("102", Oid2, 60), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await Commit(b, "B cung sua 1");
        Draw(b, Line("101", Oid1, 51), Line("102", Oid2, 60), Line("103", Oid3, 77), Line("104", Oid4, 8));

        var pulled = await _service.PullAsync(b.Repo, b.Wt, Author);
        Assert.Equal(PullOutcome.Conflicts, pulled.Outcome);
        Assert.Equal(BlobAt(77), BlobOf(b.ByOid(Oid3)));
        await _service.ResolveAsync(b.Repo, b.Wt, new Dictionary<string, ConflictChoice> { [Oid1] = ConflictChoice.TakeTheirs });
        Assert.Equal(BlobAt(77), BlobOf(b.ByOid(Oid3)));
        var merge = await _service.FinishMergeAsync(b.Repo, b.Wt, "gop", Author);

        Assert.Equal(BlobAt(50), BlobOf(b.ByOid(Oid1)));
        Assert.Equal(BlobAt(77), BlobOf(b.ByOid(Oid3)));
        Assert.Equal(BlobAt(7), b.Repo.LoadSnapshot(merge).Objects[Oid3].Blob);
        var item = Assert.Single(b.Status().Items);
        Assert.Equal(StatusKind.Modified, item.Kind);
        Assert.Equal(Oid3, item.Oid);
    }

    [Fact]
    public async Task A1_MergeNhanh_TrungThiTuChoi_KhacThiGiu()
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 6), Line("103", Oid3, 7));
        await Commit(a, "goc");
        await _service.BranchAsync(a.Repo, "phu");
        await _service.SwitchAsync(a.Repo, a.Wt, "phu");
        Draw(a, Line("101", Oid1, 50), Line("102", Oid2, 6), Line("103", Oid3, 7));
        await Commit(a, "phu sua 1");
        await _service.SwitchAsync(a.Repo, a.Wt, "main");
        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 60), Line("103", Oid3, 7));
        var head = await Commit(a, "main sua 2");

        Draw(a, Line("101", Oid1, 99), Line("102", Oid2, 60), Line("103", Oid3, 7));
        var error = await Assert.ThrowsAsync<CoreException>(() => _service.MergeAsync(a.Repo, a.Wt, "phu", Author));
        Assert.Equal(CoreErrorCode.DirtyConflict, error.Code);
        Assert.Equal(head, a.Head);
        Assert.Equal(BlobAt(99), BlobOf(a.ByOid(Oid1)));

        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 60), Line("103", Oid3, 77));
        var merged = await _service.MergeAsync(a.Repo, a.Wt, "phu", Author);
        Assert.Equal(PullOutcome.Merged, merged.Outcome);
        Assert.Equal(BlobAt(50), BlobOf(a.ByOid(Oid1)));
        Assert.Equal(BlobAt(77), BlobOf(a.ByOid(Oid3)));
        var item = Assert.Single(a.Status().Items);
        Assert.Equal(Oid3, item.Oid);
    }

    // ---------------------------------------------------------------- A6

    /// <summary>main và nhánh "phu"; "phu" có thêm một commit chưa gộp, đang đứng ở main.</summary>
    private async Task<(Side Side, string Phu)> UnmergedBranch()
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5));
        await Commit(a, "goc");
        await _service.BranchAsync(a.Repo, "phu");
        await _service.SwitchAsync(a.Repo, a.Wt, "phu");
        Draw(a, Line("101", Oid1, 50));
        var phu = await Commit(a, "phu sua 1");
        await _service.SwitchAsync(a.Repo, a.Wt, "main");
        return (a, phu);
    }

    [Fact]
    public async Task A6_TaoNhanhTrungTen_TuChoi_NhanhCuGiuNguyen()
    {
        var (a, phu) = await UnmergedBranch();
        var error = await Assert.ThrowsAsync<CoreException>(() => _service.BranchAsync(a.Repo, "phu"));
        Assert.Equal(CoreErrorCode.InvalidSnapshot, error.Code);
        Assert.Contains("phu", error.Message);
        Assert.Equal(phu, a.Repo.Refs.ReadBranch("phu"));
    }

    [Fact]
    public async Task A6_XoaNhanhChuaGop_TuChoi_TruKhiXacNhan()
    {
        var (a, phu) = await UnmergedBranch();
        Assert.Throws<CoreException>(() => CadGit.Core.Sync.SyncService.DeleteBranch(a.Repo, "phu"));
        Assert.Equal(phu, a.Repo.Refs.ReadBranch("phu"));
        CadGit.Core.Sync.SyncService.DeleteBranch(a.Repo, "phu", force: true);
        Assert.Null(a.Repo.Refs.ReadBranch("phu"));
    }

    [Fact]
    public async Task A6_XoaNhanhDaGop_HoacDaPush_KhongCanXacNhan()
    {
        var (a, phu) = await UnmergedBranch();
        a.Repo.Refs.WriteRemote("phu", phu);
        CadGit.Core.Sync.SyncService.DeleteBranch(a.Repo, "phu");
        Assert.Null(a.Repo.Refs.ReadBranch("phu"));

        await _service.BranchAsync(a.Repo, "gop");
        CadGit.Core.Sync.SyncService.DeleteBranch(a.Repo, "gop");
        Assert.Null(a.Repo.Refs.ReadBranch("gop"));
    }

    // ---------------------------------------------------------------- B1

    [Theory]
    [InlineData("2AB", "1000")] // bản copy nhiều chữ số hơn, đứng trước theo chuỗi
    [InlineData("64", "100")]   // 0x64 = 100: chuỗi thập phân của bản gốc trùng handle bản copy
    public async Task B1_Copy_BanGocGiuLichSu(string original, string copy)
    {
        var a = NewSide("a");
        Draw(a, Line(original, Oid1, 5));
        await Commit(a, "goc");
        Draw(a, Line(copy, Oid1, 9), Line(original, Oid1, 5));

        var status = a.Status();

        var item = Assert.Single(status.Items);
        Assert.Equal(StatusKind.New, item.Kind);
        Assert.Equal("handle:" + copy, item.Id);
        Assert.Empty(status.Warnings);
    }

    [Fact]
    public async Task B1_Copy_KhongCoIndex_HandleNhoNhatTheoSo()
    {
        var a = NewSide("a");
        Draw(a, Line("2AB", Oid1, 5));
        await Commit(a, "goc");
        a.Repo.WriteIndex(new Dictionary<string, IndexEntry>());
        Draw(a, Line("1000", Oid1, 9), Line("2AB", Oid1, 5));

        var status = a.Status();

        Assert.Equal("handle:1000", Assert.Single(status.Items).Id);
        Assert.Single(status.Warnings);
    }

    // ---------------------------------------------------------------- B11

    [Fact]
    public async Task B11_PolylineQuaNhieuDinh_LaUnsupportedCoLyDo_LenhVanChay()
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5));
        await Commit(a, "goc");
        Draw(a, Line("101", Oid1, 6), BigPolyline("1A2", null, Entities.MaxVertices + 1));

        var status = a.Status();

        var bad = Assert.Single(status.Items, i => i.Kind == StatusKind.Unsupported);
        Assert.Equal("1A2", bad.Handle);
        Assert.False(string.IsNullOrEmpty(bad.Reason));
        Assert.Contains(status.Warnings, w => w.Contains("1A2") && w.Contains(bad.Reason!));
        var head = await Commit(a, "van commit duoc phan con lai");
        Assert.Equal(BlobAt(6), a.Repo.LoadSnapshot(head).Objects[Oid1].Blob);
    }

    /// <summary>Bản vẽ có entity không đọc được: AutoCAD còn handle nhưng không đọc ra hình (và có thể cả oid).</summary>
    private sealed class UnreadableWt : IWorkingTree
    {
        private readonly IWorkingTree _inner;
        private readonly string _handle;
        private readonly bool _knowsOid;
        public readonly List<WtOperation> Applied = new List<WtOperation>();

        public UnreadableWt(IWorkingTree inner, string handle, bool knowsOid)
        {
            _inner = inner;
            _handle = handle;
            _knowsOid = knowsOid;
        }

        public string Units => _inner.Units;
        public IReadOnlyDictionary<string, LayerInfo> ListLayers() => _inner.ListLayers();
        public IReadOnlyList<WtEntity> ListEntities(IReadOnlyCollection<string> trackedLayerKeys) =>
            _inner.ListEntities(trackedLayerKeys).Select(e => e.Handle != _handle ? e
                : new WtEntity(e.Handle, e.LayerKey, _knowsOid ? e.Oid : null, e.Type, null, null, true, "eWasErased")).ToList();
        public void AssignOid(string handle, string oid) => _inner.AssignOid(handle, oid);
        public void AssignOids(IReadOnlyList<KeyValuePair<string, string>> assignments) => _inner.AssignOids(assignments);
        public void ApplyOperations(IReadOnlyList<WtOperation> ops)
        {
            Applied.AddRange(ops);
            _inner.ApplyOperations(ops);
        }
        public string? ReadSyncCommit() => _inner.ReadSyncCommit();
        public void WriteSyncCommit(string? commit) => _inner.WriteSyncCommit(commit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task B11_EntityDocLoi_KhongPhaiDeleted_CommitGiuTrongKho(bool knowsOid)
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 6));
        await Commit(a, "goc");
        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 66));
        var wt = new UnreadableWt(a.Wt, "101", knowsOid);

        var status = StatusService.Compute(a.Repo, wt);

        Assert.DoesNotContain(status.Items, i => i.Kind == StatusKind.Deleted);
        var bad = Assert.Single(status.Items, i => i.Kind == StatusKind.Unsupported);
        Assert.Equal("101", bad.Handle);
        Assert.Equal(Oid1, bad.Oid);
        Assert.Equal("eWasErased", bad.Reason);
        var head = await _service.CommitAsync(a.Repo, wt, null, "sua 2", Author);
        Assert.Equal(BlobAt(5), a.Repo.LoadSnapshot(head).Objects[Oid1].Blob);
        Assert.Equal(BlobAt(66), a.Repo.LoadSnapshot(head).Objects[Oid2].Blob);
    }

    /// <summary>A sửa object `changed` rồi đẩy; B chỉ kém A một commit (pull nhanh).</summary>
    private async Task<Side> Behind(string changed)
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 6));
        await Commit(a, "goc");
        await _service.PushAsync(a.Repo);
        var b = NewSide("b");
        await _service.CloneAsync(b.Repo, b.Wt, "a", "r");
        Draw(a, Line("101", Oid1, changed == Oid1 ? 50 : 5), Line("102", Oid2, changed == Oid2 ? 60 : 6));
        await Commit(a, "A sua");
        await _service.PushAsync(a.Repo);
        return b;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task B11_PullNhanh_EntityDocLoiKhongLienQuan_GiuNguyenEntity(bool knowsOid)
    {
        var b = await Behind(Oid2);
        var handle = b.ByOid(Oid1)!.Handle;
        var wt = new UnreadableWt(b.Wt, handle, knowsOid);

        var pulled = await _service.PullAsync(b.Repo, wt, Author);

        Assert.Equal(PullOutcome.FastForward, pulled.Outcome);
        Assert.Equal(BlobAt(60), BlobOf(b.ByOid(Oid2)));
        Assert.Equal(2, b.Wt.ListEntities(All).Count);
        Assert.DoesNotContain(wt.Applied, op => op.Oid == Oid1 || op.Handle == handle);
    }

    [Fact]
    public async Task B11_PullNhanh_PolylineQuaDinhTrungSuaCuaHo_TuChoi()
    {
        var b = await Behind(Oid1);
        Draw(b, BigPolyline("101", Oid1, Entities.MaxVertices + 1), Line("102", Oid2, 6));
        await RequirePullRejected(b, Oid1);
    }

    [Fact]
    public async Task B11_SwitchNhanh_PolylineQuaDinhKhongLienQuan_GiuNguyen()
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 6));
        await Commit(a, "goc");
        await _service.BranchAsync(a.Repo, "phu");
        await _service.SwitchAsync(a.Repo, a.Wt, "phu");
        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 60));
        await Commit(a, "phu sua 2");
        Draw(a, BigPolyline("101", Oid1, Entities.MaxVertices + 1), Line("102", Oid2, 60));

        await _service.SwitchAsync(a.Repo, a.Wt, "main");

        Assert.Equal(BlobAt(6), BlobOf(a.ByOid(Oid2)));
        Assert.Equal("LWPolyline", a.ByHandle("101")!.Type);
    }
}
