using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using CadGit.Core;
using CadGit.Core.Net;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using netDxf;
using netDxf.Blocks;
using netDxf.Entities;
using netDxf.Tables;
using Newtonsoft.Json;
using Xunit;

namespace CadGit.E2E.Scenarios;

/// <summary>
/// Khối chèn là một object, chạy trên DXF thật và server thật (spec/format.md §6.1). Người
/// dùng "vẽ" bằng netDxf ngay trên tệp. Không khẳng định gì về hiển thị trên bản đồ.
/// </summary>
[Collection("e2e")]
[Trait("Category", "E2E-Dxf")]
public class DxfBlockScenarios
{
    private readonly E2EFixture _fx;

    public DxfBlockScenarios(E2EFixture fx)
    {
        _fx = fx;
    }

    private static void Draw(VirtualUser user, Action<DxfDocument> edit)
    {
        var doc = DxfDocument.Load(user.WtPath);
        edit(doc);
        Assert.True(doc.Save(user.WtPath));
        user.ReloadWt();
    }

    private static Block Tree(DxfDocument doc, double length = 3)
    {
        if (!doc.Layers.Contains("Tan La")) doc.Layers.Add(new Layer("Tan La") { Color = new AciColor((short)3) });
        var block = new Block("Cay Xanh");
        block.Entities.Add(new Line(new Vector3(0, 0, 0), new Vector3(length, 0, 0)));
        block.Entities.Add(new Circle(new Vector3(1, 1, 0), 0.5) { Layer = doc.Layers["Tan La"] });
        return block;
    }

    private static void Put(DxfDocument doc, Block block, double x)
        => doc.Entities.Add(new Insert(block, new Vector3(x, 20, 0)) { Layer = doc.Layers["A"], Rotation = 30, Scale = new Vector3(2, -1.5, 1) });

    private static Insert At(DxfDocument doc, double x) => doc.Entities.Inserts.Single(i => Math.Abs(i.Position.X - x) < 1e-9);

    /// <summary>A có kho với hai lần chèn khối `Cay Xanh` ở x = 10 và x = 50, đã push.</summary>
    private async Task<VirtualUser> OwnerAsync(string tag, string repo)
    {
        var a = await _fx.CreateVirtualUserAsync(tag, "dxf" + repo, "dxf");
        await a.CreateRepoAsync(repo);
        a.EnsureLayerTracked("A");
        a.WriteEntities(VirtualUser.LayerDoc());
        Draw(a, doc =>
        {
            var block = Tree(doc);
            Put(doc, block, 10);
            Put(doc, block, 50);
        });
        await a.CommitAllAsync("goc");
        Assert.True((await a.PushAsync()).Pushed);
        return a;
    }

    private async Task<VirtualUser> CloneAsync(VirtualUser a, string tag, string repo)
    {
        var b = await _fx.CreateVirtualUserAsync(tag, "dxf" + repo, "dxf");
        await _fx.AdminCallAsync(HttpMethod.Put, $"repos/{a.Login}/{repo}/collaborators/{b.Login}", new { permission = "write" });
        await b.CloneAsync(a.Login, repo);
        return b;
    }

    private static Snapshot Head(VirtualUser user) => user.Repo.LoadSnapshot(user.Repo.Refs.ReadHead().Hash!);

    private static string Text(Snapshot snapshot) => SnapshotValidator.ToJObject(snapshot).ToString(Formatting.None);

    /// <summary>Mở lại tệp từ đĩa: không có thay đổi nào, mọi object có đúng mã băm của HEAD.</summary>
    private static void AssertClean(VirtualUser user)
    {
        user.ReloadWt();
        var status = user.Status();
        Assert.True(status.Items.Count == 0, string.Join("; ", status.Items.Select(i => i.Kind + " " + i.Id + " " + i.Reason)));
        Assert.Empty(status.Warnings);
        var head = Head(user);
        foreach (var entity in user.Wt.ListEntities(user.Repo.Config.TrackedLayers))
            Assert.Equal(head.Objects[entity.Oid!].Blob, entity.BlobHash);
    }

