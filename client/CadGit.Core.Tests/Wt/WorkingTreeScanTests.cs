#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CadGit.Core.Wt;
using Xunit;

namespace CadGit.Core.Tests.Wt;

/// <summary>các đường nhanh phải cho đúng kết quả của đường cũ.</summary>
public class WorkingTreeScanTests : WtTestBase
{
    private static readonly string[] Both = { "A", "B" };

    private static MemoryWorkingTree Drawing()
    {
        var wt = new MemoryWorkingTree();
        wt.AddLayer(LayerA());
        wt.AddLayer(LayerB());
        wt.Add("A", Oid1, 5);
        wt.Add("B", Oid2, 6);
        wt.Add("A", null, 7);
        wt.Add("A", Oid1, 5); // COPY chưa commit
        return wt;
    }

    private static List<string> Describe(IEnumerable<WtEntity> entities) =>
        entities.Select(e => e.Handle + "|" + e.LayerKey + "|" + e.Oid + "|" + BlobOf(e.ToWorkingTreeObject()) + "|" + e.BlobHash).ToList();

    private static void SameAsDrawing(WorkingTreeScan scan, MemoryWorkingTree wt)
    {
        foreach (var keys in new[] { Both, new[] { "A" }, new[] { "B" } })
            Assert.Equal(Describe(wt.ListEntities(keys)), Describe(scan.ListEntities(keys)));
        Assert.Equal(wt.ListLayers().Keys, scan.ListLayers().Keys);
    }

    [Fact]
    public void SauMoiLoaiThaoTac_KhopVoiQuetLai_MaKhongQuetLai()
    {
        var wt = Drawing();
        var scan = WorkingTreeScan.Of(wt);
        SameAsDrawing(scan, wt);

        var line = MemoryWorkingTree.Line("0", "A", null, 42);
        wt.Scans = 0;
        scan.ApplyOperations(new[]
        {
            WtOperation.CreateLayer("C", new LayerInfo("C", LayerA().Props)),
            WtOperation.Delete("100", Oid1),
            WtOperation.Create(Oid3, "B", "Line", line.Geom!, line.Props!),
            WtOperation.Update("101", Oid2, "A", "Line", line.Geom!, line.Props!),
            WtOperation.ChangeLayer("103", Oid1, "B"),
        });
        scan.ListEntities(Both);
        Assert.Equal(0, wt.Scans);
        SameAsDrawing(scan, wt);

        wt.Scans = 0;
        scan.AssignOids(new[]
        {
            new KeyValuePair<string, string>("102", "df2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f"),
            new KeyValuePair<string, string>("103", "ef2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f"),
        });
        scan.ListEntities(Both);
        Assert.Equal(0, wt.Scans);
        SameAsDrawing(scan, wt);
    }

    [Fact]
    public void XoaKhongCoHandle_QuetLai()
    {
        var wt = Drawing();
        var scan = WorkingTreeScan.Of(wt);
        scan.ListEntities(Both);
        scan.ApplyOperations(new[] { WtOperation.Delete(null, Oid2) });
        SameAsDrawing(scan, wt);
    }

    [Fact]
    public void LayerDocThem_KhongDocLaiLayerDaCo()
    {
        var wt = Drawing();
        var scan = WorkingTreeScan.Of(wt);
        scan.ListEntities(new[] { "A" });
        wt.EntitiesRead = 0;
        Assert.Equal(4, scan.ListEntities(Both).Count);
        Assert.Equal(1, wt.EntitiesRead);
        Assert.Same(scan, WorkingTreeScan.Of(scan));
    }

