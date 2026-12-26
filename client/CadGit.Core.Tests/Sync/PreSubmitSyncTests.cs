using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Tests.Wt;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests.Sync;

/// <summary>tên nhánh đụng nhau trên máy chủ (6), nhánh chỉ có ở origin (9), fetch không tải lại lịch sử (13).</summary>
public class PreSubmitSyncTests : WtTestBase
{
    private readonly FakeCadGitClient _fake = new FakeCadGitClient();
    private readonly WarnUi _ui = new WarnUi();

    private sealed class WarnUi : ISyncUi
    {
        public readonly List<string> Warnings = new List<string>();
        public IProgress<SyncProgress> Progress { get; } = new Progress<SyncProgress>(_ => { });
        public void Warn(string message) => Warnings.Add(message);
    }

    private CadGit.Core.Sync.SyncService Service() => new CadGit.Core.Sync.SyncService(_fake, _ui);

    private static JObject LayersOfA() => new JObject
    {
        ["A"] = new JObject
        {
            ["name"] = "A",
            ["props"] = new JObject { ["color"] = "aci:7", ["linetype"] = "continuous", ["lineweight"] = "default" },
        },
    };

    private static RepoConfig Config()
    {
        var config = ConfigWith("A");
        config.Remote = new RemoteConfig { Url = string.Empty, Owner = "a", Repo = "r" };
        return config;
    }

    /// <summary>Máy A: kho gốc với `count` đường, mỗi lần `Edit` là một commit đã push.</summary>
    private (LocalRepo Repo, string Path) MachineA(int count = 1)
    {
        var path = WtPath("a.json");
        var lines = new JArray();
        for (int i = 0; i < count; i++)
            lines.Add(LineEntity((256 + i).ToString("x"), "A", null, 5 + i));
        WriteWtFile(path, LayersOfA(), lines);
        return (LocalRepo.Init(RepoPath("a.cadgit"), Config()), path);
    }

    private static void Edit(string path, int index, double x2)
    {
        var doc = (JObject)ParseSafe(File.ReadAllText(path));
        ((JArray)((JObject)((JArray)doc["entities"]!)[index]!)["geom"]!["end"]!)[0] = x2;
        File.WriteAllText(path, doc.ToString(Newtonsoft.Json.Formatting.None) + "\n");
    }

    private async Task<string> CommitPush((LocalRepo Repo, string Path) side, string message)
    {
        var head = await Service().CommitAsync(side.Repo, JsonWorkingTree.Open(side.Path), null, message, Author());
        await Service().PushAsync(side.Repo);
        return head;
    }

    private async Task<(LocalRepo Repo, string Path)> Clone(string name)
    {
        var path = WtPath(name + ".json");
        var repo = LocalRepo.Init(RepoPath(name + ".cadgit"), Config());
        await Service().CloneAsync(repo, JsonWorkingTree.Create(path, "m"), "a", "r");
        return (repo, path);
    }

    // ---------------------------------------------------------------- mục 1

    private async Task<(LocalRepo Repo, AttachPoint Point)> Attach(string name, string? commit, string? branch)
    {
        var repo = LocalRepo.Init(RepoPath(name + ".cadgit"), ConfigWith());
        var point = await Service().AttachFetchAsync(repo, "a", "r", await _fake.GetRepoAsync("a", "r"), commit, branch);
        Assert.Null(repo.Refs.ReadHead().Hash);
        return (repo, point);
    }

    [Fact]
    public async Task M1_GanLai_BanVeCuHonHaiCommit_StatusSach_PullLayDu()
    {
        var a = MachineA(3);
        var old = await CommitPush(a, "goc");
        var b = await Clone("b");
        Edit(a.Path, 0, 100);
        await CommitPush(a, "dong nghiep 1");
        Edit(a.Path, 1, 200);
        var latest = await CommitPush(a, "dong nghiep 2");
        Directory.Delete(b.Repo.RepoDir, true);

        var (repo, point) = await Attach("b", JsonWorkingTree.Open(b.Path).ReadSyncCommit(), "main");
        Assert.True(point.Found);
        Assert.Equal(old, point.Commit);
        Assert.Equal(latest, point.RemoteHead);
        Service().CompleteAttach(repo, point);

        Assert.Equal(old, repo.Refs.ReadHead().Hash);
        Assert.Equal("main", repo.Refs.ReadHead().Branch);
        Assert.Equal(old, repo.ReadSync().Commit);
        Assert.Equal(latest, repo.Refs.ReadRemote("main"));
        Assert.Empty(StatusService.Compute(repo, JsonWorkingTree.Open(b.Path)).Items);

        // Có commit riêng trên bản cũ: gộp ba chiều, giữ cả ba thay đổi.
        // Clone xếp entity theo oid, nên tìm line thứ ba (x2 = 7) thay vì theo vị trí.
        var third = ((JArray)((JObject)ParseSafe(File.ReadAllText(b.Path)))["entities"]!)
            .Select(e => (double)e["geom"]!["end"]![0]!).ToList().IndexOf(7);
        Edit(b.Path, third, 300);
        await Service().CommitAsync(repo, JsonWorkingTree.Open(b.Path), null, "cua toi", Author());
        var pulled = await Service().PullAsync(repo, JsonWorkingTree.Open(b.Path), Author());
        Assert.Equal(PullOutcome.Merged, pulled.Outcome);
        var ends = ((JArray)((JObject)ParseSafe(File.ReadAllText(b.Path)))["entities"]!)
            .Select(e => (double)e["geom"]!["end"]![0]!).OrderBy(x => x);
        Assert.Equal(new[] { 100.0, 200.0, 300.0 }, ends);
    }

