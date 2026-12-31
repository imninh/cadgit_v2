using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CadGit.Core;
using CadGit.Core.Repo;
using CadGit.Core.Wt;
using netDxf;
using netDxf.Blocks;
using netDxf.Entities;
using netDxf.Tables;
using netDxf.Units;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Dxf.Tests;

/// <summary>
/// `BlockReference` trên đường DXF (spec/format.md §6.1). Bản vẽ trong test là fixture tự
/// dựng: phần người dùng vẽ thì tạo bằng netDxf, phần netDxf không ghi được (MINSERT, khối động…)
/// thì chèn thẳng vào chữ của tệp.
/// </summary>
public class DxfBlockTests : DxfTestBase
{
    private static readonly JObject ByLayer = JObject.Parse("{\"color\":\"bylayer\",\"linetype\":\"bylayer\",\"lineweight\":\"bylayer\"}");

    private static readonly string[] LayerKeys = { "A", "B", "0" };

    // ---------------------------------------------------------------- dựng bản vẽ

    /// <summary>Bản vẽ của cadgit có layer A, sau đó người dùng sửa bằng netDxf.</summary>
    private string Draw(string name, Action<DxfDocument> draw, string units = "m")
    {
        var path = WtPath(name);
        using (var wt = DxfWorkingTree.Create(path, units))
            wt.ApplyOperations(new List<WtOperation> { WtOperation.CreateLayer("A", LayerA()) });
        Edit(path, draw);
        return path;
    }

    private static void Edit(string path, Action<DxfDocument> draw)
    {
        var doc = DxfDocument.Load(path);
        draw(doc);
        Assert.True(doc.Save(path));
    }

    private static Block Tree(string name = "Cay")
    {
        var block = new Block(name);
        block.Entities.Add(new Line(new Vector3(0, 0, 0), new Vector3(3, 0, 0)));
        block.Entities.Add(new Circle(new Vector3(1, 1, 0), 0.5) { Color = AciColor.ByBlock });
        return block;
    }

    private static Insert Put(DxfDocument doc, Block block, double x = 10, string layer = "A")
    {
        var insert = new Insert(block, new Vector3(x, 20, 0)) { Layer = doc.Layers[layer] };
        doc.Entities.Add(insert);
        return insert;
    }

    /// <summary>Sửa chữ của tệp: `edit` nhận danh sách dòng (mã và giá trị xen kẽ).</summary>
    private static void EditText(string path, Action<List<string>> edit)
    {
        var lines = File.ReadAllLines(path).ToList();
        edit(lines);
        File.WriteAllLines(path, lines);
    }

    /// <summary>Vị trí dòng mã `0` của bản ghi `type` cuối cùng trong tệp.</summary>
    private static int LastRecord(List<string> lines, string type)
    {
        for (int i = lines.Count - 2 - lines.Count % 2; i >= 0; i -= 2)
        {
            if (lines[i].Trim() == "0" && lines[i + 1].Trim() == type) return i;
        }
        throw new InvalidOperationException("khong thay " + type);
    }

    private static int EndOf(List<string> lines, int record)
    {
        int i = record + 2;
        while (lines[i].Trim() != "0") i += 2;
        return i;
    }

    private static List<string> RawValues(string path, string record, string code)
    {
        var lines = File.ReadAllLines(path);
        var values = new List<string>();
        for (int i = 0; i + 1 < lines.Length; i += 2)
        {
            if (lines[i].Trim() != "0" || lines[i + 1].Trim() != record) continue;
            for (int j = i + 2; lines[j].Trim() != "0"; j += 2)
            {
                if (lines[j].Trim() == code) { values.Add(lines[j + 1].Trim()); break; }
            }
        }
        return values;
    }

    private static WtEntity Only(DxfWorkingTree wt) => Assert.Single(wt.ListEntities(LayerKeys));

    private static WtEntity OnlyIn(string path)
    {
        using var wt = DxfWorkingTree.Open(path);
        return Only(wt);
    }

    private static string BlockHash(string geom) => BlobOf(new JObject
    {
        ["type"] = "BlockReference", ["geom"] = JObject.Parse(geom), ["props"] = ByLayer.DeepClone(),
    });

    private static JObject Geom(string name = "cay", double x = 10, double end = 3, string layer = "0") => JObject.Parse(
        "{\"name\":\"" + name + "\",\"position\":[" + x.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ",20,0],\"rotation\":0,\"parts\":[[\"Line\",\"" + layer + "\",{\"start\":[0,0,0],\"end\":["
        + end.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",0,0]}," + ByLayer.ToString(Newtonsoft.Json.Formatting.None) + "]]}");

    private static WtOperation CreateBlock(string oid, JObject geom, string layer = "A")
        => WtOperation.Create(oid, layer, "BlockReference", geom, (JObject)ByLayer.DeepClone());

