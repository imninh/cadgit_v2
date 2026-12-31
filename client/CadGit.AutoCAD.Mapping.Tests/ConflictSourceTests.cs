#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.Core;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.AutoCAD.Mapping.Tests
{
    /// <summary>Ba bản của xung đột và diff hai commit đọc từ kho thật trên đĩa.</summary>
    public sealed class ConflictSourceTests : IDisposable
    {
        private const string Time = "2026-12-26T01:30:00Z";
        private static readonly LayerProps Plain = new LayerProps("aci:7", "continuous", "default", null);

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "cadgit-p528-" + Guid.NewGuid().ToString("N"));
        private readonly LocalRepo _repo;

        public ConflictSourceTests() => _repo = LocalRepo.Init(_dir, new RepoConfig());

        public void Dispose() => Directory.Delete(_dir, true);

        private static string Oid(int n) => n.ToString("x8") + "-aaaa-4aaa-8aaa-aaaaaaaaaaaa";

        private string Blob(string type, JObject geom, JObject? props = null) =>
            _repo.Objects.Put(ObjectKind.Blob, EntityConverter.ToBlob(WtBuilder.Entity(type, geom, props ?? WtBuilder.Props())).Body);

        private string Line(double x, JObject? props = null) => Blob("Line",
            new JObject { ["start"] = new JArray(0.0, 0.0, 0.0), ["end"] = new JArray(x, 0.0, 0.0) }, props);

        private string Circle(double radius) => Blob("Circle",
            new JObject { ["center"] = new JArray(1.0, 2.0, 0.0), ["radius"] = radius });

        private static Snapshot Snap(LayerInfo[] layers, params (int Oid, string Layer, string Blob)[] objects)
        {
            var layerMap = new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance);
            foreach (var layer in layers) layerMap[layer.Name.ToUpperInvariant()] = layer;
            var objectMap = new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance);
            foreach (var item in objects) objectMap[Oid(item.Oid)] = new SnapshotObject(item.Layer, item.Blob);
            return new Snapshot(layerMap, objectMap);
        }

        private static LayerInfo[] Layers(LayerProps? props = null) =>
            new[] { new LayerInfo("Nha", Plain), new LayerInfo("Duong", Plain), new LayerInfo("Song", props ?? Plain) };

        private MergeSession Session(Snapshot @base, Snapshot ours, Snapshot theirs, params MergeResolution[] done)
        {
            var author = new CommitAuthor(1, "Tham do");
            string Commit(Snapshot snapshot, string message) =>
                _repo.CreateCommit(snapshot, new List<string>(), author, message, Time, message);
            string b = Commit(@base, "goc");
            string o = Commit(ours, "cua toi");
            string t = Commit(theirs, "cua ho");
            var keys = new HashSet<string>(done.Select(d => d.Key));
            var conflicts = Merge.MergeSnapshots(@base, ours, theirs).Conflicts.Where(c => !keys.Contains(MergeSession.KeyOf(c))).ToList();
            return new MergeSession(b, o, t, conflicts, done);
        }

        private static ComparisonLine LineOf(ConflictComparison comparison, string label) => comparison.Lines.Single(l => l.Label == label);

        private ConflictRow Read(MergeSession session, string key)
        {
            var source = new ConflictSource(_repo, session);
            var row = source.BuildRows().Single(r => r.Key == key);
            source.ReadDetail(row).ApplyTo(row);
            return row;
        }

        [Fact]
        public void SuaSua_NoiDungPhanKhacVaInDamPhanKhacGoc()
        {
            var session = Session(
                Snap(Layers(), (1, "NHA", Line(10))),
                Snap(Layers(), (1, "NHA", Line(20, WtBuilder.Props("aci:1", "bylayer", "lw:30")))),
                Snap(Layers(), (1, "NHA", Line(30, WtBuilder.Props("aci:1")))));
            var row = Read(session, Oid(1));
            Assert.Equal("Line 00000001", row.EntityText);
            Assert.Equal("Nha", row.LayerText);
            Assert.Equal("hình dạng, độ dày", row.Detail);

            var shape = LineOf(row.Comparison!, "Hình dạng");
            Assert.Equal("(0; 0) → (10; 0)", shape.Base);
            Assert.Equal("(0; 0) → (20; 0)", shape.Ours);
            Assert.Equal("(0; 0) → (30; 0)", shape.Theirs);
            Assert.True(shape.OursDiffers && shape.TheirsDiffers);
            var color = LineOf(row.Comparison!, "Màu");
            Assert.Equal(("ByLayer", "ACI 1", "ACI 1"), (color.Base, color.Ours, color.Theirs));
            var weight = LineOf(row.Comparison!, "Độ dày");
            Assert.Equal("0.3 mm", weight.Ours);
            Assert.True(weight.OursDiffers);
            Assert.False(weight.TheirsDiffers);
            var layer = LineOf(row.Comparison!, "Layer");
            Assert.Equal("Nha", layer.Base);
            Assert.False(layer.OursDiffers || layer.TheirsDiffers);
        }

        [Fact]
        public void HaiLayer_NoiTenHaiLayer_KeCaTruocKhiDocBlob()
        {
            string blob = Line(10);
            var session = Session(Snap(Layers(), (1, "NHA", blob)), Snap(Layers(), (1, "DUONG", blob)), Snap(Layers(), (1, "SONG", blob)));
            const string text = "object được chuyển sang hai layer khác nhau: của tôi Duong, của họ Song";
            var row = new ConflictSource(_repo, session).BuildRows().Single();
            Assert.Equal(text, row.Detail);
            Assert.Equal(new[] { "Duong", "Song" }, row.Layers);
            Assert.Equal(text, Read(session, Oid(1)).Detail);
        }

        [Fact]
        public void XoaVaSua_NoiBenNaoXoaVaBenKiaDoiGi()
        {
            var session = Session(
                Snap(Layers(), (1, "NHA", Line(10)), (2, "NHA", Circle(5))),
                Snap(Layers(), (2, "DUONG", Circle(5))),
                Snap(Layers(), (1, "NHA", Line(30))));
            var deletedHere = Read(session, Oid(1));
            Assert.Equal("của tôi: đã xóa; của họ: đổi hình dạng", deletedHere.Detail);
            Assert.Equal("(đã xóa)", LineOf(deletedHere.Comparison!, "Màu").Ours);
            Assert.True(LineOf(deletedHere.Comparison!, "Màu").OursDiffers);
            Assert.Equal("của tôi: đổi layer; của họ: đã xóa", Read(session, Oid(2)).Detail);
            Assert.Equal("tâm (1; 2), bán kính 5", LineOf(Read(session, Oid(2)).Comparison!, "Hình dạng").Base);
        }

        [Fact]
        public void ThemThem_KhongCoGoc_KhongInDam()
        {
            var session = Session(Snap(Layers()), Snap(Layers(), (1, "NHA", Line(10))), Snap(Layers(), (1, "NHA", Circle(2))));
            var row = Read(session, Oid(1));
            Assert.Equal("Line → Circle 00000001", row.EntityText);
            Assert.Equal("kiểu", row.Detail);
            Assert.Equal("(không có)", LineOf(row.Comparison!, "Hình dạng").Base);
            Assert.DoesNotContain(row.Comparison!.Lines, l => l.OursDiffers || l.TheirsDiffers);
        }

        [Fact]
        public void ThuocTinhLayer_SoTungThuocTinh()
        {
            var session = Session(Snap(Layers()),
                Snap(Layers(new LayerProps("aci:1", "continuous", "default", null))),
                Snap(Layers(new LayerProps("aci:3", "continuous", "lw:50", null))));
            var row = Read(session, "layer:SONG");
            Assert.Equal("Layer", row.EntityText);
            Assert.Equal("Song", row.LayerText);
            Assert.Equal("màu, độ dày", row.Detail);
            Assert.Equal("0.5 mm", LineOf(row.Comparison!, "Độ dày").Theirs);
            Assert.False(LineOf(row.Comparison!, "Độ dày").OursDiffers);
            Assert.Equal((null, null), new ConflictSource(_repo, session).Ghosts("layer:SONG"));
        }

        [Fact]
        public void MucDaGiai_LayBaBanTuSnapshot_DienSanLuaChon()
        {
            var done = new MergeResolution { Key = Oid(1), Kind = ConflictKind.EditEdit, Choice = ConflictChoice.TakeTheirs };
            var session = Session(Snap(Layers(), (1, "NHA", Line(10))), Snap(Layers(), (1, "NHA", Line(20))), Snap(Layers(), (1, "NHA", Line(30))), done);
            var row = Read(session, Oid(1));
            Assert.Equal(ConflictChoice.TakeTheirs, row.Choice);
            Assert.False(row.Changed);
            Assert.Equal("hình dạng", row.Detail);
            var (@base, theirs) = new ConflictSource(_repo, session).Ghosts(Oid(1));
            Assert.Equal(10.0, (double)@base!["geom"]!["end"]![0]!);
            Assert.Equal(30.0, (double)theirs!["geom"]!["end"]![0]!);
        }

        [Fact]
        public void ThieuBlob_BaoLoiODongDo()
        {
            var session = Session(Snap(Layers(), (1, "NHA", Line(10))), Snap(Layers(), (1, "NHA", Line(20))),
                Snap(Layers(), (1, "NHA", new string('a', 64))));
            var row = Read(session, Oid(1));
            Assert.StartsWith("không đọc được: ", row.Detail);
            Assert.Null(row.Comparison);
        }

        [Fact]
        public void DocNen_DuMoiDong()
        {
            var ids = Enumerable.Range(1, 300).ToArray();
            var session = Session(
                Snap(Layers(), ids.Select(i => (i, "NHA", Line(i))).ToArray()),
                Snap(Layers(), ids.Select(i => (i, "NHA", Line(i + 0.25))).ToArray()),
                Snap(Layers(), ids.Select(i => (i, "NHA", Line(i + 0.5))).ToArray()));
            var source = new ConflictSource(_repo, session);
            var rows = source.BuildRows();
            // Không có thời gian đọc ngay: mọi dòng phải qua luồng nền.
            var loader = new ConflictDetailLoader(rows, source.ReadDetail, 0);
            Assert.True(SpinWait.SpinUntil(() => loader.Finished, 60000));
            Assert.Equal(300, loader.Take().Count);
            Assert.All(rows, r => Assert.Equal("hình dạng", r.Detail));
            Assert.Empty(loader.Take());
        }

        [Fact]
        public void DocNgay_ItDong_MoRaDaDuChu()
        {
            var session = Session(Snap(Layers(), (1, "NHA", Line(10))), Snap(Layers(), (1, "NHA", Line(20))), Snap(Layers(), (1, "NHA", Line(30))));
            var source = new ConflictSource(_repo, session);
            var rows = source.BuildRows();
            _ = new ConflictDetailLoader(rows, source.ReadDetail, 60000);
            Assert.Equal("hình dạng", rows.Single().Detail);
        }

        // ---------------------------------------------------------------- diff hai commit

        [Fact]
        public void DiffHaiCommit_DuBonLoaiVaThuocTinhLayer()
        {
            string same = Line(1);
            var from = Snap(Layers(), (1, "NHA", Line(10)), (2, "NHA", Circle(5)), (3, "NHA", same), (5, "NHA", Line(7)));
            var to = Snap(Layers(new LayerProps("aci:3", "continuous", "default", null)),
                (1, "NHA", Line(20)), (3, "DUONG", same), (4, "SONG", Circle(9)), (5, "DUONG", Line(8)));
            var model = CommitDiffModel.Build(from, to, blob => (string)EntityConverter.FromBlob(_repo.Objects.Get(blob).Body)["type"]!, 2000);

            StatusRow Row(int oid) => model.Rows.Single(r => r.Oid == Oid(oid));
            Assert.Equal(("modified", 30), (Row(1).Kind, Row(1).Aci));
            Assert.Equal(("deleted", 1, "Nha", "Circle đã xóa"), (Row(2).Kind, Row(2).Aci, Row(2).LayerName, Row(2).Description));
            Assert.Equal(("moved", 150, "Line từ Nha → Duong"), (Row(3).Kind, Row(3).Aci, Row(3).Description));
            Assert.Equal(("new", 3), (Row(4).Kind, Row(4).Aci));
            Assert.Contains("chuyển từ Nha → Duong", Row(5).Description);
            Assert.Equal("layer Song: màu ACI 7 → ACI 3", model.Rows.Single(r => r.Oid == null).Description);

            // Sửa: bóng xám rồi bản mới cam; ba loại kia mỗi loại một hình.
            Assert.Equal(new[] { 8, 30 }, model.ShapesOf(Oid(1)).Select(s => s.Aci));
            Assert.Equal(new[] { Line(10), Line(20) }, model.ShapesOf(Oid(1)).Select(s => s.Blob));
            Assert.Equal(Circle(5), model.ShapesOf(Oid(2)).Single().Blob);
            Assert.Equal(new[] { 1, 3, 8, 8, 30, 30, 150 }, model.Shapes.Select(s => s.Aci).OrderBy(a => a));
            Assert.False(model.Truncated);
            // Chú thích có đủ mọi màu đang vẽ.
            Assert.Subset(CommitDiffModel.CommitLegend.Select(l => l.Aci).ToHashSet(), model.Shapes.Select(s => (int?)s.Aci).ToHashSet());
        }

        [Fact]
        public void DiffHaiCommit_CatOGioiHan_VanZoomDuoc()
        {
            var from = Snap(Layers(), (1, "NHA", Line(1)), (2, "NHA", Line(2)));
            var to = Snap(Layers(), (1, "NHA", Line(3)), (2, "NHA", Line(4)));
            var model = CommitDiffModel.Build(from, to, _ => "Line", 3);
            Assert.True(model.Truncated);
            Assert.Equal(2, model.Shapes.Count);
            Assert.Equal(2, model.Rows.Count);
            Assert.Equal(2, model.ShapesOf(Oid(2)).Count);
        }
    }
}
