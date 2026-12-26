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
/// merge có xung đột luôn hoàn tất được hoặc hủy được sạch
///. Dữ liệu là fixture tự dựng (Line trên layer A, B).
/// </summary>
public class MergeStateTests : IDisposable
{
    private const string Suffix = "-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private const string Oid1 = "00000001" + Suffix;
    private const string Oid2 = "00000002" + Suffix;
    private const string Oid3 = "00000003" + Suffix;
    private const string Oid4 = "00000004" + Suffix;
    private static readonly CommitAuthor Author = new CommitAuthor(1, "a");
    private static readonly string[] All = { "A", "B", "C" };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cadgit sync", "merge " + Guid.NewGuid().ToString("N"));
    private readonly CadGit.Core.Sync.SyncService _service;

    public MergeStateTests()
    {
        Directory.CreateDirectory(_dir);
        _service = new CadGit.Core.Sync.SyncService(new FakeCadGitClient(), NullSyncUi.Instance);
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

    // ---------------------------------------------------------------- dựng dữ liệu

    private sealed class Side
    {
        public LocalRepo Repo = null!;
        public JsonWorkingTree Wt = null!;
        public string Path = string.Empty;
        public string Head => Repo.Refs.ReadHead().Hash!;
        public List<StatusItem> Status() => StatusService.Compute(Repo, Wt).Items.ToList();
        public WtEntity? ByOid(string oid) => Wt.ListEntities(All).FirstOrDefault(e => e.Oid == oid);
        public WtEntity? ByHandle(string handle) => Wt.ListEntities(All).FirstOrDefault(e => e.Handle == handle);
        public int Count => Wt.ListEntities(All).Count;
        public bool HasFile(string name) => File.Exists(System.IO.Path.Combine(Repo.RepoDir, name));

        /// <summary>Mở lại kho và bản vẽ từ đĩa, như một lệnh hay phiên AutoCAD khác.</summary>
        public void Reopen()
        {
            Repo = LocalRepo.Open(Repo.RepoDir);
            Wt = JsonWorkingTree.Open(Path);
        }
    }

    private Side NewSide(string name)
    {
        var path = Path.Combine(_dir, name + ".json");
        return new Side
        {
            Repo = LocalRepo.Init(Path.Combine(_dir, name + ".cadgit"), new RepoConfig
            {
                Remote = new RemoteConfig { Url = "http://fake", Owner = "a", Repo = "r" },
                TrackedLayers = new List<string> { "A", "B" },
                Units = "m",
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

    private static JObject Insert(string handle) => Entity(handle, "A", null, "Insert", new JObject());

    private static string BlobAt(double x2)
    {
        var line = Line("x", null, x2);
        line.Remove("handle");
        line.Remove("layer");
        return EntityConverter.ToBlob(line).Hash;
    }

    private static string? BlobOf(WtEntity? entity) =>
        entity == null ? null : EntityConverter.ToBlob(entity.ToWorkingTreeObject()).Hash;

    private static void DrawWith(Side side, IReadOnlyDictionary<string, string> layerColors, params JObject[] entities)
    {
        var layers = new JObject();
        foreach (var pair in layerColors)
        {
            layers[pair.Key] = new JObject
            {
                ["name"] = pair.Key,
                ["props"] = new JObject { ["color"] = pair.Value, ["linetype"] = "continuous", ["lineweight"] = "default" },
            };
        }
        var sync = side.Wt.ReadSyncCommit();
        var doc = new JObject
        {
            ["format"] = JsonWorkingTree.FormatTag,
            ["units"] = "m",
            ["syncCommit"] = sync == null ? JValue.CreateNull() : new JValue(sync),
            ["layers"] = layers,
            ["entities"] = new JArray(entities),
        };
        File.WriteAllText(side.Path, doc.ToString(Formatting.None) + "\n");
        side.Wt = JsonWorkingTree.Open(side.Path);
    }

    private static readonly Dictionary<string, string> Plain = new Dictionary<string, string> { ["A"] = "aci:7", ["B"] = "aci:7" };

    private static void Draw(Side side, params JObject[] entities) => DrawWith(side, Plain, entities);

    /// <summary>Sửa bản vẽ hiện có trên đĩa (giữ mọi thứ khác), như người dùng sửa tay.</summary>
    private static void Edit(Side side, Action<JArray> edit)
    {
        var doc = JObject.Parse(File.ReadAllText(side.Path));
        edit((JArray)doc["entities"]!);
        File.WriteAllText(side.Path, doc.ToString(Formatting.None) + "\n");
        side.Wt = JsonWorkingTree.Open(side.Path);
    }

    private static JToken Find(JArray entities, string oid) => entities.First(e => (string?)e["xdata"]?["oid"] == oid);

    private static void MoveEnd(Side side, string oid, double x2) =>
        Edit(side, all => Find(all, oid)["geom"]!["end"] = new JArray(x2, 2.0, 0.0));

    private Task<string> Commit(Side side, string message) =>
        _service.CommitAsync(side.Repo, side.Wt, null, message, Author);

    /// <summary>
    /// Bốn Line (x2 = 5, 6, 7, 8). A sửa Oid1 = 50, Oid2 = 60, Oid4 = 80 và đẩy;
    /// B sửa Oid1 = 51, Oid2 = 61. Pull ở B: xung đột ở Oid1, Oid2; Oid4 gộp tự động.
    /// </summary>
    private async Task<Side> TwoConflicts(params JObject[] extraInB)
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5), Line("102", Oid2, 6), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await Commit(a, "goc");
        await _service.PushAsync(a.Repo);
        var b = NewSide("b");
        await _service.CloneAsync(b.Repo, b.Wt, "a", "r");
        Draw(a, Line("101", Oid1, 50), Line("102", Oid2, 60), Line("103", Oid3, 7), Line("104", Oid4, 80));
        await Commit(a, "A sua");
        await _service.PushAsync(a.Repo);
        Draw(b, Line("101", Oid1, 51), Line("102", Oid2, 61), Line("103", Oid3, 7), Line("104", Oid4, 8));
        await Commit(b, "B sua");
        if (extraInB.Length > 0)
            Edit(b, all => { foreach (var entity in extraInB) all.Add(entity); });
        return b;
    }

    private async Task<Side> Merging(params JObject[] extraInB)
    {
        var b = await TwoConflicts(extraInB);
        var pulled = await _service.PullAsync(b.Repo, b.Wt, Author);
        Assert.Equal(PullOutcome.Conflicts, pulled.Outcome);
        Assert.Equal(2, pulled.Session!.Conflicts.Count);
        return b;
    }

    private Task<Snapshot> Resolve(Side side, params (string Key, ConflictChoice Choice)[] choices) =>
        _service.ResolveAsync(side.Repo, side.Wt, choices.ToDictionary(c => c.Key, c => c.Choice));

    private Task<string> Finish(Side side) => _service.FinishMergeAsync(side.Repo, side.Wt, "gop", Author);

    private static void RequireNoMergeState(Side side)
    {
        Assert.Null(side.Repo.ReadMergeHead());
        Assert.Empty(side.Repo.ReadConflicts());
        foreach (var name in new[] { "MERGE_HEAD", "conflicts.json", "resolutions.json" })
            Assert.False(side.HasFile(name), "còn tệp " + name);
    }

    // ---------------------------------------------------------------- A2

    [Fact]
    public async Task A2_BanVeCoInsert_HoanTatMergeDuoc()
    {
        var b = await Merging(Insert("1AA"));
        var ours = b.Head;
        await Resolve(b, (Oid1, ConflictChoice.TakeTheirs), (Oid2, ConflictChoice.KeepOurs));

        var merge = await Finish(b);

        var snapshot = b.Repo.LoadSnapshot(merge);
        Assert.Equal(new[] { ours, b.Repo.Refs.ReadRemote("main")! }, b.Repo.ReadCommit(merge).Parents);
        Assert.Equal(BlobAt(50), snapshot.Objects[Oid1].Blob);
        Assert.Equal(BlobAt(61), snapshot.Objects[Oid2].Blob);
        Assert.Equal(4, snapshot.Objects.Count);
        Assert.Equal("Insert", b.ByHandle("1AA")!.Type);
        Assert.Equal(StatusKind.Unsupported, Assert.Single(b.Status()).Kind);
        RequireNoMergeState(b);
    }

    // ---------------------------------------------------------------- A3

    [Fact]
    public async Task A3_GiaiTungPhan_CongDon_QuaTungLanMoLai()
    {
        var b = await Merging();
        await Resolve(b, (Oid1, ConflictChoice.TakeTheirs));
        Assert.Equal(Oid2, Assert.Single(b.Repo.ReadConflicts()).Oid);
        b.Reopen();

        await Resolve(b, (Oid2, ConflictChoice.KeepOurs));

        Assert.Empty(b.Repo.ReadConflicts());
        Assert.Equal(BlobAt(50), BlobOf(b.ByOid(Oid1)));
        var snapshot = b.Repo.LoadSnapshot(await Finish(b));
        Assert.Equal(BlobAt(50), snapshot.Objects[Oid1].Blob);
        Assert.Equal(BlobAt(61), snapshot.Objects[Oid2].Blob);
        Assert.Equal(BlobAt(80), snapshot.Objects[Oid4].Blob);
        Assert.Empty(b.Status());
    }

    [Fact]
    public async Task A3_HuyLoiNhan_ApDungLaiKhongChonGi_GiuLuaChonCu()
    {
        var b = await Merging();
        await Resolve(b, (Oid1, ConflictChoice.TakeTheirs), (Oid2, ConflictChoice.TakeTheirs));
        b.Reopen();

        await Resolve(b);

        Assert.Empty(b.Repo.ReadConflicts());
        Assert.Equal(BlobAt(50), BlobOf(b.ByOid(Oid1)));
        Assert.Equal(BlobAt(60), BlobOf(b.ByOid(Oid2)));
    }

    [Fact]
    public async Task A3_GiuCaHai_LanApSauKhongSinhOidMoi()
    {
        var b = await Merging();
        var first = await Resolve(b, (Oid1, ConflictChoice.KeepBoth));
        var both = Assert.Single(first.Objects.Keys, k => k != Oid1 && k != Oid2 && k != Oid3 && k != Oid4);
        b.Reopen();

        await Resolve(b, (Oid2, ConflictChoice.KeepOurs));
        var third = await Resolve(b, (Oid1, ConflictChoice.KeepBoth));

        Assert.Equal(5, third.Objects.Count);
        Assert.Equal(BlobAt(50), third.Objects[both].Blob);
        Assert.Equal(5, b.Count);
        Assert.Equal(BlobAt(50), BlobOf(b.ByOid(both)));
        Assert.Equal(5, b.Repo.LoadSnapshot(await Finish(b)).Objects.Count);
        Assert.Empty(b.Status());
    }

    [Fact]
    public async Task A3_DoiTuGiuCaHaiSangGiuCuaToi_BoObjectThem()
    {
        var b = await Merging();
        await Resolve(b, (Oid1, ConflictChoice.KeepBoth), (Oid2, ConflictChoice.KeepOurs));
        Assert.Equal(5, b.Count);

        await Resolve(b, (Oid1, ConflictChoice.KeepOurs));

        Assert.Equal(4, b.Count);
        Assert.Equal(BlobAt(51), BlobOf(b.ByOid(Oid1)));
        Assert.Equal(4, b.Repo.LoadSnapshot(await Finish(b)).Objects.Count);
    }

    [Fact]
    public async Task A3_SuaTayTrongLucMerge_KhongBiGhiDe_VaVanLaViecDoSauMerge()
    {
        var b = await Merging();
        await Resolve(b, (Oid1, ConflictChoice.TakeTheirs));
        MoveEnd(b, Oid1, 555); // sửa tiếp object vừa giải
        MoveEnd(b, Oid3, 77);  // sửa object không liên quan
        MoveEnd(b, Oid4, 88);  // sửa object gộp tự động

        await Resolve(b, (Oid2, ConflictChoice.KeepOurs));
        var snapshot = b.Repo.LoadSnapshot(await Finish(b));

        Assert.Equal(BlobAt(555), BlobOf(b.ByOid(Oid1)));
        Assert.Equal(BlobAt(77), BlobOf(b.ByOid(Oid3)));
        Assert.Equal(BlobAt(88), BlobOf(b.ByOid(Oid4)));
        Assert.Equal(BlobAt(50), snapshot.Objects[Oid1].Blob);
        Assert.Equal(BlobAt(7), snapshot.Objects[Oid3].Blob);
        Assert.Equal(BlobAt(80), snapshot.Objects[Oid4].Blob);
        Assert.Equal(
            new[] { Oid1, Oid3, Oid4 },
            b.Status().Where(i => i.Kind == StatusKind.Modified).Select(i => i.Oid!).OrderBy(o => o, StringComparer.Ordinal).ToArray());
    }

    /// <summary>U sau Áp dụng đưa bản vẽ về bản của mình, còn lựa chọn vẫn lưu ở `.cadgit`.</summary>
    [Fact]
    public async Task A3_UndoSauApDung_CommitMergeVanDungLuaChon_BanVeKhop()
    {
        var b = await Merging();
        await Resolve(b, (Oid1, ConflictChoice.TakeTheirs), (Oid2, ConflictChoice.KeepOurs));
        MoveEnd(b, Oid1, 51);
        MoveEnd(b, Oid4, 8);

        var snapshot = b.Repo.LoadSnapshot(await Finish(b));

        Assert.Equal(BlobAt(50), snapshot.Objects[Oid1].Blob);
        Assert.Equal(BlobAt(80), snapshot.Objects[Oid4].Blob);
        Assert.Equal(BlobAt(50), BlobOf(b.ByOid(Oid1)));
        Assert.Equal(BlobAt(80), BlobOf(b.ByOid(Oid4)));
        Assert.Empty(b.Status());
    }

    [Fact]
    public async Task HoanTatMerge_CoObjectMoiVeVaBanCopy_KhongHong_KhongMat()
    {
        var b = await Merging(Line("1BB", null, 9));
        await Resolve(b, (Oid1, ConflictChoice.TakeTheirs), (Oid2, ConflictChoice.KeepOurs));
        Edit(b, all => all.Add(Line("1CC", Oid4, 99))); // COPY của Oid4 trong lúc merge

        var snapshot = b.Repo.LoadSnapshot(await Finish(b));

        Assert.Equal(4, snapshot.Objects.Count);
        Assert.Equal(BlobAt(9), BlobOf(b.ByHandle("1BB")));
        Assert.Equal(BlobAt(99), BlobOf(b.ByHandle("1CC")));
        Assert.Equal(new[] { StatusKind.New, StatusKind.New }, b.Status().Select(i => i.Kind).ToArray());
    }

    [Fact]
    public async Task HaiLichSuKhongLienQuan_GiaiVaHoanTatDuoc()
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5));
        await Commit(a, "goc a");
        await _service.PushAsync(a.Repo);
        var b = NewSide("b");
        Draw(b, Line("101", Oid1, 6));
        await Commit(b, "goc b");
        Assert.Equal(PullOutcome.Conflicts, (await _service.PullAsync(b.Repo, b.Wt, Author)).Outcome);

        await Resolve(b, (Oid1, ConflictChoice.TakeTheirs));

        Assert.Equal(BlobAt(5), b.Repo.LoadSnapshot(await Finish(b)).Objects[Oid1].Blob);
    }