    [Theory]
    [InlineData("phu")]
    [InlineData("main")]
    [InlineData("")]
    [InlineData("nhanh da xoa")]
    public async Task M1_GanLai_BanVeONhanhPhu_TimDungNhanh_DuTenDaLuuCu(string savedBranch)
    {
        var a = MachineA();
        await CommitPush(a, "goc");
        await Service().BranchAsync(a.Repo, "phu");
        await Service().SwitchAsync(a.Repo, JsonWorkingTree.Open(a.Path), "phu");
        Edit(a.Path, 0, 50);
        var onBranch = await CommitPush(a, "phu 1");
        Edit(a.Path, 0, 60);
        var tip = await CommitPush(a, "phu 2");

        var (repo, point) = await Attach("b", onBranch, savedBranch);
        Service().CompleteAttach(repo, point);

        Assert.True(point.Found);
        Assert.Equal("phu", repo.Refs.ReadHead().Branch);
        Assert.Equal(onBranch, repo.Refs.ReadHead().Hash);
        Assert.Equal(tip, repo.Refs.ReadRemote("phu"));
        Assert.Null(repo.Refs.ReadBranch("main"));
    }

    [Fact]
    public async Task M1_GanLai_KhongThayCommit_BaoKhongThay_ChuaGanGi()
    {
        var a = MachineA();
        var head = await CommitPush(a, "goc");
        foreach (var commit in new[] { null, new string('7', 64), "rac" })
        {
            var (repo, point) = await Attach("b" + (commit ?? "null").Length, commit, "main");
            Assert.False(point.Found);
            Assert.Equal(head, point.Commit);
            Assert.Null(repo.ReadSync().Commit);
            Assert.Null(repo.Config.Remote);
        }
    }

    // ---------------------------------------------------------------- mục 9

    [Fact]
    public async Task M9_ChuyenSangNhanhChiCoOOrigin_TaoNhanhCucBo()
    {
        var a = MachineA();
        await CommitPush(a, "goc");
        await Service().BranchAsync(a.Repo, "phu");
        await Service().SwitchAsync(a.Repo, JsonWorkingTree.Open(a.Path), "phu");
        Edit(a.Path, 0, 50);
        var tip = await CommitPush(a, "sua o phu");

        // Ngay sau clone, không cần fetch thêm.
        var b = await Clone("b");
        Assert.Null(b.Repo.Refs.ReadBranch("phu"));
        Assert.Equal(tip, await Service().SwitchAsync(b.Repo, JsonWorkingTree.Open(b.Path), "phu"));

        Assert.Equal(tip, b.Repo.Refs.ReadBranch("phu"));
        Assert.Equal("phu", b.Repo.Refs.ReadHead().Branch);
        Assert.Empty(StatusService.Compute(b.Repo, JsonWorkingTree.Open(b.Path)).Items);
        Assert.False((await Service().PushAsync(b.Repo)).Pushed);
    }

    [Fact]
    public async Task M9_GopNhanhChiCoOOrigin()
    {
        var a = MachineA();
        await CommitPush(a, "goc");
        var b = await Clone("b");
        await Service().BranchAsync(a.Repo, "phu");
        await Service().SwitchAsync(a.Repo, JsonWorkingTree.Open(a.Path), "phu");
        Edit(a.Path, 0, 50);
        var tip = await CommitPush(a, "sua o phu");

        await Service().FetchAsync(b.Repo, "a", "r");
        var result = await Service().MergeAsync(b.Repo, JsonWorkingTree.Open(b.Path), "phu", Author());

        Assert.Equal(PullOutcome.FastForward, result.Outcome);
        Assert.Equal(tip, b.Repo.Refs.ReadBranch("main"));
        Assert.Equal(tip, b.Repo.Refs.ReadBranch("phu"));
    }

