using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Mapping;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Wt
{
    /// <summary>
    /// Entity đọc từ bản vẽ: handle, layer, oid, kiểu, geom + props working-tree.
    /// `Unsupported` = kiểu ngoài bảng format §6 (không version, chỉ cảnh báo).
    /// </summary>
    public sealed class ReadEntity
    {
        public string Handle { get; }
        public string LayerKey { get; }
        public string LayerName { get; }
        public string? Oid { get; }
        public string Type { get; }
        public JObject? Geom => _geom ?? BuildGeom?.Invoke();
        public JObject Props { get; }
        public bool Unsupported { get; }
        public string? OrigLinetype { get; }
        public string? OrigStyle { get; }

        /// <summary>Lý do `Unsupported` khi kiểu có hỗ trợ mà giá trị nằm ngoài schema.</summary>
        public string? UnsupportedReason { get; }

        /// <summary>Chỉ có ở khối chèn: dựng geom khi cần, vì geom chép đủ nội dung khối.</summary>
        public Func<JObject>? BuildGeom { get; }

        private readonly JObject? _geom;

        public ReadEntity(string handle, string layerKey, string layerName, string? oid, string type, JObject? geom, JObject props, bool unsupported, string? origLinetype, string? origStyle, string? unsupportedReason = null, Func<JObject>? buildGeom = null)
        {
            Handle = handle;
            LayerKey = layerKey;
            LayerName = layerName;
            Oid = oid;
            Type = type;
            _geom = geom;
            Props = props;
            Unsupported = unsupported;
            OrigLinetype = origLinetype;
            OrigStyle = origStyle;
            UnsupportedReason = unsupportedReason;
            BuildGeom = buildGeom;
        }
    }

    /// <summary>
    /// Entity → DTO thuần. Mọi quyết định (màu, OCS, căn lề) gọi vào
    /// `CadGit.AutoCAD.Mapping`; lớp này chỉ chép dữ liệu AutoCAD.
    /// Chỉ đọc (không mở ForWrite, không cần `LockDocument`).
    /// </summary>
    internal static class AcadReader
    {
        /// <param name="blocks">Nội dung khối đã đọc trong lần quét này; vắng thì đọc riêng cho entity này.</param>
        public static ReadEntity Read(Entity entity, Transaction tr, AcadBlocks? blocks = null)
        {
            string handle = entity.Handle.ToString();
            string layerName = LayerNameOf(entity, tr);
            string layerKey = PropMapping.LayerKey(layerName);
            string? oid = OidXData.ReadOid(entity, tr);
            var (origLt, origSt) = OidXData.ReadResourceNames(entity, tr);
            JObject props = ReadProps(entity, tr);

            // Switch theo tên lớp CLR; trường Type ghi tên kiểu theo spec §6
            // (LWPolyline, Point, Text), không phải tên lớp CLR.
            string clrName = entity.GetType().Name;
            string name = EntityTypeNames.ToWtType(clrName);
            try
            {
                // `MInsertBlock` không phải kiểu của format, nhưng đọc để lý do nêu được tên khối.
                if (clrName == nameof(BlockReference) || clrName == nameof(MInsertBlock))
                {
                    var build = (blocks ?? new AcadBlocks(tr)).Read((BlockReference)entity);
                    return new ReadEntity(handle, layerKey, layerName, oid, name, null, props, false, origLt, origSt, null, build);
                }
                JObject? geom = clrName switch
                {
                    nameof(Line) => AcadConverter.LineToWt(ReadLine((Line)entity)),
                    nameof(DBPoint) => AcadConverter.PointToWt(new AcadPoint { X = ((DBPoint)entity).Position.X, Y = ((DBPoint)entity).Position.Y, Z = ((DBPoint)entity).Position.Z }),
                    nameof(Circle) => AcadConverter.CircleToWt(ReadCircle((Circle)entity)),
                    nameof(Arc) => AcadConverter.ArcToWt(ReadArc((Arc)entity)),
                    nameof(Ellipse) => AcadConverter.EllipseToWt(ReadEllipse((Ellipse)entity)),
                    nameof(Polyline) => AcadConverter.LwPolylineToWt(ReadLwPolyline((Polyline)entity)),
                    nameof(Polyline2d) => AcadConverter.Polyline2dToWt(ReadPolyline2d((Polyline2d)entity, tr)),
                    nameof(Polyline3d) => AcadConverter.Polyline3dToWt(ReadPolyline3d((Polyline3d)entity, tr)),
                    nameof(DBText) => AcadConverter.TextToWt(ReadText((DBText)entity, tr)),
                    nameof(MText) => AcadConverter.MTextToWt(ReadMText((MText)entity, tr)),
                    _ => null,
                };
                if (geom == null)
                    return new ReadEntity(handle, layerKey, layerName, oid, name, null, props, true, origLt, origSt);
                return new ReadEntity(handle, layerKey, layerName, oid, name, geom, props, false, origLt, origSt);
            }
            catch (MappingException ex)
            {
                // Giá trị ngoài schema (vd Text căn lề thiếu điểm): coi như
                // không hỗ trợ thay vì làm sập lần quét.
                return new ReadEntity(handle, layerKey, layerName, oid, name, null, props, true, origLt, origSt, ex.Message);
            }
        }

        /// <summary>
        /// Entity còn dùng tài nguyên thay thế (`Continuous`,
        /// `Standard`) mà XData giữ tên gốc thì đọc ra tên gốc, để blob không đổi
        /// và status không báo sửa giả. Người dùng đổi sang tài nguyên khác thì tên
        /// thực tế thắng.
        /// </summary>
        internal static (JObject? Geom, JObject Props) WithOriginalResources(ReadEntity read)
        {
            JObject? geom = read.Geom;
            if (read.OrigStyle != null && geom != null && (string?)geom["style"] == "standard")
            {
                geom = (JObject)geom.DeepClone();
                geom["style"] = read.OrigStyle;
            }
            return (geom, OriginalProps(read));
        }

        internal static JObject OriginalProps(ReadEntity read)
        {
            if (read.OrigLinetype == null || (string?)read.Props["linetype"] != "continuous") return read.Props;
            var props = (JObject)read.Props.DeepClone();
            props["linetype"] = read.OrigLinetype;
            return props;
        }

        public static string LayerNameOf(Entity entity, Transaction tr)
        {
            var record = (LayerTableRecord)tr.GetObject(entity.LayerId, OpenMode.ForRead);
            return record.Name;
        }

        public static JObject ReadProps(Entity entity, Transaction tr)
        {
            return new JObject
            {
                ["color"] = ReadColor(entity),
                ["linetype"] = ReadLinetype(entity, tr),
                ["lineweight"] = PropMapping.LineweightFromHundredths((int)entity.LineWeight),
            };
        }

        private static string ReadColor(Entity entity)
        {
            var color = entity.Color;
            if (color.IsByLayer) return "bylayer";
            if (color.IsByBlock) return "byblock";
            if (color.IsByColor)
                return PropMapping.ColorFromRgb(color.Red, color.Green, color.Blue);
            return PropMapping.ColorFromAci(color.ColorIndex);
        }

        private static string ReadLinetype(Entity entity, Transaction tr)
        {
            var record = (LinetypeTableRecord)tr.GetObject(entity.LinetypeId, OpenMode.ForRead);
            string name = record.Name;
            if (name.Equals("ByLayer", StringComparison.OrdinalIgnoreCase)) return "bylayer";
            if (name.Equals("ByBlock", StringComparison.OrdinalIgnoreCase)) return "byblock";
            return PropMapping.FoldName(name);
        }

        private static string StyleNameOf(ObjectId styleId, Transaction tr)
        {
            var record = (TextStyleTableRecord)tr.GetObject(styleId, OpenMode.ForRead);
            return PropMapping.FoldName(record.Name);
        }

        private static AcadLine ReadLine(Line line) => new AcadLine
        {
            Sx = line.StartPoint.X, Sy = line.StartPoint.Y, Sz = line.StartPoint.Z,
            Ex = line.EndPoint.X, Ey = line.EndPoint.Y, Ez = line.EndPoint.Z,
        };

        private static AcadCircle ReadCircle(Circle c) => new AcadCircle
        {
            Cx = c.Center.X, Cy = c.Center.Y, Cz = c.Center.Z,
            Radius = c.Radius, Nx = c.Normal.X, Ny = c.Normal.Y, Nz = c.Normal.Z,
        };

        private static AcadArc ReadArc(Arc a) => new AcadArc
        {
            Cx = a.Center.X, Cy = a.Center.Y, Cz = a.Center.Z,
            Radius = a.Radius, StartAngle = a.StartAngle, EndAngle = a.EndAngle,
            Nx = a.Normal.X, Ny = a.Normal.Y, Nz = a.Normal.Z,
        };

        private static AcadEllipse ReadEllipse(Ellipse e)
        {
            double span = NormalizeAngle(e.EndParam - e.StartParam);
            bool closed = Math.Abs(span - 2.0 * Math.PI) < 1e-9 || Math.Abs(span) < 1e-9;
            return new AcadEllipse
            {
                Cx = e.Center.X, Cy = e.Center.Y, Cz = e.Center.Z,
                MaxX = e.MajorAxis.X, MaxY = e.MajorAxis.Y, MaxZ = e.MajorAxis.Z,
                RadiusRatio = e.RadiusRatio,
                IsClosed = closed,
                StartParam = closed ? 0.0 : e.StartParam,
                EndParam = closed ? 0.0 : e.EndParam,
                Nx = e.Normal.X, Ny = e.Normal.Y, Nz = e.Normal.Z,
            };
        }

        private static AcadLwPolyline ReadLwPolyline(Polyline poly)
        {
            var d = new AcadLwPolyline
            {
                Closed = poly.Closed,
                Elevation = poly.Elevation,
                Nx = poly.Normal.X, Ny = poly.Normal.Y, Nz = poly.Normal.Z,
            };
            for (int i = 0; i < poly.NumberOfVertices; i++)
            {
                Point2d pt = poly.GetPoint2dAt(i);
                d.Vertices.Add(new AcadLwVertex
                {
                    X = pt.X, Y = pt.Y,
                    Bulge = poly.GetBulgeAt(i),
                    StartWidth = poly.GetStartWidthAt(i),
                    EndWidth = poly.GetEndWidthAt(i),
                });
            }
            return d;
        }

        private static AcadPolyline2d ReadPolyline2d(Polyline2d poly, Transaction tr)
        {
            var d = new AcadPolyline2d
            {
                Closed = poly.Closed,
                Elevation = poly.Elevation,
                Nx = poly.Normal.X, Ny = poly.Normal.Y, Nz = poly.Normal.Z,
            };
            // fit/spline không nằm trong spec (unsupported, như đường MappingException).
            if (poly.PolyType != Poly2dType.SimplePoly)
                throw new MappingException("Polyline2d fit/spline: chưa hỗ trợ");
            foreach (ObjectId id in poly)
            {
                // Đỉnh đã xóa (pull đổi số đỉnh) vẫn nằm trong danh sách tới khi lưu.
                if (id.IsErased) continue;
                var vertex = (Vertex2d)tr.GetObject(id, OpenMode.ForRead);
                if (vertex.VertexType != Vertex2dType.SimpleVertex) continue;
                d.Vertices.Add(new AcadPline2dVertex { X = vertex.Position.X, Y = vertex.Position.Y, Bulge = vertex.Bulge });
            }
            return d;
        }

        private static AcadPolyline3d ReadPolyline3d(Polyline3d poly, Transaction tr)
        {
            // Như Polyline2d, chỉ SimplePoly và đỉnh thường.
            if (poly.PolyType != Poly3dType.SimplePoly)
                throw new MappingException("Polyline3d fit/spline: chưa hỗ trợ");
            var d = new AcadPolyline3d { Closed = poly.Closed };
            foreach (ObjectId id in poly)
            {
                if (id.IsErased) continue;
                var vertex = (PolylineVertex3d)tr.GetObject(id, OpenMode.ForRead);
                if (vertex.VertexType != Vertex3dType.SimpleVertex) continue;
                Point3d p = vertex.Position;
                d.Vertices.Add(new[] { p.X, p.Y, p.Z });
            }
            return d;
        }

        private static AcadText ReadText(DBText text, Transaction tr)
        {
            int h = (int)text.HorizontalMode;
            int v = (int)text.VerticalMode;
            bool aligned = h != 0 || v != 0;
            // Điểm chèn và điểm căn lề: WCS đúng như API báo (format §6).
            // Trước đây điểm căn bị đổi OCS→WCS lần nữa, lệch khi normal xoay.
            // Position suy ra từ điểm căn được thay bằng điểm căn ở
            // AcadConverter.TextToWt.
            Point3d align = text.AlignmentPoint;
            return new AcadText
            {
                X = text.Position.X, Y = text.Position.Y, Z = text.Position.Z,
                Height = text.Height, Rotation = text.Rotation,
                Contents = text.TextString ?? string.Empty,
                Style = StyleNameOf(text.TextStyleId, tr),
                WidthFactor = text.WidthFactor, Oblique = text.Oblique,
                HAlign = h, VAlign = v,
                HasAlignPoint = aligned,
                Ax = aligned ? align.X : 0.0, Ay = aligned ? align.Y : 0.0, Az = aligned ? align.Z : 0.0,
                MirrorX = text.IsMirroredInX, MirrorY = text.IsMirroredInY,
                Nx = text.Normal.X, Ny = text.Normal.Y, Nz = text.Normal.Z,
            };
        }

        private static AcadMText ReadMText(MText text, Transaction tr) => new AcadMText
        {
            X = text.Location.X, Y = text.Location.Y, Z = text.Location.Z,
            Width = text.Width, Height = text.TextHeight,
            // `MText.Rotation` đo theo UCS hiện hành; góc lưu đo trong OCS từ `Direction`.
            Rotation = OcsTransform.AngleInOcs(text.Direction.X, text.Direction.Y, text.Direction.Z,
                text.Normal.X, text.Normal.Y, text.Normal.Z),
            Contents = text.Contents ?? string.Empty,
            Style = StyleNameOf(text.TextStyleId, tr),
            Attachment = (int)text.Attachment,
            Nx = text.Normal.X, Ny = text.Normal.Y, Nz = text.Normal.Z,
        };

        private static double NormalizeAngle(double a)
        {
            double twoPi = 2.0 * Math.PI;
            a %= twoPi;
            if (a < 0.0) a += twoPi;
            return a;
        }
    }
}