    // ---------------------------------------------------------------- A7

    [Theory]
    [InlineData("commit")]
    [InlineData("switch")]
    [InlineData("pull")]
    [InlineData("pull-apply")]
    [InlineData("merge")]
    public async Task A7_DangMergeDo_LenhKhacTuChoi_GiuNguyenTrangThai(string command)
    {
        var b = await TwoConflicts();
        await _service.BranchAsync(b.Repo, "phu");
        await _service.PullAsync(b.Repo, b.Wt, Author);
        await Resolve(b, (Oid1, ConflictChoice.TakeTheirs));
        var head = b.Head;
        var mergeHead = b.Repo.ReadMergeHead();
        var drawing = File.ReadAllText(b.Path);

        var error = await Assert.ThrowsAsync<CoreException>(async () =>
        {
            switch (command)
            {
                case "commit": await Commit(b, "chen ngang"); break;
                case "switch": await _service.SwitchAsync(b.Repo, b.Wt, "phu"); break;
                case "pull": await _service.PullAsync(b.Repo, b.Wt, Author); break;
                case "pull-apply": _service.PullApply(b.Repo, b.Wt, Author); break;
                default: await _service.MergeAsync(b.Repo, b.Wt, "phu", Author); break;
            }
        });

        Assert.Contains("CG_RESOLVE", error.Message);
        Assert.Equal(head, b.Head);
        Assert.Equal("main", b.Repo.Refs.ReadHead().Branch);
        Assert.Equal(mergeHead, b.Repo.ReadMergeHead());
        Assert.Equal(Oid2, Assert.Single(b.Repo.ReadConflicts()).Oid);
        Assert.Equal(drawing, File.ReadAllText(b.Path));
    }

