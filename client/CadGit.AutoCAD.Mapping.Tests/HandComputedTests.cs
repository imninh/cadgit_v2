using System;
using System.IO;
using System.Text.RegularExpressions;
using CadGit.AutoCAD.Mapping;
using CadGit.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CadGit.AutoCAD.Mapping.Tests
{
    /// <summary>Giá trị tính tay cho từng kiểu (bulge, cung, căn lề, ByColor...).</summary>
    public sealed class HandComputedTests
    {
        [Fact]
        public void LwPolyline_Bulge_Closed_Elevation_Normal()
        {
            var d = new AcadLwPolyline { Closed = true, Elevation = 12.5, Nx = 0, Ny = 0, Nz = 1 };
            d.Vertices.Add(new AcadLwVertex { X = 0, Y = 0, Bulge = 1.0, StartWidth = 0, EndWidth = 0 });
            d.Vertices.Add(new AcadLwVertex { X = 10, Y = 0, Bulge = -0.5, StartWidth = 2, EndWidth = 3 });
            d.Vertices.Add(new AcadLwVertex { X = 10, Y = 10, Bulge = 0, StartWidth = 0, EndWidth = 0 });
            var g = AcadConverter.LwPolylineToWt(d);
            Assert.Equal(3, ((Newtonsoft.Json.Linq.JArray)g["vertices"]!).Count);
            Assert.True((bool)((Newtonsoft.Json.Linq.JValue)g["closed"]!).Value!);
            Assert.Equal(12.5, (double)((Newtonsoft.Json.Linq.JValue)g["elevation"]!).Value!);
            Assert.Null(g["normal"]);
            var back = AcadConverter.WtToLwPolyline(g);
            Assert.Equal(1.0, back.Vertices[0].Bulge);
            Assert.Equal(2.0, back.Vertices[1].StartWidth);
        }

        [Fact]
        public void Arc_GocAm_ChuanHoaVeBlob()
        {
            var g = AcadConverter.ArcToWt(new AcadArc { Cx = 1, Cy = 2, Cz = 3, Radius = 5, StartAngle = -Math.PI / 2, EndAngle = Math.PI, Nx = 0, Ny = 0, Nz = 1 });
            var blob = CadGit.Core.EntityConverter.ToBlob(WtBuilder.Entity("Arc", g, WtBuilder.Props()));
            var wt = CadGit.Core.EntityConverter.FromBlob(blob.Body);
            // Góc âm được chuẩn hóa về [0,2π): 3π/2.
            var geom = (Newtonsoft.Json.Linq.JObject)wt["geom"]!;
            Assert.Equal(3 * Math.PI / 2, (double)((Newtonsoft.Json.Linq.JValue)geom["startAngle"]!).Value!, 9);
        }

        [Fact]
        public void Ellipse_DayDu_BoThamSo()
        {
            var g = AcadConverter.EllipseToWt(new AcadEllipse
            {
                Cx = 0, Cy = 0, Cz = 0, MaxX = 10, MaxY = 0, MaxZ = 0,
                RadiusRatio = 0.5, IsClosed = true, Nx = 0, Ny = 0, Nz = 1,
            });
            Assert.Null(g["startParam"]);
            Assert.Null(g["endParam"]);
            Assert.True((bool)((Newtonsoft.Json.Linq.JValue)g["closed"]!).Value!);
        }

        [Fact]
        public void Text_CanLe_BatBuocAlignPoint()
        {
            var d = new AcadText { X = 1, Y = 2, Z = 3, Height = 10, Contents = "Nha", Style = "Standard", HAlign = 1, HasAlignPoint = false, Nx = 0, Ny = 0, Nz = 1 };
            Assert.Throws<MappingException>(() => AcadConverter.TextToWt(d));
            d.HasAlignPoint = true;
            d.Ax = 5; d.Ay = 6; d.Az = 0;
            var g = AcadConverter.TextToWt(d);
            Assert.NotNull(g["alignPoint"]);
            var bad = new AcadText { X = 1, Y = 2, Z = 3, Height = 10, Contents = "Nha", Style = "Standard", HasAlignPoint = true, Ax = 5, Ay = 6, Az = 0, Nx = 0, Ny = 0, Nz = 1 };
            Assert.Throws<MappingException>(() => AcadConverter.TextToWt(bad));
        }

        [Fact]
        public void MText_GiuNguyenMa_P()
        {
            var g = AcadConverter.MTextToWt(new AcadMText { X = 0, Y = 0, Z = 0, Height = 2.5, Contents = "Dong 1\\PDong 2", Style = "Standard", Nx = 0, Ny = 0, Nz = 1 });
            Assert.Equal("Dong 1\\PDong 2", (string)((Newtonsoft.Json.Linq.JValue)g["contents"]!).Value!);
        }

        [Fact]
        public void Props_ByColor_LineweightEnum()
        {
            Assert.Equal("rgb:10,20,30", PropMapping.ColorFromRgb(10, 20, 30));
            Assert.Equal("bylayer", PropMapping.ColorFromAci(256));
            Assert.Equal("byblock", PropMapping.ColorFromAci(0));
            Assert.Equal("aci:7", PropMapping.ColorFromAci(7));
            Assert.Equal("bylayer", PropMapping.LineweightFromHundredths(-1));
            Assert.Equal("byblock", PropMapping.LineweightFromHundredths(-2));
            Assert.Equal("default", PropMapping.LineweightFromHundredths(-3));
            Assert.Equal("lw:25", PropMapping.LineweightFromHundredths(25));
            Assert.Equal(25, PropMapping.LineweightToHundredths("lw:25"));
            Assert.Throws<MappingException>(() => PropMapping.LineweightFromHundredths(212));
            Assert.Throws<MappingException>(() => PropMapping.ColorFromAci(257));
        }

        [Fact]
        public void FoldName_NfcTruocRoiGap()
        {
            Assert.Equal("continuous", PropMapping.FoldName("Continuous"));
            Assert.Equal("standard", PropMapping.FoldName("STANDARD"));
            Assert.Equal("NHA", PropMapping.LayerKey("Nha"));
        }

        [Fact]
        public void Ocs_DefaultNormal_DongNhat()
        {
            var (x, y, z) = OcsTransform.ToWcs(3.0, 4.0, 5.0, 0, 0, 1);
            Assert.Equal((3.0, 4.0, 5.0), (x, y, z));
            var (ox, oy, elev) = OcsTransform.ToOcs(3.0, 4.0, 5.0, 0, 0, 1);
            Assert.Equal((3.0, 4.0, 5.0), (ox, oy, elev));
        }

        [Fact]
        public void Ocs_Xoay90_VongKin()
        {
            // Pháp tuyến (1,0,0): mặt phẳng YZ.
            var (x, y, z) = OcsTransform.ToWcs(2.0, 3.0, 7.0, 1, 0, 0);
            var (ox, oy, elev) = OcsTransform.ToOcs(x, y, z, 1, 0, 0);
            Assert.Equal(2.0, ox, 9);
            Assert.Equal(3.0, oy, 9);
            Assert.Equal(7.0, elev, 9);
        }

        // Trục OCS phải là trục đơn vị. Thuật toán AutoCAD: Ax = Wz×N (hoặc
        // Wy×N khi |Nx|,|Ny| < 1/64), rồi chuẩn hóa Ax; Ay = N×Ax, chuẩn hóa Ay.
        private static readonly double[][] PhapTuyen =
        {
            new[] { 0.6, 0.0, 0.8 },      // nhánh Wz, Ax = (0,0.6,0) trước khi chuẩn hóa
            new[] { 0.01, 0.01, 0.9999 }, // nhánh Wy
            new[] { 0.0, 0.0, -1.0 },     // nhánh Wy, pháp tuyến âm
        };

        [Fact]
        public void Ocs_PhapTuyenNghieng_TrucDonVi()
        {
            foreach (var n in PhapTuyen)
            {
                var ax = OcsTransform.ToWcs(1.0, 0.0, 0.0, n[0], n[1], n[2]);
                var ay = OcsTransform.ToWcs(0.0, 1.0, 0.0, n[0], n[1], n[2]);
                double[] vx = { ax.X, ax.Y, ax.Z };
                double[] vy = { ay.X, ay.Y, ay.Z };
                double len = Math.Sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
                double[] un = { n[0] / len, n[1] / len, n[2] / len };
                Assert.Equal(1.0, Norm(vx), 12);
                Assert.Equal(1.0, Norm(vy), 12);
                Assert.Equal(0.0, Dot(vx, vy), 12);
                Assert.Equal(0.0, Dot(vx, un), 12);
                Assert.Equal(0.0, Dot(vy, un), 12);
            }
        }

        [Fact]
        public void Ocs_PhapTuyenNghieng_KhuHoi()
        {
            foreach (var n in PhapTuyen)
            {
                foreach (var (x, y, e) in new[] { (2.5, -7.25, 0.0), (-3.0, 4.0, 5.5), (0.5, 0.25, -12.0) })
                {
                    var w = OcsTransform.ToWcs(x, y, e, n[0], n[1], n[2]);
                    var back = OcsTransform.ToOcs(w.X, w.Y, w.Z, n[0], n[1], n[2]);
                    Assert.Equal(x, back.X, 9);
                    Assert.Equal(y, back.Y, 9);
                    Assert.Equal(e, back.Elevation, 9);
                }
            }
        }

        [Fact]
        public void Ocs_GiaTriTinhTay()
        {
            // N = (0,6; 0; 0,8) thuộc nhánh Wz (|Nx| = 0,6 >= 1/64).
            // Wz×N = (0; 0,6; 0) -> chuẩn hóa Ax = (0; 1; 0).
            // Ay = N×Ax = (0,6·0 − 0,8·1; 0,8·0 − 0,6·0; 0,6·1 − 0·0) = (−0,8; 0; 0,6).
            var n = new[] { 0.6, 0.0, 0.8 };
            var ax = OcsTransform.ToWcs(1.0, 0.0, 0.0, n[0], n[1], n[2]);
            var ay = OcsTransform.ToWcs(0.0, 1.0, 0.0, n[0], n[1], n[2]);
            Assert.Equal(0.0, ax.X, 12);
            Assert.Equal(1.0, ax.Y, 12);
            Assert.Equal(0.0, ax.Z, 12);
            Assert.Equal(-0.8, ay.X, 12);
            Assert.Equal(0.0, ay.Y, 12);
            Assert.Equal(0.6, ay.Z, 12);
        }

        [Fact]
        public void Polyline2d_GiuBulge_KhuHoi()
        {
            var d = new AcadPolyline2d { Closed = false, Elevation = 2.5, Nx = 0, Ny = 0, Nz = 1 };
            d.Vertices.Add(new AcadPline2dVertex { X = 0, Y = 0, Bulge = 0.41421356 }); // cung 90 độ
            d.Vertices.Add(new AcadPline2dVertex { X = 10, Y = 0, Bulge = -1.0 });      // nửa vòng, chiều kim đồng hồ
            d.Vertices.Add(new AcadPline2dVertex { X = 10, Y = 10, Bulge = 0.0 });
            var g = AcadConverter.Polyline2dToWt(d);
            var back = AcadConverter.WtToPolyline2d(g);
            Assert.Equal(0.41421356, back.Vertices[0].Bulge, 12);
            Assert.Equal(-1.0, back.Vertices[1].Bulge);
            Assert.Equal(0.0, back.Vertices[2].Bulge);

            // Blob canonical: bulge lượng tử q9 (roundHalfEven(x·1e9)).
            var body = JObject.Parse(CadGit.Core.EntityConverter.ToBlob(WtBuilder.Entity("Polyline2d", g, WtBuilder.Props())).Body);
            var verts = (JArray)body["geom"]!["vertices"]!;
            Assert.Equal(414213560L, Convert.ToInt64(((JValue)verts[0]![2]!).Value));
            Assert.Equal(-1000000000L, Convert.ToInt64(((JValue)verts[1]![2]!).Value));
            Assert.Equal(0L, Convert.ToInt64(((JValue)verts[2]![2]!).Value));
        }

        private static double Norm(double[] v) => Math.Sqrt(Dot(v, v));

        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    }

    /// <summary>
    /// Plugin phải kiểm loại polyline
    /// và ghi bulge của đỉnh Polyline2d, không ghi số 0 cố định.
    /// </summary>
    public sealed class PolylineSourceTests
    {
        [Fact]
        public void AcadReaderKiemPolyTypeVaDinhThuong()
        {
            string text = File.ReadAllText(Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD", "Wt", "AcadReader.cs"));
            Assert.Contains("PolyType != Poly2dType.SimplePoly", text);
            Assert.Contains("PolyType != Poly3dType.SimplePoly", text);
            Assert.Contains("VertexType", text);
            Assert.Contains("vertex.Bulge", text);
        }

        [Fact]
        public void AcadWriterKhongGhiBulgeCoDinhBangKhong()
        {
            string text = File.ReadAllText(Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD", "Wt", "AcadWriter.cs"));
            var hardZero = new Regex(@"new Vertex2d\([^;]*,\s*0\.0,\s*0\.0,\s*0\.0,\s*0\.0\)");
            Assert.False(hardZero.IsMatch(text), "AcadWriter con tao Vertex2d voi bulge 0.0 co dinh.");
            Assert.Contains("v.Bulge", text);
        }

        // Cung ellipse lưu tham số; hàm dựng/Set của AutoCAD nhận góc.
        [Fact]
        public void AcadWriter_CungEllipseDatQuaStartParamEndParam()
        {
            string text = File.ReadAllText(Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD", "Wt", "AcadWriter.cs"));
            string create = MethodBody(text, "private static Ellipse CreateEllipse(");
            Assert.DoesNotContain("d.StartParam", create);
            Assert.Contains("EllipseStartAngle(d)", create);
            Assert.Contains("EllipseEndAngle(d)", create);
            Assert.DoesNotContain("e.IsClosed ? 0.0 : e.StartParam", text);
            Assert.Contains("AcadConverter.EllipseAngleFromParam(d.StartParam", text);
            Assert.Contains("AcadConverter.EllipseAngleFromParam(d.EndParam", text);
        }

        [Fact]
        public void EllipseAngleFromParam_TinhTay()
        {
            // radiusRatio 1 (đường tròn): góc = tham số.
            Assert.Equal(1.2, AcadConverter.EllipseAngleFromParam(1.2, 1.0), 12);
            // Bốn điểm trục: 0, π/2, π, 3π/2 không đổi.
            Assert.Equal(0.0, AcadConverter.EllipseAngleFromParam(0.0, 0.4), 12);
            Assert.Equal(Math.PI / 2.0, AcadConverter.EllipseAngleFromParam(Math.PI / 2.0, 0.4), 12);
            Assert.Equal(Math.PI, AcadConverter.EllipseAngleFromParam(Math.PI, 0.4), 12);
            Assert.Equal(1.5 * Math.PI, AcadConverter.EllipseAngleFromParam(1.5 * Math.PI, 0.4), 12);
            // Góc 0.3 rad, ratio 0.4 ↔ tham số atan(tan 0.3 / 0.4) (đo trong AutoCAD: 0.658272530).
            double param = Math.Atan(Math.Tan(0.3) / 0.4);
            Assert.Equal(0.658272530, param, 9);
            Assert.Equal(0.3, AcadConverter.EllipseAngleFromParam(param, 0.4), 12);
            // Góc phần tư III: tham số 4.0 rad giữ trong (π, 3π/2).
            double a = AcadConverter.EllipseAngleFromParam(4.0, 0.5);
            Assert.InRange(a, Math.PI, 1.5 * Math.PI);
            Assert.Equal(0.5 * Math.Tan(4.0), Math.Tan(a), 9);
        }

        // Góc MText đo trong OCS từ Direction (không theo UCS hiện hành).
        [Fact]
        public void AngleInOcs_PhapTuyenMacDinhLaGocThuong()
        {
            Assert.Equal(0.5, OcsTransform.AngleInOcs(Math.Cos(0.5), Math.Sin(0.5), 0.0, 0, 0, 1), 12);
            Assert.Equal(0.0, OcsTransform.AngleInOcs(1.0, 0.0, 0.0, 0, 0, 1), 12);
            // Góc âm quy về [0, 2π).
            Assert.Equal(2.0 * Math.PI - 0.25, OcsTransform.AngleInOcs(Math.Cos(-0.25), Math.Sin(-0.25), 0.0, 0, 0, 1), 12);
        }

        [Fact]
        public void AngleInOcs_DiVeQuaDirectionFromOcsAngle()
        {
            double s = Math.Sin(Math.PI / 4.0);
            double[][] normals = { new[] { 0.0, 0.0, 1.0 }, new[] { 0.0, -s, s }, new[] { 1.0, 0.0, 0.0 }, new[] { 0.3, 0.4, -0.866 } };
            foreach (var n in normals)
            {
                foreach (double angle in new[] { 0.0, 0.3, 1.7, 3.5, 6.0 })
                {
                    var (x, y, z) = OcsTransform.DirectionFromOcsAngle(angle, n[0], n[1], n[2]);
                    Assert.Equal(1.0, Math.Sqrt(x * x + y * y + z * z), 9);
                    Assert.Equal(angle, OcsTransform.AngleInOcs(x, y, z, n[0], n[1], n[2]), 9);
                }
            }
        }

        [Fact]
        public void AcadWriter_DatNormalTruocDiemVaMTextQuaDirection()
        {
            string text = File.ReadAllText(Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD", "Wt", "AcadWriter.cs"));
            string setText = MethodBody(text, "private static void SetText(");
            string setMText = MethodBody(text, "private static void SetMText(");
            Assert.True(setText.IndexOf("text.Normal", StringComparison.Ordinal)
                < setText.IndexOf("text.Position", StringComparison.Ordinal), "Text: Normal phai dat truoc Position.");
            Assert.DoesNotContain("ToOcs", setText);
            Assert.True(setMText.IndexOf("text.Normal", StringComparison.Ordinal)
                < setMText.IndexOf("text.Location", StringComparison.Ordinal), "MText: Normal phai dat truoc Location.");
            Assert.Contains("text.Direction", setMText);
            Assert.DoesNotContain("text.Rotation", setMText);
            string reader = File.ReadAllText(Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD", "Wt", "AcadReader.cs"));
            Assert.Contains("OcsTransform.AngleInOcs(text.Direction", reader);
        }

        // AppendVertex trên polyline chưa vào database ném eNoDatabase
        // (CG_CLONE/CG_PULL hỏng với Polyline2d, Polyline3d trong AutoCAD thật).
        [Fact]
        public void CreatePolyline_KhongAppendVertexTruocKhiVaoDatabase()
        {
            string text = File.ReadAllText(Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD", "Wt", "AcadWriter.cs"));
            string body2d = MethodBody(text, "private static Polyline2d CreatePolyline2d(");
            string body3d = MethodBody(text, "private static Polyline3d CreatePolyline3d(");
            Assert.DoesNotContain("AppendVertex", body2d);
            Assert.DoesNotContain("AppendVertex", body3d);
            Assert.Contains("Point3dCollection", body2d);
            Assert.Contains("bulges", body2d);
            Assert.Contains("Point3dCollection", body3d);
        }

        // Chữ dựng ngoài bản vẽ (hình tạm) không được AutoCAD tự căn; phải căn sau khi đặt đủ điểm căn và cờ lật.
        [Fact]
        public void AcadWriter_TextCanLeTinhLaiSauCung()
        {
            string text = File.ReadAllText(Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD", "Wt", "AcadWriter.cs"));
            string body = MethodBody(text, "private static void SetText(");
            int adjust = body.IndexOf("if (d.HasAlignPoint) text.AdjustAlignment(db);", StringComparison.Ordinal);
            Assert.True(adjust > 0, "SetText phai goi AdjustAlignment.");
            foreach (string before in new[] { "text.TextStyleId =", "text.AlignmentPoint =", "text.IsMirroredInX =", "text.IsMirroredInY =" })
                Assert.InRange(body.IndexOf(before, StringComparison.Ordinal), 0, adjust);
        }

        // Bề rộng đỉnh Polyline2d không được version nên phải giữ lại.
        [Fact]
        public void UpdatePolyline2d_GiuBeRongDinhVaSuaTaiCho()
        {
            string text = File.ReadAllText(Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD", "Wt", "AcadWriter.cs"));
            string body = MethodBody(text, "private static void UpdatePolyline2d(");
            Assert.DoesNotContain("0.0, 0.0, 0.0)", body);
            Assert.Contains("StartWidth", body);
            Assert.Contains("EndWidth", body);
            Assert.Contains("Vertex2dType.SimpleVertex", body);
            Assert.Contains("Position", body);
            Assert.Contains("Bulge", body);
        }

        // Pull đổi số đỉnh Polyline2d/Polyline3d ném eWasErased vì đỉnh
        // mới AppendVertex mà không vào transaction (lộ ở pline-vertex-count-pull).
        [Fact]
        public void UpdatePolyline_DinhMoiVaoTransaction()
        {
            string text = File.ReadAllText(Path.Combine(FindRepoRoot(), "client", "CadGit.AutoCAD", "Wt", "AcadWriter.cs"));
            foreach (string signature in new[] { "private static void UpdatePolyline2d(", "private static void UpdatePolyline3d(" })
            {
                string body = MethodBody(text, signature);
                Assert.Equal(CountOf(body, "AppendVertex("), CountOf(body, "tr.AddNewlyCreatedDBObject("));
                Assert.True(CountOf(body, "AppendVertex(") > 0, signature);
            }
        }

        // Sau pull đổi số đỉnh, đỉnh đã xóa vẫn nằm trong danh sách đỉnh
        // tới khi lưu; đọc hay sửa lần sau phải bỏ qua, nếu không ném eWasErased.
        [Fact]
        public void Polyline_BoQuaDinhDaXoaKhiDocVaSua()
        {
            string root = FindRepoRoot();
            string reader = File.ReadAllText(Path.Combine(root, "client", "CadGit.AutoCAD", "Wt", "AcadReader.cs"));
            string writer = File.ReadAllText(Path.Combine(root, "client", "CadGit.AutoCAD", "Wt", "AcadWriter.cs"));
            Assert.Contains("IsErased", MethodBody(reader, "private static AcadPolyline2d ReadPolyline2d("));
            Assert.Contains("IsErased", MethodBody(reader, "private static AcadPolyline3d ReadPolyline3d("));
            Assert.Contains("IsErased", MethodBody(writer, "private static void UpdatePolyline2d("));
            Assert.Contains("IsErased", MethodBody(writer, "private static void UpdatePolyline3d("));
        }

        private static int CountOf(string text, string needle)
        {
            int count = 0;
            for (int at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
                count++;
            return count;
        }

        private static string MethodBody(string source, string signature)
        {
            int start = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(start >= 0, "Khong tim thay " + signature);
            int open = source.IndexOf('{', start);
            Assert.True(open >= 0, "Khong tim thay dau { cua " + signature);
            int depth = 0;
            for (int i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}')
                {
                    depth--;
                    if (depth == 0) return source.Substring(open, i - open + 1);
                }
            }
            throw new InvalidOperationException("Khong tim thay cuoi " + signature);
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "client", "CadGit.AutoCAD", "PluginApp.cs")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Khong tim thay thu muc goc repo tu " + AppContext.BaseDirectory);
        }
    }
}
