using System.Collections.Generic;
using System.Linq;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.Core;
using Xunit;

namespace CadGit.AutoCAD.Mapping.Tests
{
    /// <summary>Lọc, sắp xếp, tick và áp lựa chọn của bảng CG_RESOLVE.</summary>
    public sealed class ConflictTableTests
    {
        private static ConflictRow Row(string key, string kind, params string[] layers) =>
            new ConflictRow(key, ConflictModel.KindText(kind), "chi tiết " + key, ConflictModel.ValidChoices(kind), null, layers);

        /// <summary>a, b: sửa–sửa ở Nhà; c: xóa–sửa ở Nhà; d: layer–layer Nhà / Đường; e: sửa–sửa ở Đường.</summary>
        private static ConflictTable Table() => new ConflictTable(new[]
        {
            Row("a", ConflictKind.EditEdit, "Nhà"),
            Row("b", ConflictKind.EditEdit, "Nhà"),
            Row("c", ConflictKind.DeleteEdit, "Nhà"),
            Row("d", ConflictKind.LayerLayer, "Nhà", "Đường"),
            Row("e", ConflictKind.EditEdit, "Đường"),
        });

        private static string Keys(IEnumerable<ConflictRow> rows) => string.Concat(rows.Select(r => r.Key));

        private static ConflictRow Get(ConflictTable table, string key) => table.Rows.Single(r => r.Key == key);

        private static void Tick(ConflictTable table, string keys)
        {
            foreach (char key in keys) Get(table, key.ToString()).Ticked = true;
        }

        [Fact]
        public void Loc_TheoLoaiLayerTrangThai()
        {
            var table = Table();
            Assert.Equal(new[] { "Sửa–sửa", "Xóa–sửa", "Layer–layer" }, table.Kinds());
            Assert.Equal(new HashSet<string> { "Đường", "Nhà" }, table.Layers().ToHashSet());

            table.Filter("Sửa–sửa", null, ConflictStateFilter.All);
            Assert.Equal("abe", Keys(table.Visible));
            // Dòng layer–layer thuộc cả hai layer.
            table.Filter(null, "Đường", ConflictStateFilter.All);
            Assert.Equal("de", Keys(table.Visible));
            table.Filter("Sửa–sửa", "Đường", ConflictStateFilter.All);
            Assert.Equal("e", Keys(table.Visible));

            Get(table, "a").Choice = ConflictChoice.KeepOurs;
            table.Filter(null, null, ConflictStateFilter.Pending);
            Assert.Equal("bcde", Keys(table.Visible));
            table.Filter(null, null, ConflictStateFilter.Chosen);
            Assert.Equal("a", Keys(table.Visible));
        }

        [Fact]
        public void Loc_KhongMatTickVaLuaChon()
        {
            var table = Table();
            Tick(table, "ac");
            table.Apply(table.Targets(new ConflictRow[0]), ConflictChoice.TakeTheirs);
            table.Filter(null, "Đường", ConflictStateFilter.All);
            table.Filter(null, null, ConflictStateFilter.All);
            Assert.Equal("ac", Keys(table.Rows.Where(r => r.Ticked)));
            Assert.Equal("ac", Keys(table.Rows.Where(r => r.Choice == ConflictChoice.TakeTheirs && r.Changed)));
        }

        [Fact]
        public void Nut_TacDongDongTickTruocRoiMoiToiBoiDen()
        {
            var table = Table();
            var highlighted = new[] { Get(table, "e") };
            Assert.Equal("e", Keys(table.Targets(highlighted)));
            Tick(table, "ab");
            Assert.Equal("ab", Keys(table.Targets(highlighted)));
        }

        [Fact]
        public void Nut_KhongDoiDongTickBiLocAn()
        {
            var table = Table();
            Tick(table, "abe");
            table.Filter(null, "Đường", ConflictStateFilter.All);
            Assert.Equal(2, table.HiddenTickedCount);
            Assert.Equal("Đã chọn 0/5; 3 dòng đang tick (2 dòng tick đang bị lọc ẩn, các nút không đổi chúng)", table.Summary());
            Assert.Equal(1, table.Apply(table.Targets(new ConflictRow[0]), ConflictChoice.KeepOurs));
            Assert.Equal("e", Keys(table.Rows.Where(r => r.Choice.HasValue)));

            // Mọi dòng tick đều bị ẩn: nút tác động lên dòng bôi đen đang hiện, không phải dòng ẩn.
            table.Filter("Layer–layer", null, ConflictStateFilter.All);
            Assert.Equal("d", Keys(table.Targets(new[] { Get(table, "d"), Get(table, "a") })));
        }