    private static List<string> BlockNames(string path) => DxfDocument.Load(path).Blocks
        .Select(b => b.Name).Where(n => !n.StartsWith("*", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal).ToList();

    // ---------------------------------------------------------------- đọc

    [Fact]
    public void Doc_PhepDatVaNoiDung_DungTheoSpec()
    {
        var path = Draw("doc.dxf", doc =>
        {
            doc.Layers.Add(new Layer("Tan La"));
            var block = Tree("Cây Xanh");
            block.Origin = new Vector3(0.5, 0.25, 0);
            block.Entities.Add(new Point(new Vector3(9, 8, 7)) { Layer = doc.Layers["Tan La"], Color = new AciColor((short)3) });
            var insert = Put(doc, block);
            insert.Normal = new Vector3(0.6, 0, 0.8);
            insert.Position = new Vector3(10, 20, 30);
            insert.Rotation = 90;
            insert.Scale = new Vector3(2, -3, 1.5);
        });

        // Vị trí trong tệp là OCS: Ax=(0;1;0), Ay=(−0,8;0;0,6), N=(0,6;0;0,8).
        Assert.Equal("20.0", Assert.Single(RawValues(path, "INSERT", "10")));
        Assert.Equal("10.0", Assert.Single(RawValues(path, "INSERT", "20")));

        var entity = OnlyIn(path);
        Assert.False(entity.Unsupported, entity.UnsupportedReason);
        Assert.Equal("BlockReference", entity.Type);
        Assert.Equal("A", entity.LayerKey);
        Assert.Equal(BlockHash(@"{""name"":""cây xanh"",""position"":[10,20,30],""rotation"":1.5707963267948966,
            ""scale"":[2,-3,1.5],""base"":[0.5,0.25,0],""normal"":[0.6,0,0.8],""parts"":[
            [""Line"",""0"",{""start"":[0,0,0],""end"":[3,0,0]},{""color"":""bylayer"",""linetype"":""bylayer"",""lineweight"":""bylayer""}],
            [""Circle"",""0"",{""center"":[1,1,0],""radius"":0.5},{""color"":""byblock"",""linetype"":""bylayer"",""lineweight"":""bylayer""}],
            [""Point"",""TAN LA"",{""position"":[9,8,7]},{""color"":""aci:3"",""linetype"":""bylayer"",""lineweight"":""bylayer""}]]}"),
            entity.BlobHash);
    }

    [Fact]
    public void Doc_DonViKhoiKhacBanVe_TiLeLaSoTrongTep()
    {
        var path = Draw("don-vi.dxf", doc =>
        {
            var block = Tree();
            block.Record.Units = DrawingUnits.Millimeters;
            Put(doc, block).Scale = new Vector3(2, 2, 2);
        });
        Assert.Equal("0.002", Assert.Single(RawValues(path, "INSERT", "41")));

        using var wt = DxfWorkingTree.Open(path);
        var entity = Only(wt);
        Assert.Equal(0.002, (double)entity.Geom!["scale"]![0]!, 12);

        // Dời khối: tỉ lệ trong tệp giữ nguyên dù định nghĩa có đơn vị riêng.
        var geom = (JObject)entity.Geom!;
        geom["position"] = new JArray(1.0, 2.0, 3.0);
        wt.ApplyOperations(new List<WtOperation> { WtOperation.Update(entity.Handle, Oid1, "A", "BlockReference", geom, (JObject)ByLayer.DeepClone()) });
        Assert.Equal(0.002, double.Parse(Assert.Single(RawValues(path, "INSERT", "41")), System.Globalization.CultureInfo.InvariantCulture), 12);
        Assert.Equal(entity.Handle, OnlyIn(path).Handle);
    }

    public static IEnumerable<object[]> Unsupported() => new Dictionary<string, (Action<DxfDocument> Draw, Action<List<string>>? Text)>
    {
        ["có khối lồng bên trong"] = (doc =>
        {
            var outer = new Block("Cay");
            outer.Entities.Add(new Line());
            outer.Entities.Add(new Insert(Tree("Trong")));
            Put(doc, outer);
        }, null),
        ["có thuộc tính (ATTDEF)"] = (doc =>
        {
            var block = Tree();
            block.AttributeDefinitions.Add(new AttributeDefinition("SO", 1.0, TextStyle.Default));
            Put(doc, block);
        }, null),
        ["có phần kiểu SPLINE chưa hỗ trợ"] = (doc =>
        {
            var block = Tree();
            block.Entities.Add(new Spline(new[] { new Vector3(0, 0, 0), new Vector3(1, 1, 0), new Vector3(2, 0, 0) }));
            Put(doc, block);
        }, null),
        ["có phần kiểu Text chưa hỗ trợ"] = (doc =>
        {
            var block = Tree();
            block.Entities.Add(new Text("giữa", new Vector3(0, 0, 0), 1) { Alignment = TextAlignment.MiddleCenter });
            Put(doc, block);
        }, null),
        // netDxf lặng lẽ bỏ REGION khi nạp.
        ["có phần kiểu REGION chưa hỗ trợ"] = (doc => Put(doc, Tree()), lines => lines[LastRecord(lines, "CIRCLE") + 1] = "REGION"),
        ["định nghĩa rỗng"] = (doc => Put(doc, new Block("Cay")), null),
        ["có 2001 phần, quá giới hạn 2000"] = (doc =>
            Put(doc, new Block("Cay", Enumerable.Range(0, 2001).Select(i => (EntityObject)new Point(new Vector3(i, 0, 0))))), null),
        ["chèn theo lưới (MINSERT)"] = (doc => Put(doc, Tree()), lines =>
            lines.InsertRange(EndOf(lines, LastRecord(lines, "INSERT")), new[] { "70", "3", "71", "1", "44", "10.0" })),
        ["tỉ lệ bằng 0"] = (doc => Put(doc, Tree()), lines =>
        {
            int i = LastRecord(lines, "INSERT");
            while (lines[i].Trim() != "42") i += 2;
            lines[i + 1] = "0.0";
        }),
        ["khối annotative"] = (doc =>
        {
            var block = Tree();
            var data = new XData(new ApplicationRegistry("AcadAnnotative"));
            data.XDataRecord.Add(new XDataRecord(XDataCode.String, "AnnotativeData"));
            data.XDataRecord.Add(XDataRecord.OpenControlString);
            data.XDataRecord.Add(new XDataRecord(XDataCode.Int16, (short)1));
            data.XDataRecord.Add(new XDataRecord(XDataCode.Int16, (short)1));
            data.XDataRecord.Add(XDataRecord.CloseControlString);
            block.Record.XData.Add(data);
            Put(doc, block);
        }, null),
        ["khối động"] = (doc => Put(doc, Tree()), lines =>
        {
            int record = 0;
            for (int i = 0; i + 1 < lines.Count; i += 2)
            {
                if (lines[i].Trim() != "0" || lines[i + 1].Trim() != "BLOCK_RECORD") continue;
                for (int j = i + 2; lines[j].Trim() != "0"; j += 2)
                    if (lines[j].Trim() == "2" && lines[j + 1].Trim() == "Cay") record = i;
            }
            int at = record + 2;
            while (lines[at].Trim() != "5") at += 2;
            var handle = lines[at + 1].Trim();
            lines.InsertRange(at + 2, new[] { "102", "{ACAD_XDICTIONARY", "360", "FFF1", "102", "}" });
            lines.InsertRange(LastRecord(lines, "DICTIONARY"), new[]
            {
                "0", "DICTIONARY", "5", "FFF1", "102", "{ACAD_REACTORS", "330", handle, "102", "}", "330", handle,
                "100", "AcDbDictionary", "280", "1", "281", "1", "3", "ACAD_ENHANCEDBLOCK", "360", "FFF2",
            });
        }),
        ["tham chiếu ngoài (xref)"] = (doc => Put(doc, new Block("Cay", "ngoai.dwg")), null),
    }.Select(pair => new object[] { pair.Key, pair.Value.Draw, pair.Value.Text! });

    [Theory]
    [MemberData(nameof(Unsupported))]
    public void Doc_KhoiKhongGhiDuoc_BaoTenVaNguyenNhan(string cause, Action<DxfDocument> draw, Action<List<string>>? text)
    {
        var path = Draw("la.dxf", draw);
        if (text != null) EditText(path, text);
        var entity = OnlyIn(path);
        Assert.True(entity.Unsupported);
        Assert.Null(entity.Geom);
        Assert.Equal("khối \"Cay\": " + cause, entity.UnsupportedReason);
    }

    [Theory]
    [InlineData("*U7", "khối vô danh")]
    [InlineData("Cay$CG0123ABCD", "tên khối không hợp lệ")]
    public void Doc_TenKhoiKhongDungDuoc(string name, string cause)
    {
        var path = Draw("ten.dxf", doc => Put(doc, Tree("TENTAM")));
        EditText(path, lines =>
        {
            for (int i = 1; i < lines.Count; i += 2) if (lines[i].Trim() == "TENTAM") lines[i] = name;
        });
        Assert.Equal("khối \"" + name + "\": " + cause, OnlyIn(path).UnsupportedReason);
    }

    [Fact]
    public void Doc_TiLeQuaGioiHan_BaoNguyenNhan_KhongLamHongStatus()
    {
        var path = Draw("ti-le-lon.dxf", doc =>
        {
            Put(doc, Tree()).Scale = new Vector3(1e8, 1, 1);
            doc.Entities.Add(new Line(new Vector3(0, 0, 0), new Vector3(1, 0, 0)) { Layer = doc.Layers["A"] });
        });
        using var wt = DxfWorkingTree.Open(path);
        var status = StatusService.Compute(LocalRepo.Init(RepoPath(), ConfigWith("A")), wt);
        Assert.Single(status.Items, i => i.Kind == StatusKind.New);
        Assert.Contains("khối \"Cay\": tỉ lệ quá giới hạn", Assert.Single(status.Warnings));
    }

    [Theory]
    [InlineData("70", "3")]
    [InlineData("41", "0.0")]
    public void Doc_InsertKhongCoHandle_LuoiHayTiLe0_KhongDocThieu(string code, string value)
    {
        var path = Draw("khong-handle.dxf", doc => { var block = Tree(); Put(doc, block, 1); Put(doc, block, 2); });
        EditText(path, lines =>
        {
            int record = LastRecord(lines, "INSERT");
            int at = record + 2;
            while (lines[at].Trim() != code && lines[at].Trim() != "0") at += 2;
            if (lines[at].Trim() == code) lines[at + 1] = value;
            else lines.InsertRange(at, new[] { code, value });
            int handle = record + 2;
            while (lines[handle].Trim() != "5") handle += 2;
            lines.RemoveRange(handle, 2);
        });
        using var wt = DxfWorkingTree.Open(path);
        var entities = wt.ListEntities(LayerKeys);
        Assert.Equal(2, entities.Count);
        Assert.Equal("khối \"Cay\": không đối chiếu được với tệp DXF", Assert.Single(entities, e => e.Unsupported).UnsupportedReason);
    }

    [Fact]
    public void Status_NhieuLanChenCungKhoiLa_MotCanhBao()
    {
        var path = Draw("nhom.dxf", doc =>
        {
            var block = Tree();
            block.AttributeDefinitions.Add(new AttributeDefinition("SO", 1.0, TextStyle.Default));
            for (int i = 0; i < 5; i++) Put(doc, block, i);
        });
        using var wt = DxfWorkingTree.Open(path);
        var status = StatusService.Compute(LocalRepo.Init(RepoPath(), ConfigWith("A")), wt);
        Assert.Equal(5, status.Items.Count(i => i.Kind == StatusKind.Unsupported));
        Assert.EndsWith(" (và 4 mục khác): khối \"Cay\": có thuộc tính (ATTDEF)", Assert.Single(status.Warnings));
    }

    // ---------------------------------------------------------------- ghi

    private static JArray Vectors()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var file = Path.Combine(dir.FullName, "spec", "vectors", "canonical", "block-entities.json");
            if (File.Exists(file)) return JArray.Parse(File.ReadAllText(file));
            dir = dir.Parent;
        }
        throw new FileNotFoundException("block-entities.json");
    }

    /// <summary>Hai giới hạn có sẵn của đường DXF: Text căn lề không ghi được, Polyline2d đọc lại thành LWPolyline.</summary>
    private static bool FitsDxf(JObject geom) => geom["parts"]!.All(part =>
        (string)part[0]! != "Polyline2d" && part[2]!["hAlign"] == null && part[2]!["vAlign"] == null);

    [Fact]
    public void VectorChung_GhiRoiMoLai_DungMaBam()
    {
        int written = 0;
        foreach (var vector in Vectors())
        {
            var name = (string)vector["name"]!;
            var entity = EntityConverter.FromBlob((string)vector["body"]!);
            if (!FitsDxf((JObject)entity["geom"]!)) continue;
            var path = WtPath(name + ".dxf");
            using (var wt = DxfWorkingTree.Create(path, "m"))
            {
                wt.ApplyOperations(new List<WtOperation>
                {
                    WtOperation.CreateLayer("A", LayerA()),
                    WtOperation.Create(Oid1, "A", "BlockReference", entity["geom"]!, (JObject)entity["props"]!),
                });
                Assert.True((string)vector["hash"]! == Only(wt).BlobHash, name + ": đọc lại ngay không đúng mã băm");
            }
            var back = OnlyIn(path);
            Assert.Equal(Oid1, back.Oid);
            Assert.True((string)vector["hash"]! == back.BlobHash, name + ": mở lại không đúng mã băm; " + back.UnsupportedReason);
            written++;
        }
        Assert.True(written >= 24, "chỉ thử được " + written + " vector");
    }

    [Fact]
    public void Ghi_TextCanLeTrongKhoi_BaoLossy_TepGiuNguyen()
    {
        var path = Draw("can-le.dxf", _ => { });
        var before = Sha256File(path);
        var vector = Vectors().First(v => (string)v["name"]! == "block-part-text");
        var geom = (JObject)EntityConverter.FromBlob((string)vector["body"]!)["geom"]!;
        using var wt = DxfWorkingTree.Open(path);
        var ex = Assert.Throws<CoreException>(() => wt.ApplyOperations(new List<WtOperation> { CreateBlock(Oid1, geom) }));
        Assert.Equal(CoreErrorCode.LossyWrite, ex.Code);
        Assert.Equal(before, Sha256File(path));
    }

    [Fact]
    public void Ghi_CungNoiDung_DungChungMotDinhNghia()
    {
        var path = WtPath();
        using (var wt = DxfWorkingTree.Create(path, "m"))
        {
            wt.ApplyOperations(new List<WtOperation>
            {
                WtOperation.CreateLayer("A", LayerA()),
                CreateBlock(Oid1, Geom(x: 1)), CreateBlock(Oid2, Geom(x: 2)),
            });
        }
        Assert.Equal(new[] { "cay" }, BlockNames(path));
        using (var wt = DxfWorkingTree.Open(path))
            wt.ApplyOperations(new List<WtOperation> { CreateBlock(Oid3, Geom(x: 3)) });
        Assert.Equal(new[] { "cay" }, BlockNames(path));
    }

    [Fact]
    public void Ghi_TenDaCoNoiDungKhac_TaoBienThe_KhongSuaBanCu()
    {
        var path = Draw("trung-ten.dxf", doc => Put(doc, Tree()));
        var old = OnlyIn(path).BlobHash;
        using (var wt = DxfWorkingTree.Open(path))
            wt.ApplyOperations(new List<WtOperation> { CreateBlock(Oid1, Geom(x: 1)), CreateBlock(Oid2, Geom(x: 2)) });

        var variant = BlockContent.Suffixed("cay", BlockContent.KeyOf(Geom()));
        Assert.Equal(new[] { "Cay", variant }, BlockNames(path));
        using (var wt = DxfWorkingTree.Open(path))
        {
            var byOid = wt.ListEntities(LayerKeys).ToDictionary(e => e.Oid ?? "cu", e => e.BlobHash);
            Assert.Equal(old, byOid["cu"]);
            Assert.Equal(BlobOf(WtObject("BlockReference", Geom(x: 1))), byOid[Oid1]);
            Assert.Equal(BlobOf(WtObject("BlockReference", Geom(x: 2))), byOid[Oid2]);
        }
    }

    [Fact]
    public void Sua_VeNoiDungCu_HaiTenDaBiChiem_TaoBienTheKeTiep()
    {
        var path = Draw("hai-ten.dxf", doc => Put(doc, Tree()));
        using (var wt = DxfWorkingTree.Open(path))
            wt.ApplyOperations(new List<WtOperation> { CreateBlock(Oid1, Geom()) });
        var hex = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(BlockContent.KeyOf(Geom())))).ToLowerInvariant();
        string first = "cay$cg" + hex.Substring(0, 8), second = "cay$cg" + hex.Substring(8, 8);

        // Người dùng sửa biến thể: giờ cả `cay` lẫn biến thể đầu đều mang nội dung khác.
        Edit(path, doc => doc.Blocks[first].Entities.Add(new Circle(Vector3.Zero, 1)));
        using (var wt = DxfWorkingTree.Open(path))
        {
            var edited = wt.ListEntities(LayerKeys).Single(e => e.Oid == Oid1);
            wt.ApplyOperations(new List<WtOperation> { WtOperation.Update(edited.Handle, Oid1, "A", "BlockReference", Geom(), (JObject)ByLayer.DeepClone()) });
            wt.ApplyOperations(new List<WtOperation> { CreateBlock(Oid2, Geom(x: 2)) });
        }

        Assert.Equal(new[] { "Cay", first, second }.OrderBy(n => n, StringComparer.Ordinal), BlockNames(path));
        using (var wt = DxfWorkingTree.Open(path))
        {
            var byOid = wt.ListEntities(LayerKeys).ToDictionary(e => e.Oid ?? "cu", e => e.BlobHash);
            Assert.Equal(BlobOf(WtObject("BlockReference", Geom())), byOid[Oid1]);
            Assert.Equal(BlobOf(WtObject("BlockReference", Geom(x: 2))), byOid[Oid2]);
        }
    }

    [Fact]
    public void Ghi_DinhNghiaCungTenMaKhongGhiDuoc_CoiNhuTenDaBiChiem()
    {
        // Bỏ REGION đi thì phần còn lại trùng nội dung cần ghi; vẫn không được dùng lại.
        var path = Draw("region.dxf", doc =>
        {
            var block = new Block("Cay");
            block.Entities.Add(new Line(new Vector3(0, 0, 0), new Vector3(3, 0, 0)));
            block.Entities.Add(new Circle(new Vector3(1, 1, 0), 0.5));
            Put(doc, block);
        });
        EditText(path, lines => lines[LastRecord(lines, "CIRCLE") + 1] = "REGION");
        using var wt = DxfWorkingTree.Open(path);
        // Ghi vẫn bị rào chặn vì netDxf làm mất REGION.
        var ex = Assert.Throws<CoreException>(() => wt.ApplyOperations(new List<WtOperation> { CreateBlock(Oid1, Geom(x: 1)) }));
        Assert.Equal(CoreErrorCode.LossyWrite, ex.Code);
        var created = Assert.Single(wt.ReadEntities(wt.WrittenHandles));
        Assert.Equal(BlobOf(WtObject("BlockReference", Geom(x: 1))), created.BlobHash);
    }

    [Fact]
    public void Ghi_TenChiKhacChuDHoaThuong_LaHaiKhoi()
    {
        var path = WtPath();
        using (var wt = DxfWorkingTree.Create(path, "m"))
        {
            wt.ApplyOperations(new List<WtOperation>
            {
                WtOperation.CreateLayer("A", LayerA()),
                CreateBlock(Oid1, Geom("Đèn")), CreateBlock(Oid2, Geom("đèn")),
            });
        }
        using (var wt = DxfWorkingTree.Open(path))
        {
            var names = wt.ListEntities(LayerKeys).ToDictionary(e => e.Oid!, e => EntityConverter.FromBlob(
                EntityConverter.ToBlob(e.ToWorkingTreeObject()).Body)["geom"]!["name"]!.ToString());
            Assert.Equal("Đèn", names[Oid1]);
            Assert.Equal("đèn", names[Oid2]);
        }
    }

    [Fact]
    public void Ghi_KhoiCoPolyline2d_NhieuLanChen_KhongLoi()
    {
        // Đọc lại thành LWPolyline, nhưng lần chèn thứ ba không được báo tên biến thể bị chiếm.
        var vector = Vectors().First(v => (string)v["name"]! == "block-part-polyline2d");
        var geom = (JObject)EntityConverter.FromBlob((string)vector["body"]!)["geom"]!;
        var path = WtPath();
        using (var wt = DxfWorkingTree.Create(path, "m"))
        {
            wt.ApplyOperations(new List<WtOperation>
            {
                WtOperation.CreateLayer("A", LayerA()),
                CreateBlock(Oid1, geom), CreateBlock(Oid2, geom), CreateBlock(Oid3, geom),
            });
        }
        Assert.Single(BlockNames(path));
    }

    // ---------------------------------------------------------------- sửa

    [Fact]
    public void Sua_ChiPhepDat_GiuHandleVaDinhNghia()
    {
        var path = WtPath();
        string handle;
        using (var wt = DxfWorkingTree.Create(path, "m"))
        {
            wt.ApplyOperations(new List<WtOperation> { WtOperation.CreateLayer("A", LayerA()), CreateBlock(Oid1, Geom()) });
            handle = Only(wt).Handle;
            var geom = Geom(x: -7.5);
            geom["rotation"] = 0.75;
            geom["scale"] = new JArray(-1.0, 2.0, 1.0);
            geom["normal"] = new JArray(0.0, 0.0, -1.0);
            wt.ApplyOperations(new List<WtOperation> { WtOperation.Update(handle, Oid1, "A", "BlockReference", geom, (JObject)ByLayer.DeepClone()) });
            Assert.Equal(BlobOf(WtObject("BlockReference", geom)), OnlyIn(path).BlobHash);
            Assert.Equal(handle, OnlyIn(path).Handle);

            // Về lại hình cũ: tỉ lệ và pháp tuyến mặc định phải được đặt lại.
            wt.ApplyOperations(new List<WtOperation> { WtOperation.Update(handle, Oid1, "A", "BlockReference", Geom(), (JObject)ByLayer.DeepClone()) });
        }
        Assert.Equal(BlobOf(WtObject("BlockReference", Geom())), OnlyIn(path).BlobHash);
        Assert.Equal(handle, OnlyIn(path).Handle);
        Assert.Equal(new[] { "cay" }, BlockNames(path));
    }

    [Fact]
    public void Sua_DoiNoiDung_ThayInsert_GiuXDataNhomVaBaoHandleMoi()
    {
        var path = WtPath();
        using (var wt = DxfWorkingTree.Create(path, "m"))
            wt.ApplyOperations(new List<WtOperation>
            {
                WtOperation.CreateLayer("A", LayerA()),
                WtOperation.CreateLayer("B", new LayerInfo("B", new LayerProps("aci:3", "continuous", "default", null))),
                CreateBlock(Oid1, Geom()), CreateBlock(Oid2, Geom(x: 50)),
            });
        Edit(path, doc =>
        {
            var insert = doc.Entities.Inserts.First(i => i.Position.X == 10);
            var data = new XData(new ApplicationRegistry("KHAC"));
            data.XDataRecord.Add(new XDataRecord(XDataCode.String, "giữ lại"));
            insert.XData.Add(data);
            var group = new netDxf.Objects.Group("NHOM");
            group.Entities.Add(insert);
            doc.Groups.Add(group);
        });

        using (var wt = DxfWorkingTree.Open(path))
        {
            var old = wt.ListEntities(LayerKeys).Single(e => e.Oid == Oid1);
            var scan = WorkingTreeScan.Of(wt);
            scan.ListEntities(LayerKeys);
            scan.ApplyOperations(new List<WtOperation>
            {
                WtOperation.Update(old.Handle, Oid1, "B", "BlockReference", Geom(end: 4), JObject.Parse("{\"color\":\"aci:5\",\"linetype\":\"bylayer\",\"lineweight\":\"bylayer\"}")),
            });
            var handle = Assert.Single(wt.WrittenHandles);
            Assert.NotEqual(old.Handle, handle);
            Assert.Empty(wt.ReadEntities(new[] { old.Handle }));
            var now = scan.ListEntities(LayerKeys).Single(e => e.Oid == Oid1);
            Assert.Equal(handle, now.Handle);
            Assert.Equal("B", now.LayerKey);
        }

        // Lần chèn kia vẫn dùng định nghĩa cũ.
        var variant = BlockContent.Suffixed("cay", BlockContent.KeyOf(Geom(end: 4)));
        Assert.Equal(new[] { "cay", variant }, BlockNames(path));
        var saved = DxfDocument.Load(path);
        var replaced = saved.Entities.Inserts.Single(i => i.Block.Name == variant);
        Assert.Equal("giữ lại", replaced.XData["KHAC"].XDataRecord[0].Value);
        Assert.Equal((short)5, replaced.Color.Index);
        Assert.Same(replaced, Assert.Single(saved.Groups["NHOM"].Entities));
        using (var wt = DxfWorkingTree.Open(path))
        {
            var byOid = wt.ListEntities(LayerKeys).ToDictionary(e => e.Oid!);
            Assert.Equal(4.0, (double)byOid[Oid1].Geom!["parts"]![0]![2]!["end"]![0]!);
            Assert.Equal(BlobOf(WtObject("BlockReference", Geom(x: 50))), byOid[Oid2].BlobHash);
        }
    }

    [Theory]
    [InlineData("Line")]
    [InlineData("BlockReference")]
    public void Sua_VuaDoiHinhVuaDoiLayer_SangLayerMoi(string type)
    {
        var first = type == "Line" ? (JObject)WtLine(5.0)["geom"]! : Geom();
        var second = type == "Line" ? (JObject)WtLine(9.0)["geom"]! : Geom(x: 9);
        var path = WtPath();
        using (var wt = DxfWorkingTree.Create(path, "m"))
        {
            wt.ApplyOperations(new List<WtOperation>
            {
                WtOperation.CreateLayer("A", LayerA()),
                WtOperation.CreateLayer("B", new LayerInfo("B", new LayerProps("aci:3", "continuous", "default", null))),
                WtOperation.Create(Oid1, "A", type, first, (JObject)ByLayer.DeepClone()),
            });
            wt.ApplyOperations(new List<WtOperation> { WtOperation.Update(Only(wt).Handle, Oid1, "B", type, second, (JObject)ByLayer.DeepClone()) });
        }
        var entity = OnlyIn(path);
        Assert.Equal("B", entity.LayerKey);
        Assert.Equal(BlobOf(WtObject(type, second)), entity.BlobHash);
    }

    [Fact]
    public void Xoa_InsertCoThuocTinh_KhongBiRaoChan()
    {
        var path = Draw("xoa.dxf", doc =>
        {
            var block = Tree();
            block.AttributeDefinitions.Add(new AttributeDefinition("SO", 1.0, TextStyle.Default));
            Put(doc, block);
        });
        using (var wt = DxfWorkingTree.Open(path))
            wt.ApplyOperations(new List<WtOperation> { WtOperation.Delete(Only(wt).Handle, null) });
        using (var wt = DxfWorkingTree.Open(path))
            Assert.Empty(wt.ListEntities(LayerKeys));
        Assert.Equal(new[] { "Cay" }, BlockNames(path));
    }

    // ---------------------------------------------------------------- xóa entity trong GROUP

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Xoa_EntityTrongNhom_MatKhoiTepVaKhoiNhom(bool conPhanTuKhac)
    {
        var path = Draw("xoa-nhom.dxf", doc =>
        {
            var gone = new Line(new Vector3(0, 0, 0), new Vector3(1, 0, 0)) { Layer = doc.Layers["A"] };
            doc.Entities.Add(gone);
            var group = new netDxf.Objects.Group("NHOM");
            group.Entities.Add(gone);
            if (conPhanTuKhac)
            {
                var kept = new Line(new Vector3(0, 5, 0), new Vector3(1, 5, 0)) { Layer = doc.Layers["A"] };
                doc.Entities.Add(kept);
                group.Entities.Add(kept);
            }
            doc.Groups.Add(group);
        });
        using (var wt = DxfWorkingTree.Open(path))
        {
            var target = wt.ListEntities(LayerKeys).Single(e => (double)e.Geom!["start"]![1]! == 0.0);
            wt.ApplyOperations(new List<WtOperation> { WtOperation.Delete(target.Handle, null) });
        }
        using (var wt = DxfWorkingTree.Open(path))
            Assert.Equal(conPhanTuKhac ? 1 : 0, wt.ListEntities(LayerKeys).Count);
        var saved = DxfDocument.Load(path);
        if (conPhanTuKhac) Assert.Single(saved.Groups["NHOM"].Entities);
        else Assert.DoesNotContain(saved.Groups, g => g.Entities.Count > 0);
        // Ghi lại lần nữa: nhóm còn (hay đã bỏ) không làm rào chặn.
        using (var wt = DxfWorkingTree.Open(path))
            wt.WriteSyncCommit(new string('b', 64));
    }

    [Fact]
    public void Xoa_NetDxfTuChoi_BaoLoiChuKhongImLang()
    {
        // Đường biên của HATCH liên kết: netDxf không cho xóa.
        var path = Draw("xoa-bien.dxf", doc =>
        {
            var circle = new Circle(new Vector3(0, 0, 0), 2) { Layer = doc.Layers["A"] };
            var hatch = new Hatch(HatchPattern.Solid, new[] { new HatchBoundaryPath(new EntityObject[] { circle }) }, true)
            { Layer = doc.Layers["A"] };
            doc.Entities.Add(hatch);
        });
        var before = Sha256File(path);
        using (var wt = DxfWorkingTree.Open(path))
        {
            var circle = wt.ListEntities(LayerKeys).Single(e => e.Type == "Circle");
            var ex = Assert.Throws<CoreException>(() =>
                wt.ApplyOperations(new List<WtOperation> { WtOperation.Delete(circle.Handle, null) }));
            Assert.Equal(CoreErrorCode.InvalidSnapshot, ex.Code);
            Assert.Contains(circle.Handle, ex.Message);
        }
        Assert.Equal(before, Sha256File(path));
    }

    // ---------------------------------------------------------------- import --explode-blocks

    [Theory]
    [InlineData(false, "70", "MINSERT")]
    [InlineData(true, "70", "MINSERT")]
    [InlineData(false, "42", "INSERT")]
    [InlineData(true, "42", "INSERT")]
    public void ImportTachKhoi_MinsertHayTiLe0_BoQuaVaDem(bool long_, string code, string countedAs)
    {
        // Bản nguồn: một đoạn thẳng cạnh một lần chèn "Cay"; `long_` thì cả hai nằm trong khối "Cum".
        var source = WtPath("nguon.dxf");
        var doc = new DxfDocument();
        var tree = Tree();
        var line = new Line(new Vector3(0, 9, 0), new Vector3(1, 9, 0));
        var insert = new Insert(tree, new Vector3(5, 0, 0));
        // Một lần chèn lành đứng trước trong cùng khối: không được bỏ nhầm nó.
        var good = new Insert(new Block("Diem", new EntityObject[] { new Point(new Vector3(0, 0, 0)) }));
        if (long_) doc.Entities.Add(new Insert(new Block("Cum", new EntityObject[] { good, insert, line })));
        else { doc.Entities.Add(line); doc.Entities.Add(insert); }
        Assert.True(doc.Save(source));
        EditText(source, lines =>
        {
            // INSERT của "Cay": trong "Cum" (BLOCKS đứng trước ENTITIES) hay ở model space.
            int i = 0;
            while (!(lines[i].Trim() == "0" && lines[i + 1].Trim() == "INSERT"
                && lines.GetRange(i, EndOf(lines, i) - i).Contains("Cay"))) i += 2;
            if (code == "70") lines.InsertRange(EndOf(lines, i), new[] { "70", "3", "71", "2", "44", "10.0", "45", "5.0" });
            else
            {
                while (lines[i].Trim() != code) i += 2;
                lines[i + 1] = "0.0";
            }
        });

        using var wt = DxfWorkingTree.Create(WtPath("tach.dxf"), "m");
        var result = wt.ImportFrom(source, new DxfImportOptions { ExplodeBlocks = true });
        Assert.Equal(long_ ? 2 : 1, result.Copied);
        var skipped = Assert.Single(result.SkippedByType);
        Assert.Equal(countedAs, skipped.Key);
        Assert.Equal(1, skipped.Value);
    }

    [Fact]
    public void Minsert_MoiLanGhiDeuBiChan_TruKhiXoaNo()
    {
        var path = Draw("luoi.dxf", doc => Put(doc, Tree()));
        EditText(path, lines => lines.InsertRange(EndOf(lines, LastRecord(lines, "INSERT")), new[] { "70", "3", "71", "2", "44", "10.0", "45", "5.0" }));
        var before = Sha256File(path);
        using (var wt = DxfWorkingTree.Open(path))
        {
            var ex = Assert.Throws<CoreException>(() => wt.WriteSyncCommit(new string('b', 64)));
            Assert.Equal(CoreErrorCode.LossyWrite, ex.Code);
            Assert.Contains("MINSERT", ex.Message);
        }
        Assert.Equal(before, Sha256File(path));
        using (var wt = DxfWorkingTree.Open(path))
            wt.ApplyOperations(new List<WtOperation> { WtOperation.Delete(Only(wt).Handle, null) });
        using (var wt = DxfWorkingTree.Open(path))
            Assert.Empty(wt.ListEntities(LayerKeys));
    }

    [Fact]
    public void TiLe0_MoiLanGhiDeuBiChan_TruKhiXoaNo()
    {
        // netDxf nạp 0 thành 1: ghi lại thì lần đọc sau thấy một khối thường với tỉ lệ sai.
        var path = Draw("ti-le-0.dxf", doc => Put(doc, Tree()));
        EditText(path, lines =>
        {
            int i = LastRecord(lines, "INSERT");
            while (lines[i].Trim() != "43") i += 2;
            lines[i + 1] = "0.0";
        });
        var before = Sha256File(path);
        using (var wt = DxfWorkingTree.Open(path))
        {
            var ex = Assert.Throws<CoreException>(() => wt.WriteSyncCommit(new string('b', 64)));
            Assert.Equal(CoreErrorCode.LossyWrite, ex.Code);
        }
        Assert.Equal(before, Sha256File(path));
        using (var wt = DxfWorkingTree.Open(path))
            wt.ApplyOperations(new List<WtOperation> { WtOperation.Delete(Only(wt).Handle, null) });
        using (var wt = DxfWorkingTree.Open(path))
            Assert.Empty(wt.ListEntities(LayerKeys));
    }

    // ---------------------------------------------------------------- layer

    [Fact]
    public void LayerCuaPhan_TaoTheoKey_RoiDoiDungChuHoaThuong()
    {
        var path = WtPath();
        using (var wt = DxfWorkingTree.Create(path, "m"))
        {
            wt.ApplyOperations(new List<WtOperation> { WtOperation.CreateLayer("A", LayerA()), CreateBlock(Oid1, Geom(layer: "TÁN LA")) });
            var made = wt.ListLayers()["TÁN LA"];
            Assert.Equal("TÁN LA", made.Name);
            Assert.Equal("aci:7", made.Props.Color);
            wt.ApplyOperations(new List<WtOperation>
            {
                WtOperation.UpdateLayerProps("TÁN LA", new LayerInfo("TÁN La", new LayerProps("aci:3", "continuous", "lw:25", null))),
            });
        }
        using (var wt = DxfWorkingTree.Open(path))
        {
            var layer = wt.ListLayers()["TÁN LA"];
            Assert.Equal("TÁN La", layer.Name);
            Assert.Equal("aci:3", layer.Props.Color);
            Assert.Equal(BlobOf(WtObject("BlockReference", Geom(layer: "TÁN LA"))), Only(wt).BlobHash);
        }
    }

    [Fact]
    public void LayerCuaPhan_TrungTenLayerKhacChuD_BaoLoi_TepGiuNguyen()
    {
        var path = Draw("chu-d.dxf", doc => doc.Layers.Add(new Layer("Đen")));
        var before = Sha256File(path);
        using var wt = DxfWorkingTree.Open(path);
        var ex = Assert.Throws<CoreException>(() => wt.ApplyOperations(new List<WtOperation> { CreateBlock(Oid1, Geom(layer: "đEN")) }));
        Assert.Equal(CoreErrorCode.InvalidSnapshot, ex.Code);
        Assert.Equal(before, Sha256File(path));
    }

    // ---------------------------------------------------------------- nhập

    [Fact]
    public void Nhap_KhoiHoTro_MotObject_LayerPhanGiuThuocTinh_KhoiLaBiDem()
    {
        var source = Draw("nguon.dxf", doc =>
        {
            doc.Layers.Add(new Layer("Tan La") { Color = new AciColor((short)3) });
            var block = Tree();
            block.Record.Units = DrawingUnits.Millimeters;
            block.Entities.Add(new Point(new Vector3(1, 2, 0)) { Layer = doc.Layers["Tan La"] });
            Put(doc, block, 1).Scale = new Vector3(3, 3, 3);
            Put(doc, block, 2);
            var tagged = Tree("CoThuocTinh");
            tagged.AttributeDefinitions.Add(new AttributeDefinition("SO", 1.0, TextStyle.Default));
            Put(doc, tagged, 3);
        });
        var before = Sha256File(source);
        List<string?> expected;
        using (var wt = DxfWorkingTree.Open(source))
            expected = wt.ListEntities(LayerKeys).Where(e => !e.Unsupported).Select(e => e.BlobHash).OrderBy(h => h).ToList();

        var path = WtPath("dich.dxf");
        using (var wt = DxfWorkingTree.Create(path, "m"))
        {
            var result = wt.ImportFrom(source, new DxfImportOptions());
            Assert.Equal(2, result.Copied);
            Assert.Equal(new[] { "A" }, result.CopiedLayers);
            Assert.Equal(1, Assert.Single(result.SkippedByType, p => p.Key == "INSERT").Value);
        }
        Assert.Equal(before, Sha256File(source));
        Assert.Equal(new[] { "cay" }, BlockNames(path));
        using (var wt = DxfWorkingTree.Open(path))
        {
            Assert.Equal(expected, wt.ListEntities(LayerKeys).Select(e => e.BlobHash).OrderBy(h => h).ToList());
            var layer = wt.ListLayers()["TAN LA"];
            Assert.Equal("Tan La", layer.Name);
            Assert.Equal("aci:3", layer.Props.Color);
        }
    }
}
