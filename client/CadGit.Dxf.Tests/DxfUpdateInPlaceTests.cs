using System;
using System.Collections.Generic;
using System.Linq;
using CadGit.Core;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.Dxf.Tests;

/// <summary>
/// P5-27 mục 2 và 3: tạo mới, và sửa tại chỗ giữa mọi cặp hình của cùng một kiểu, rồi mở lại tệp:
/// phải đọc ra đúng blob của hình đích (kể cả khi thuộc tính tùy chọn mất đi).
/// </summary>
public class DxfUpdateInPlaceTests : DxfTestBase
{
    private static readonly Dictionary<string, string[]> Shapes = new Dictionary<string, string[]>
    {
        ["Line"] = new[]
        {
            "{\"start\":[1,2,0],\"end\":[5,2,0]}",
            "{\"start\":[-3.25,2.5,7],\"end\":[105.125,-22.75,1.5]}",
        },
        ["Point"] = new[] { "{\"position\":[1,2,0]}", "{\"position\":[-9.5,8.25,3]}" },
        ["Circle"] = new[]
        {
            "{\"center\":[1,2,0],\"radius\":3}",
            "{\"center\":[4,5,6],\"radius\":0.75,\"normal\":[0,0,-1]}",
        },
        ["Arc"] = new[]
        {
            "{\"center\":[1,2,0],\"radius\":3,\"startAngle\":0.5,\"endAngle\":2.25}",
            "{\"center\":[4,5,6],\"radius\":0.75,\"startAngle\":5.5,\"endAngle\":1.125,\"normal\":[0,0,-1]}",
        },
        ["Ellipse"] = new[]
        {
            "{\"center\":[1,2,0],\"majorAxis\":[4,0,0],\"radiusRatio\":0.5,\"closed\":true}",
            "{\"center\":[4,5,0],\"majorAxis\":[3,4,0],\"radiusRatio\":0.25,\"startParam\":0.5,\"endParam\":2.25}",
            "{\"center\":[4,5,0],\"majorAxis\":[-6,2.5,0],\"radiusRatio\":0.8,\"startParam\":5.5,\"endParam\":1.125}",
        },
        ["LWPolyline"] = new[]
        {
            "{\"vertices\":[[0,0,0,0,0],[5,0,0,0,0]]}",
            "{\"vertices\":[[0,0,0.5,0.1,0.2],[5,0,-1,0,0],[5,7,0,0.3,0]],\"closed\":true,\"elevation\":12.5}",
            "{\"vertices\":[[1,1,0,0,0],[2,3,0,0,0]],\"normal\":[0,0,-1]}",
        },
        ["Polyline3d"] = new[]
        {
            "{\"vertices\":[[0,0,0],[5,0,1]]}",
            "{\"vertices\":[[0,0,1],[5,0,2],[5,7,3]],\"closed\":true}",
        },
        ["Text"] = new[]
        {
            "{\"position\":[1,2,0],\"height\":2.5,\"rotation\":0,\"contents\":\"Thửa 12\",\"style\":\"standard\"}",
            "{\"position\":[4,5,6],\"height\":1.25,\"rotation\":0.75,\"contents\":\"Đất ở\",\"style\":\"khac\",\"widthFactor\":0.8,\"oblique\":0.261799388}",
            "{\"position\":[4,5,0],\"height\":1.25,\"rotation\":0.75,\"contents\":\"soi ngang\",\"style\":\"standard\",\"mirrorX\":true}",
            "{\"position\":[4,5,0],\"height\":1.25,\"rotation\":0,\"contents\":\"soi doc\",\"style\":\"standard\",\"mirrorY\":true,\"oblique\":-0.261799388}",
            "{\"position\":[4,5,0],\"height\":1.25,\"rotation\":0,\"contents\":\"ca hai\",\"style\":\"standard\",\"mirrorX\":true,\"mirrorY\":true,\"normal\":[0,0,-1]}",
        },
        ["MText"] = new[]
        {
            "{\"location\":[1,2,0],\"height\":2.5,\"rotation\":0,\"contents\":\"Ghi chú\",\"style\":\"standard\"}",
            "{\"location\":[4,5,6],\"height\":1.25,\"rotation\":0.75,\"contents\":\"Hai\\\\Pdòng\",\"style\":\"khac\",\"width\":30,\"attachment\":5}",
        },
    };

    private static readonly string[] Props =
    {
        "{\"color\":\"bylayer\",\"linetype\":\"bylayer\",\"lineweight\":\"bylayer\"}",
        "{\"color\":\"rgb:10,20,30\",\"linetype\":\"net-dut\",\"lineweight\":\"lw:35\"}",
    };

    public static IEnumerable<object[]> Types() => Shapes.Keys.Select(t => new object[] { t });