    private static double PositionX(VirtualUser user, string oid) => (double)user.Wt
        .ListEntities(user.Repo.Config.TrackedLayers).Single(e => e.Oid == oid).Geom!["position"]![0]!;

    [Fact]
    public async Task D12_Khoi_StatusCommitPushClonePullRevert_CungMaBam()
    {
        using var a = await _fx.CreateVirtualUserAsync("d12a", "dxfd12", "dxf");
        await a.CreateRepoAsync("d12");
        a.EnsureLayerTracked("A");
        a.WriteEntities(VirtualUser.LayerDoc());
        Draw(a, doc =>
        {
            var block = Tree(doc);
            Put(doc, block, 10);
            Put(doc, block, 50);
        });
        var fresh = a.Status();
        Assert.Equal(2, fresh.Items.Count(i => i.Kind == StatusKind.New));
        var goc = await a.CommitAllAsync("goc");
        Assert.Equal(fresh.Items.Where(i => i.Blob != null).Select(i => i.Blob).OrderBy(h => h),
            Head(a).Objects.Values.Select(o => o.Blob).OrderBy(h => h));
        AssertClean(a);
        Assert.True((await a.PushAsync()).Pushed);

        using var b = await CloneAsync(a, "d12b", "d12");
        Assert.Equal(Text(Head(a)), Text(Head(b)));
        AssertClean(b);
        Assert.Equal("cay xanh", Assert.Single(DxfDocument.Load(b.WtPath).Entities.Inserts.Select(i => i.Block.Name).Distinct()));

        // Dời một lần chèn: một object đổi, B pull sửa tại chỗ (giữ handle).
        Draw(a, doc => At(doc, 10).Position = new Vector3(12, 20, 0));
        var moved = Assert.Single(a.Status().Items);
        Assert.Equal(StatusKind.Modified, moved.Kind);
        await a.CommitAllAsync("doi cho");
        var change = Assert.Single(Diff.DiffSnapshots(a.Repo.LoadSnapshot(goc), Head(a)).Changes);
        Assert.Equal(moved.Oid, change.Oid);
        Assert.True((await a.PushAsync()).Pushed);
        var handle = b.Wt.ListEntities(new[] { "A" }).Single(e => e.Oid == moved.Oid).Handle;
        Assert.Equal(PullOutcome.FastForward, (await b.PullAsync()).Outcome);
        AssertClean(b);
        Assert.Equal(12.0, PositionX(b, moved.Oid!));
        Assert.Equal(handle, b.Wt.ListEntities(new[] { "A" }).Single(e => e.Oid == moved.Oid).Handle);

        // B xóa một lần chèn rồi revert: khối trở lại đúng mã băm.
        Draw(b, doc => Assert.True(doc.Entities.Remove(At(doc, 50))));
        var status = b.Status();
        Assert.Equal(StatusKind.Deleted, Assert.Single(status.Items).Kind);
        b.Wt.ApplyOperations(RevertService.Revert(b.Repo, b.Wt, status.Items, status.Items.Select(i => i.Id).ToList()));
        AssertClean(b);
    }

