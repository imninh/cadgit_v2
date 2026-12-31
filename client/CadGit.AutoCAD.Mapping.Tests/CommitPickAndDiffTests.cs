using System;
using System.Collections.Generic;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.AutoCAD.Mapping.Tests
{
    public sealed class EntitySummaryTests
    {
        [Theory]
        [InlineData("Line", "{start:[0,0,0],end:[1.5,2,3]}", "(0; 0) → (1.5; 2; 3)")]
        [InlineData("Circle", "{center:[1,2,0],radius:2.25}", "tâm (1; 2), bán kính 2.25")]
        [InlineData("LWPolyline", "{vertices:[[1,2,0.5],[3,4,0]],closed:true}", "2 đỉnh, kín, đỉnh đầu (1; 2)")]
        [InlineData("Polyline3d", "{vertices:[[1,2,3]]}", "1 đỉnh, hở, đỉnh đầu (1; 2)")]
        [InlineData("Text", "{contents:'So nha 12',position:[5,6,0],height:2.5}", "\"So nha 12\", tại (5; 6), cao 2.5")]
        [InlineData("MText", "{contents:'a\\nb',location:[5,6,0],height:2.5}", "\"a b\", tại (5; 6), cao 2.5")]
        public void Hinh(string type, string geom, string expected) =>
            Assert.Equal(expected, EntitySummary.Geometry(type, JObject.Parse(geom)));

        [Fact]
        public void ThuocTinh()
        {
            Assert.Equal("RGB 1,2,3", EntitySummary.Color("rgb:1,2,3"));
            Assert.Equal("ByBlock", EntitySummary.Linetype("byblock"));
            Assert.Equal("dashed", EntitySummary.Linetype("dashed"));
            Assert.Equal("Mặc định", EntitySummary.Lineweight("default"));
            Assert.Equal("0.25 mm", EntitySummary.Lineweight("lw:25"));
        }
    }

    public sealed class CommitPickModelTests
    {
        private static readonly string A = new string('a', 64);
        private static readonly string B = new string('b', 64);
        private static readonly string C = new string('c', 64);

        private static IReadOnlyList<string> ParentsOf(string hash) =>
            hash == C ? new[] { B } : hash == B ? new[] { A } : new string[0];

        [Fact]
        public void MacDinh_TuLaCha_ToiLaCommitDangChon()
        {
            var model = new CommitPickModel(new[] { C, B, A }, B, ParentsOf);
            Assert.Equal((2, 1), (model.From, model.To));
            model = new CommitPickModel(new[] { C, B, A }, null, ParentsOf);
            Assert.Equal((1, 0), (model.From, model.To));
        }

        [Fact]
        public void CommitDauTien_KhongCoCha() =>
            Assert.Equal(-1, new CommitPickModel(new[] { C, B, A }, A, ParentsOf).From);

        [Fact]
        public void CommitNgoaiDanhSach_DuocThemVao()
        {
            var model = new CommitPickModel(new[] { C }, B, ParentsOf);
            Assert.Equal(new[] { C, B, A }, model.Hashes);
            Assert.Equal((2, 1), (model.From, model.To));
        }

        [Fact]
        public void CungCommit_BaoLoi()
        {
            Assert.Null(CommitPickModel.Validate(1, 0));
            Assert.Contains("cùng một commit", CommitPickModel.Validate(1, 1));
            Assert.Contains("ô Từ", CommitPickModel.Validate(-1, 1));
            Assert.Contains("ô Tới", CommitPickModel.Validate(0, -1));
        }

        [Fact]
        public void Nhan_CoGioVaTacGia()
        {
            string body = "{\"author\":{\"id\":1,\"name\":\"Tham do\"},\"message\":\"Sua nha\\nchi tiet\",\"parents\":[],\"time\":\"2026-12-26T01:30:00Z\",\"tree\":\"" + A + "\",\"v\":1}";
            var zone = TimeZoneInfo.CreateCustomTimeZone("vn", TimeSpan.FromHours(7), "vn", "vn");
            Assert.Equal("bbbbbbbb  26/12/2026 08:30  Tham do  Sua nha", CommitPickModel.Label(B, TreeReader.ParseCommitBody(body), zone));
            Assert.Equal("bbbbbbbb", CommitPickModel.Label(B, null, zone));
        }
    }
}