    private static string Expected(string type, string geom, string props) => BlobOf(new JObject
    {
        ["type"] = type, ["geom"] = JObject.Parse(geom), ["props"] = JObject.Parse(props),
    });

    private string ReadBack(string path)
    {
        using var wt = DxfWorkingTree.Open(path);
        var entity = Assert.Single(wt.ListEntities(new List<string> { "A" }));
        Assert.Equal(Oid1, entity.Oid);
        return BlobOf(entity.ToWorkingTreeObject());
    }

    private string Create(string name, string type, string geom, string props)
    {
        var path = WtPath(name);
        using var wt = DxfWorkingTree.Create(path, "m");
        wt.ApplyOperations(new List<WtOperation>
        {
            WtOperation.CreateLayer("A", LayerA()),
            WtOperation.Create(Oid1, "A", type, JObject.Parse(geom), JObject.Parse(props)),
        });
        return path;
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void TaoMoi_DocLaiDungBlob(string type)
    {
        var shapes = Shapes[type];
        for (int i = 0; i < shapes.Length; i++)
        {
            var path = Create("tao " + i + ".dxf", type, shapes[i], Props[i % 2]);
            Assert.True(Expected(type, shapes[i], Props[i % 2]) == ReadBack(path), type + " hình " + i + ": đọc lại không đúng blob");
        }
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void SuaTaiCho_DocLaiDungBlob(string type)
    {
        var shapes = Shapes[type];
        for (int from = 0; from < shapes.Length; from++)
        {
            for (int to = 0; to < shapes.Length; to++)
            {
                if (from == to) continue;
                var path = Create("sua " + from + "-" + to + ".dxf", type, shapes[from], Props[from % 2]);
                string handle;
                using (var wt = DxfWorkingTree.Open(path))
                {
                    handle = Assert.Single(wt.ListEntities(new List<string> { "A" })).Handle;
                    wt.ApplyOperations(new List<WtOperation>
                    {
                        WtOperation.Update(handle, Oid1, "A", type, JObject.Parse(shapes[to]), JObject.Parse(Props[to % 2])),
                    });
                }
                Assert.True(Expected(type, shapes[to], Props[to % 2]) == ReadBack(path),
                    type + " từ hình " + from + " sang hình " + to + ": đọc lại không đúng blob");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void Xoa_KhongBiChanVaMatHan(string type)
    {
        for (int i = 0; i < Shapes[type].Length; i++)
        {
            var path = Create("xoa " + i + ".dxf", type, Shapes[type][i], Props[0]);
            using (var wt = DxfWorkingTree.Open(path))
                wt.ApplyOperations(new List<WtOperation> { WtOperation.Delete(null, Oid1) });
            using var after = DxfWorkingTree.Open(path);
            Assert.Empty(after.ListEntities(new List<string> { "A" }));
        }
    }

    /// <summary>Đường DXF đọc POLYLINE 2D thành `LWPolyline` (giới hạn đã biết, spec/format.md mục 6): hình phải đúng.</summary>
    [Fact]
    public void Polyline2d_SuaTaiCho_HinhDung()
    {
        const string wide = "{\"vertices\":[[0,0,0.5],[5,0,-1],[5,7,0]],\"closed\":true,\"elevation\":12.5,\"normal\":[0,0,-1]}";
        const string narrow = "{\"vertices\":[[1,1,0],[2,3,0]]}";
        foreach (var (from, to) in new[] { (wide, narrow), (narrow, wide) })
        {
            var path = Create("p2d " + from.Length + ".dxf", "Polyline2d", from, Props[0]);
            using (var wt = DxfWorkingTree.Open(path))
            {
                var handle = Assert.Single(wt.ListEntities(new List<string> { "A" })).Handle;
                wt.ApplyOperations(new List<WtOperation> { WtOperation.Update(handle, Oid1, "A", "Polyline2d", JObject.Parse(to), JObject.Parse(Props[0])) });
            }
            var expected = JObject.Parse(to);
            foreach (JArray vertex in (JArray)expected["vertices"]!)
            {
                vertex.Add(0);
                vertex.Add(0);
            }
            Assert.Equal(Expected("LWPolyline", expected.ToString(), Props[0]), ReadBack(path));
        }
    }

    private static string[] Pairs(string path) => System.IO.File.ReadAllLines(path).Select(l => l.Trim()).ToArray();

    /// <summary>Vị trí dòng giá trị của nhóm `code` đầu tiên trong entity ELLIPSE của tệp.</summary>
    private static int EllipseValueAt(string[] lines, string code)
    {
        // Tệp là các cặp dòng (mã, giá trị): mã ở dòng chẵn.
        int i = 0;
        while (!(lines[i] == "0" && lines[i + 1] == "ELLIPSE")) i += 2;
        for (i += 2; lines[i] != "0"; i += 2)
        {
            if (lines[i] == code) return i + 1;
        }
        throw new Xunit.Sdk.XunitException("ELLIPSE thiếu nhóm " + code);
    }

    private static double Number(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>netDxf ghi tham số trong (-π, π]; cùng điểm trên ellipse với giá trị trong [0, 2π).</summary>
    private static double Turn(double radians) => radians < 0 ? radians + 2 * Math.PI : radians;

    /// <summary>
    /// nhóm 41, 42 là tham số ellipse theo radian (tài liệu DXF, và là thứ AutoCAD đọc),
    /// không phải góc cực. Đủ bốn góc phần tư, tỉ lệ trục khác 1, cả tạo mới lẫn sửa tại chỗ.
    /// </summary>
    [Theory]
    [InlineData(0.5, 0.5, 2.25)]
    [InlineData(0.25, 1.75, 3.5)]
    [InlineData(0.8, 5.5, 1.125)]
    [InlineData(0.1, 4, 6)]
    public void CungEllipse_Nhom41Va42LaThamSo(double ratio, double start, double end)
    {
        var geom = new JObject
        {
            ["center"] = new JArray(4, 5, 0), ["majorAxis"] = new JArray(3, 4, 0), ["radiusRatio"] = ratio,
            ["startParam"] = start, ["endParam"] = end,
        }.ToString();
        var created = Create("cung.dxf", "Ellipse", geom, Props[0]);
        var updated = Create("cung sua.dxf", "Ellipse", Shapes["Ellipse"][0], Props[0]);
        using (var wt = DxfWorkingTree.Open(updated))
        {
            var handle = Assert.Single(wt.ListEntities(new List<string> { "A" })).Handle;
            wt.ApplyOperations(new List<WtOperation> { WtOperation.Update(handle, Oid1, "A", "Ellipse", JObject.Parse(geom), JObject.Parse(Props[0])) });
        }
        foreach (var path in new[] { created, updated })
        {
            var lines = Pairs(path);
            Assert.Equal(ratio, Number(lines[EllipseValueAt(lines, "40")]), 9);
            Assert.Equal(start, Turn(Number(lines[EllipseValueAt(lines, "41")])), 9);
            Assert.Equal(end, Turn(Number(lines[EllipseValueAt(lines, "42")])), 9);
            Assert.Equal(Expected("Ellipse", geom, Props[0]), ReadBack(path));
        }
    }

    /// <summary>
    /// Đọc phần thực thể ELLIPSE viết tay theo tài liệu DXF (netDxf chỉ dựng phần đầu tệp): nhóm 41, 42
    /// phải ra đúng `startParam`, `endParam`.
    /// </summary>
    [Fact]
    public void CungEllipse_DocDxfVietTay()
    {
        var path = Create("viet tay.dxf", "Ellipse", Shapes["Ellipse"][0], Props[0]);
        var lines = System.IO.File.ReadAllLines(path).ToList();
        int at = 0;
        while (!(lines[at].Trim() == "0" && lines[at + 1].Trim() == "ELLIPSE")) at += 2;
        int next = at + 2;
        while (lines[next].Trim() != "0") next += 2;
        lines.RemoveRange(at, next - at);
        lines.InsertRange(at, new[]
        {
            "0", "ELLIPSE", "5", "7F1", "100", "AcDbEntity", "8", "A", "100", "AcDbEllipse",
            "10", "10.0", "20", "20.0", "30", "0.0", "11", "0.0", "21", "8.0", "31", "0.0",
            "210", "0.0", "220", "0.0", "230", "1.0", "40", "0.25", "41", "0.75", "42", "4.5",
        });
        System.IO.File.WriteAllLines(path, lines);
        using var wt = DxfWorkingTree.Open(path);
        var entity = Assert.Single(wt.ListEntities(new List<string> { "A" }));
        Assert.Equal(
            Expected("Ellipse", "{\"center\":[10,20,0],\"majorAxis\":[0,8,0],\"radiusRatio\":0.25,\"startParam\":0.75,\"endParam\":4.5}", Props[0]),
            BlobOf(entity.ToWorkingTreeObject()));
    }

    [Fact]
    public void Text_GocNghieng_GhiBangDo_NhuAutoCad()
    {
        var path = Create("nghieng.dxf", "Text", Shapes["Text"][1], Props[0]);
        var lines = System.IO.File.ReadAllLines(path).Select(l => l.Trim()).ToArray();
        int at = Array.IndexOf(lines, "Đất ở");
        Assert.True(at > 0);
        // Nhóm 51 (độ) nằm sau nội dung chữ trong cùng entity.
        int oblique = Array.IndexOf(lines, "51", at);
        Assert.Equal(15.0, double.Parse(lines[oblique + 1], System.Globalization.CultureInfo.InvariantCulture), 5);
    }
}
