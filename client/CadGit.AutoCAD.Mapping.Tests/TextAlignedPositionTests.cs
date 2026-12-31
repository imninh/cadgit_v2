using System;
using CadGit.AutoCAD.Mapping;
using CadGit.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.AutoCAD.Mapping.Tests
{
    /// <summary>
    /// Text căn lề mà AutoCAD suy `Position` từ điểm căn thì
    /// `position` lấy bằng `alignPoint`; căn trái, Aligned (3) và Fit (5) giữ nguyên.
    /// `hAlign` theo enum `TextHorizontalMode`: Left 0, Center 1, Right 2,
    /// Align 3, Mid 4, Fit 5; `vAlign` theo `TextVerticalMode`: Base 0, Bottom 1,
    /// Mid 2, Top 3.
    /// </summary>
    public sealed class TextAlignedPositionTests
    {
        private static readonly double S45 = Math.Sin(Math.PI / 4.0);

        private static AcadText Text(int h, int v, double[] pos, double[]? align, double[]? normal = null)
        {
            normal ??= new[] { 0.0, 0.0, 1.0 };
            return new AcadText
            {
                X = pos[0], Y = pos[1], Z = pos[2],
                Height = 2.5, Rotation = 0.0, Contents = "Chu", Style = "Standard", WidthFactor = 1.0,
                HAlign = h, VAlign = v,
                HasAlignPoint = align != null,
                Ax = align?[0] ?? 0.0, Ay = align?[1] ?? 0.0, Az = align?[2] ?? 0.0,
                Nx = normal[0], Ny = normal[1], Nz = normal[2],
            };
        }

        private static JObject BlobGeom(JObject wtGeom)
        {
            var blob = EntityConverter.ToBlob(WtBuilder.Entity("Text", wtGeom, WtBuilder.Props()));
            return (JObject)JObject.Parse(blob.Body)["geom"]!;
        }

        private static long[] Ints(JToken token)
        {
            var a = (JArray)token;
            return new[] { Convert.ToInt64(((JValue)a[0]).Value), Convert.ToInt64(((JValue)a[1]).Value), Convert.ToInt64(((JValue)a[2]).Value) };
        }

        private static double[] Doubles(JToken token)
        {
            var a = (JArray)token;
            return new[] { (double)a[0], (double)a[1], (double)a[2] };
        }

        [Fact]
        public void TaiHienLoi5_P513_BlobHaiBanVeGiongNhau()
        {
            // Số đo thật của kịch bản `text-tilted`: Text MC (h 1, v 2),
            // pháp tuyến (0, -sin45, cos45). A là bản gốc; B là bản clone, AutoCAD
            // tính lại Position từ điểm căn đã làm tròn q6.
            var normal = new[] { 0.0, -S45, S45 };
            var a = Text(1, 2,
                new[] { 1.0675306957708042, 2.6516504294495533, 2.6516504294495529 },
                new[] { 10.0, 3.5355339059327378, 3.5355339059327373 }, normal);
            var b = Text(1, 2,
                new[] { 1.0675306957708042, 2.6516505235168162, 2.6516505235168162 },
                new[] { 10.0, 3.5355340000000006, 3.5355340000000006 }, normal);

            // Nguyên nhân: Position y lượng tử q6 rơi về hai phía của 2651650,5.
            Assert.Equal(2651650L, (long)Math.Round(2.6516504294495533 * 1e6, MidpointRounding.ToEven));
            Assert.Equal(2651651L, (long)Math.Round(2.6516505235168162 * 1e6, MidpointRounding.ToEven));

            var blobA = EntityConverter.ToBlob(WtBuilder.Entity("Text", AcadConverter.TextToWt(a), WtBuilder.Props()));
            var blobB = EntityConverter.ToBlob(WtBuilder.Entity("Text", AcadConverter.TextToWt(b), WtBuilder.Props()));
            Assert.Equal(blobA.Body, blobB.Body);
            Assert.Equal(blobA.Hash, blobB.Hash);

            // Hai điểm trong blob bằng nhau: q6 của điểm căn (10; 3,535534; 3,535534).
            var geom = (JObject)JObject.Parse(blobA.Body)["geom"]!;
            Assert.Equal(new[] { 10000000L, 3535534L, 3535534L }, Ints(geom["position"]!));
            Assert.Equal(new[] { 10000000L, 3535534L, 3535534L }, Ints(geom["alignPoint"]!));
        }

        [Fact]
        public void CanTrai_GiuPosition_KhongCoAlignPoint()
        {
            var g = AcadConverter.TextToWt(Text(0, 0, new[] { 1.2345674, 2.5, 0.0 }, null));
            Assert.Equal(new[] { 1.2345674, 2.5, 0.0 }, Doubles(g["position"]!));
            Assert.Null(g["alignPoint"]);
            Assert.Equal(new[] { 1234567L, 2500000L, 0L }, Ints(BlobGeom(g)["position"]!));
            Assert.False(AcadConverter.PositionDerivedFromAlignPoint(0, 0));
        }

        [Theory]
        [InlineData(1, 0)] // Center
        [InlineData(2, 0)] // Right
        [InlineData(4, 0)] // Middle (TextMid)
        [InlineData(1, 2)] // MC
        [InlineData(0, 3)] // TL: căn trái nhưng vAlign khác 0
        [InlineData(2, 1)] // BR
        public void CanLeSuyRa_PositionBangAlignPoint(int h, int v)
        {
            // Position (do AutoCAD suy ra) khác hẳn điểm căn: phải bị bỏ.
            var g = AcadConverter.TextToWt(Text(h, v, new[] { 3.0000004, 4.9999996, 0.0 }, new[] { 12.3456784, -7.6543216, 0.5 }));
            Assert.True(AcadConverter.PositionDerivedFromAlignPoint(h, v));
            Assert.Equal(new[] { 12.3456784, -7.6543216, 0.5 }, Doubles(g["position"]!));
            Assert.Equal(new[] { 12.3456784, -7.6543216, 0.5 }, Doubles(g["alignPoint"]!));
            var blob = BlobGeom(g);
            Assert.Equal(new[] { 12345678L, -7654322L, 500000L }, Ints(blob["position"]!));
            Assert.Equal(new[] { 12345678L, -7654322L, 500000L }, Ints(blob["alignPoint"]!));
            // Ghi ra bản vẽ: Position đặt bằng điểm căn, AutoCAD tự tính lại.
            var back = AcadConverter.WtToText(g);
            Assert.Equal(12.3456784, back.X);
            Assert.Equal(12.3456784, back.Ax);
        }

        [Theory]
        [InlineData(3)] // Aligned (TextAlign)
        [InlineData(5)] // Fit (TextFit)
        public void AlignedVaFit_GiuHaiDiem(int h)
        {
            var g = AcadConverter.TextToWt(Text(h, 0, new[] { 1.1111114, 2.2222226, 0.0 }, new[] { 21.3333334, 2.2222226, 0.0 }));
            Assert.False(AcadConverter.PositionDerivedFromAlignPoint(h, 0));
            Assert.Equal(new[] { 1.1111114, 2.2222226, 0.0 }, Doubles(g["position"]!));
            Assert.Equal(new[] { 21.3333334, 2.2222226, 0.0 }, Doubles(g["alignPoint"]!));
            var blob = BlobGeom(g);
            Assert.Equal(new[] { 1111111L, 2222223L, 0L }, Ints(blob["position"]!));
            Assert.Equal(new[] { 21333333L, 2222223L, 0L }, Ints(blob["alignPoint"]!));
        }

        private static AcadText TwoPoint(int h, double[] pos, double[] align, double height, double rotation, double widthFactor, double[]? normal = null)
        {
            var t = Text(h, 0, pos, align, normal);
            t.Height = height;
            t.Rotation = rotation;
            t.WidthFactor = widthFactor;
            return t;
        }

        private static double Num(JObject g, string name) => (double)g[name]!;

        [Fact]
        public void Aligned_GocVaChieuCaoTuHaiDiemDaLamTron()
        {
            // Hai điểm (0,0,0) và (3,0000004; 4,0000004; 0). Sau q6: (3; 4), dài 5.
            double raw = Math.Sqrt(3.0000004 * 3.0000004 + 4.0000004 * 4.0000004);
            var g = AcadConverter.TextToWt(TwoPoint(3, new[] { 0.0, 0.0, 0.0 }, new[] { 3.0000004, 4.0000004, 0.0 }, 2.5, 0.92, 1.0));
            Assert.Equal(Math.Atan2(4.0, 3.0), Num(g, "rotation"), 15); // 0,927295218…
            Assert.Equal(2.5 * 5.0 / raw, Num(g, "height"), 15);         // 2,4999997…
            Assert.Null(g["widthFactor"]);
            var blob = BlobGeom(g);
            Assert.Equal(927295218L, Convert.ToInt64(((JValue)blob["rotation"]!).Value));
            Assert.Equal(2500000L, Convert.ToInt64(((JValue)blob["height"]!).Value));
        }

        [Fact]
        public void Fit_GocVaHeSoRongTuHaiDiemDaLamTron_GiuChieuCao()
        {
            double raw = Math.Sqrt(3.0000004 * 3.0000004 + 4.0000004 * 4.0000004);
            var g = AcadConverter.TextToWt(TwoPoint(5, new[] { 0.0, 0.0, 0.0 }, new[] { 3.0000004, 4.0000004, 0.0 }, 2.5, 0.92, 1.2));
            Assert.Equal(Math.Atan2(4.0, 3.0), Num(g, "rotation"), 15);
            Assert.Equal(2.5, Num(g, "height"));
            Assert.Equal(1.2 * 5.0 / raw, Num(g, "widthFactor"), 15);
        }

        [Fact]
        public void AlignedFit_HaiDiemTrung_GiuGiaTriAutoCad()
        {
            foreach (int h in new[] { 3, 5 })
            {
                var g = AcadConverter.TextToWt(TwoPoint(h, new[] { 1.0, 2.0, 0.0 }, new[] { 1.0, 2.0, 0.0 }, 2.5, 0.3, 1.5));
                Assert.Equal(0.3, Num(g, "rotation"));
                Assert.Equal(2.5, Num(g, "height"));
                Assert.Equal(1.5, Num(g, "widthFactor"));
            }
        }

        [Theory]
        [InlineData(3)]
        [InlineData(5)]
        public void AlignedFit_HaiDiemNghieng_PhapTuyenNghieng(int h)
        {
            // Pháp tuyến (0, -sin45, cos45): trục OCS Ax = (1,0,0), Ay = (0, s, s).
            // Hai điểm OCS (1,2) và (4,6) → WCS (1, 2s, 2s) và (4, 6s, 6s).
            // q6: 2s → 1,414214; 6s → 4,242641; hiệu y = z = 2,828427.
            // Trong OCS: x = 3, y = 2,828427·√2 (≈ 3,9999995).
            var normal = new[] { 0.0, -S45, S45 };
            var g = AcadConverter.TextToWt(TwoPoint(h, new[] { 1.0, 2 * S45, 2 * S45 }, new[] { 4.0, 6 * S45, 6 * S45 }, 2.5, 0.9, 1.3, normal));
            double oy = 2.828427 * Math.Sqrt(2.0);
            double rounded = Math.Sqrt(9.0 + 2.0 * 2.828427 * 2.828427);
            Assert.Equal(Math.Atan2(oy, 3.0), Num(g, "rotation"), 12);
            if (h == 3)
            {
                Assert.Equal(2.5 * rounded / 5.0, Num(g, "height"), 12);
                Assert.Equal(1.3, Num(g, "widthFactor"));
            }
            else
            {
                Assert.Equal(2.5, Num(g, "height"));
                Assert.Equal(1.3 * rounded / 5.0, Num(g, "widthFactor"), 12);
            }
        }

        [Fact]
        public void AlignedFit_SoDoThatP516_BlobBanGocVaBanCloneGiongNhau()
        {
            // Số đo thật của `text-aligned-clone` (lần chạy 2, 02/12): A bản gốc,
            // B bản clone (AutoCAD tính lại góc, chiều cao, hệ số rộng).
            var alignedA = TwoPoint(3, new[] { 0.70710678118, 10.14142135623, 0.0 }, new[] { 15.57735026918, 12.73205080756, 0.0 }, 3.3502085891044824, 0.17248454282307363, 1.0);
            var alignedB = TwoPoint(3, new[] { 0.707107, 10.141421, 0.0 }, new[] { 15.57735, 12.732051, 0.0 }, 3.3502085032996, 0.17248458418222889, 1.0);
            var fitA = TwoPoint(5, new[] { 20.16180339887, 10.30277563773, 0.0 }, new[] { 36.61803398874, 10.30277563773, 0.0 }, 2.5, 0.0, 6.0577109967983489);
            var fitB = TwoPoint(5, new[] { 20.161803, 10.302776, 0.0 }, new[] { 36.618034, 10.302776, 0.0 }, 2.5, 0.0, 6.0577111477715011);
            foreach (var (a, b) in new[] { (alignedA, alignedB), (fitA, fitB) })
            {
                var blobA = EntityConverter.ToBlob(WtBuilder.Entity("Text", AcadConverter.TextToWt(a), WtBuilder.Props()));
                var blobB = EntityConverter.ToBlob(WtBuilder.Entity("Text", AcadConverter.TextToWt(b), WtBuilder.Props()));
                Assert.Equal(blobA.Body, blobB.Body);
            }
        }

        [Fact]
        public void AlignedFit_BiLat_SoDoThatP530_BlobBanGocVaBanCloneGiongNhau()
        {
            // Số đo thật của `text-mirrored` (27/12): A bản gốc, B bản clone. Lật ngang (mirrorX) thì AutoCAD
            // báo góc hai điểm cộng π; blob vẫn lưu góc hai điểm, cờ lật nằm riêng.
            foreach (int h in new[] { 3, 5 })
            {
                double x0 = h == 3 ? 20.83056357028 : 81.20093393758, x1 = h == 3 ? 35.700807058289996 : 96.071177425590008;
                double heightA = h == 3 ? 2.7753650947352528 : 2.5, heightB = h == 3 ? 2.7753649720157347 : 2.5;
                double widthA = h == 3 ? 1.0 : 2.7399210648200643, widthB = h == 3 ? 1.0 : 2.7399209436677894;
                foreach (bool mirrorX in new[] { true, false })
                {
                    double turn = mirrorX ? Math.PI : 0.0;
                    var a = TwoPoint(h, new[] { x0, 1.41421356237, 0.0 }, new[] { x1, 7.18771625426, 0.0 }, heightA, 0.37034384481597638 + turn, widthA);
                    var b = TwoPoint(h, new[] { Math.Round(x0, 6), 1.414214, 0.0 }, new[] { Math.Round(x1, 6), 7.187716, 0.0 }, heightB, 0.37034381545529022 + turn, widthB);
                    a.MirrorX = b.MirrorX = mirrorX;
                    a.MirrorY = b.MirrorY = !mirrorX;
                    var geomA = BlobGeom(AcadConverter.TextToWt(a));
                    Assert.Equal(geomA.ToString(), BlobGeom(AcadConverter.TextToWt(b)).ToString());
                    Assert.Equal(370343815L, Convert.ToInt64(((JValue)geomA["rotation"]!).Value));
                    Assert.True((bool)geomA[mirrorX ? "mirrorX" : "mirrorY"]!);
                    Assert.Null(geomA[mirrorX ? "mirrorY" : "mirrorX"]);
                    var back = AcadConverter.WtToText(AcadConverter.TextToWt(a));
                    Assert.Equal((mirrorX, !mirrorX), (back.MirrorX, back.MirrorY));
                }
            }
        }

        [Fact]
        public void PhapTuyenNghieng_PositionBangAlignPoint_GiuNormal()
        {
            var normal = new[] { 0.0, -S45, S45 };
            var g = AcadConverter.TextToWt(Text(4, 0, new[] { 0.5, 1.0, 1.0 }, new[] { 10.0, 5 * S45, 5 * S45 }, normal));
            Assert.Equal(Doubles(g["alignPoint"]!), Doubles(g["position"]!));
            Assert.Equal(normal, Doubles(g["normal"]!));
            var blob = BlobGeom(g);
            // 5·sin45 = 3,5355339059…, q6 = 3535534.
            Assert.Equal(new[] { 10000000L, 3535534L, 3535534L }, Ints(blob["position"]!));
            Assert.Equal(Ints(blob["alignPoint"]!), Ints(blob["position"]!));
        }
    }
}
