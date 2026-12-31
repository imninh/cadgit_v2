using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Mapping;
using CadGit.Core;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Wt
{
    /// <summary>
    /// Tìm hoặc tạo định nghĩa khối cho các lần chèn cần ghi (spec/format.md §6.1). Không bao giờ sửa
    /// nội dung một định nghĩa đang có. Sống trong một lần `ApplyOperations`, dùng transaction của nó.
    /// </summary>
    internal sealed class AcadBlockWriter
    {
        private readonly Database _db;
        private readonly Transaction _tr;
        private readonly Func<string, ObjectId> _requireLayer;
        private readonly ResourceCache _resources;
        private readonly AcadBlocks _reader;

        /// <summary>Định nghĩa đã chọn theo tên, khóa nội dung và kiểu tỉ lệ.</summary>
        private readonly Dictionary<(string Name, string Key, bool Uniform), ObjectId> _chosen =
            new Dictionary<(string Name, string Key, bool Uniform), ObjectId>();

        /// <summary>Định nghĩa cũ → các định nghĩa mà lần áp này chuyển khối chèn sang.</summary>
        private readonly Dictionary<ObjectId, HashSet<ObjectId>> _moved = new Dictionary<ObjectId, HashSet<ObjectId>>();

        public AcadBlockWriter(Database db, Transaction tr, Func<string, ObjectId> requireLayer, ResourceCache resources)
        {
            _db = db;
            _tr = tr;
            _requireLayer = requireLayer;
            _resources = resources;
            _reader = new AcadBlocks(tr);
        }

        /// <param name="geom">Geom working tree của khối chèn.</param>
        public ObjectId EnsureDefinition(JObject geom)
        {
            var placement = AcadConverter.WtToBlockReference(geom);
            double size = Math.Abs(placement.Sx);
            bool uniform = Math.Abs(placement.Sy) == size && Math.Abs(placement.Sz) == size;
            string key = BlockContent.KeyOf(geom);
            var request = (placement.Name, key, uniform);
            if (_chosen.TryGetValue(request, out ObjectId known)) return known;

            var choice = BlockContent.Choose(placement.Name, key, name => Find(name, uniform));
            ObjectId id = choice.Reuse ? Lookup(choice.Name) : CreateDefinition(choice.Name, placement, geom);
            if (!choice.Reuse && _reader.KeyOf(id) != key)
                CadGitLog.Warn("block definition " + choice.Name + " does not read back as written");
            _chosen[request] = id;
            return id;
        }

        /// <summary>Một khối chèn đang có vừa chuyển từ định nghĩa `from` sang `to`.</summary>
        public void Moved(ObjectId from, ObjectId to)
        {
            if (!_moved.TryGetValue(from, out HashSet<ObjectId>? targets) || targets == null) _moved[from] = targets = new HashSet<ObjectId>();
            targets.Add(to);
        }

        /// <summary>
        /// Trả tên quen thuộc cho nội dung mới: định nghĩa `N` không còn khối chèn nào thì đổi thành
        /// `N$cg…` theo nội dung của nó, và biến thể vừa thay chỗ nó lấy lại tên `N`. Chỉ đổi tên; thiếu
        /// một điều kiện thì để nguyên, vì tên trong bản vẽ không ảnh hưởng tới object đọc ra.
        /// </summary>
        public void RestoreNames()
        {
            foreach (var pair in _moved)
            {
                if (pair.Value.Count != 1) continue;
                var old = (BlockTableRecord)_tr.GetObject(pair.Key, OpenMode.ForRead);
                var variant = (BlockTableRecord)_tr.GetObject(pair.Value.Single(), OpenMode.ForRead);
                string name = old.Name;
                if (Names.StripBlockSuffix(name) != name || Names.StripBlockSuffix(variant.Name) == variant.Name) continue;
                if (PropMapping.FoldName(Names.StripBlockSuffix(variant.Name)) != PropMapping.FoldName(name)) continue;
                string? key = _reader.KeyOf(pair.Key);
                if (key == null || HasReferences(old)) continue;
                string? aside = Enumerable.Range(0, BlockContent.VariantCount)
                    .Select(attempt => BlockContent.Suffixed(name, key, attempt))
                    .FirstOrDefault(candidate => Lookup(candidate).IsNull);
                if (aside == null) continue;
                old.UpgradeOpen();
                variant.UpgradeOpen();
                old.Name = aside;
                variant.Name = name;
            }
        }

        /// <summary>Còn khối chèn nào trỏ tới không, kể cả ở layout khác và trong khối khác.</summary>
        private static bool HasReferences(BlockTableRecord record)
        {
            foreach (ObjectId id in record.GetBlockReferenceIds(true, true))
                if (!id.IsErased) return true;
            return false;
        }

        private ExistingBlock? Find(string name, bool uniform)
        {
            ObjectId id = Lookup(name);
            if (id.IsNull) return null;
            var record = (BlockTableRecord)_tr.GetObject(id, OpenMode.ForRead);
            return new ExistingBlock(record.Name, _reader.KeyOf(id), uniform || record.BlockScaling != BlockScaling.Uniform);
        }

        private ObjectId Lookup(string name)
        {
            var table = (BlockTable)_tr.GetObject(_db.BlockTableId, OpenMode.ForRead);
            return table.Has(name) ? table[name] : ObjectId.Null;
        }

        private ObjectId CreateDefinition(string name, AcadBlockReference placement, JObject geom)
        {
            var table = (BlockTable)_tr.GetObject(_db.BlockTableId, OpenMode.ForWrite);
            var record = new BlockTableRecord
            {
                Name = name,
                Origin = new Point3d(placement.Bx, placement.By, placement.Bz),
                Units = UnitsValue.Undefined,
                BlockScaling = BlockScaling.Any,
            };
            ObjectId id = table.Add(record);
            _tr.AddNewlyCreatedDBObject(record, true);
            foreach (var (layer, part) in AcadConverter.BlockPartsOf(geom))
            {
                var partGeom = (JObject)part["geom"]!;
                var props = (JObject)part["props"]!;
                var entity = AcadWriter.Create((string)part["type"]!, partGeom, props, _db, _tr, _requireLayer(layer), _resources);
                record.AppendEntity(entity);
                _tr.AddNewlyCreatedDBObject(entity, true);
                var (linetype, style) = AcadWriter.SubstitutedResources(entity, _tr, partGeom, props);
                if (linetype != null || style != null) OidXData.WriteResourceNames(entity, _tr, linetype, style);
            }
            return id;
        }
    }
}
