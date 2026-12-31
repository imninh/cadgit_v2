#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Core.Tests;

/// <summary>`BlockReference` (spec/format.md §6.1): tên, giới hạn và chọn định nghĩa khi ghi.</summary>
public class BlockReferenceTests
{
    private static readonly string Suffix = "$cg0123abcd";

    private static JObject Props() => new() { ["color"] = "bylayer", ["linetype"] = "bylayer", ["lineweight"] = "bylayer" };

    private static JArray Part(string type, JObject geom, string layer = "0") => new(type, layer, geom, Props());

    private static JArray Circle(double radius) =>
        Part("Circle", new JObject { ["center"] = new JArray(0.0, 0.0, 0.0), ["radius"] = radius });

    private static JArray Text(string contents) => Part("Text", new JObject
    {
        ["position"] = new JArray(0.0, 0.0, 0.0),
        ["height"] = 1.0,
        ["rotation"] = 0.0,
        ["contents"] = contents,
        ["style"] = "standard",
    });

    private static JObject Block(params JArray[] parts) => new()
    {
        ["type"] = "BlockReference",
        ["geom"] = new JObject
        {
            ["name"] = "Cay",
            ["position"] = new JArray(1.0, 2.0, 0.0),
            ["rotation"] = 0.5,
            ["parts"] = new JArray(parts.Cast<object>().ToArray()),
        },
        ["props"] = Props(),
    };

    private static string CodeOf(JObject entity) => Assert.Throws<CoreException>(() => EntityConverter.ToBlob(entity)).Code;

    // ---------------------------------------------------------------- tên

    [Theory]
    [InlineData("Cay$cg0123abcd", "Cay")]
    [InlineData("cay$cg0123abcd$cg89abcdef", "cay$cg0123abcd")]
    [InlineData("cay$cg0123abc", "cay$cg0123abc")]
    [InlineData("cay$cg0123ABCD", "cay$cg0123ABCD")]
    [InlineData("cay$CG0123abcd", "cay$CG0123abcd")]
    [InlineData("cay$cg0123abcd\n", "cay$cg0123abcd\n")]
    public void StripBlockSuffix_ChiBoDuoiHexThuongOCuoi(string name, string expected) =>
        Assert.Equal(expected, Names.StripBlockSuffix(name));

    [Fact]
    public void IsBlockName()
    {
        foreach (var name in new[] { "c", "cây xanh", "Đ", new string('n', 244), "cay$cg0123abc", "a$b" })
            Assert.True(Names.IsBlockName(name), name);
        foreach (var name in new[] { "", "Cay", "cây".Normalize(NormalizationForm.FormD), new string('n', 245), "cay" + Suffix, "*u1", "a|b", "a`b", "a\u0000" })
            Assert.False(Names.IsBlockName(name), name);
    }

    // ---------------------------------------------------------------- giới hạn

    [Fact]
    public void Dung2000Phan_NhanVaVongKin()
    {
        var parts = Enumerable.Range(0, Entities.MaxBlockParts).Select(i => Circle(1 + i)).ToArray();
        var (body, hash) = EntityConverter.ToBlob(Block(parts));
        Assert.Equal((body, hash), EntityConverter.ToBlob(EntityConverter.FromBlob(body)));
    }

    [Fact]
    public void MoiPhanTheoGioiHanCuaKieuDo_CaThanTheo1MiB()
    {
        EntityConverter.ToBlob(Block(Text(new string('x', Entities.MaxContentsLength))));
        Assert.Equal(CoreErrorCode.EntityTooLarge, CodeOf(Block(Text(new string('x', Entities.MaxContentsLength + 1)))));
        var vertices = new JArray(Enumerable.Range(0, Entities.MaxVertices + 1).Select(_ => new JArray(0.0, 0.0, 0.0)));
        Assert.Equal(CoreErrorCode.EntityTooLarge, CodeOf(Block(Part("Polyline3d", new JObject { ["vertices"] = vertices }))));
        var texts = Enumerable.Range(0, 11).Select(_ => Text(new string('x', Entities.MaxContentsLength))).ToArray();
        Assert.Equal(CoreErrorCode.EntityTooLarge, CodeOf(Block(texts)));
    }

    [Fact]
    public void SurrogateLeOStyleHoacLayerCuaPhan_LaNotCanonical()
    {
        var style = Text("a");
        style[2]!["style"] = "s\ud800";
        Assert.Equal(CoreErrorCode.NotCanonical, CodeOf(Block(style)));
        Assert.Equal(CoreErrorCode.NotCanonical, CodeOf(Block(Part("Point", new JObject { ["position"] = new JArray(0.0, 0.0, 0.0) }, "l\ud800"))));
    }

    // ---------------------------------------------------------------- khóa nội dung

    [Fact]
    public void Key_LaJsonChuanHoa_BaseLuonGhi_VaKhopNoiDungTrongBlob()
    {
        var entity = Block(Circle(2), Circle(1));
        var key = BlockContent.KeyOf((JObject)entity["geom"]!);
        const string circle = "[\"Circle\",\"0\",{\"center\":[0,0,0],\"radius\":%},{\"color\":\"bylayer\",\"linetype\":\"bylayer\",\"lineweight\":\"bylayer\"}]";
        Assert.Equal("{\"base\":[0,0,0],\"parts\":[" + circle.Replace("%", "1000000") + "," + circle.Replace("%", "2000000") + "]}", key);

        var blob = (JObject)CanonicalJson.ParseCanonical(EntityConverter.ToBlob(entity).Body);
        Assert.Equal(key, BlockContent.Key(new JArray(0L, 0L, 0L), (JArray)blob["geom"]!["parts"]!));
    }

