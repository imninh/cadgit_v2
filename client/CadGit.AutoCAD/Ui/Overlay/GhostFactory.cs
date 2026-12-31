using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Mapping;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Ui.Overlay
{
    /// <summary>
    /// Dựng entity trong bộ nhớ từ blob để vẽ hình tạm. Khác `AcadWriter.Create` ở một chỗ: linetype
    /// mà bản vẽ chưa có thì dùng ByLayer, vì tra tiếp sẽ nạp linetype vào bản vẽ và làm đổi DWG.
    /// Một lần vẽ dùng một đối tượng, trong transaction của nơi gọi.
    /// </summary>
    internal sealed class GhostFactory
    {
        private readonly Database _db;
        private readonly Transaction _tr;
        private readonly ObjectId _layerZero;
        private readonly HashSet<string> _linetypes = new HashSet<string>(StringComparer.Ordinal) { "bylayer", "byblock" };
        private readonly ResourceCache _cache = new ResourceCache();

        public GhostFactory(Database db, Transaction tr)
        {
            _db = db;
            _tr = tr;
            _layerZero = ((LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))["0"];
            foreach (ObjectId id in (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead))
                _linetypes.Add(PropMapping.FoldName(((LinetypeTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name));
        }

        /// <summary>
        /// Các hình của một object: một hình, hoặc mỗi phần của khối chèn một hình đã đặt đúng chỗ. Không tạo
        /// định nghĩa khối, vì xem không được làm đổi bản vẽ. Nơi gọi giải phóng các hình.
        /// </summary>
        /// <param name="entity">Entity dạng working tree (`EntityConverter.FromBlob`).</param>
        public IReadOnlyList<Entity> CreateAll(JObject entity)
        {
            if ((string)entity["type"]! != Entities.BlockReference) return new[] { Create(entity) };
            var geom = (JObject)entity["geom"]!;
            var placement = AcadConverter.WtToBlockReference(geom);
            var matrix = new Matrix3d(BlockPlacement.Matrix(placement));
            var shapes = new List<Entity>();
            try
            {
                foreach (var (_, part) in AcadConverter.BlockPartsOf(geom))
                {
                    using (Entity local = Create(part))
                    {
                        Place(local, matrix, placement.Name, shapes);
                    }
                }
            }
            catch
            {
                foreach (var shape in shapes) shape.Dispose();
                throw;
            }
            return shapes;
        }

        /// <summary>
        /// Thêm bản đã đặt đúng chỗ của `part`. Dưới tỉ lệ không đều AutoCAD không biến đổi được polyline và
        /// MText: tách thành đường, cung, chữ rồi biến đổi từng mảnh. Vẫn không được thì bỏ qua và ghi log.
        /// </summary>
        private static void Place(Entity part, Matrix3d matrix, string block, List<Entity> shapes)
        {
            try
            {
                shapes.Add(part.GetTransformedCopy(matrix));
                return;
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
            }
            var pieces = new DBObjectCollection();
            try
            {
                part.Explode(pieces);
                foreach (DBObject piece in pieces)
                    if (piece is Entity entity) shapes.Add(entity.GetTransformedCopy(matrix));
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                CadGitLog.Warn("skipping part " + part.GetType().Name + " of block " + block + ": " + ex.Message);
            }
            finally
            {
                foreach (DBObject piece in pieces) piece.Dispose();
            }
        }

        private Entity Create(JObject entity)
        {
            var props = (JObject)entity["props"]!;
            if (!_linetypes.Contains((string)props["linetype"]!))
            {
                props = (JObject)props.DeepClone();
                props["linetype"] = "bylayer";
            }
            return AcadWriter.Create((string)entity["type"]!, (JObject)entity["geom"]!, props, _db, _tr, _layerZero, _cache);
        }

        /// <summary>Khung chung của các hình; null khi không hình nào có khung.</summary>
        internal static Extents3d? Union(IEnumerable<Entity> entities)
        {
            Extents3d? all = null;
            foreach (var entity in entities)
            {
                Extents3d one;
                try
                {
                    one = entity.GeometricExtents;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception)
                {
                    // Chữ rỗng, polyline một đỉnh: không có khung.
                    continue;
                }
                if (all.HasValue)
                {
                    var merged = all.Value;
                    merged.AddExtents(one);
                    all = merged;
                }
                else
                {
                    all = one;
                }
            }
            return all;
        }
    }
}
