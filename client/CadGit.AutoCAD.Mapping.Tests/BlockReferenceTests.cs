using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.AutoCAD.Mapping.Tests
{
    /// <summary>Khối chèn (spec/format.md §6.1) qua lớp Mapping, không cần AutoCAD.</summary>
    public sealed class BlockReferenceTests
    {
        public static IEnumerable<object[]> Vectors() =>
            JArray.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "spec", "vectors", "canonical", "block-entities.json")))
                .Select(v => new object[] { (string)v["name"]!, (string)v["body"]!, (string)v["hash"]! });

        [Theory]
        [MemberData(nameof(Vectors))]
        public void VectorQuaDtoGiuMaBam(string name, string body, string hash)
        {
            var entity = EntityConverter.FromBlob(body);
            var geom = (JObject)entity["geom"]!;
            var parts = new JArray(AcadConverter.BlockPartsOf(geom)
                .Select(p => new JArray(p.Entity["type"]!, p.Layer, p.Entity["geom"]!, p.Entity["props"]!)));
            var back = AcadConverter.BlockReferenceToWt(AcadConverter.WtToBlockReference(geom), parts);
            var blob = EntityConverter.ToBlob(WtBuilder.Entity("BlockReference", back, (JObject)entity["props"]!));
            Assert.True(body == blob.Body, name);
            Assert.Equal(hash, blob.Hash);
        }

        [Fact]
        public void GeomCuaHaiLanChenKhongDungChungPhan()
        {
            var parts = new JArray { new JArray("Point", "0", new JObject { ["position"] = new JArray(1.0, 2.0, 0.0) }, WtBuilder.Props()) };
            var placement = new AcadBlockReference { Name = "cay" };
            var first = AcadConverter.BlockReferenceToWt(placement, parts);
            var second = AcadConverter.BlockReferenceToWt(placement, parts);
            first["parts"]![0]![1] = "KHAC";
            Assert.Equal("0", (string)second["parts"]![0]![1]!);
            Assert.Equal("0", (string)parts[0]![1]!);
            Assert.Null(first["scale"]);
            Assert.Null(first["base"]);
            Assert.Null(first["normal"]);
        }

        private static double[] Apply(AcadBlockReference d, double x, double y, double z)
        {
            var m = BlockPlacement.Matrix(d);
            return Enumerable.Range(0, 3).Select(i => m[4 * i] * x + m[4 * i + 1] * y + m[4 * i + 2] * z + m[4 * i + 3]).ToArray();
        }

        private static void Near(double[] actual, params double[] expected)
        {
            for (int i = 0; i < 3; i++) Assert.Equal(expected[i], actual[i], 9);
        }

        [Fact]
        public void MaTran_XoayTiLeVaDiemGoc()
        {
            // (3-1)·2 = 4 theo X, (4-1)·3 = 9 theo Y; xoay 90°: (-9, 4); dời (100, 200).
            var d = new AcadBlockReference { X = 100, Y = 200, Z = 5, Rotation = Math.PI / 2, Sx = 2, Sy = 3, Sz = 4, Bx = 1, By = 1, Bz = 1 };
            Near(Apply(d, 3, 4, 2), 91, 204, 9);
            Near(Apply(d, 1, 1, 1), 100, 200, 5);
        }

        [Fact]
        public void MaTran_LatVaPhapTuyenNghieng()
        {
            Near(Apply(new AcadBlockReference { Sx = -1 }, 3, 4, 0), -3, 4, 0);
            // Pháp tuyến (1,0,0): trục X của OCS là (0,1,0), trục Y là (0,0,1).
            Near(Apply(new AcadBlockReference { Nx = 1, Ny = 0, Nz = 0, X = 10 }, 3, 4, 5), 15, 3, 4);
            // Pháp tuyến (0,0,-1): trục X của OCS là (-1,0,0).
            Near(Apply(new AcadBlockReference { Nz = -1 }, 3, 4, 0), -3, 4, 0);
        }

        [Fact]
        public void SoPhepDat_ChapNhanSaiSoMayTinh_KhongChapNhanLechThat()
        {
            var d = new AcadBlockReference { X = 585000.5, Y = 2325000.25, Rotation = 0.3, Sx = 1.5, Sy = -2, Sz = 1, Bx = 584000, By = 2324000 };
            var m = BlockPlacement.Matrix(d);
            Assert.True(BlockPlacement.Matches(d, m));
            foreach (int i in new[] { 0, 1, 4, 5, 10 })
            {
                var off = (double[])m.Clone();
                off[i] += 1e-6;
                Assert.False(BlockPlacement.Matches(d, off), "phần xoay " + i);
            }
            var moved = (double[])m.Clone();
            moved[3] += 0.1;
            Assert.False(BlockPlacement.Matches(d, moved));
            moved[3] = double.NaN;
            Assert.False(BlockPlacement.Matches(d, moved));
        }

        [Fact]
        public void LyDoNeuTenKhoi()
        {
            Assert.Equal("khối \"Cây\": có khối lồng bên trong", BlockUnsupported.Of("Cây", BlockUnsupported.Nested).Message);
            Assert.Equal("có phần kiểu Hatch chưa hỗ trợ", BlockUnsupported.Part("Hatch", null));
        }

        [Theory]
        [InlineData("BlockReference", "BlockReference")]
        [InlineData("MInsertBlock", "MInsertBlock")]
        [InlineData("Table", "Table")]
        public void ChiDungLopBlockReference(string clrName, string expected) =>
            Assert.Equal(expected, EntityTypeNames.ToWtType(clrName));

        [Theory]
        [InlineData("{name:'cay',position:[5,6,0],rotation:0,parts:[1,2]}", "khối \"cay\", tại (5; 6), 2 phần")]
        [InlineData("{name:'cay',position:[5,6,0],rotation:1.5707963267948966,scale:[2,-1,1],parts:[1]}",
            "khối \"cay\", tại (5; 6), góc 90°, tỉ lệ (2; -1; 1), 1 phần")]
        public void TomTat(string geom, string expected) =>
            Assert.Equal(expected, EntitySummary.Geometry("BlockReference", JObject.Parse(geom)));

        [Fact]
        public void DiffHaiCommit_DemPhanCuaKhoi()
        {
            string small = new string('a', 64), big = new string('b', 64);
            string Oid(int n) => "00000000-0000-4000-8000-00000000000" + n;
            Snapshot Snap(params (int N, string Blob)[] objects)
            {
                var map = new SortedDictionary<string, SnapshotObject>(StringComparer.Ordinal);
                foreach (var (n, blob) in objects) map[Oid(n)] = new SnapshotObject("NHA", blob);
                return new Snapshot(new SortedDictionary<string, LayerInfo>(StringComparer.Ordinal), map);
            }
            var model = CommitDiffModel.Build(Snap(), Snap((1, small), (2, big), (3, small)), _ => "BlockReference", 5,
                blob => blob == big ? 5 : 1);
            Assert.True(model.Truncated);
            Assert.Equal(new[] { Oid(1) }, model.Shapes.Select(s => s.Oid));
            Assert.Equal(5, model.ShapesOf(Oid(2)).Single().Weight);
        }

        [Fact]
        public void LenhGhiBanVeTuChoiKhiDangSuaKhoi()
        {
            string commands = Path.Combine(RepoRoot(), "client", "CadGit.AutoCAD", "Commands");
            var expected = new Dictionary<string, int>
            {
                ["CloneCommand.cs"] = 2, ["InitCommand.cs"] = 2, ["CommitCommand.cs"] = 2, ["PullCommand.cs"] = 2,
                ["RevertCommand.cs"] = 2, ["SwitchMergeCommands.cs"] = 2, ["ResolveCommand.cs"] = 3, ["UntrackCleanupCommands.cs"] = 1,
            };
            foreach (var pair in expected)
                Assert.Equal(pair.Value, File.ReadAllText(Path.Combine(commands, pair.Key)).Split("RefuseWhileEditingBlock(").Length - 1);
        }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "client", "CadGit.AutoCAD", "PluginApp.cs"))) dir = dir.Parent;
            return (dir ?? throw new DirectoryNotFoundException(AppContext.BaseDirectory)).FullName;
        }
    }
}
