using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Mapping;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Wt
{
    /// <summary>
    /// Kết quả tra linetype và text style theo tên. Dùng cho một lần áp: thiếu tài nguyên
    /// thì đọc lại `acad.lin`, `acadiso.lin` và cảnh báo một lần, không phải mỗi entity một lần.
    /// </summary>
    public sealed class ResourceCache
    {
        internal readonly System.Collections.Generic.Dictionary<string, ObjectId> Linetypes =
            new System.Collections.Generic.Dictionary<string, ObjectId>(StringComparer.Ordinal);
        internal readonly System.Collections.Generic.Dictionary<string, ObjectId> TextStyles =
            new System.Collections.Generic.Dictionary<string, ObjectId>(StringComparer.Ordinal);

        /// <summary>Nơi tìm hoặc tạo định nghĩa khối; null khi chỉ dựng hình tạm (không được sửa bảng khối).</summary>
        internal AcadBlockWriter? Blocks;
    }

    /// <summary>
    /// DTO → tạo/cập nhật entity. Mọi quyết định (màu, OCS, căn lề) ở lớp
    /// Mapping; lớp này chỉ chép dữ liệu + mở đúng đối tượng.
    ///
    /// - Sửa TẠI CHỖ để giữ handle; đổi kiểu mới xóa + tạo lại rồi gắn lại
    ///   đúng `oid`.
    /// - Ghi đúng giá trị đã lượng tử (`n/10⁶`, `n/10⁹`): đọc lại + lượng tử
    ///   phải ra đúng `n` (ổn định ghi–đọc). Vì geom working-tree
    ///   đã là số thực sau `FromBlob` (n/10⁶), ghi thẳng, KHÔNG làm tròn thêm.
    /// - Mọi hàm NHẬN `Transaction` hiện hành, không tự mở; caller giữ
    ///   `DocumentLock` (mọi ghi bản vẽ nằm trong hoặc nhận Transaction).
    /// </summary>
    public static class AcadWriter
    {
        // ---------------------------------------------------------------- tạo

        public static Entity Create(string type, JObject geom, JObject props, Database db, Transaction tr, ObjectId layerId, ResourceCache? cache = null)
        {
            cache = cache ?? new ResourceCache();
            Entity entity = type switch
            {
                "Line" => CreateLine(AcadConverter.WtToLine(geom)),
                "Point" => CreatePoint(AcadConverter.WtToPoint(geom)),
                "Circle" => CreateCircle(AcadConverter.WtToCircle(geom)),
                "Arc" => CreateArc(AcadConverter.WtToArc(geom)),
                "Ellipse" => CreateEllipse(AcadConverter.WtToEllipse(geom)),
                "LWPolyline" => CreateLwPolyline(AcadConverter.WtToLwPolyline(geom)),
                "Polyline2d" => CreatePolyline2d(AcadConverter.WtToPolyline2d(geom), db),
                "Polyline3d" => CreatePolyline3d(AcadConverter.WtToPolyline3d(geom)),
                "Text" => CreateText(AcadConverter.WtToText(geom), db, tr, cache),
                "MText" => CreateMText(AcadConverter.WtToMText(geom), db, tr, cache),
                "BlockReference" => CreateBlockReference(geom, cache),
                _ => throw new MappingException("kiểu không hỗ trợ: " + type),
            };
            entity.LayerId = layerId;
            ApplyProps(entity, props, db, tr, cache);
            return entity;
        }

        private static Line CreateLine(AcadLine d) =>
            new Line(new Point3d(d.Sx, d.Sy, d.Sz), new Point3d(d.Ex, d.Ey, d.Ez));

        private static DBPoint CreatePoint(AcadPoint d) =>
            new DBPoint(new Point3d(d.X, d.Y, d.Z));

        private static Circle CreateCircle(AcadCircle d)
        {
            var c = new Circle(new Point3d(d.Cx, d.Cy, d.Cz), Vector3d.ZAxis, d.Radius);
            c.Normal = new Vector3d(d.Nx, d.Ny, d.Nz);
            return c;
        }

        private static Arc CreateArc(AcadArc d)
        {
            var a = new Arc(new Point3d(d.Cx, d.Cy, d.Cz), d.Radius, d.StartAngle, d.EndAngle);
            a.Normal = new Vector3d(d.Nx, d.Ny, d.Nz);
            return a;
        }

        private static Ellipse CreateEllipse(AcadEllipse d)
        {
            var e = new Ellipse(
                new Point3d(d.Cx, d.Cy, d.Cz),
                new Vector3d(d.Nx, d.Ny, d.Nz),
                new Vector3d(d.MaxX, d.MaxY, d.MaxZ),
                d.RadiusRatio,
                EllipseStartAngle(d),
                EllipseEndAngle(d));
            return e;
        }

        // Hàm dựng và `Ellipse.Set` nhận GÓC đầu/cuối, còn format lưu
        // THAM SỐ (`StartParam`/`EndParam`); truyền thẳng tham số làm cung
        // ellipse đổi hình sau clone/pull (khác nhau khi radiusRatio < 1).
        private static double EllipseStartAngle(AcadEllipse d) =>
            d.IsClosed ? 0.0 : AcadConverter.EllipseAngleFromParam(d.StartParam, d.RadiusRatio);

        private static double EllipseEndAngle(AcadEllipse d) =>
            d.IsClosed ? Math.PI * 2.0 : AcadConverter.EllipseAngleFromParam(d.EndParam, d.RadiusRatio);

        private static Polyline CreateLwPolyline(AcadLwPolyline d)
        {
            var poly = new Polyline();
            poly.Normal = new Vector3d(d.Nx, d.Ny, d.Nz);
            poly.Elevation = d.Elevation;
            for (int i = 0; i < d.Vertices.Count; i++)
            {
                var v = d.Vertices[i];
                poly.AddVertexAt(i, new Point2d(v.X, v.Y), v.Bulge, v.StartWidth, v.EndWidth);
            }
            poly.Closed = d.Closed;
            return poly;
        }

        // Polyline chưa nằm trong database thì `AppendVertex` ném
        // eNoDatabase (clone/pull Polyline2d, Polyline3d hỏng trong AutoCAD thật).
        // Dùng hàm dựng nhận danh sách đỉnh: AutoCAD tạo đỉnh khi AppendEntity.
        private static Polyline2d CreatePolyline2d(AcadPolyline2d d, Database db)
        {
            var points = new Point3dCollection();
            var bulges = new DoubleCollection();
            foreach (var v in d.Vertices)
            {
                points.Add(new Point3d(v.X, v.Y, 0.0));
                bulges.Add(v.Bulge);
            }
            var poly = new Polyline2d(Poly2dType.SimplePoly, points, d.Elevation, d.Closed, 0.0, 0.0, bulges);
            poly.Normal = new Vector3d(d.Nx, d.Ny, d.Nz);
            poly.Elevation = d.Elevation;
            return poly;
        }

        private static Polyline3d CreatePolyline3d(AcadPolyline3d d)
        {
            var points = new Point3dCollection();
            foreach (var v in d.Vertices)
                points.Add(new Point3d(v[0], v[1], v[2]));
            return new Polyline3d(Poly3dType.SimplePoly, points, d.Closed);
        }

        private static DBText CreateText(AcadText d, Database db, Transaction tr, ResourceCache cache)
        {
            var text = new DBText();
            SetText(text, d, db, tr, cache);
            return text;
        }

        private static MText CreateMText(AcadMText d, Database db, Transaction tr, ResourceCache cache)
        {
            var text = new MText();
            SetMText(text, d, db, tr, cache);
            return text;
        }

        private static BlockReference CreateBlockReference(JObject geom, ResourceCache cache)
        {
            var reference = new BlockReference(Point3d.Origin, DefinitionFor(geom, cache));
            SetPlacement(reference, geom);
            return reference;
        }

        private static void UpdateBlockReference(BlockReference reference, JObject geom, ResourceCache cache)
        {
            ObjectId definition = DefinitionFor(geom, cache);
            if (reference.BlockTableRecord != definition)
            {
                cache.Blocks!.Moved(reference.BlockTableRecord, definition);
                reference.BlockTableRecord = definition;
            }
            SetPlacement(reference, geom);
        }

        private static ObjectId DefinitionFor(JObject geom, ResourceCache cache) =>
            (cache.Blocks ?? throw new InvalidOperationException("no block writer")).EnsureDefinition(geom);

        // Đặt Normal trước Position như Text: setter Normal của AutoCAD xoay điểm đã đặt.
        private static void SetPlacement(BlockReference reference, JObject geom)
        {
            var d = AcadConverter.WtToBlockReference(geom);
            reference.Normal = new Vector3d(d.Nx, d.Ny, d.Nz);
            reference.Position = new Point3d(d.X, d.Y, d.Z);
            reference.ScaleFactors = new Scale3d(d.Sx, d.Sy, d.Sz);
            reference.Rotation = d.Rotation;
        }

        // Đặt Normal TRƯỚC các điểm, vì setter Normal xoay điểm đã đặt
        // (Text nghiêng clone sang lệch vị trí). Điểm chèn/điểm căn là WCS như
        // API báo (format §6), không đổi hệ. Với Text căn lề suy
        // ra, `position` bằng điểm căn; AutoCAD tự tính lại Position từ điểm căn.
        private static void SetText(DBText text, AcadText d, Database db, Transaction tr, ResourceCache cache)
        {
            text.Normal = new Vector3d(d.Nx, d.Ny, d.Nz);
            text.Position = new Point3d(d.X, d.Y, d.Z);
            text.Height = d.Height;
            text.Rotation = d.Rotation;
            text.TextString = d.Contents;
            text.TextStyleId = ResolveTextStyle(db, tr, d.Style, cache);
            text.WidthFactor = d.WidthFactor;
            text.Oblique = d.Oblique;
            text.HorizontalMode = (TextHorizontalMode)d.HAlign;
            text.VerticalMode = (TextVerticalMode)d.VAlign;
            if (d.HasAlignPoint)
                text.AlignmentPoint = new Point3d(d.Ax, d.Ay, d.Az);
            text.IsMirroredInX = d.MirrorX;
            text.IsMirroredInY = d.MirrorY;
            // Hình tạm không nằm trong bản vẽ nên AutoCAD không tự căn; thiếu dòng này thì chữ căn giữa,
            // căn phải bị vẽ lệch và chữ Aligned, Fit lật ngang bị vẽ ra ngoài hai điểm của nó.
            if (d.HasAlignPoint) text.AdjustAlignment(db);
        }

        // `MText.Rotation` của API đo theo UCS hiện hành; góc lưu đo
        // trong OCS nên ghi qua `Direction` (WCS), sau khi đã đặt Normal.
        private static void SetMText(MText text, AcadMText d, Database db, Transaction tr, ResourceCache cache)
        {
            text.Normal = new Vector3d(d.Nx, d.Ny, d.Nz);
            text.Location = new Point3d(d.X, d.Y, d.Z);
            text.Contents = d.Contents;
            text.TextHeight = d.Height;
            var (dx, dy, dz) = OcsTransform.DirectionFromOcsAngle(d.Rotation, d.Nx, d.Ny, d.Nz);
            text.Direction = new Vector3d(dx, dy, dz);
            text.TextStyleId = ResolveTextStyle(db, tr, d.Style, cache);
            text.Width = d.Width;
            text.Attachment = (AttachmentPoint)d.Attachment;
        }

        // ---------------------------------------------------------------- sửa tại chỗ

        /// <summary>
        /// Sửa entity tại chỗ theo geom mới. Đổi kiểu → false (caller xóa +
        /// tạo lại rồi gắn lại `oid`).
        /// </summary>
        public static bool UpdateInPlace(Entity entity, string type, JObject geom, JObject props, Database db, Transaction tr, ResourceCache cache)
        {
            // So kiểu đã ánh xạ (LWPolyline, Point, Text) với kiểu của blob.
            if (EntityTypeNames.ToWtType(entity.GetType().Name) != type) return false;
            switch (type)
            {
                case "Line":
                    var line = AcadConverter.WtToLine(geom);
                    var ln = (Line)entity;
                    ln.StartPoint = new Point3d(line.Sx, line.Sy, line.Sz);
                    ln.EndPoint = new Point3d(line.Ex, line.Ey, line.Ez);
                    break;
                case "Point":
                    var pt = AcadConverter.WtToPoint(geom);
                    ((DBPoint)entity).Position = new Point3d(pt.X, pt.Y, pt.Z);
                    break;
                case "Circle":
                    var c = AcadConverter.WtToCircle(geom);
                    var circle = (Circle)entity;
                    circle.Center = new Point3d(c.Cx, c.Cy, c.Cz);
                    circle.Radius = c.Radius;
                    circle.Normal = new Vector3d(c.Nx, c.Ny, c.Nz);
                    break;
                case "Arc":
                    var a = AcadConverter.WtToArc(geom);
                    var arc = (Arc)entity;
                    arc.Center = new Point3d(a.Cx, a.Cy, a.Cz);
                    arc.Radius = a.Radius;
                    arc.StartAngle = a.StartAngle;
                    arc.EndAngle = a.EndAngle;
                    arc.Normal = new Vector3d(a.Nx, a.Ny, a.Nz);
                    break;
                case "Ellipse":
                    var e = AcadConverter.WtToEllipse(geom);
                    ((Ellipse)entity).Set(
                        new Point3d(e.Cx, e.Cy, e.Cz),
                        new Vector3d(e.Nx, e.Ny, e.Nz),
                        new Vector3d(e.MaxX, e.MaxY, e.MaxZ),
                        e.RadiusRatio,
                        EllipseStartAngle(e),
                        EllipseEndAngle(e));
                    break;
                case "LWPolyline":
                    UpdateLwPolyline((Polyline)entity, AcadConverter.WtToLwPolyline(geom));
                    break;
                case "Polyline2d":
                    UpdatePolyline2d((Polyline2d)entity, AcadConverter.WtToPolyline2d(geom), tr);
                    break;
                case "Polyline3d":
                    UpdatePolyline3d((Polyline3d)entity, AcadConverter.WtToPolyline3d(geom), tr);
                    break;
                case "Text":
                    UpdateText((DBText)entity, AcadConverter.WtToText(geom), db, tr, cache);
                    break;
                case "MText":
                    UpdateMText((MText)entity, AcadConverter.WtToMText(geom), db, tr, cache);
                    break;
                case "BlockReference":
                    UpdateBlockReference((BlockReference)entity, geom, cache);
                    break;
                default:
                    return false;
            }
            ApplyProps(entity, props, db, tr, cache);
            return true;
        }

        private static void UpdateLwPolyline(Polyline poly, AcadLwPolyline d)
        {
            poly.Normal = new Vector3d(d.Nx, d.Ny, d.Nz);
            poly.Elevation = d.Elevation;
            while (poly.NumberOfVertices > d.Vertices.Count)
                poly.RemoveVertexAt(poly.NumberOfVertices - 1);
            for (int i = 0; i < d.Vertices.Count; i++)
            {
                var v = d.Vertices[i];
                if (i < poly.NumberOfVertices)
                {
                    poly.SetPointAt(i, new Point2d(v.X, v.Y));
                    poly.SetBulgeAt(i, v.Bulge);
                    poly.SetStartWidthAt(i, v.StartWidth);
                    poly.SetEndWidthAt(i, v.EndWidth);
                }
                else
                {
                    poly.AddVertexAt(i, new Point2d(v.X, v.Y), v.Bulge, v.StartWidth, v.EndWidth);
                }
            }
            poly.Closed = d.Closed;
        }

        private static void UpdatePolyline2d(Polyline2d poly, AcadPolyline2d d, Transaction tr)
        {
            // Bề rộng đầu/cuối của đỉnh Polyline2d không được version (format §4.3)
            // nên phải giữ lại. Chép id ra collection trước rồi mới sửa cấu trúc.
            var ids = new ObjectIdCollection();
            // Bỏ đỉnh đã xóa ở lần pull trước (còn trong danh sách tới khi lưu).
            foreach (ObjectId id in poly) if (!id.IsErased) ids.Add(id);
            var simpleIds = new ObjectIdCollection();
            var widths = new System.Collections.Generic.List<double[]>();
            foreach (ObjectId id in ids)
            {
                var existing = (Vertex2d)tr.GetObject(id, OpenMode.ForRead);
                if (existing.VertexType != Vertex2dType.SimpleVertex) continue;
                simpleIds.Add(id);
                widths.Add(new[] { existing.StartWidth, existing.EndWidth });
            }

            poly.Normal = new Vector3d(d.Nx, d.Ny, d.Nz);
            poly.Elevation = d.Elevation;
            poly.Closed = d.Closed;

            if (simpleIds.Count == ids.Count && simpleIds.Count == d.Vertices.Count)
            {
                // Số đỉnh không đổi: sửa tại chỗ, không Erase/Append → giữ handle
                // của từng đỉnh và tự nhiên giữ nguyên StartWidth/EndWidth.
                for (int i = 0; i < d.Vertices.Count; i++)
                {
                    var v = d.Vertices[i];
                    var vertex = (Vertex2d)OidXData.OpenForWrite(tr, simpleIds[i]);
                    vertex.Position = new Point3d(v.X, v.Y, 0.0);
                    vertex.Bulge = v.Bulge;
                }
                return;
            }

            // Số đỉnh đổi: dựng lại như cũ (giữ entity + handle), nhưng đỉnh mới
            // thứ i nhận bề rộng của đỉnh cũ thứ i; đỉnh thừa lấy của đỉnh cũ cuối.
            foreach (ObjectId id in ids)
            {
                var vertex = (DBObject)OidXData.OpenForWrite(tr, id);
                vertex.Erase();
            }
            for (int i = 0; i < d.Vertices.Count; i++)
            {
                var v = d.Vertices[i];
                double sw = 0.0, ew = 0.0;
                if (widths.Count > 0)
                {
                    int w = i < widths.Count ? i : widths.Count - 1;
                    sw = widths[w][0];
                    ew = widths[w][1];
                }
                // Đỉnh mới phải vào transaction, nếu không đỉnh bị bỏ khi
                // transaction kết thúc và lần đọc sau ném eWasErased.
                var vertex = new Vertex2d(new Point3d(v.X, v.Y, 0.0), v.Bulge, sw, ew, 0.0);
                poly.AppendVertex(vertex);
                tr.AddNewlyCreatedDBObject(vertex, true);
            }
        }

        private static void UpdatePolyline3d(Polyline3d poly, AcadPolyline3d d, Transaction tr)
        {
            var ids = new ObjectIdCollection();
            foreach (ObjectId id in poly) if (!id.IsErased) ids.Add(id);
            foreach (ObjectId id in ids)
            {
                var vertex = (DBObject)OidXData.OpenForWrite(tr, id);
                vertex.Erase();
            }
            poly.Closed = d.Closed;
            foreach (var v in d.Vertices)
            {
                var vertex = new PolylineVertex3d(new Point3d(v[0], v[1], v[2]));
                poly.AppendVertex(vertex);
                tr.AddNewlyCreatedDBObject(vertex, true);
            }
        }

        private static void UpdateText(DBText text, AcadText d, Database db, Transaction tr, ResourceCache cache) =>
            SetText(text, d, db, tr, cache);

        private static void UpdateMText(MText text, AcadMText d, Database db, Transaction tr, ResourceCache cache) =>
            SetMText(text, d, db, tr, cache);

        // ---------------------------------------------------------------- props

        private static void ApplyEntityColor(Entity entity, string spec)
        {
            if (spec == "bylayer")
            {
                entity.ColorIndex = 256;
                return;
            }
            if (spec == "byblock")
            {
                entity.ColorIndex = 0;
                return;
            }
            int? aci = PropMapping.ColorToAci(spec);
            if (aci.HasValue)
            {
                entity.ColorIndex = (short)aci.Value;
                return;
            }
            var (r, g, b) = PropMapping.ColorToRgb(spec);
            entity.Color = Autodesk.AutoCAD.Colors.Color.FromRgb((byte)r, (byte)g, (byte)b);
        }

        private static void ApplyProps(Entity entity, JObject props, Database db, Transaction tr, ResourceCache cache)
        {
            string color = Str(props, "color", "bylayer");
            string linetype = Str(props, "linetype", "bylayer");
            string lineweight = Str(props, "lineweight", "bylayer");
            ApplyEntityColor(entity, color);
            entity.LinetypeId = ResolveLinetype(db, tr, linetype, cache);
            entity.LineWeight = (LineWeight)PropMapping.LineweightToHundredths(lineweight);
        }

        /// <summary>
        /// Linetype theo tên: thử mở trực tiếp; thiếu thì nạp từ
        /// `acad.lin`/`acadiso.lin`; không có nữa → `Continuous` + cảnh báo.
        /// Blob giữ tên gốc nên lần sau không `modified` giả.
        /// </summary>
        public static ObjectId ResolveLinetype(Database db, Transaction tr, string spec, out bool substituted)
        {
            substituted = false;
            if (spec == "bylayer") return db.ByLayerLinetype;
            if (spec == "byblock") return db.ByBlockLinetype;
            var table = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            foreach (ObjectId id in table)
            {
                var record = (LinetypeTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (PropMapping.FoldName(record.Name) == spec) return id;
            }
            // Thử nạp từ file định nghĩa chuẩn.
            foreach (string file in new[] { "acad.lin", "acadiso.lin" })
            {
                try
                {
                    db.LoadLineTypeFile(spec, file);
                    foreach (ObjectId id in table)
                    {
                        var record = (LinetypeTableRecord)tr.GetObject(id, OpenMode.ForRead);
                        if (PropMapping.FoldName(record.Name) == spec) return id;
                    }
                }
                catch (Autodesk.AutoCAD.Runtime.Exception)
                {
                }
            }
            substituted = true;
            CadGitLog.Warn("missing linetype " + spec + ", using Continuous for now");
            return db.ContinuousLinetype;
        }

        /// <summary>Text style: thiếu → `Standard` + cảnh báo.</summary>
        public static ObjectId ResolveTextStyle(Database db, Transaction tr, string spec, out bool substituted)
        {
            substituted = false;
            var table = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            // `Has` phân biệt hoa/thường nên quét tay để khớp tên đã gấp.
            foreach (ObjectId id in table)
            {
                var record = (TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (PropMapping.FoldName(record.Name) == spec) return id;
            }
            substituted = true;
            CadGitLog.Warn("missing text style " + spec + ", using Standard for now");
            return db.Textstyle;
        }

        internal static ObjectId ResolveLinetype(Database db, Transaction tr, string spec, ResourceCache cache)
        {
            if (!cache.Linetypes.TryGetValue(spec, out ObjectId id))
            {
                id = ResolveLinetype(db, tr, spec, out _);
                cache.Linetypes[spec] = id;
            }
            return id;
        }

        private static ObjectId ResolveTextStyle(Database db, Transaction tr, string spec, ResourceCache cache)
        {
            if (!cache.TextStyles.TryGetValue(spec, out ObjectId id))
            {
                id = ResolveTextStyle(db, tr, spec, out _);
                cache.TextStyles[spec] = id;
            }
            return id;
        }

        /// <summary>
        /// Tên linetype/text style gốc khi bản vẽ thiếu tài nguyên đó và `entity` vừa ghi đang
        /// dùng tài nguyên mặc định thay thế; null khi không phải thay.
        /// </summary>
        internal static (string? Linetype, string? Style) SubstitutedResources(Entity entity, Transaction tr, JObject? geom, JObject? props)
        {
            string? linetype = null;
            string? style = null;
            if (props?["linetype"] is JValue lt && lt.Type == JTokenType.String
                && (string)lt.Value! != "bylayer" && (string)lt.Value! != "byblock")
            {
                var record = (LinetypeTableRecord)tr.GetObject(entity.LinetypeId, OpenMode.ForRead);
                if (PropMapping.FoldName(record.Name) != (string)lt.Value!) linetype = (string)lt.Value!;
            }
            ObjectId styleId = entity is DBText text ? text.TextStyleId : entity is MText mtext ? mtext.TextStyleId : ObjectId.Null;
            if (!styleId.IsNull && geom?["style"] is JValue sv && sv.Type == JTokenType.String)
            {
                var record = (TextStyleTableRecord)tr.GetObject(styleId, OpenMode.ForRead);
                if (PropMapping.FoldName(record.Name) != (string)sv.Value!) style = (string)sv.Value!;
            }
            return (linetype, style);
        }

        private static string Str(JObject props, string name, string fallback)
        {
            if (props[name] is JValue v && v.Type == JTokenType.String)
                return (string)v.Value!;
            return fallback;
        }
    }
}