    [Fact]
    public async Task A7_HuyMerge_VeHead_XoaTrangThai_GiuViecDoKhongLienQuan()
    {
        var b = await TwoConflicts(Line("1BB", null, 9), Insert("1AA"));
        MoveEnd(b, Oid3, 77);
        var head = b.Head;
        Assert.Equal(PullOutcome.Conflicts, (await _service.PullAsync(b.Repo, b.Wt, Author)).Outcome);
        await Resolve(b, (Oid1, ConflictChoice.KeepBoth));

        _service.AbortMerge(b.Repo, b.Wt);

        Assert.Equal(head, b.Head);
        Assert.Equal(head, b.Wt.ReadSyncCommit());
        RequireNoMergeState(b);
        Assert.Equal(BlobAt(51), BlobOf(b.ByOid(Oid1)));
        Assert.Equal(BlobAt(61), BlobOf(b.ByOid(Oid2)));
        Assert.Equal(BlobAt(77), BlobOf(b.ByOid(Oid3)));
        Assert.Equal(BlobAt(8), BlobOf(b.ByOid(Oid4)));
        Assert.Equal(6, b.Count);
        Assert.Equal(
            new[] { StatusKind.Modified, StatusKind.New, StatusKind.Unsupported },
            b.Status().Select(i => i.Kind).OrderBy(k => k, StringComparer.Ordinal).ToArray());

        // Merge lại từ đầu được, không dính lựa chọn cũ.
        var again = await _service.PullAsync(b.Repo, b.Wt, Author);
        Assert.Equal(2, again.Session!.Conflicts.Count);
        await Resolve(b, (Oid2, ConflictChoice.KeepOurs));
        Assert.Equal(Oid1, Assert.Single(b.Repo.ReadConflicts()).Oid);
    }

