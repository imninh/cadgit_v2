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
/// Pull, giải, hoàn tất và hủy merge khi một object được gộp riêng hình dạng và thuộc tính
/// (spec/protocol.md §6.9, §6.10). Dữ liệu là fixture tự dựng (Line trên layer A, B).
/// </summary>
public class ContentMergeTests : IDisposable
{
    private const string Suffix = "-7b1e-4d2a-9c55-0a1b2c3d4e5f";
    private const string Oid1 = "00000001" + Suffix;
    private const string Oid2 = "00000002" + Suffix;
    private const string Oid3 = "00000003" + Suffix;
    private static readonly CommitAuthor Author = new CommitAuthor(1, "a");
    private static readonly string[] All = { "A", "B", "C" };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cadgit sync", "content " + Guid.NewGuid().ToString("N"));
    private readonly SyncService _service = new SyncService(new FakeCadGitClient(), NullSyncUi.Instance);

    public ContentMergeTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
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
        public int Count => Wt.ListEntities(All).Count;

        /// <summary>`(layer, blob)` của object trong bản vẽ, để so với snapshot.</summary>
        public (string Layer, string Blob) Drawn(string oid)
        {
            var entity = Wt.ListEntities(All).Single(e => e.Oid == oid);
            return (entity.LayerKey, entity.BlobHash!);
        }