        [Fact]
        public void Nut_ChiBatKhiMoiDongCungCho()
        {
            var table = Table();
            Tick(table, "ab");
            Assert.True(ConflictTable.CanApply(table.Targets(new ConflictRow[0]), ConflictChoice.KeepBoth));
            Tick(table, "c");
            var targets = table.Targets(new ConflictRow[0]);
            Assert.False(ConflictTable.CanApply(targets, ConflictChoice.KeepBoth));
            Assert.Equal(0, table.Apply(targets, ConflictChoice.KeepBoth));
            Assert.DoesNotContain(table.Rows, r => r.Choice.HasValue);
            Assert.False(ConflictTable.CanApply(new ConflictRow[0], ConflictChoice.KeepOurs));
        }

        [Fact]
        public void ApChoMucConLai_BoQuaDongDaChonVaDongKhongCho()
        {
            var table = Table();
            table.Apply(new[] { Get(table, "a") }, ConflictChoice.TakeTheirs);
            table.Filter(null, "Nhà", ConflictStateFilter.All);
            Assert.Equal((1, 2), table.ApplyToRest(ConflictChoice.KeepBoth));
            Assert.Equal(ConflictChoice.TakeTheirs, Get(table, "a").Choice);
            Assert.Equal(ConflictChoice.KeepBoth, Get(table, "b").Choice);
            Assert.Null(Get(table, "c").Choice);
            Assert.Null(Get(table, "e").Choice);
        }

        [Fact]
        public void ApChoMucConLai_KhiDangLocChuaChon_DongVuaChonRoiKhoiBang()
        {
            var table = Table();
            table.Filter(null, null, ConflictStateFilter.Pending);
            Assert.Equal((5, 0), table.ApplyToRest(ConflictChoice.KeepOurs));
            Assert.Empty(table.Visible);
            Assert.Equal("Đã chọn 5/5; 0 dòng đang tick", table.Summary());
        }

        [Fact]
        public void TickTatCa_BaTrangThai()
        {
            var table = Table();
            Assert.Equal(TickState.None, table.VisibleTicks);
            Tick(table, "a");
            Assert.Equal(TickState.Some, table.VisibleTicks);
            table.Filter("Sửa–sửa", null, ConflictStateFilter.All);
            table.ToggleVisibleTicks();
            Assert.Equal(TickState.All, table.VisibleTicks);
            Assert.Equal("abe", Keys(table.Rows.Where(r => r.Ticked)));
            table.ToggleVisibleTicks();
            Assert.Equal(TickState.None, table.VisibleTicks);
            table.Filter("không có", null, ConflictStateFilter.All);
            Assert.Equal(TickState.None, table.VisibleTicks);
        }

        [Fact]
        public void PhimCach_TickHetRoiMoiBo()
        {
            var table = Table();
            Tick(table, "a");
            var highlighted = new[] { Get(table, "a"), Get(table, "b") };
            table.ToggleTicks(highlighted);
            Assert.Equal("ab", Keys(table.Rows.Where(r => r.Ticked)));
            table.ToggleTicks(highlighted);
            Assert.DoesNotContain(table.Rows, r => r.Ticked);
        }

        [Fact]
        public void SapXep_GiuThuTuGocKhiBangNhau_BamLaiThiDao()
        {
            var table = Table();
            table.SortBy(ConflictColumn.Kind);
            Assert.Equal("dabec", Keys(table.Visible));
            table.SortBy(ConflictColumn.Kind);
            Assert.True(table.Descending);
            Assert.Equal("cabed", Keys(table.Visible));
            table.SortBy(ConflictColumn.Entity);
            Assert.False(table.Descending);
            table.Filter("Sửa–sửa", null, ConflictStateFilter.All);
            Assert.Equal("abe", Keys(table.Visible));
        }

        [Fact]
        public void HaiNghinDong_ThaoTacNhanh()
        {
            var rows = Enumerable.Range(0, 2000).Select(i => Row("k" + i, ConflictKind.EditEdit, "L" + (i % 50))).ToArray();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var table = new ConflictTable(rows);
            table.ToggleVisibleTicks();
            table.Filter(null, "L7", ConflictStateFilter.All);
            table.Filter(null, null, ConflictStateFilter.All);
            Assert.Equal(2000, table.Apply(table.Targets(new ConflictRow[0]), ConflictChoice.KeepBoth));
            Assert.True(clock.ElapsedMilliseconds < 1000, clock.ElapsedMilliseconds + " ms");
        }
    }
}
