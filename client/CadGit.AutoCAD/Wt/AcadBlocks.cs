using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Mapping;
using CadGit.Core;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Wt
{
    /// <summary>
    /// Đọc khối chèn thành object `BlockReference` (spec/format.md §6.1). Nội dung mỗi định nghĩa
    /// đọc một lần rồi nhớ, nên một đối tượng chỉ dùng cho một lần quét, trong một transaction.
    /// </summary>
    internal sealed class AcadBlocks
    {
        /// <summary>Nội dung một định nghĩa; chỉ giữ giá trị, không giữ đối tượng AutoCAD.</summary>
        private sealed class Definition
        {
            /// <summary>Tên trong bản vẽ đã bỏ đuôi `$cg…`, còn nguyên chữ hoa/thường.</summary>
            public string DisplayName = string.Empty;
            public string Name = string.Empty;
            public Point3d Base;
            public JArray Parts = new JArray();

            /// <summary>Khóa nội dung; null khi không ghi được, lúc đó `Cause` có lý do.</summary>
            public string? Key;
            public string? Cause;
        }

        private readonly Transaction _tr;
        private readonly Dictionary<ObjectId, Definition> _definitions = new Dictionary<ObjectId, Definition>();

        public AcadBlocks(Transaction tr)
        {
            _tr = tr;
        }

        /// <summary>
        /// Hàm dựng geom của khối chèn, dùng được sau khi transaction đã đóng. Ném `MappingException`
        /// khi khối chèn không ghi được: không bao giờ trả nội dung thiếu phần.
        /// </summary>
        public Func<JObject> Read(BlockReference reference)
        {
            var definition = DefinitionOf(reference.BlockTableRecord);
            string? cause = CauseOf(reference, out string name) ?? definition.Cause;
            if (cause != null) throw BlockUnsupported.Of(name.Length == 0 ? definition.DisplayName : name, cause);

            Scale3d scale = reference.ScaleFactors;
            var placement = new AcadBlockReference
            {
                Name = definition.Name,
                X = reference.Position.X, Y = reference.Position.Y, Z = reference.Position.Z,
                Rotation = reference.Rotation,
                Sx = scale.X, Sy = scale.Y, Sz = scale.Z,
                Bx = definition.Base.X, By = definition.Base.Y, Bz = definition.Base.Z,
                Nx = reference.Normal.X, Ny = reference.Normal.Y, Nz = reference.Normal.Z,
            };
            bool flat;
            try
            {
                flat = Numbers.Q9(scale.X) == 0 || Numbers.Q9(scale.Y) == 0 || Numbers.Q9(scale.Z) == 0;
            }
            catch (CoreException ex)
            {
                // Tỉ lệ vượt miền số của format: chỉ khối này không ghi được, không làm hỏng cả lần quét.
                throw BlockUnsupported.Of(definition.DisplayName, ex.Message);
            }
            if (flat) throw BlockUnsupported.Of(definition.DisplayName, BlockUnsupported.ZeroScale);
            if (!BlockPlacement.Matches(placement, reference.BlockTransform.ToArray()))
                throw BlockUnsupported.Of(definition.DisplayName, BlockUnsupported.Transform);
            JArray parts = definition.Parts;
            return () => AcadConverter.BlockReferenceToWt(placement, parts);
        }

        /// <summary>Khóa nội dung của một định nghĩa; null khi định nghĩa không ghi được thành object.</summary>
        public string? KeyOf(ObjectId blockId) => DefinitionOf(blockId).Key;

        /// <summary>Nguyên nhân thuộc riêng lần chèn. `name` chỉ có khi tên khác tên của định nghĩa.</summary>
        private string? CauseOf(BlockReference reference, out string name)
        {
            name = string.Empty;
            if (reference.IsDynamicBlock)
            {
                // Khối động đã kéo giãn trỏ tới định nghĩa vô danh; người dùng chỉ biết tên gốc.
                if (!reference.DynamicBlockTableRecord.IsNull)
                    name = ((BlockTableRecord)_tr.GetObject(reference.DynamicBlockTableRecord, OpenMode.ForRead)).Name;
                return BlockUnsupported.Dynamic;
            }
            if (reference is MInsertBlock) return BlockUnsupported.MInsert;
            return reference.AttributeCollection.Count > 0 ? BlockUnsupported.Attributes : null;
        }

        private Definition DefinitionOf(ObjectId blockId)
        {
            if (_definitions.TryGetValue(blockId, out Definition? known) && known != null) return known;
            var record = (BlockTableRecord)_tr.GetObject(blockId, OpenMode.ForRead);
            var definition = new Definition
            {
                DisplayName = Names.StripBlockSuffix(record.Name),
                Base = record.Origin,
            };
            definition.Name = PropMapping.FoldName(definition.DisplayName);
            definition.Cause = CauseOf(record, definition.Name) ?? ReadParts(record, definition.Parts);
            if (definition.Cause == null) Check(definition);
            _definitions[blockId] = definition;
            return definition;
        }

        private static string? CauseOf(BlockTableRecord record, string name)
        {
            if (record.IsFromExternalReference || record.IsFromOverlayReference) return BlockUnsupported.Xref;
            if (record.IsDynamicBlock) return BlockUnsupported.Dynamic;
            if (record.IsAnonymous || record.IsLayout || name.StartsWith("*", StringComparison.Ordinal)) return BlockUnsupported.Anonymous;
            if (record.Annotative == AnnotativeStates.True) return BlockUnsupported.Annotative;
            if (!Names.IsBlockName(name)) return BlockUnsupported.BadName;
            return record.HasAttributeDefinitions ? BlockUnsupported.Attributes : null;
        }

        private string? ReadParts(BlockTableRecord record, JArray parts)
        {
            foreach (ObjectId id in record)
            {
                if (id.IsErased || !(_tr.GetObject(id, OpenMode.ForRead) is Entity entity)) continue;
                if (entity is AttributeDefinition) return BlockUnsupported.Attributes;
                string clrName = entity.GetType().Name;
                if (clrName == nameof(BlockReference) || clrName == nameof(MInsertBlock)) return BlockUnsupported.Nested;
                ReadEntity read;
                try
                {
                    read = AcadReader.Read(entity, _tr, this);
                }
                catch (Autodesk.AutoCAD.Runtime.Exception ex)
                {
                    return BlockUnsupported.Part(EntityTypeNames.ToWtType(clrName), ex.Message);
                }
                if (read.Unsupported) return BlockUnsupported.Part(read.Type, read.UnsupportedReason);
                var (geom, props) = AcadReader.WithOriginalResources(read);
                parts.Add(new JArray(read.Type, read.LayerKey, geom!, props));
            }
            return parts.Count == 0 ? BlockUnsupported.Empty : null;
        }

        /// <summary>
        /// Thử đổi cả khối sang blob một lần cho mỗi định nghĩa: lỗi lộ ra ở đây thì lý do có tên khối
        /// và mọi lần chèn của khối đó gộp thành một dòng cảnh báo.
        /// </summary>
        private static void Check(Definition definition)
        {
            var geom = AcadConverter.BlockReferenceToWt(new AcadBlockReference
            {
                Name = definition.Name,
                Bx = definition.Base.X, By = definition.Base.Y, Bz = definition.Base.Z,
            }, definition.Parts);
            try
            {
                EntityConverter.ToBlob(new JObject { ["type"] = Entities.BlockReference, ["geom"] = geom, ["props"] = new JObject() });
                definition.Key = BlockContent.KeyOf(geom);
            }
            catch (CoreException ex)
            {
                definition.Cause = ex.Message;
            }
        }
    }
}