        public (string Layer, string Blob) Committed(string commit, string oid)
        {
            var state = Repo.LoadSnapshot(commit).Objects[oid];
            return (state.Layer, state.Blob);
        }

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
                TrackedLayers = new List<string>(All),
                Units = "m",
            }),
            Wt = JsonWorkingTree.Create(path, "m"),
            Path = path,
        };
    }

    private static JObject Line(string oid, double x2, string color = "bylayer", string layer = "A") => new JObject
    {
        ["handle"] = "10" + oid[7],
        ["layer"] = layer,
        ["type"] = "Line",
        ["geom"] = new JObject { ["start"] = new JArray(1.0, 2.0, 0.0), ["end"] = new JArray(x2, 2.0, 0.0) },
        ["props"] = new JObject { ["color"] = color, ["linetype"] = "bylayer", ["lineweight"] = "bylayer" },
        ["xdata"] = new JObject { ["oid"] = oid },
    };

    private static string Blob(double x2, string color = "bylayer")
    {
        var line = Line(Oid1, x2, color);
        foreach (var name in new[] { "handle", "layer", "xdata" }) line.Remove(name);
        return EntityConverter.ToBlob(line).Hash;
    }

    private static void Draw(Side side, params JObject[] entities)
    {
        var layers = new JObject();
        foreach (var name in All)
        {
            layers[name] = new JObject
            {
                ["name"] = name,
                ["props"] = new JObject { ["color"] = "aci:7", ["linetype"] = "continuous", ["lineweight"] = "default" },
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

    /// <summary>Thay một object trong bản vẽ, giữ phần còn lại, như người dùng sửa tay.</summary>
    private static void Redraw(Side side, JObject line)
    {
        var doc = JObject.Parse(File.ReadAllText(side.Path));
        var entities = (JArray)doc["entities"]!;
        entities.Single(e => (string?)e["xdata"]?["oid"] == (string?)line["xdata"]!["oid"]).Replace(line);
        File.WriteAllText(side.Path, doc.ToString(Formatting.None) + "\n");
        side.Wt = JsonWorkingTree.Open(side.Path);
    }

    private Task<string> Commit(Side side) => _service.CommitAsync(side.Repo, side.Wt, null, "sua", Author);

    private Task<PullResult> Pull(Side side) => _service.PullAsync(side.Repo, side.Wt, Author);

    private Task<string> Finish(Side side) => _service.FinishMergeAsync(side.Repo, side.Wt, "gop", Author);

    private Task<Snapshot> Resolve(Side side, string key, ConflictChoice choice) =>
        _service.ResolveAsync(side.Repo, side.Wt, new Dictionary<string, ConflictChoice> { [key] = choice });

    /// <summary>`theirs` do A commit và đẩy trước; `ours` do B commit, chưa pull. Trả B.</summary>
    private async Task<Side> Diverged(JObject[] start, JObject[] theirs, JObject[] ours)
    {
        var a = NewSide("a");
        Draw(a, start);
        await Commit(a);
        await _service.PushAsync(a.Repo);
        var b = NewSide("b");
        await _service.CloneAsync(b.Repo, b.Wt, "a", "r");
        Draw(a, theirs);
        await Commit(a);
        await _service.PushAsync(a.Repo);
        Draw(b, ours);
        await Commit(b);
        return b;
    }

    /// <summary>Oid1: họ đổi màu, mình đổi hình (gộp được). Oid2: cả hai đổi hình (xung đột).</summary>
    private Task<Side> Mixed() => Diverged(
        new[] { Line(Oid1, 5), Line(Oid2, 6), Line(Oid3, 7) },
        new[] { Line(Oid1, 5, "aci:1"), Line(Oid2, 60), Line(Oid3, 7) },
        new[] { Line(Oid1, 50), Line(Oid2, 61), Line(Oid3, 7) });

    private static void RequireNoMergeState(Side side)
    {
        foreach (var name in new[] { "MERGE_HEAD", "conflicts.json", "resolutions.json" })
            Assert.False(File.Exists(Path.Combine(side.Repo.RepoDir, name)), "còn tệp " + name);
    }

    // ---------------------------------------------------------------- pull gộp sạch

    [Fact]
    public async Task Pull_GopSachTheoNoiDung_BanVeCoCaHai_PushDuoc_NguoiThuBaThay()
    {
        var b = await Diverged(
            new[] { Line(Oid1, 5) }, new[] { Line(Oid1, 5, "aci:1") }, new[] { Line(Oid1, 50) });
        var both = Blob(50, "aci:1");
        await _service.FetchAsync(b.Repo, "a", "r");
        var preview = SyncService.ComputeMerge(b.Repo, b.Head, b.Repo.Refs.ReadRemote("main")!);
        Assert.Empty(preview.Conflicts);
        Assert.Equal(both, Assert.Single(preview.Blobs).Hash);
        Assert.False(b.Repo.Objects.Has(both)); // xem trước không ghi kho

        var pulled = await Pull(b);

        Assert.Equal(PullOutcome.Merged, pulled.Outcome);
        Assert.Equal(2, b.Repo.ReadCommit(pulled.Head).Parents.Count);
        Assert.True(b.Repo.Objects.Has(both));
        Assert.Equal(("A", both), b.Drawn(Oid1));
        Assert.Equal(("A", both), b.Committed(pulled.Head, Oid1));
        Assert.Empty(b.Status());
        RequireNoMergeState(b);
        Assert.True((await _service.PushAsync(b.Repo)).Pushed);
        var c = NewSide("c");
        await _service.CloneAsync(c.Repo, c.Wt, "a", "r");
        Assert.Equal(("A", both), c.Drawn(Oid1));
        Assert.Empty(c.Status());
    }

    [Fact]
    public async Task ViecDoTrenObjectDuocGopNoiDung_TuChoi_KhongDoiGi()
    {
        var b = await Diverged(
            new[] { Line(Oid1, 5) }, new[] { Line(Oid1, 5, "aci:1") }, new[] { Line(Oid1, 50) });
        Redraw(b, Line(Oid1, 555));
        var head = b.Head;
        var drawing = File.ReadAllText(b.Path);

        var error = await Assert.ThrowsAsync<CoreException>(() => Pull(b));

        Assert.Equal(CoreErrorCode.DirtyConflict, error.Code);
        Assert.Contains(Oid1, error.Message);
        Assert.Equal(head, b.Head);
        Assert.Equal(drawing, File.ReadAllText(b.Path));
        RequireNoMergeState(b);
    }

    // ---------------------------------------------------------------- trộn gộp được và xung đột thật

    [Fact]
    public async Task Tron_ChiBaoXungDotThat_MoLaiRoiGiai_HoanTatDuCaHai()
    {
        var b = await Mixed();
        var pulled = await Pull(b);
        Assert.Equal(PullOutcome.Conflicts, pulled.Outcome);
        Assert.Equal(Oid2, Assert.Single(pulled.Session!.Conflicts).Oid);
        Assert.Equal(("A", Blob(50, "aci:1")), b.Drawn(Oid1));
        b.Reopen();
        Assert.Equal(Oid2, Assert.Single(MergeSession.Load(b.Repo)!.Conflicts).Oid);

        await Resolve(b, Oid2, ConflictChoice.TakeTheirs);
        b.Reopen();
        var merge = await Finish(b);

        Assert.Equal(("A", Blob(50, "aci:1")), b.Committed(merge, Oid1));
        Assert.Equal(("A", Blob(60)), b.Committed(merge, Oid2));
        Assert.Equal(("A", Blob(50, "aci:1")), b.Drawn(Oid1));
        Assert.Empty(b.Status());
        RequireNoMergeState(b);
        Assert.True((await _service.PushAsync(b.Repo)).Pushed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tron_HuyMerge_VeHead_KeCaObjectDaGopNoiDung(bool resolvedFirst)
    {
        var b = await Mixed();
        var head = b.Head;
        await Pull(b);
        if (resolvedFirst) await Resolve(b, Oid2, ConflictChoice.KeepBoth);
        b.Reopen();

        Assert.Equal(head, _service.AbortMerge(b.Repo, b.Wt));

        Assert.Equal(("A", Blob(50)), b.Drawn(Oid1));
        Assert.Equal(("A", Blob(61)), b.Drawn(Oid2));
        Assert.Equal(3, b.Count);
        Assert.Equal(head, b.Head);
        Assert.Empty(b.Status());
        RequireNoMergeState(b);
    }

    // ---------------------------------------------------------------- layer khi giải edit-edit

    [Theory]
    [InlineData(ConflictChoice.KeepOurs)]
    [InlineData(ConflictChoice.TakeTheirs)]
    [InlineData(ConflictChoice.KeepBoth)]
    public async Task HoChuyenLayer_CaHaiSuaHinh_MoiLuaChonDeuGiuLayerMoi(ConflictChoice choice)
    {
        var b = await Diverged(
            new[] { Line(Oid1, 5) }, new[] { Line(Oid1, 60, layer: "B") }, new[] { Line(Oid1, 61) });
        Assert.Equal(ConflictKind.EditEdit, Assert.Single((await Pull(b)).Session!.Conflicts).Kind);
        Assert.Equal(("A", Blob(61)), b.Drawn(Oid1)); // trước khi giải vẫn là bản của mình

        var target = await Resolve(b, Oid1, choice);

        var kept = choice == ConflictChoice.TakeTheirs ? Blob(60) : Blob(61);
        Assert.Equal(("B", kept), b.Drawn(Oid1));
        var merge = await Finish(b);
        Assert.Equal(("B", kept), b.Committed(merge, Oid1));
        Assert.Equal(choice == ConflictChoice.KeepBoth ? 2 : 1, target.Objects.Count);
        if (choice == ConflictChoice.KeepBoth)
        {
            var added = target.Objects.Keys.Single(oid => oid != Oid1);
            Assert.Equal(("B", Blob(60)), b.Drawn(added));
            Assert.Equal(("B", Blob(60)), b.Committed(merge, added));
        }
        Assert.Empty(b.Status());
    }

    [Theory]
    [InlineData(ConflictChoice.KeepOurs)]
    [InlineData(ConflictChoice.TakeTheirs)]
    [InlineData(ConflictChoice.KeepBoth)]
    public async Task HoChuyenLayer_GiaiRoiHuyMerge_VeLayerCuCuaHead(ConflictChoice choice)
    {
        var b = await Diverged(
            new[] { Line(Oid1, 5) }, new[] { Line(Oid1, 60, layer: "B") }, new[] { Line(Oid1, 61) });
        await Pull(b);
        await Resolve(b, Oid1, choice);
        b.Reopen();

        _service.AbortMerge(b.Repo, b.Wt);

        Assert.Equal(("A", Blob(61)), b.Drawn(Oid1));
        Assert.Equal(1, b.Count);
        Assert.Empty(b.Status());
        RequireNoMergeState(b);
    }

    /// <summary>
    /// Đủ nhiều để blob được đọc thành nhiều nhóm; các object dùng chung blob và xen kẽ ba loại:
    /// gộp được, xung đột hình, xung đột cả layer (bước gộp không đọc blob của loại này).
    /// </summary>
    [Fact]
    public async Task NhieuXungDot_DocTheoNhom_TungObjectDungKetQua()
    {
        const int count = 330;
        string Oid(int i) => (i + 1).ToString("x8") + Suffix;
        JObject[] Lines(Func<int, JObject> make) => Enumerable.Range(0, count).Select(i =>
        {
            var line = make(i);
            line["handle"] = (0x1000 + i).ToString("X");
            return line;
        }).ToArray();
        double Start(int i) => 5 + i % 7;
        var b = await Diverged(
            Lines(i => Line(Oid(i), Start(i))),
            Lines(i => i % 3 == 0 ? Line(Oid(i), Start(i), "aci:1") : Line(Oid(i), 1000 + i, layer: i % 3 == 1 ? "A" : "B")),
            Lines(i => i % 3 == 2 ? Line(Oid(i), 2000 + i, layer: "C") : Line(Oid(i), 2000 + i)));

        var pulled = await Pull(b);

        Assert.Equal(
            Enumerable.Range(0, count).Where(i => i % 3 != 0).Select(Oid),
            pulled.Session!.Conflicts.Select(c => c.Oid));
        var drawn = b.Wt.ListEntities(All).ToDictionary(e => e.Oid!, e => (e.LayerKey, e.BlobHash!));
        for (var i = 0; i < count; i++)
            Assert.Equal((i % 3 == 2 ? "C" : "A", Blob(2000 + i, i % 3 == 0 ? "aci:1" : "bylayer")), drawn[Oid(i)]);
    }

    // ---------------------------------------------------------------- merge dở do bản cũ tạo ra

    /// <summary>
    /// Trạng thái mà bản cũ (chưa gộp riêng) để lại sau pull: `conflicts.json` ghi cả object nay tự gộp
    /// được, bản vẽ giữ bản của mình ở các object đó.
    /// </summary>
    private async Task<Side> LeftByOldVersion(Side b, params string[] resolvedKeys)
    {
        await _service.FetchAsync(b.Repo, "a", "r");
        var theirs = b.Repo.Refs.ReadRemote("main")!;
        var old = Merge.MergeSnapshots(
            b.Repo.LoadSnapshot(b.Repo.MergeBase(b.Head, theirs)!), b.Repo.LoadSnapshot(b.Head), b.Repo.LoadSnapshot(theirs));
        Assert.Contains(old.Conflicts, c => c.Oid == Oid1);
        b.Repo.WriteMergeProgress(new MergeProgress
        {
            Head = b.Head,
            Theirs = theirs,
            Resolutions = resolvedKeys.Select(k => new MergeResolution
            {
                Key = k, Kind = ConflictKind.EditEdit, Choice = ConflictChoice.TakeTheirs,
            }).ToList(),
        });
        b.Repo.WriteConflicts(old.Conflicts.Where(c => !resolvedKeys.Contains(c.Oid)).ToList());
        b.Repo.WriteMergeHead(theirs);
        b.Reopen();
        return b;
    }

    [Fact]
    public async Task BanCu_GiaiXungDotThat_ObjectConLaiTuGop_HoanTatSach()
    {
        var b = await LeftByOldVersion(await Mixed());
        Assert.Equal(2, b.Repo.ReadConflicts().Count);
        Assert.Equal(Oid2, Assert.Single(MergeSession.Load(b.Repo)!.Conflicts).Oid);
        await Assert.ThrowsAsync<CoreException>(() => Finish(b));

        await Resolve(b, Oid2, ConflictChoice.KeepOurs);
        Assert.Equal(("A", Blob(50, "aci:1")), b.Drawn(Oid1));
        var merge = await Finish(b);

        Assert.Equal(("A", Blob(50, "aci:1")), b.Committed(merge, Oid1));
        Assert.Equal(("A", Blob(61)), b.Committed(merge, Oid2));
        Assert.Empty(b.Status());
        RequireNoMergeState(b);
    }

    [Fact]
    public async Task BanCu_MoiXungDotNayDeuTuGop_HoanTatThang_BanVeCoBanGop()
    {
        var b = await LeftByOldVersion(await Diverged(
            new[] { Line(Oid1, 5) }, new[] { Line(Oid1, 5, "aci:1") }, new[] { Line(Oid1, 50) }));

        var merge = await Finish(b);

        Assert.Equal(("A", Blob(50, "aci:1")), b.Committed(merge, Oid1));
        Assert.Equal(("A", Blob(50, "aci:1")), b.Drawn(Oid1));
        Assert.Empty(b.Status());
    }

    [Fact]
    public async Task BanCu_DaChonLayCuaHo_LuaChonVanCoHieuLuc()
    {
        var b = await LeftByOldVersion(await Mixed(), Oid1);
        Redraw(b, Line(Oid1, 5, "aci:1")); // bản cũ đã áp lựa chọn vào bản vẽ

        await Resolve(b, Oid2, ConflictChoice.KeepOurs);
        var merge = await Finish(b);

        Assert.Equal(("A", Blob(5, "aci:1")), b.Committed(merge, Oid1));
        Assert.Equal(("A", Blob(5, "aci:1")), b.Drawn(Oid1));
        Assert.Empty(b.Status());
    }

    [Fact]
    public async Task BanCu_SuaTayObjectNayTuGop_KhongBiGhiDe()
    {
        var b = await LeftByOldVersion(await Mixed());
        Redraw(b, Line(Oid1, 555));

        await Resolve(b, Oid2, ConflictChoice.KeepOurs);
        var merge = await Finish(b);

        Assert.Equal(("A", Blob(50, "aci:1")), b.Committed(merge, Oid1));
        Assert.Equal(("A", Blob(555)), b.Drawn(Oid1));
        var item = Assert.Single(b.Status());
        Assert.Equal(StatusKind.Modified, item.Kind);
        Assert.Equal(Oid1, item.Oid);
    }

    [Fact]
    public async Task BanCu_XoaTayObjectNayTuGop_KhongBiVeLai()
    {
        var b = await LeftByOldVersion(await Mixed());
        Draw(b, Line(Oid2, 61), Line(Oid3, 7));

        await Resolve(b, Oid2, ConflictChoice.KeepOurs);
        await Finish(b);

        Assert.Equal(2, b.Count);
        var item = Assert.Single(b.Status());
        Assert.Equal((StatusKind.Deleted, Oid1), (item.Kind, item.Oid));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BanCu_HuyMerge_VeHead(bool resolvedByOldVersion)
    {
        var b = await LeftByOldVersion(await Mixed(), resolvedByOldVersion ? new[] { Oid1 } : Array.Empty<string>());
        if (resolvedByOldVersion) Redraw(b, Line(Oid1, 5, "aci:1"));
        var head = b.Head;

        _service.AbortMerge(b.Repo, b.Wt);

        Assert.Equal(head, b.Head);
        Assert.Equal(("A", Blob(50)), b.Drawn(Oid1));
        Assert.Empty(b.Status());
        RequireNoMergeState(b);
    }
}