    [Fact]
    public void KiemThangSnapshot_CungKetQuaVoiKiemQuaJson()
    {
        LayerInfo Layer(string name, string color = "aci:7", string linetype = "continuous", string lineweight = "default", string? description = null) =>
            new(name, new LayerProps(color, linetype, lineweight, description));
        Snapshot One(string key, LayerInfo info, string oid = Oid1, string layer = "A", string? blob = null) =>
            new(new Dictionary<string, LayerInfo> { [key] = info },
                new Dictionary<string, SnapshotObject> { [oid] = new SnapshotObject(layer, blob ?? BlobA) });
        var cases = new[]
        {
            One("A", Layer("A")), One("A", Layer("a")), One("a", Layer("a")), One("A", Layer("A*")), One("A", Layer("")),
            One("A", Layer("A", color: "aci:0")), One("A", Layer("A", linetype: "bylayer")), One("A", Layer("A", lineweight: "lw:300")),
            One("A", Layer("A", description: new string('x', 255))), One("A", Layer("A", description: new string('x', 256))),
            One("A", Layer("A"), oid: "khong-phai-oid"), One("A", Layer("A"), blob: "abc"), One("A", Layer("A"), layer: "B"),
            One("a", Layer("a", color: "do")), One("A", Layer("A"), blob: BlobA.ToUpperInvariant()),
        };
        var rejected = 0;
        foreach (var snapshot in cases)
        {
            var old = Record.Exception(() => { SnapshotValidator.Validate(SnapshotValidator.ToJObject(snapshot)); }) as CoreException;
            var now = Record.Exception(() => SnapshotValidator.Check(snapshot)) as CoreException;
            Assert.Equal(old?.Code, now?.Code);
            Assert.Equal(old?.Message, now?.Message);
            Assert.Equal(old?.Details, now?.Details);
            if (old != null) rejected++;
        }
        Assert.Equal(12, rejected);
    }

    [Fact]
    public void GiaiHangLoat_BangGiaiLanLuot()
    {
        var ours = new ObjectState("A", BlobA);
        var theirs = new ObjectState("B", BlobB);
        var merged = Snap(LayersAB(),
            new KeyValuePair<string, SnapshotObject>(Oid1, new SnapshotObject("A", BlobA)),
            new KeyValuePair<string, SnapshotObject>(Oid2, new SnapshotObject("A", BlobA)));
        var answers = new List<(Conflict, ConflictChoice, string?)>
        {
            (new Conflict(Oid1, null, ConflictKind.EditEdit, ours, ours, theirs), ConflictChoice.KeepBoth, "df2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f"),
            (new Conflict(Oid2, null, ConflictKind.EditDelete, ours, ours, null), ConflictChoice.TakeTheirs, null),
            (new Conflict(Oid3, null, ConflictKind.DeleteEdit, ours, null, theirs), ConflictChoice.KeepBoth, null),
            (new Conflict(null, "A", ConflictKind.LayerProps, LayerA(), LayerA(), new LayerInfo("a", LayerB().Props)), ConflictChoice.TakeTheirs, null),
        };
        var oneByOne = merged;
        foreach (var (conflict, choice, newOid) in answers)
            oneByOne = Merge.ResolveConflict(oneByOne, conflict, choice, newOid);
        var batch = Merge.ResolveConflicts(merged, answers);
        Assert.Equal(SnapshotValidator.ToJObject(oneByOne).ToString(), SnapshotValidator.ToJObject(batch).ToString());
        Assert.Equal(3, batch.Objects.Count);
        Assert.Equal(2, merged.Objects.Count);

        // Bản của họ nằm ở layer không có: lần giải sau phải từ chối, như khi giải lần lượt.
        var lost = (new Conflict(Oid1, null, ConflictKind.EditEdit, ours, ours, new ObjectState("Z", BlobB)), ConflictChoice.TakeTheirs, (string?)null);
        Assert.Throws<CoreException>(() => Merge.ResolveConflicts(merged, new[] { lost, answers[1] }));
    }

    [Fact]
    public void SoSanhTheoByte_KhopCachCu()
    {
        var names = new[] { "", "A", "B", "AB", "Aé", "é", "éA", "A\u007f", "A\u0080", "Lớp 1", "Lớp 2", "\uffff", "\U0001F600", "A\U0001F600", "A\uffff", Oid1, Oid2 };
        foreach (var a in names)
        {
            foreach (var b in names)
            {
                var old = Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b));
                Assert.Equal(Math.Sign(old), Math.Sign(Names.CompareCodePoints(a, b)));
            }
        }
    }
}