    [Fact]
    public void KeyOf_KhongPhuThuocPhepDat_NhungPhuThuocDiemGoc()
    {
        var placed = (JObject)Block(Circle(1))["geom"]!;
        var definition = new JObject { ["base"] = new JArray(0.0, 0.0, 0.0), ["parts"] = new JArray { Circle(1) } };
        Assert.Equal(BlockContent.KeyOf(placed), BlockContent.KeyOf(definition));
        definition["base"] = new JArray(0.0, 1.0, 0.0);
        Assert.NotEqual(BlockContent.KeyOf(placed), BlockContent.KeyOf(definition));
    }

    [Fact]
    public void Suffixed_La8HexDauCuaSha256TrenKhoa()
    {
        // SHA-256("abc") = ba7816bf… (giá trị chuẩn FIPS 180-2).
        Assert.Equal("cay$cgba7816bf", BlockContent.Suffixed("cay", "abc"));
        Assert.Equal("cay", Names.StripBlockSuffix(BlockContent.Suffixed("cay", "abc")));
        Assert.Equal(255, BlockContent.Suffixed(new string('n', Names.MaxBlockNameLength), "abc").Length);
    }

    // ---------------------------------------------------------------- Choose

    private const string Key = "abc";
    private const string Variant = "cay$cgba7816bf";

    /// <summary>Tìm theo tên không phân biệt hoa/thường kiểu Unicode, như bảng khối của AutoCAD.</summary>
    private static BlockChoice Choose(string name, params ExistingBlock[] blocks) =>
        BlockContent.Choose(name, Key, wanted => blocks.FirstOrDefault(b => b.Name.ToUpperInvariant() == wanted.ToUpperInvariant()));

    private static void AssertChoice(BlockChoice choice, bool reuse, string name) =>
        Assert.Equal((reuse, name), (choice.Reuse, choice.Name));

    [Fact]
    public void Choose_TenChuaDung_TaoTen() => AssertChoice(Choose("cay"), false, "cay");

    [Fact]
    public void Choose_CungNoiDung_DungLai_GiuTenThat() =>
        AssertChoice(Choose("cay", new ExistingBlock("CAY", Key)), true, "CAY");

    [Theory]
    [InlineData("noi dung khac")]
    [InlineData(null)] // định nghĩa có phần không ghi được (ví dụ Hatch)
    public void Choose_TenBiChiemBoiNoiDungKhac_TaoBienThe(string? other) =>
        AssertChoice(Choose("cay", new ExistingBlock("Cay", other)), false, Variant);

    [Fact]
    public void Choose_BienTheDaCo_DungLai_KeCaKhiTenGocConTrong()
    {
        AssertChoice(Choose("cay", new ExistingBlock("Cay", "khac"), new ExistingBlock(Variant, Key)), true, Variant);
        AssertChoice(Choose("cay", new ExistingBlock(Variant, Key)), true, Variant);
    }

    [Fact]
    public void Choose_TenChiKhacChuHoaNgoaiAscii_CoiNhuDaBiChiem()
    {
        AssertChoice(Choose("đ", new ExistingBlock("Đ", Key)), false, "đ$cgba7816bf");
        AssertChoice(Choose("đ", new ExistingBlock("Đ", Key), new ExistingBlock("đ$cgba7816bf", Key)), true, "đ$cgba7816bf");
    }

    [Fact]
    public void Choose_DinhNghiaChiNhanTiLeDeu_TaoBienThe() =>
        AssertChoice(Choose("cay", new ExistingBlock("cay", Key, usableForScale: false)), false, Variant);

    /// <summary>Tám tên biến thể của khóa "abc": từng 8 ký tự hex của SHA-256 (FIPS 180-2).</summary>
    private static readonly string[] Variants = new[]
    {
        "ba7816bf", "8f01cfea", "414140de", "5dae2223", "b00361a3", "96177a9c", "b410ff61", "f20015ad",
    }.Select(hex => "cay$cg" + hex).ToArray();

    private static ExistingBlock[] Taken(int variants) => Variants.Take(variants)
        .Select(name => new ExistingBlock(name, "khac")).Prepend(new ExistingBlock("cay", "khac")).ToArray();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    public void Choose_CacTenDauBiChiem_TaoTenKeTiep(int taken) =>
        AssertChoice(Choose("cay", Taken(taken)), false, Variants[taken]);

    [Fact]
    public void Choose_BienTheSauDungLaiDuoc_UuTienHonTaoMoi()
    {
        var later = new ExistingBlock(Variants[3], Key);
        AssertChoice(Choose("cay", later), true, Variants[3]);
        AssertChoice(Choose("cay", new ExistingBlock("cay", "khac"), later), true, Variants[3]);
    }

    [Fact]
    public void Choose_CaTamBienTheBiChiem_BaoLoi()
    {
        foreach (var last in new[] { new ExistingBlock(Variants[7], "va cham"), new ExistingBlock(Variants[7], null), new ExistingBlock(Variants[7], Key, false) })
        {
            var error = Assert.Throws<CoreException>(() => Choose("cay", Taken(7).Append(last).ToArray()));
            Assert.Equal(CoreErrorCode.InvalidSnapshot, error.Code);
            Assert.Contains(Variant, error.Message);
        }
    }
}
