using System.Collections.Generic;
using System.IO;
using System.Linq;
using CadGit.Core;
using CadGit.Core.Wt;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Dxf.Tests;

/// <summary>Ảnh chụp gọn trong bộ nhớ và đọc lại từng entity phải cho đúng nội dung như quét cả bản vẽ.</summary>
public class DxfLargeDrawingTests : DxfTestBase
{
    private static readonly string[] Layers = { "A", "B" };

    private static JObject Props() => (JObject)WtLine(1.0)["props"]!;

    private static JObject Polyline(double x) => JObject.Parse(
        "{\"vertices\":[[" + x.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
        + ",0.0,0.5,0.0,0.0],[10.0,0.0,0.0,0.1,0.2],[10.0,5.0,0.0,0.0,0.0]],\"closed\":true,\"elevation\":2.5}");

    private static JObject LineGeom(double x2) => (JObject)WtLine(x2)["geom"]!;

    private static JObject TextGeom(string contents) => new JObject
    {
        ["position"] = new JArray(1.0, 2.0, 0.0),
        ["height"] = 2.5,
        ["rotation"] = 0.3,
        ["contents"] = contents,
        ["style"] = "standard",
    };

    private DxfWorkingTree NewDrawing()
    {
        var wt = DxfWorkingTree.Create(WtPath(), "m");
        wt.ApplyOperations(new List<WtOperation>
        {
            WtOperation.CreateLayer("A", LayerA()),
            WtOperation.CreateLayer("B", new LayerInfo("B", new LayerProps("aci:3", "continuous", "default", null))),
            WtOperation.Create(Oid1, "A", "LWPolyline", Polyline(0.0), Props()),
            WtOperation.Create(Oid2, "A", "Line", LineGeom(5.0), Props()),
            WtOperation.Create(null!, "A", "Text", TextGeom("Hồ Gươm"), Props()),
            WtOperation.Create(null!, "B", "Line", LineGeom(7.0), Props()),
        });
        return wt;
    }

    private static List<string> Describe(IEnumerable<WtEntity> entities) => entities
        .Select(e => e.Handle + "|" + e.LayerKey + "|" + e.Oid + "|" + e.Type + "|" + e.BlobHash + "|"
            + e.ToWorkingTreeObject().ToString(Formatting.None))
        .OrderBy(line => line).ToList();

    [Fact]
    public void AnhChup_KhongDoiKhiBanVeBiSua()
    {
        using var wt = NewDrawing();
        var before = wt.ListEntities(Layers);
        var polyline = before.Single(e => e.Oid == Oid1);
        var line = before.Single(e => e.Oid == Oid2);

        wt.ApplyOperations(new List<WtOperation>
        {
            WtOperation.Update(polyline.Handle, Oid1, "A", "LWPolyline", Polyline(-50.0), Props()),
            WtOperation.Update(line.Handle, Oid2, "A", "Line", LineGeom(99.0), Props()),
        });

        // Đọc sau khi sửa: vẫn phải là nội dung lúc quét, kể cả khi trước đó chưa ai đọc `Geom`.
        Assert.True(JToken.DeepEquals(Polyline(0.0), polyline.Geom), polyline.Geom!.ToString());
        Assert.True(JToken.DeepEquals(LineGeom(5.0), line.Geom), line.Geom!.ToString());
        Assert.NotEqual(polyline.BlobHash, wt.ListEntities(Layers).Single(e => e.Oid == Oid1).BlobHash);
    }

    [Fact]
    public void DocLaiTungEntity_GiongQuetCaBanVe()
    {
        using var wt = NewDrawing();
        var scan = WorkingTreeScan.Of(wt);
        var first = scan.ListEntities(Layers);
        var text = first.Single(e => e.Type == "Text");
        var onB = first.Single(e => e.LayerKey == "B");

        scan.AssignOids(new[] { new KeyValuePair<string, string>(text.Handle, Oid3) });
        Assert.Equal(Describe(wt.ListEntities(Layers)), Describe(scan.ListEntities(Layers)));

        scan.ApplyOperations(new List<WtOperation>
        {
            WtOperation.Create("df2a9c10-7b1e-4d2a-9c55-0a1b2c3d4e5f", "B", "LWPolyline", Polyline(3.0), Props()),
            WtOperation.Update(text.Handle, Oid3, "A", "Text", TextGeom("Hồ Tây"), Props()),
            WtOperation.ChangeLayer(onB.Handle, null!, "A"),
            WtOperation.Delete(first.Single(e => e.Oid == Oid2).Handle, Oid2),
        });
        var expected = Describe(wt.ListEntities(Layers));
        Assert.Equal(4, expected.Count);
        Assert.Equal(expected, Describe(scan.ListEntities(Layers)));
        using var reopened = DxfWorkingTree.Open(WtPath());
        // Góc đi qua độ trong tệp nên lệch ở chữ số cuối; mã băm (đã làm tròn) phải giống.
        Assert.Equal(
            wt.ListEntities(Layers).Select(e => (e.Handle, e.LayerKey, e.Oid, e.BlobHash)).OrderBy(e => e.Handle),
            reopened.ListEntities(Layers).Select(e => (e.Handle, e.LayerKey, e.Oid, e.BlobHash)).OrderBy(e => e.Handle));
    }

    [Fact]
    public void MatDuLieu_VanBiChan_KhiTepLonHonBoDem()
    {
        // Tệp gốc nhiều hơn bản trong bộ nhớ 1 LINE ở cuối: rào `lossy_write` phải đếm hết tệp.
        using var wt = NewDrawing();
        var ops = new List<WtOperation>();
        for (int i = 0; i < 2000; i++) ops.Add(WtOperation.Create(null!, "A", "Line", LineGeom(i + 10.0), Props()));
        wt.ApplyOperations(ops);
        var text = File.ReadAllText(WtPath());
        Assert.True(text.Length > 200_000);
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        int end = text.IndexOf("ENDSEC", text.IndexOf("ENTITIES", System.StringComparison.Ordinal), System.StringComparison.Ordinal);
        end = text.LastIndexOf('0', end);
        File.WriteAllText(WtPath(), text.Substring(0, end) + "0" + newline + "LINE" + newline + text.Substring(end));
        var hash = Sha256File(WtPath());

        var error = Assert.Throws<CoreException>(() => wt.WriteSyncCommit(new string('a', 64)));
        Assert.Equal(CoreErrorCode.LossyWrite, error.Code);
        Assert.Equal(1L, error.Details["ENTITIES/LINE"]);
        Assert.Equal(hash, Sha256File(WtPath()));
    }
}