    [Fact]
    public async Task M9_NhanhBanDo_KhongTaoNhanhCucBo()
    {
        var a = MachineA();
        await CommitPush(a, "goc");
        await Service().BranchAsync(a.Repo, "phu");
        await Service().SwitchAsync(a.Repo, JsonWorkingTree.Open(a.Path), "phu");
        Edit(a.Path, 0, 50);
        await CommitPush(a, "sua o phu");
        var b = await Clone("b");
        Edit(b.Path, 0, 70);

        var error = await Assert.ThrowsAsync<CoreException>(() => Service().SwitchAsync(b.Repo, JsonWorkingTree.Open(b.Path), "phu"));

        Assert.Equal(CoreErrorCode.DirtyConflict, error.Code);
        Assert.Null(b.Repo.Refs.ReadBranch("phu"));
        Assert.Equal("main", b.Repo.Refs.ReadHead().Branch);
    }

    [Fact]
    public async Task M9_KhoCuCoTenNhanhMaChuaCoObject_BaoCanFetch()
    {
        var a = MachineA();
        await CommitPush(a, "goc");
        var b = await Clone("b");
        b.Repo.Refs.WriteRemote("phu", new string('9', 64));

        var error = await Assert.ThrowsAsync<CoreException>(() => Service().SwitchAsync(b.Repo, JsonWorkingTree.Open(b.Path), "phu"));

        Assert.Contains("fetch", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("phu", error.Message);
    }

    // ---------------------------------------------------------------- mục 6

    [Theory]
    [InlineData("main", "Main")]
    [InlineData("dev", "dev/x")]
    public async Task M6_MayChuDaCoHaiTenDungDo_FetchVaCloneVanDung_BaoRoHaiTen(string first, string second)
    {
        var a = MachineA();
        var head = await CommitPush(a, "goc");
        var before = await Clone("b");
        _fake.Refs["refs/heads/" + first] = head;
        _fake.Refs["refs/heads/" + second] = head;

        await Service().FetchAsync(before.Repo, "a", "r");
        var cloned = await Clone("c");

        foreach (var repo in new[] { before.Repo, cloned.Repo })
        {
            Assert.Equal(head, repo.Refs.ReadRemote("main"));
            Assert.Single(repo.Refs.ListRemotes().Where(n => n == first || n == second));
        }
        Assert.Equal(2, _ui.Warnings.Count);
        Assert.All(_ui.Warnings, w =>
        {
            Assert.Contains("'" + first + "'", w);
            Assert.Contains("'" + second + "'", w);
        });
    }

    [Fact]
    public async Task M6_NhanhCuTrenMayChuDaXoa_NhuongChoTenMoi()
    {
        var a = MachineA();
        var head = await CommitPush(a, "goc");
        _fake.Refs["refs/heads/dev"] = head;
        var b = await Clone("b");
        Assert.Equal(head, b.Repo.Refs.ReadRemote("dev"));
        _fake.Refs.Remove("refs/heads/dev");
        _fake.Refs["refs/heads/dev/x"] = head;

        await Service().FetchAsync(b.Repo, "a", "r");

        Assert.Equal(head, b.Repo.Refs.ReadRemote("dev/x"));
        Assert.Null(b.Repo.Refs.ReadRemote("dev"));
        Assert.Empty(_ui.Warnings);
    }

    // ---------------------------------------------------------------- mục 13

    [Fact]
    public async Task M13_FetchKhiHeadChuaPush_KhongTaiLaiLichSu()
    {
        const int objects = 200;
        var a = MachineA(objects);
        await CommitPush(a, "goc");
        for (int i = 0; i < 10; i++)
        {
            Edit(a.Path, i, 1000 + i);
            await CommitPush(a, "sua " + i);
        }
        var b = await Clone("b");
        // B có commit chưa push: máy chủ không biết hash này nên `have` phải kèm origin/main.
        Edit(b.Path, 150, 7000);
        await Service().CommitAsync(b.Repo, JsonWorkingTree.Open(b.Path), null, "chua push", Author());
        Edit(a.Path, 20, 2000);
        var last = await CommitPush(a, "sua cuoi");
        _fake.Fetched.Clear();

        await Service().FetchAsync(b.Repo, "a", "r");

        Assert.Equal(last, b.Repo.Refs.ReadRemote("main"));
        int fetched = Assert.Single(_fake.Fetched);
        // Một commit mới sửa một đường: blob, bucket, layer, root, commit.
        Assert.True(fetched == 5, "fetch tải " + fetched + " object, trong khi chỉ có 5 object mới");
    }
}
