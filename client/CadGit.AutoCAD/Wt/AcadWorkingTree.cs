using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using CadGit.Core;
using CadGit.Core.Wt;
using CadGit.AutoCAD.Mapping;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.Wt
{
    /// <summary>
    /// `IWorkingTree` trên bản vẽ AutoCAD thật (plan §6.16).
    ///
    /// - Mọi đọc mở `ForRead`; mọi ghi mở `ForWrite` trong transaction do
    ///   chính các hàm này mở (caller giữ `DocumentLock`).
    /// - `ApplyOperations` áp TẤT CẢ trong MỘT transaction rồi commit;
    ///   `WriteSyncCommit` ghi NOD trong transaction riêng ngay sau đó, cùng
    ///   lệnh gọi nên cùng nhóm UNDO (lệch khỏi chữ "cùng transaction" của
    ///   plan §6.9 vì `IWorkingTree` không truyền transaction qua hai cuộc
    ///   gọi — xem báo cáo P5-02).
    /// - Kiểu ngoài 10 kiểu format §6 → `Unsupported=true` (không version).
    /// - COPY trùng `oid`: `FindDuplicateOids` liệt kê để tầng trên xử lý
    ///   theo plan §6.1 (handle khớp index giữ oid, còn lại oid mới).
    /// </summary>
    public sealed class AcadWorkingTree : IWorkingTree, IReadsBackEntities
    {
        private readonly Database _db;

        /// <summary>Kết quả tra linetype và text style, chỉ sống trong một lần `ApplyOperations`.</summary>
        private ResourceCache _resources = new ResourceCache();

        /// <summary>Entity được tạo hoặc sửa trong lần `ApplyOperations` gần nhất.</summary>
        private readonly List<string> _written = new List<string>();

        public AcadWorkingTree(Database db)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public string Units
        {
            get
            {
                using (var tr = _db.TransactionManager.StartTransaction())
                {
                    string units = UnitsMap.ToUnitsString(_db.Insunits);
                    tr.Commit();
                    return units;
                }
            }
        }

        public IReadOnlyDictionary<string, LayerInfo> ListLayers()
        {
            var result = new Dictionary<string, LayerInfo>();
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                var table = (LayerTable)tr.GetObject(_db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId id in table)
                {
                    var record = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    string key = PropMapping.LayerKey(record.Name);
                    result[key] = new LayerInfo(record.Name, ReadLayerProps(record, tr));
                }
                tr.Commit();
            }
            return result;
        }

        public IReadOnlyList<WtEntity> ListEntities(IReadOnlyCollection<string> trackedLayerKeys)
        {
            var tracked = new HashSet<string>(trackedLayerKeys);
            var result = new List<WtEntity>();
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                var modelId = SymbolUtilityServices.GetBlockModelSpaceId(_db);
                var model = (BlockTableRecord)tr.GetObject(modelId, OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    var obj = tr.GetObject(id, OpenMode.ForRead);
                    if (!(obj is Entity entity)) continue;
                    string layerName = AcadReader.LayerNameOf(entity, tr);
                    string layerKey = PropMapping.LayerKey(layerName);
                    if (!tracked.Contains(layerKey)) continue;
                    result.Add(ReadOne(entity, layerKey, tr));
                }
                tr.Commit();
            }
            return result;
        }

        public IReadOnlyList<string> WrittenHandles => _written;

        /// <summary>Đọc lại các entity theo handle; entity đã xóa thì bỏ qua.</summary>
        public IReadOnlyList<WtEntity> ReadEntities(IReadOnlyCollection<string> handles)
        {
            var result = new List<WtEntity>(handles.Count);
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                foreach (string handle in handles)
                {
                    if (!_db.TryGetObjectId(new Handle(Convert.ToInt64(handle, 16)), out ObjectId id) || id.IsErased) continue;
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity entity)) continue;
                    result.Add(ReadOne(entity, PropMapping.LayerKey(AcadReader.LayerNameOf(entity, tr)), tr));
                }
                tr.Commit();
            }
            return result;
        }

        private static WtEntity ReadOne(Entity entity, string layerKey, Transaction tr)
        {
            ReadEntity read;
            try
            {
                read = AcadReader.Read(entity, tr);
            }
            catch (Exception ex) when (ex is Autodesk.AutoCAD.Runtime.Exception || ex is MappingException)
            {
                // Entity lỗi đọc: không làm sập lần quét, nhưng vẫn phải có mặt
                // trong danh sách, nếu không `oid` của nó thành deleted và commit
                // sau xóa object khỏi kho.
                CadGitLog.Warn("unreadable entity " + entity.Handle + ": " + ex.Message);
                return new WtEntity(
                    entity.Handle.ToString(), layerKey, OidXData.ReadOid(entity, tr),
                    EntityTypeNames.ToWtType(entity.GetType().Name), null, null, true, ex.Message);
            }
            var (geom, props) = WithOriginalResources(read);
            return new WtEntity(
                read.Handle, read.LayerKey, read.Oid, read.Type,
                geom, props, read.Unsupported, read.UnsupportedReason);
        }

        /// <summary>
        /// `oid` → handle của entity trên các layer này, chỉ đọc XData (không đọc hình học).
        /// Trùng `oid` (COPY) thì lấy entity đứng trước trong bản vẽ, như `ListEntities`.
        /// </summary>
        public IReadOnlyDictionary<string, string> HandlesByOid(IReadOnlyCollection<string> trackedLayerKeys)
        {
            var tracked = new HashSet<string>(trackedLayerKeys);
            var result = new Dictionary<string, string>();
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                var modelId = SymbolUtilityServices.GetBlockModelSpaceId(_db);
                var model = (BlockTableRecord)tr.GetObject(modelId, OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity entity)) continue;
                    string? oid = OidXData.ReadOid(entity, tr);
                    if (oid == null || result.ContainsKey(oid)) continue;
                    if (tracked.Contains(PropMapping.LayerKey(AcadReader.LayerNameOf(entity, tr))))
                        result[oid] = entity.Handle.ToString();
                }
                tr.Commit();
            }
            return result;
        }

        public void AssignOid(string handle, string oid)
        {
            AssignOids(new[] { new KeyValuePair<string, string>(handle, oid) });
        }

        /// <summary>Gán nhiều `oid` trong cùng một transaction.</summary>
        public void AssignOids(IReadOnlyList<KeyValuePair<string, string>> assignments)
        {
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                foreach (var pair in assignments)
                {
                    var id = _db.GetObjectId(false, new Handle(Convert.ToInt64(pair.Key, 16)), 0);
                    var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    OidXData.WriteOid(entity, tr, pair.Value);
                }
                tr.Commit();
            }
        }

        public void ApplyOperations(IReadOnlyList<WtOperation> ops)
        {
            UiThread.AssertOnUiThread("AcadWorkingTree.ApplyOperations");
            _resources = new ResourceCache();
            _written.Clear();
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                var modelId = SymbolUtilityServices.GetBlockModelSpaceId(_db);
                var model = (BlockTableRecord)tr.GetObject(modelId, OpenMode.ForWrite);
                foreach (var op in ops)
                    ApplyOne(model, tr, op);
                tr.Commit();
            }
        }

        public string? ReadSyncCommit()
        {
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                var read = SyncPointStore.Read(_db, tr);
                tr.Commit();
                return read?.SyncCommit;
            }
        }

        public void WriteSyncCommit(string? commit)
        {
            UiThread.AssertOnUiThread("AcadWorkingTree.WriteSyncCommit");
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                var current = SyncPointStore.Read(_db, tr);
                SyncPointStore.Write(_db, tr,
                    current?.RepoUrl ?? string.Empty, commit, current?.Branch ?? string.Empty);
                tr.Commit();
            }
        }

        /// <summary>
        /// Ghi tên nhánh đang đứng vào điểm đồng bộ của bản vẽ, để gắn lại đúng nhánh khi mất
        /// `.cadgit`.
        /// </summary>
        public void WriteBranch(string branch)
        {
            UiThread.AssertOnUiThread("AcadWorkingTree.WriteBranch");
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                var current = SyncPointStore.Read(_db, tr);
                if (current != null && current.Value.Branch != branch)
                    SyncPointStore.Write(_db, tr, current.Value.RepoUrl, current.Value.SyncCommit, branch);
                tr.Commit();
            }
        }

        /// <summary>Nhóm handle theo `oid` (nhóm &gt;1 là COPY trùng, plan §6.1).</summary>
        public IReadOnlyList<IReadOnlyList<string>> FindDuplicateOids(IReadOnlyCollection<string> trackedLayerKeys)
        {
            var byOid = new Dictionary<string, List<string>>();
            using (var tr = _db.TransactionManager.StartTransaction())
            {
                var modelId = SymbolUtilityServices.GetBlockModelSpaceId(_db);
                var model = (BlockTableRecord)tr.GetObject(modelId, OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    var obj = tr.GetObject(id, OpenMode.ForRead);
                    if (!(obj is Entity entity)) continue;
                    string layerKey = PropMapping.LayerKey(AcadReader.LayerNameOf(entity, tr));
                    if (!trackedLayerKeys.Contains(layerKey)) continue;
                    string? oid = OidXData.ReadOid(entity, tr);
                    if (oid == null) continue;
                    if (!byOid.TryGetValue(oid, out var list))
                    {
                        list = new List<string>();
                        byOid[oid] = list;
                    }
                    list.Add(entity.Handle.ToString());
                }
                tr.Commit();
            }
            var result = new List<IReadOnlyList<string>>();
            foreach (var list in byOid.Values)
            {
                if (list.Count > 1)
                {
                    list.Sort(StringComparer.Ordinal);
                    result.Add(list);
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- nội bộ

        /// <summary>
        /// entity còn dùng tài nguyên thay thế (`Continuous`,
        /// `Standard`) mà XData giữ tên gốc thì đọc ra tên gốc, để blob không đổi
        /// và status không báo sửa giả. Người dùng đổi sang tài nguyên khác thì tên
        /// thực tế thắng.
        /// </summary>
        private static (JObject? Geom, JObject Props) WithOriginalResources(ReadEntity read)
        {
            JObject props = read.Props;
            JObject? geom = read.Geom;
            if (read.OrigLinetype != null && (string?)props["linetype"] == "continuous")
            {
                props = (JObject)props.DeepClone();
                props["linetype"] = read.OrigLinetype;
            }
            if (read.OrigStyle != null && geom != null && (string?)geom["style"] == "standard")
            {
                geom = (JObject)geom.DeepClone();
                geom["style"] = read.OrigStyle;
            }
            return (geom, props);
        }

        /// <summary>
        /// Ghi `oid`, kèm tên linetype/text style gốc khi bản vẽ thiếu tài nguyên
        /// đó và `AcadWriter` đã thay bằng tài nguyên mặc định (plan §6.9).
        /// </summary>
        private static void WriteOidAndResources(Entity entity, Transaction tr, string oid, WtOperation op)
        {
            string? linetype = null;
            string? style = null;
            if (op.Props?["linetype"] is JValue lt && lt.Type == JTokenType.String
                && (string)lt.Value! != "bylayer" && (string)lt.Value! != "byblock")
            {
                var record = (LinetypeTableRecord)tr.GetObject(entity.LinetypeId, OpenMode.ForRead);
                if (PropMapping.FoldName(record.Name) != (string)lt.Value!) linetype = (string)lt.Value!;
            }
            ObjectId styleId = entity is DBText text ? text.TextStyleId : entity is MText mtext ? mtext.TextStyleId : ObjectId.Null;
            if (!styleId.IsNull && op.Geom is JObject geom && geom["style"] is JValue sv && sv.Type == JTokenType.String)
            {
                var record = (TextStyleTableRecord)tr.GetObject(styleId, OpenMode.ForRead);
                if (PropMapping.FoldName(record.Name) != (string)sv.Value!) style = (string)sv.Value!;
            }
            OidXData.WriteOidWithResources(entity, tr, oid, linetype, style);
        }

        private static LayerProps ReadLayerProps(LayerTableRecord record, Transaction tr)
        {
            string color = record.Color.IsByColor
                ? PropMapping.ColorFromRgb(record.Color.Red, record.Color.Green, record.Color.Blue)
                : PropMapping.ColorFromAci(record.Color.ColorIndex);
            string linetype;
            if (record.LinetypeObjectId.IsNull)
            {
                linetype = "continuous";
            }
            else
            {
                var lt = (LinetypeTableRecord)tr.GetObject(record.LinetypeObjectId, OpenMode.ForRead);
                linetype = PropMapping.FoldName(lt.Name);
            }
            // Như entity: đang dùng `Continuous` thay cho linetype bản vẽ thiếu thì đọc ra tên gốc.
            if (linetype == "continuous") linetype = OidXData.ReadLayerLinetype(record) ?? linetype;
            string lineweight = PropMapping.LineweightFromHundredths((int)record.LineWeight);
            return new LayerProps(color, linetype, lineweight,
                string.IsNullOrEmpty(record.Description) ? null : record.Description);
        }

        private void ApplyOne(BlockTableRecord model, Transaction tr, WtOperation op)
        {
            switch (op.Kind)
            {
                case WtOperationKind.CreateLayer:
                    CreateOrUpdateLayer(tr, op.Key!, op.Info!, false);
                    break;
                case WtOperationKind.UpdateLayerProps:
                    CreateOrUpdateLayer(tr, op.Key!, op.Info!, true);
                    break;
                case WtOperationKind.Create:
                    CreateEntity(model, tr, op);
                    break;
                case WtOperationKind.Update:
                    UpdateEntity(model, tr, op);
                    break;
                case WtOperationKind.ChangeLayer:
                    MoveToLayer(tr, op);
                    break;
                case WtOperationKind.Delete:
                    DeleteEntity(tr, op);
                    break;
                default:
                    throw new MappingException("unknown operation kind: " + op.Kind);
            }
        }

        private void CreateOrUpdateLayer(Transaction tr, string key, LayerInfo info, bool updateOnly)
        {
            var table = (LayerTable)tr.GetObject(_db.LayerTableId, OpenMode.ForRead);
            LayerTableRecord record;
            if (table.Has(info.Name))
            {
                var id = table[info.Name];
                record = (LayerTableRecord)tr.GetObject(id, OpenMode.ForWrite);
                // `Has` không phân biệt hoa thường: tên trong kho có thể chỉ khác cách viết.
                if (record.Name != info.Name) record.Name = info.Name;
            }
            else
            {
                if (updateOnly) return;
                table.UpgradeOpen();
                record = new LayerTableRecord { Name = info.Name };
                var id = table.Add(record);
                tr.AddNewlyCreatedDBObject(record, true);
                record = (LayerTableRecord)tr.GetObject(id, OpenMode.ForWrite);
            }
            if (info.Props.Color.StartsWith("aci:", StringComparison.Ordinal))
            {
                int aci = PropMapping.ColorToAci(info.Props.Color) ?? 7;
                record.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(
                    Autodesk.AutoCAD.Colors.ColorMethod.ByAci, (short)aci);
            }
            else
            {
                var (r, g, b) = PropMapping.ColorToRgb(info.Props.Color);
                record.Color = Autodesk.AutoCAD.Colors.Color.FromRgb((byte)r, (byte)g, (byte)b);
            }
            record.LinetypeObjectId = AcadWriter.ResolveLinetype(_db, tr, info.Props.Linetype, _resources);
            var used = (LinetypeTableRecord)tr.GetObject(record.LinetypeObjectId, OpenMode.ForRead);
            OidXData.WriteLayerLinetype(record, tr,
                PropMapping.FoldName(used.Name) == info.Props.Linetype ? null : info.Props.Linetype);
            record.Description = info.Props.Description ?? string.Empty;
            record.LineWeight = (LineWeight)PropMapping.LineweightToHundredths(info.Props.Lineweight);
        }

        private void CreateEntity(BlockTableRecord model, Transaction tr, WtOperation op)
        {
            var layerId = RequireLayer(tr, op.Layer!);
            var entity = AcadWriter.Create(op.Type!, (JObject)op.Geom!, op.Props ?? new JObject(), _db, tr, layerId, _resources);
            var id = model.AppendEntity(entity);
            tr.AddNewlyCreatedDBObject(entity, true);
            _written.Add(entity.Handle.ToString());
            if (!string.IsNullOrEmpty(op.Oid))
            {
                var created = (Entity)tr.GetObject(id, OpenMode.ForRead);
                WriteOidAndResources(created, tr, op.Oid!, op);
            }
        }

        private void UpdateEntity(BlockTableRecord model, Transaction tr, WtOperation op)
        {
            var id = _db.GetObjectId(false, new Handle(Convert.ToInt64(op.Handle!, 16)), 0);
            var entity = (Entity)OidXData.OpenForWrite(tr, id);
            bool sameType = AcadWriter.UpdateInPlace(entity, op.Type!, (JObject)op.Geom!, op.Props ?? new JObject(), _db, tr, _resources);
            if (!sameType)
            {
                var layerId = RequireLayer(tr, op.Layer!);
                entity.Erase();
                var created = AcadWriter.Create(op.Type!, (JObject)op.Geom!, op.Props ?? new JObject(), _db, tr, layerId, _resources);
                var newId = model.AppendEntity(created);
                tr.AddNewlyCreatedDBObject(created, true);
                _written.Add(created.Handle.ToString());
                if (!string.IsNullOrEmpty(op.Oid))
                {
                    var obj = (Entity)tr.GetObject(newId, OpenMode.ForRead);
                    WriteOidAndResources(obj, tr, op.Oid!, op);
                }
            }
            else
            {
                // Một thao tác Update mang cả layer đích (object vừa sửa vừa đổi layer).
                entity.LayerId = RequireLayer(tr, op.Layer!);
                if (!string.IsNullOrEmpty(op.Oid))
                    WriteOidAndResources(entity, tr, op.Oid!, op);
            }
        }

        private void MoveToLayer(Transaction tr, WtOperation op)
        {
            var id = _db.GetObjectId(false, new Handle(Convert.ToInt64(op.Handle!, 16)), 0);
            var entity = (Entity)OidXData.OpenForWrite(tr, id);
            entity.LayerId = RequireLayer(tr, op.Layer!);
            if (!string.IsNullOrEmpty(op.Oid))
            {
                // Đổi layer không đụng linetype/style: giữ tên gốc đã lưu (nếu có).
                var (linetype, style) = OidXData.ReadResourceNames(entity, tr);
                OidXData.WriteOidWithResources(entity, tr, op.Oid!, linetype, style);
            }
        }

        private void DeleteEntity(Transaction tr, WtOperation op)
        {
            ObjectId id;
            if (!string.IsNullOrEmpty(op.Handle))
            {
                id = _db.GetObjectId(false, new Handle(Convert.ToInt64(op.Handle!, 16)), 0);
            }
            else
            {
                // Xóa theo oid (dự phòng khi mất handle).
                id = ObjectId.Null;
                var modelId = SymbolUtilityServices.GetBlockModelSpaceId(_db);
                var model = (BlockTableRecord)tr.GetObject(modelId, OpenMode.ForRead);
                foreach (ObjectId candidate in model)
                {
                    var obj = tr.GetObject(candidate, OpenMode.ForRead);
                    if (obj is Entity entity && OidXData.ReadOid(entity, tr) == op.Oid)
                    {
                        id = candidate;
                        break;
                    }
                }
                if (id.IsNull) return;
            }
            var target = (Entity)OidXData.OpenForWrite(tr, id);
            target.Erase();
        }

        private ObjectId RequireLayer(Transaction tr, string layerName)
        {
            var table = (LayerTable)tr.GetObject(_db.LayerTableId, OpenMode.ForRead);
            if (table.Has(layerName)) return table[layerName];
            table.UpgradeOpen();
            var record = new LayerTableRecord { Name = layerName };
            var id = table.Add(record);
            tr.AddNewlyCreatedDBObject(record, true);
            return id;
        }
    }
}