    [Fact]
    public async Task D13_Khoi_HaiNguoiSua_GopRieng_VaXungDot()
    {
        using var a = await OwnerAsync("d13a", "d13");
        using var b = await CloneAsync(a, "d13b", "d13");

        // A dời khối, B đổi màu cùng khối đó: gộp được.
        Draw(a, doc => At(doc, 10).Position = new Vector3(12, 20, 0));
        await a.CommitAllAsync("A doi cho");
        Assert.True((await a.PushAsync()).Pushed);
        Draw(b, doc => At(doc, 10).Color = new AciColor((short)1));
        var oid = Assert.Single(b.Status().Items).Oid!;
        await b.CommitAllAsync("B doi mau");
        await Assert.ThrowsAsync<NonFastForwardException>(() => b.PushAsync());
        Assert.Equal(PullOutcome.Merged, (await b.PullAsync()).Outcome);
        AssertClean(b);
        var entity = b.Wt.ListEntities(new[] { "A" }).Single(e => e.Oid == oid);
        Assert.Equal(12.0, (double)entity.Geom!["position"]![0]!);
        Assert.Equal("aci:1", (string?)entity.Props!["color"]);
        Assert.True((await b.PushAsync()).Pushed);
        Assert.Equal(PullOutcome.FastForward, (await a.PullAsync()).Outcome);
        AssertClean(a);
        Assert.Equal(Text(Head(b)), Text(Head(a)));

        // A sửa nội dung khối, B dời đúng lần chèn đó: xung đột, B lấy của A.
        Draw(a, doc => doc.Blocks["Cay Xanh"].Entities.OfType<Line>().Single().EndPoint = new Vector3(4, 0, 0));
        Assert.Equal(2, a.Status().Items.Count(i => i.Kind == StatusKind.Modified));
        await a.CommitAllAsync("A sua dinh nghia");
        Assert.True((await a.PushAsync()).Pushed);
        Draw(b, doc => At(doc, 12).Position = new Vector3(99, 20, 0));
        await b.CommitAllAsync("B doi cho");
        Assert.Equal(PullOutcome.Conflicts, (await b.PullAsync()).Outcome);
        await b.ResolveAsync(new Dictionary<string, ConflictChoice> { [oid] = ConflictChoice.TakeTheirs });
        await b.FinishMergeAsync("gop");
        AssertClean(b);
        Assert.Equal(12.0, PositionX(b, oid));
        Assert.Equal(Head(a).Objects[oid].Blob, Head(b).Objects[oid].Blob);
        Assert.True((await b.PushAsync()).Pushed);
    }

    [Fact]
    public async Task D14_Khoi_TenDaCoNoiDungKhac_KhongSuaDinhNghiaCu()
    {
        using var a = await OwnerAsync("d14a", "d14");
        using var b = await CloneAsync(a, "d14b", "d14");

        // B tự vẽ một khối trùng tên với khối A sắp gửi.
        Draw(b, doc =>
        {
            var own = new Block("Nha");
            own.Entities.Add(new Point(new Vector3(7, 7, 0)));
            Put(doc, own, 80);
        });
        await b.CommitAllAsync("B them khoi Nha");
        Draw(a, doc =>
        {
            var house = new Block("NHA");
            house.Entities.Add(new Line(new Vector3(0, 0, 0), new Vector3(8, 0, 0)));
            Put(doc, house, 90);
            doc.Blocks["Cay Xanh"].Entities.OfType<Line>().Single().EndPoint = new Vector3(4, 0, 0);
        });
        await a.CommitAllAsync("A them khoi NHA, sua Cay Xanh");
        Assert.True((await a.PushAsync()).Pushed);

        Assert.Equal(PullOutcome.Merged, (await b.PullAsync()).Outcome);
        AssertClean(b);
        var doc = DxfDocument.Load(b.WtPath);
        Assert.IsType<Point>(Assert.Single(doc.Blocks["Nha"].Entities));
        Assert.Equal(new Vector3(3, 0, 0), doc.Blocks["cay xanh"].Entities.OfType<Line>().Single().EndPoint);
        Assert.Matches(@"^nha\$cg[0-9a-f]{8}$", At(doc, 90).Block.Name);
        Assert.Matches(@"^cay xanh\$cg[0-9a-f]{8}$", At(doc, 10).Block.Name);
        Assert.Equal("Nha", At(doc, 80).Block.Name);

        Assert.True((await b.PushAsync()).Pushed);
        await a.PullAsync();
        AssertClean(a);
        Assert.Equal(Text(Head(b)), Text(Head(a)));
    }

