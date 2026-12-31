using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Mapping
{
    /// <summary>
    /// DTO AutoCAD ↔ geom working-tree (`JObject` số thực, đúng tên trường
    /// `format.md` §6). Bỏ trường giá trị mặc định (giữ hash ổn định).
    /// Lượng tử do `CadGit.Core` làm lúc `ToBlob`.
    /// </summary>
    public static class AcadConverter
    {
        public const int MaxVertices = 100000;
        public const int MaxContents = 100000;

        // ---------------------------------------------------------------- DTO -> WT

        public static JObject LineToWt(AcadLine d) => new JObject
        {
            ["start"] = Pt(d.Sx, d.Sy, d.Sz),
            ["end"] = Pt(d.Ex, d.Ey, d.Ez),
        };

        public static JObject PointToWt(AcadPoint d) => new JObject
        {
            ["position"] = Pt(d.X, d.Y, d.Z),
        };

        public static JObject CircleToWt(AcadCircle d)
        {
            RequirePositive(d.Radius, "radius");
            var g = new JObject { ["center"] = Pt(d.Cx, d.Cy, d.Cz), ["radius"] = d.Radius };
            AddNormal(g, d.Nx, d.Ny, d.Nz);
            return g;
        }

        public static JObject ArcToWt(AcadArc d)
        {
            RequirePositive(d.Radius, "radius");
            var g = new JObject
            {
                ["center"] = Pt(d.Cx, d.Cy, d.Cz),
                ["radius"] = d.Radius,
                ["startAngle"] = d.StartAngle,
                ["endAngle"] = d.EndAngle,
            };
            AddNormal(g, d.Nx, d.Ny, d.Nz);
            return g;
        }

        /// <summary>
        /// Tham số ellipse → góc (đo từ trục lớn) mà hàm dựng/`Ellipse.Set` của
        /// AutoCAD nhận: tan(góc) = radiusRatio·tan(tham số), cùng góc phần tư,
        /// trong [0, 2π).
        /// </summary>
        public static double EllipseAngleFromParam(double param, double radiusRatio)
        {
            double angle = Math.Atan2(radiusRatio * Math.Sin(param), Math.Cos(param));
            if (angle < 0.0) angle += 2.0 * Math.PI;
            return angle;
        }

        public static JObject EllipseToWt(AcadEllipse d)
        {
            if (d.RadiusRatio <= 0.0 || d.RadiusRatio > 1.0)
                throw new MappingException("radiusRatio ngoài (0,1]: " + d.RadiusRatio);
            var g = new JObject
            {
                ["center"] = Pt(d.Cx, d.Cy, d.Cz),
                ["majorAxis"] = Pt(d.MaxX, d.MaxY, d.MaxZ),
                ["radiusRatio"] = d.RadiusRatio,
            };
            if (d.IsClosed) g["closed"] = true;
            else
            {
                g["startParam"] = d.StartParam;
                g["endParam"] = d.EndParam;
            }
            AddNormal(g, d.Nx, d.Ny, d.Nz);
            return g;
        }

        public static JObject LwPolylineToWt(AcadLwPolyline d)
        {
            if (d.Vertices.Count < 1) throw new MappingException("LWPolyline thiếu đỉnh");
            if (d.Vertices.Count > MaxVertices) throw new MappingException("LWPolyline quá nhiều đỉnh");
            var verts = new JArray();
            foreach (var v in d.Vertices)
                verts.Add(new JArray(v.X, v.Y, v.Bulge, v.StartWidth, v.EndWidth));
            var g = new JObject { ["vertices"] = verts };
            if (d.Closed) g["closed"] = true;
            if (d.Elevation != 0.0) g["elevation"] = d.Elevation;
            AddNormalOcs(g, d.Nx, d.Ny, d.Nz);
            return g;
        }

        public static JObject Polyline2dToWt(AcadPolyline2d d)
        {
            if (d.Vertices.Count < 1) throw new MappingException("Polyline2d thiếu đỉnh");
            if (d.Vertices.Count > MaxVertices) throw new MappingException("Polyline2d quá nhiều đỉnh");
            var verts = new JArray();
            foreach (var v in d.Vertices)
                verts.Add(new JArray(v.X, v.Y, v.Bulge));
            var g = new JObject { ["vertices"] = verts };
            if (d.Closed) g["closed"] = true;
            if (d.Elevation != 0.0) g["elevation"] = d.Elevation;
            AddNormalOcs(g, d.Nx, d.Ny, d.Nz);
            return g;
        }

        public static JObject Polyline3dToWt(AcadPolyline3d d)
        {
            if (d.Vertices.Count > MaxVertices) throw new MappingException("Polyline3d quá nhiều đỉnh");
            var verts = new JArray();
            foreach (var v in d.Vertices)
            {
                if (v == null || v.Length != 3) throw new MappingException("đỉnh Polyline3d phải có 3 tọa độ");
                verts.Add(Pt(v[0], v[1], v[2]));
            }
            var g = new JObject { ["vertices"] = verts };
            if (d.Closed) g["closed"] = true;
            return g;
        }

        /// <summary>`TextHorizontalMode.TextAlign` (Aligned).</summary>
        public const int HAlignAligned = 3;

        /// <summary>`TextHorizontalMode.TextFit` (Fit).</summary>
        public const int HAlignFit = 5;

        /// <summary>
        /// Text căn lề khác trái mà AutoCAD suy `Position` từ điểm
        /// căn. Aligned và Fit thì cả hai điểm là dữ liệu của người vẽ.
        /// </summary>
        public static bool PositionDerivedFromAlignPoint(int hAlign, int vAlign) =>
            (hAlign != 0 || vAlign != 0) && hAlign != HAlignAligned && hAlign != HAlignFit;

        /// <summary>
        /// Aligned và Fit — hai điểm là dữ liệu gốc; góc,
        /// chiều cao (Aligned) và hệ số rộng (Fit) mà AutoCAD suy từ hai điểm được
        /// tính lại từ hai điểm đã lượng tử q6 (và pháp tuyến đã lượng tử q9),
        /// để bản gốc và bản clone cho cùng giá trị. Hai điểm trùng nhau thì giữ
        /// giá trị AutoCAD báo.
        /// </summary>
        public static (double Rotation, double Height, double WidthFactor) TwoPointDerived(AcadText d)
        {
            double rx = Q6Round(d.X), ry = Q6Round(d.Y), rz = Q6Round(d.Z);
            double ax = Q6Round(d.Ax), ay = Q6Round(d.Ay), az = Q6Round(d.Az);
            double dx = ax - rx, dy = ay - ry, dz = az - rz;
            double rounded = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double ux = d.Ax - d.X, uy = d.Ay - d.Y, uz = d.Az - d.Z;
            double raw = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            if (rounded == 0.0 || raw == 0.0) return (d.Rotation, d.Height, d.WidthFactor);
            double nx = Q9Round(d.Nx), ny = Q9Round(d.Ny), nz = Q9Round(d.Nz);
            double rotation = OcsTransform.AngleInOcs(dx, dy, dz, nx, ny, nz);
            double ratio = rounded / raw;
            if (d.HAlign == HAlignAligned) return (rotation, d.Height * ratio, d.WidthFactor);
            return (rotation, d.Height, d.WidthFactor * ratio);
        }

        private static double Q6Round(double v) => CadGit.Core.Numbers.Q6(v) / (double)CadGit.Core.Numbers.Q6Scale;

        private static double Q9Round(double v) => CadGit.Core.Numbers.Q9(v) / (double)CadGit.Core.Numbers.Q9Scale;

        public static JObject TextToWt(AcadText d)
        {
            RequireContents(d.Contents);
            if (d.Height <= 0.0) throw new MappingException("chiều cao chữ phải > 0");
            bool aligned = d.HAlign != 0 || d.VAlign != 0;
            if (aligned && !d.HasAlignPoint)
                throw new MappingException("thiếu alignPoint khi căn lề");
            if (!aligned && d.HasAlignPoint)
                throw new MappingException("thừa alignPoint khi không căn lề");
            // Position suy ra bị AutoCAD tính lại từ điểm căn đã làm tròn
            // sau clone; lấy bằng điểm căn để không sinh thay đổi giả.
            bool derived = PositionDerivedFromAlignPoint(d.HAlign, d.VAlign);
            double rotation = d.Rotation, height = d.Height, widthFactor = d.WidthFactor;
            if (aligned && (d.HAlign == HAlignAligned || d.HAlign == HAlignFit))
                (rotation, height, widthFactor) = TwoPointDerived(d);
            var g = new JObject
            {
                ["position"] = derived ? Pt(d.Ax, d.Ay, d.Az) : Pt(d.X, d.Y, d.Z),
                ["height"] = height,
                ["rotation"] = rotation,
                ["contents"] = d.Contents,
                ["style"] = PropMapping.FoldName(d.Style),
            };
            if (widthFactor != 1.0) g["widthFactor"] = widthFactor;
            if (d.Oblique != 0.0) g["oblique"] = d.Oblique;
            if (d.HAlign != 0) g["hAlign"] = d.HAlign;
            if (d.VAlign != 0) g["vAlign"] = d.VAlign;
            if (aligned) g["alignPoint"] = Pt(d.Ax, d.Ay, d.Az);
            if (d.MirrorX) g["mirrorX"] = true;
            if (d.MirrorY) g["mirrorY"] = true;
            AddNormal(g, d.Nx, d.Ny, d.Nz);
            return g;
        }

        public static JObject MTextToWt(AcadMText d)
        {
            RequireContents(d.Contents);
            if (d.Height <= 0.0) throw new MappingException("chiều cao chữ phải > 0");
            if (d.Attachment < 1 || d.Attachment > 9)
                throw new MappingException("attachment ngoài 1-9: " + d.Attachment);
            var g = new JObject
            {
                ["location"] = Pt(d.X, d.Y, d.Z),
                ["height"] = d.Height,
                ["rotation"] = d.Rotation,
                ["contents"] = d.Contents,
                ["style"] = PropMapping.FoldName(d.Style),
            };
            if (d.Width != 0.0) g["width"] = d.Width;
            if (d.Attachment != 1) g["attachment"] = d.Attachment;
            AddNormal(g, d.Nx, d.Ny, d.Nz);
            return g;
        }

        /// <summary>
        /// Khối chèn: `parts` là các phần `[type, layer, geom, props]` trong hệ của định nghĩa khối.
        /// Kết quả giữ bản chép riêng của `parts`: nhiều lần chèn dùng chung một định nghĩa đã đọc.
        /// </summary>
        public static JObject BlockReferenceToWt(AcadBlockReference d, JArray parts)
        {
            var g = new JObject
            {
                ["name"] = d.Name,
                ["position"] = Pt(d.X, d.Y, d.Z),
                ["rotation"] = d.Rotation,
                ["parts"] = parts.DeepClone(),
            };
            if (d.Sx != 1.0 || d.Sy != 1.0 || d.Sz != 1.0) g["scale"] = Pt(d.Sx, d.Sy, d.Sz);
            if (d.Bx != 0.0 || d.By != 0.0 || d.Bz != 0.0) g["base"] = Pt(d.Bx, d.By, d.Bz);
            AddNormal(g, d.Nx, d.Ny, d.Nz);
            return g;
        }

        // ---------------------------------------------------------------- WT -> DTO

        public static AcadBlockReference WtToBlockReference(JObject g)
        {
            var position = Req(g, "position");
            var scale = g["scale"] as JArray;
            var origin = g["base"] as JArray;
            var (nx, ny, nz) = ReadNormal(g);
            return new AcadBlockReference
            {
                Name = Str(g, "name"),
                X = Num(position, 0), Y = Num(position, 1), Z = Num(position, 2),
                Rotation = Num(g, "rotation"),
                Sx = scale == null ? 1.0 : Num(scale, 0),
                Sy = scale == null ? 1.0 : Num(scale, 1),
                Sz = scale == null ? 1.0 : Num(scale, 2),
                Bx = origin == null ? 0.0 : Num(origin, 0),
                By = origin == null ? 0.0 : Num(origin, 1),
                Bz = origin == null ? 0.0 : Num(origin, 2),
                Nx = nx, Ny = ny, Nz = nz,
            };
        }

        /// <summary>Các phần của khối dưới dạng entity working tree, kèm layer của từng phần.</summary>
        public static IEnumerable<(string Layer, JObject Entity)> BlockPartsOf(JObject g)
        {
            foreach (var token in ReqArray(g, "parts"))
            {
                var part = (JArray)token;
                yield return ((string)part[1]!, new JObject { ["type"] = part[0], ["geom"] = part[2], ["props"] = part[3] });
            }
        }

        public static AcadLine WtToLine(JObject g) => new AcadLine
        {
            Sx = Num(Req(g, "start"), 0), Sy = Num(Req(g, "start"), 1), Sz = Num(Req(g, "start"), 2),
            Ex = Num(Req(g, "end"), 0), Ey = Num(Req(g, "end"), 1), Ez = Num(Req(g, "end"), 2),
        };

        public static AcadPoint WtToPoint(JObject g) => new AcadPoint
        {
            X = Num(Req(g, "position"), 0), Y = Num(Req(g, "position"), 1), Z = Num(Req(g, "position"), 2),
        };

        public static AcadCircle WtToCircle(JObject g)
        {
            var (nx, ny, nz) = ReadNormal(g);
            return new AcadCircle
            {
                Cx = Num(Req(g, "center"), 0), Cy = Num(Req(g, "center"), 1), Cz = Num(Req(g, "center"), 2),
                Radius = Num(g, "radius"), Nx = nx, Ny = ny, Nz = nz,
            };
        }

        public static AcadArc WtToArc(JObject g)
        {
            var (nx, ny, nz) = ReadNormal(g);
            return new AcadArc
            {
                Cx = Num(Req(g, "center"), 0), Cy = Num(Req(g, "center"), 1), Cz = Num(Req(g, "center"), 2),
                Radius = Num(g, "radius"), StartAngle = Num(g, "startAngle"), EndAngle = Num(g, "endAngle"),
                Nx = nx, Ny = ny, Nz = nz,
            };
        }

        public static AcadEllipse WtToEllipse(JObject g)
        {
            var (nx, ny, nz) = ReadNormal(g);
            bool closed = g["closed"] is JValue cv && cv.Type == JTokenType.Boolean && (bool)cv.Value!;
            var d = new AcadEllipse
            {
                Cx = Num(Req(g, "center"), 0), Cy = Num(Req(g, "center"), 1), Cz = Num(Req(g, "center"), 2),
                MaxX = Num(Req(g, "majorAxis"), 0), MaxY = Num(Req(g, "majorAxis"), 1), MaxZ = Num(Req(g, "majorAxis"), 2),
                RadiusRatio = Num(g, "radiusRatio"), IsClosed = closed, Nx = nx, Ny = ny, Nz = nz,
            };
            if (!closed)
            {
                d.StartParam = Num(g, "startParam");
                d.EndParam = Num(g, "endParam");
            }
            return d;
        }

        public static AcadLwPolyline WtToLwPolyline(JObject g)
        {
            var d = new AcadLwPolyline();
            foreach (var item in ReqArray(g, "vertices"))
            {
                var v = (JArray)item;
                d.Vertices.Add(new AcadLwVertex
                {
                    X = Num(v, 0), Y = Num(v, 1), Bulge = Num(v, 2),
                    StartWidth = v.Count > 3 ? Num(v, 3) : 0.0,
                    EndWidth = v.Count > 4 ? Num(v, 4) : 0.0,
                });
            }
            d.Closed = IsTrue(g, "closed");
            d.Elevation = g["elevation"] is JValue ev ? ToDouble(ev) : 0.0;
            var (nx, ny, nz) = ReadNormal(g);
            d.Nx = nx; d.Ny = ny; d.Nz = nz;
            return d;
        }

        public static AcadPolyline2d WtToPolyline2d(JObject g)
        {
            var d = new AcadPolyline2d();
            foreach (var item in ReqArray(g, "vertices"))
            {
                var v = (JArray)item;
                d.Vertices.Add(new AcadPline2dVertex { X = Num(v, 0), Y = Num(v, 1), Bulge = Num(v, 2) });
            }
            d.Closed = IsTrue(g, "closed");
            d.Elevation = g["elevation"] is JValue ev ? ToDouble(ev) : 0.0;
            var (nx, ny, nz) = ReadNormal(g);
            d.Nx = nx; d.Ny = ny; d.Nz = nz;
            return d;
        }

        public static AcadPolyline3d WtToPolyline3d(JObject g)
        {
            var d = new AcadPolyline3d();
            foreach (var item in ReqArray(g, "vertices"))
            {
                var v = (JArray)item;
                d.Vertices.Add(new[] { Num(v, 0), Num(v, 1), Num(v, 2) });
            }
            d.Closed = IsTrue(g, "closed");
            return d;
        }

        public static AcadText WtToText(JObject g)
        {
            var d = new AcadText
            {
                X = Num(Req(g, "position"), 0), Y = Num(Req(g, "position"), 1), Z = Num(Req(g, "position"), 2),
                Height = Num(g, "height"), Rotation = g["rotation"] is JValue rv ? ToDouble(rv) : 0.0,
                Contents = Str(g, "contents"), Style = Str(g, "style"),
                WidthFactor = g["widthFactor"] is JValue wv ? ToDouble(wv) : 1.0,
                Oblique = g["oblique"] is JValue ov ? ToDouble(ov) : 0.0,
                HAlign = g["hAlign"] is JValue hv ? ToInt(hv) : 0,
                VAlign = g["vAlign"] is JValue vv ? ToInt(vv) : 0,
            };
            if (d.HAlign != 0 || d.VAlign != 0)
            {
                var ap = Req(g, "alignPoint");
                d.HasAlignPoint = true;
                d.Ax = Num(ap, 0); d.Ay = Num(ap, 1); d.Az = Num(ap, 2);
            }
            d.MirrorX = IsTrue(g, "mirrorX");
            d.MirrorY = IsTrue(g, "mirrorY");
            var (nx, ny, nz) = ReadNormal(g);
            d.Nx = nx; d.Ny = ny; d.Nz = nz;
            return d;
        }

        public static AcadMText WtToMText(JObject g)
        {
            var (nx, ny, nz) = ReadNormal(g);
            return new AcadMText
            {
                X = Num(Req(g, "location"), 0), Y = Num(Req(g, "location"), 1), Z = Num(Req(g, "location"), 2),
                Width = g["width"] is JValue wv ? ToDouble(wv) : 0.0,
                Height = Num(g, "height"),
                Rotation = g["rotation"] is JValue rv ? ToDouble(rv) : 0.0,
                Contents = Str(g, "contents"), Style = Str(g, "style"),
                Attachment = g["attachment"] is JValue av ? ToInt(av) : 1,
                Nx = nx, Ny = ny, Nz = nz,
            };
        }

        // ---------------------------------------------------------------- phu tro

        private static JArray Pt(double x, double y, double z) => new JArray(x, y, z);

        private static void RequirePositive(double v, string name)
        {
            if (!(v > 0.0)) throw new MappingException(name + " phải > 0");
        }

        private static void RequireContents(string s)
        {
            if (s == null) throw new MappingException("thiếu contents");
            if (s.Length > MaxContents) throw new MappingException("contents quá dài");
        }

        private static void AddNormal(JObject g, double nx, double ny, double nz)
        {
            if (nx == 0.0 && ny == 0.0 && nz == 1.0) return;
            g["normal"] = new JArray(nx, ny, nz);
        }

        private static void AddNormalOcs(JObject g, double nx, double ny, double nz) =>
            AddNormal(g, nx, ny, nz);

        private static (double, double, double) ReadNormal(JObject g)
        {
            if (g["normal"] is JArray n && n.Count == 3)
                return (ToDouble(n[0]), ToDouble(n[1]), ToDouble(n[2]));
            return (0.0, 0.0, 1.0);
        }

        private static JArray Req(JObject g, string name)
        {
            if (g[name] is JArray a) return a;
            throw new MappingException("thiếu mảng " + name);
        }

        private static JArray ReqArray(JObject g, string name) => Req(g, name);

        private static double Num(JObject g, string name)
        {
            if (g[name] is JValue v) return ToDouble(v);
            throw new MappingException("thiếu số " + name);
        }

        private static double Num(JToken token, string name)
        {
            if (token is JValue v) return ToDouble(v);
            throw new MappingException("thiếu số " + name);
        }

        private static double Num(JArray arr, int index)
        {
            if (arr.Count > index && arr[index] is JValue v) return ToDouble(v);
            throw new MappingException("thiếu phần tử " + index);
        }

        private static double ToDouble(JToken token)
        {
            if (token is JValue v)
            {
                if (v.Type == JTokenType.Integer) return (double)((JValue)v).Value<long>();
                if (v.Type == JTokenType.Float) return (double)((JValue)v).Value<double>();
            }
            throw new MappingException("không phải số");
        }

        private static int ToInt(JToken token)
        {
            if (token is JValue v)
            {
                if (v.Type == JTokenType.Integer)
                {
                    long n = (long)((JValue)v).Value<long>();
                    if (n >= int.MinValue && n <= int.MaxValue) return (int)n;
                }
                if (v.Type == JTokenType.Float)
                {
                    double d = (double)((JValue)v).Value<double>();
                    if (d == Math.Floor(d) && d >= int.MinValue && d <= int.MaxValue) return (int)d;
                }
            }
            throw new MappingException("không phải số nguyên");
        }

        private static string Str(JObject g, string name)
        {
            if (g[name] is JValue v && v.Type == JTokenType.String)
                return (string)v.Value!;
            throw new MappingException("thiếu chuỗi " + name);
        }

        private static bool IsTrue(JObject g, string name) =>
            g[name] is JValue v && v.Type == JTokenType.Boolean && (bool)v.Value!;
    }
}