    [Fact]
    public async Task A7_HuyMerge_LayerMoiCuaHo_ThoiTheoDoi_StatusSach()
    {
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5));
        await Commit(a, "goc");
        await _service.PushAsync(a.Repo);
        var b = NewSide("b");
        await _service.CloneAsync(b.Repo, b.Wt, "a", "r");
        a.Repo.Config.TrackedLayers.Add("C");
        a.Repo.SaveConfig();
        DrawWith(a, new Dictionary<string, string> { ["A"] = "aci:7", ["B"] = "aci:7", ["C"] = "aci:3" },
            Line("101", Oid1, 50), Line("102", Oid2, 6, "C"));
        await Commit(a, "A sua, them layer C");
        await _service.PushAsync(a.Repo);
        MoveEnd(b, b.Wt.ListEntities(All)[0].Oid!, 51);
        await Commit(b, "B sua");
        Assert.Equal(PullOutcome.Conflicts, (await _service.PullAsync(b.Repo, b.Wt, Author)).Outcome);
        Assert.Contains("C", b.Repo.Config.TrackedLayers);
        b.Reopen();

        _service.AbortMerge(b.Repo, b.Wt);

        Assert.Equal(new[] { "A", "B" }, LocalRepo.Open(b.Repo.RepoDir).Config.TrackedLayers.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Empty(b.Status());
        Assert.Equal(1, b.Count);
    }

    // ---------------------------------------------------------------- B4

    /// <summary>Bản vẽ từ chối thao tác áp, như AutoCAD gặp entity không ghi được (layer khóa).</summary>
    private sealed class RefusingWt : IWorkingTree
    {
        private readonly IWorkingTree _inner;
        public RefusingWt(IWorkingTree inner) { _inner = inner; }
        public string Units => _inner.Units;
        public IReadOnlyDictionary<string, LayerInfo> ListLayers() => _inner.ListLayers();
        public IReadOnlyList<WtEntity> ListEntities(IReadOnlyCollection<string> trackedLayerKeys) => _inner.ListEntities(trackedLayerKeys);
        public void AssignOid(string handle, string oid) => _inner.AssignOid(handle, oid);
        public void AssignOids(IReadOnlyList<KeyValuePair<string, string>> assignments) => _inner.AssignOids(assignments);
        public void ApplyOperations(IReadOnlyList<WtOperation> ops) => throw new InvalidOperationException("eOnLockedLayer");
        public string? ReadSyncCommit() => _inner.ReadSyncCommit();
        public void WriteSyncCommit(string? commit) => _inner.WriteSyncCommit(commit);
    }

    [Fact]
    public async Task B4_GopSach_ApLoi_HeadGiuNguyen_ThuLaiDuoc()
    {
        var b = await TwoConflicts();
        // Trả Oid1, Oid2 về gốc và chỉ sửa Oid3: không còn xung đột, vẫn phải gộp ba chiều.
        Draw(b, Line("101", Oid1, 5), Line("102", Oid2, 6), Line("103", Oid3, 70), Line("104", Oid4, 8));
        await Commit(b, "B chi sua 3");
        var head = b.Head;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.PullAsync(b.Repo, new RefusingWt(b.Wt), Author));

        Assert.Equal(head, b.Head);
        Assert.Empty(b.Status());
        Assert.Equal(PullOutcome.Merged, (await _service.PullAsync(b.Repo, b.Wt, Author)).Outcome);
        Assert.Empty(b.Status());
    }

    [Fact]
    public async Task B4_GopCoXungDot_ApLoi_KhongDeLaiMergeDo()
    {
        var b = await TwoConflicts();

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.PullAsync(b.Repo, new RefusingWt(b.Wt), Author));

        RequireNoMergeState(b);
        Assert.Empty(b.Status());
    }

    [Fact]
    public async Task B4_HoanTatMerge_ApLoi_HeadVaMergeHeadGiuNguyen_ThuLaiDuoc()
    {
        var b = await Merging();
        await Resolve(b, (Oid1, ConflictChoice.TakeTheirs), (Oid2, ConflictChoice.KeepOurs));
        var head = b.Head;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.FinishMergeAsync(b.Repo, new RefusingWt(b.Wt), "gop", Author));

        Assert.Equal(head, b.Head);
        Assert.NotNull(b.Repo.ReadMergeHead());
        Assert.Equal(2, b.Repo.ReadCommit(await Finish(b)).Parents.Count);
        Assert.Empty(b.Status());
    }

    [Fact]
    public async Task B4_DiemDongBoLechHead_DuHaiDiemDongBoGiongNhau_PhaiBaoLech()
    {
        var a = NewSide("a");
        Assert.True(a.Repo.IsSyncedWith(null));
        Draw(a, Line("101", Oid1, 5));
        var first = await Commit(a, "mot");
        Draw(a, Line("101", Oid1, 6));
        var second = await Commit(a, "hai");
        Assert.True(a.Repo.IsSyncedWith(second));
        Assert.False(a.Repo.IsSyncedWith(first));

        a.Repo.Refs.WriteBranch("main", first, "HEAD dời mà bản vẽ chưa áp");

        Assert.False(a.Repo.IsSyncedWith(second));
    }

    // ---------------------------------------------------------------- C3

    [Fact]
    public async Task C3_ConXungDotThuocTinhLayer_HoanTatBiTuChoi()
    {
        Dictionary<string, string> Colors(string b) => new Dictionary<string, string> { ["A"] = "aci:7", ["B"] = b };
        var a = NewSide("a");
        Draw(a, Line("101", Oid1, 5));
        await Commit(a, "goc");
        await _service.PushAsync(a.Repo);
        var b = NewSide("b");
        await _service.CloneAsync(b.Repo, b.Wt, "a", "r");
        DrawWith(a, Colors("aci:1"), Line("101", Oid1, 5));
        await Commit(a, "A doi mau");
        await _service.PushAsync(a.Repo);
        DrawWith(b, Colors("aci:2"), Line("101", Oid1, 5));
        await Commit(b, "B doi mau");
        var pulled = await _service.PullAsync(b.Repo, b.Wt, Author);
        Assert.Equal(ConflictKind.LayerProps, Assert.Single(pulled.Session!.Conflicts).Kind);
        var head = b.Head;

        var error = await Assert.ThrowsAsync<CoreException>(() => Finish(b));

        Assert.Contains("layer:B", error.Message);
        Assert.Equal(head, b.Head);
        await Resolve(b, ("layer:B", ConflictChoice.TakeTheirs));
        Assert.Equal("aci:1", b.Repo.LoadSnapshot(await Finish(b)).Layers["B"].Props.Color);
        Assert.Empty(b.Status());
    }
}