    [Fact]
    public async Task D15_Khoi_LayerCuaPhan_TheoDoiSau_DoiDungTen()
    {
        using var a = await OwnerAsync("d15a", "d15");
        using var b = await CloneAsync(a, "d15b", "d15");
        // Layer của phần chưa theo dõi: B có nó với tên KEY và thuộc tính mặc định.
        var made = b.Wt.ListLayers()["TAN LA"];
        Assert.Equal("TAN LA", made.Name);
        Assert.Equal("aci:7", made.Props.Color);

        AddService.AddLayer(a.Repo, a.Wt, "Tan La");
        await a.CommitAllAsync("theo doi Tan La");
        Assert.True((await a.PushAsync()).Pushed);
        await b.PullAsync();
        AssertClean(b);
        var layer = b.Wt.ListLayers()["TAN LA"];
        Assert.Equal("Tan La", layer.Name);
        Assert.Equal("aci:3", layer.Props.Color);
    }

    [Fact]
    public async Task D16_Minsert_KhongVaoKho_KhongBiGhiHong()
    {
        using var a = await OwnerAsync("d16a", "d16");
        Draw(a, doc => Put(doc, doc.Blocks["Cay Xanh"], 70));
        var lines = File.ReadAllLines(a.WtPath).ToList();
        int at = 0;
        for (int i = 0; i + 1 < lines.Count; i += 2)
        {
            if (lines[i].Trim() != "0" || lines[i + 1].Trim() != "INSERT") continue;
            at = i + 2;
            while (lines[at].Trim() != "0") at += 2;
        }
        lines.InsertRange(at, new[] { "70", "3", "71", "2", "44", "10.0", "45", "5.0" });
        File.WriteAllLines(a.WtPath, lines);
        a.ReloadWt();

        var status = a.Status();
        var item = Assert.Single(status.Items);
        Assert.Equal(StatusKind.Unsupported, item.Kind);
        Assert.Contains("khối \"Cay Xanh\": chèn theo lưới (MINSERT)", Assert.Single(status.Warnings));

        // netDxf không giữ số hàng, cột: mọi lần ghi bị từ chối, tệp không đổi.
        var before = File.ReadAllBytes(a.WtPath);
        var ex = Assert.Throws<CoreException>(() => a.Wt.WriteSyncCommit(a.Repo.Refs.ReadHead().Hash));
        Assert.Equal(CoreErrorCode.LossyWrite, ex.Code);
        Assert.Equal(before, File.ReadAllBytes(a.WtPath));
    }

    [Fact]
    public async Task D17_NhapDxfCoKhoi_CommitPushClone_CungMaBam()
    {
        using var a = await _fx.CreateVirtualUserAsync("d17a", "dxfd17", "dxf");
        await a.CreateRepoAsync("d17");
        var source = Path.Combine(Path.GetDirectoryName(a.WtPath)!, "nguon.dxf");
        var drawing = new DxfDocument();
        drawing.DrawingVariables.InsUnits = netDxf.Units.DrawingUnits.Meters;
        drawing.Layers.Add(new Layer("A"));
        var block = Tree(drawing);
        Put(drawing, block, 10);
        Put(drawing, block, 50);
        Assert.True(drawing.Save(source));

        Dxf.DxfImportResult imported;
        using (var wt = Dxf.DxfWorkingTree.Open(a.WtPath))
            imported = wt.ImportFrom(source, new Dxf.DxfImportOptions());
        Assert.Equal(2, imported.Copied);
        Assert.Empty(imported.SkippedByType);
        a.ReloadWt();
        foreach (var layer in imported.CopiedLayers) a.EnsureLayerTracked(layer);
        await a.CommitAllAsync("nhap");
        AssertClean(a);
        Assert.Equal(2, Head(a).Objects.Count);
        Assert.True((await a.PushAsync()).Pushed);

        using var b = await CloneAsync(a, "d17b", "d17");
        Assert.Equal(Text(Head(a)), Text(Head(b)));
        AssertClean(b);
    }
}
