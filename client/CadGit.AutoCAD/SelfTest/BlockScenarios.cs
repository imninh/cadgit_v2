using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Mapping;
using CadGit.AutoCAD.Ui.Overlay;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json.Linq;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>Khối chèn là một object (spec/format.md §6.1) trong AutoCAD thật.</summary>
    internal static class BlockScenarios
    {
        private const string Layer = "SELFTEST";

        /// <summary>Lệch cho phép giữa hai bản vẽ: phép đặt và các phần đều đã làm tròn 1e-6.</summary>
        private const double Tolerance = 1e-5;

        // ================================================================ dựng khối

        internal static ObjectId Define(Database db, Transaction tr, string name, Point3d origin, IEnumerable<Entity> parts,
            Action<BlockTableRecord>? setup = null)
        {
            var record = new BlockTableRecord { Name = name, Origin = origin };
            setup?.Invoke(record);
            ObjectId id = ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite)).Add(record);
            tr.AddNewlyCreatedDBObject(record, true);
            Append(db, tr, record, parts);
            return id;
        }

        private static void Append(Database db, Transaction tr, BlockTableRecord record, IEnumerable<Entity> parts)
        {
            foreach (Entity part in parts)
            {
                if (part.LayerId.IsNull && !(part is DBText) && !(part is MText)) part.SetDatabaseDefaults(db);
                record.AppendEntity(part);
                tr.AddNewlyCreatedDBObject(part, true);
                if (part is DBText text && (text.HorizontalMode != TextHorizontalMode.TextLeft || text.VerticalMode != TextVerticalMode.TextBase))
                    text.AdjustAlignment(db);
            }
        }

        internal static ObjectId BlockId(Database db, Transaction tr, string name) =>
            ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead))[name];

        /// <summary>Sửa định nghĩa khối như người dùng sửa trong Block Editor: nội dung đổi, định nghĩa giữ nguyên.</summary>
        internal static Task<bool> EditDefinitionAsync(Ctx ctx, Document doc, string name, Action<Database, Transaction, BlockTableRecord> edit) =>
            ctx.OnUi(doc, () =>
            {
                var db = doc.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    edit(db, tr, (BlockTableRecord)tr.GetObject(BlockId(db, tr, name), OpenMode.ForWrite));
                    tr.Commit();
                }
                return true;
            });

        internal static Action<Database, Transaction, BlockTableRecord> Adding(Func<Entity> make) =>
            (db, tr, record) => Append(db, tr, record, new[] { make() });

        private static BlockReference Reference(ObjectId block, Point3d position, Scale3d scale, double rotation, Vector3d normal)
        {
            var reference = new BlockReference(Point3d.Origin, block) { Normal = normal };
            reference.Position = position;
            reference.ScaleFactors = scale;
            reference.Rotation = rotation;
            return reference;
        }

        internal static BlockReference At(ObjectId block, double x, double y) =>
            Reference(block, new Point3d(x, y, 0), new Scale3d(1.0), 0.0, Vector3d.ZAxis);

        /// <summary>Khối có đủ mười kiểu, layer riêng, linetype và text style mà bản vẽ khác không có.</summary>
        private static ObjectId DefineFull(Database db, Transaction tr, string name)
        {
            var linetype = new LinetypeTableRecord { Name = "CGT_NET", AsciiDescription = "cgt", PatternLength = 2.0, NumDashes = 2 };
            linetype.SetDashLengthAt(0, 1.0);
            linetype.SetDashLengthAt(1, -1.0);
            ObjectId linetypeId = ((LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForWrite)).Add(linetype);
            tr.AddNewlyCreatedDBObject(linetype, true);
            var style = new TextStyleTableRecord { Name = "CGT_CHU", FileName = "txt.shx" };
            ObjectId styleId = ((TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForWrite)).Add(style);
            tr.AddNewlyCreatedDBObject(style, true);
            ObjectId layerId = Ctx.EnsureLayer(db, tr, "Phụ Cây");

            var parts = SingleDocScenarios.AllTypes(db, tr).ToList();
            foreach (Entity part in parts)
                if (!(part is DBText) && !(part is MText)) part.SetDatabaseDefaults(db);
            parts[0].LinetypeId = linetypeId;
            parts[0].LayerId = layerId;
            parts[1].ColorIndex = 0; // ByBlock
            parts.OfType<DBText>().First().TextStyleId = styleId;
            parts.OfType<MText>().First().TextStyleId = styleId;
            return Define(db, tr, name, new Point3d(5, 5, 1), parts);
        }

        /// <summary>Đặt thẳng, xoay với tỉ lệ không đều, lật, nghiêng, tọa độ lớn, pháp tuyến ngược.</summary>
        private static IEnumerable<Entity> Placements(ObjectId block) => new Entity[]
        {
            At(block, 100, 0),
            Reference(block, new Point3d(200, 0, 0), new Scale3d(2, 0.5, 1), 0.7, Vector3d.ZAxis),
            Reference(block, new Point3d(300, 0, 0), new Scale3d(-1, 1, 1), 0.3, Vector3d.ZAxis),
            Reference(block, new Point3d(400, 0, 0), new Scale3d(1.5), 1.1, new Vector3d(1, 2, 3).GetNormal()),
            Reference(block, new Point3d(585000.1234567, 2325000.7654321, 3), new Scale3d(0.123456789123), 5.2, Vector3d.ZAxis),
            Reference(block, new Point3d(500, 0, 0), new Scale3d(1, 1, 1), 0.4, Vector3d.ZAxis.Negate()),
        };

        // ================================================================ đọc và so

        /// <summary>Các tên trong bảng khối, layer, linetype, text style: xem hay so thì không được đổi.</summary>
        internal static Task<string> RecordsAsync(Ctx ctx, Document doc) =>
            ctx.OnUiRead(doc, () =>
            {
                var db = doc.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    string Names(ObjectId table) => string.Join(",", ((SymbolTable)tr.GetObject(table, OpenMode.ForRead)).Cast<ObjectId>()
                        .Select(id => ((SymbolTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name).OrderBy(n => n, StringComparer.Ordinal));
                    string all = "khối " + Names(db.BlockTableId) + "; layer " + Names(db.LayerTableId)
                        + "; nét " + Names(db.LinetypeTableId) + "; kiểu chữ " + Names(db.TextStyleTableId);
                    tr.Commit();
                    return all;
                }
            });

        /// <summary>Tên các định nghĩa khối của người dùng, theo thứ tự.</summary>
        private static Task<string> BlockNamesAsync(Ctx ctx, Document doc) =>
            ctx.OnUiRead(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    string names = string.Join(", ", ((BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead)).Cast<ObjectId>()
                        .Select(id => ((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name)
                        .Where(n => !n.StartsWith("*", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal));
                    tr.Commit();
                    return names;
                }
            });

        private static Task<string> DefinitionNameAsync(Ctx ctx, Document doc, string handle) =>
            ctx.OnUiRead(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var reference = (BlockReference)tr.GetObject(Ctx.IdOf(doc.Database, handle), OpenMode.ForRead);
                    string name = ((BlockTableRecord)tr.GetObject(reference.BlockTableRecord, OpenMode.ForRead)).Name;
                    tr.Commit();
                    return name;
                }
            });

        /// <summary>oid → ma trận đặt và khung bao của từng khối chèn.</summary>
        private static Task<Dictionary<string, double[]>> PlacedAsync(Ctx ctx, Document doc) =>
            ctx.OnUiRead(doc, () =>
            {
                var result = new Dictionary<string, double[]>(StringComparer.Ordinal);
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                    foreach (ObjectId id in model)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference reference)) continue;
                        string? oid = OidXData.ReadOid(reference, tr);
                        if (oid == null) continue;
                        Extents3d box = reference.GeometricExtents;
                        // Text style thay thế có phông khác nên chỉ so góc dưới trái và ma trận.
                        result[oid] = reference.BlockTransform.ToArray()
                            .Concat(new[] { box.MinPoint.X, box.MinPoint.Y, box.MinPoint.Z }).ToArray();
                    }
                    tr.Commit();
                }
                return result;
            });

        private static void ComparePlaced(string when, Dictionary<string, double[]> x, Dictionary<string, double[]> y, ScenarioResult r, List<string> failures)
        {
            if (x.Count == 0 || x.Count != y.Count) failures.Add(when + ": số khối chèn " + x.Count + " và " + y.Count);
            double matrix = 0, box = 0;
            foreach (var pair in x)
            {
                if (!y.TryGetValue(pair.Key, out double[]? other))
                {
                    failures.Add(when + ": thiếu object " + pair.Key);
                    continue;
                }
                for (int i = 0; i < pair.Value.Length; i++)
                {
                    double diff = Math.Abs(pair.Value[i] - other[i]);
                    if (i < 16) matrix = Math.Max(matrix, diff); else box = Math.Max(box, diff);
                }
            }
            r.Measurements[when + ", lệch ma trận/khung"] = Num(matrix) + " / " + Num(box);
            if (!(matrix <= Tolerance)) failures.Add(when + ": khối chèn lệch chỗ " + Num(matrix));
        }

        private static string Num(double v) => v.ToString("G6", CultureInfo.InvariantCulture);

        private static Dictionary<string, string> Blobs(LocalRepo repo) =>
            repo.LoadSnapshot(repo.Refs.ReadHead().Hash!).Objects.ToDictionary(p => p.Key, p => p.Value.Blob, StringComparer.Ordinal);

        /// <summary>Bản vẽ sạch và mã blob đọc từ bản vẽ bằng HEAD.</summary>
        private static async Task CheckAsync(Ctx ctx, ScenarioResult r, string when, Document doc, LocalRepo repo, List<string> failures)
        {
            StatusResult status = await ctx.StatusAsync(doc, repo).ConfigureAwait(false);
            Dictionary<string, string> now = await ctx.BlobsByOidAsync(doc, repo).ConfigureAwait(false);
            Dictionary<string, string> head = Blobs(repo);
            int same = head.Count(p => now.TryGetValue(p.Key, out string? blob) && blob == p.Value);
            r.Measurements[when] = Ctx.Describe(status) + ", blob giống " + same + "/" + head.Count;
            if (status.Items.Count != 0)
            {
                failures.Add(when + ": status phải sạch, được " + Ctx.Describe(status));
                r.Measurements[when + ", chi tiết"] = await ctx.DirtyDetailsAsync(doc, repo, status).ConfigureAwait(false);
            }
            if (head.Count == 0 || now.Count != head.Count || same != head.Count)
                failures.Add(when + ": mã blob giống HEAD " + same + "/" + head.Count + ", bản vẽ có " + now.Count);
        }

        private static void Finish(List<string> failures)
        {
            if (failures.Count > 0) throw new ScenarioFailure(string.Join(" | ", failures));
        }

        // ================================================================ block-placement

        /// <summary>
        /// Những điều plugin dựa vào ở AutoCAD: `BlockTransform` đúng công thức của spec, góc không phụ thuộc
        /// UCS, khối chỉ nhận tỉ lệ đều, và `GetTransformedCopy` với từng kiểu.
        /// </summary>
        internal static async Task PlacementAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            Document doc = await ctx.OpenAsync("a").ConfigureAwait(false);
            await ctx.OnUi(doc, () => { doc.Database.Insunits = UnitsValue.Meters; return true; }).ConfigureAwait(false);
            await ctx.AddEntitiesAsync(doc, Layer, (db, tr) =>
            {
                ObjectId millimetres = Define(db, tr, "CGT_MM", new Point3d(3, 4, 0), new Entity[] { new Line(Point3d.Origin, new Point3d(10, 0, 0)) },
                    b => b.Units = UnitsValue.Millimeters);
                return Placements(DefineFull(db, tr, "CGT_DAT")).Concat(new Entity[] { At(millimetres, 600, 0) });
            }).ConfigureAwait(false);

            // Góc đo trong OCS: đổi UCS thì object đọc ra phải y nguyên.
            var plain = await ReadAllAsync(ctx, doc).ConfigureAwait(false);
            await ctx.ActivateAsync(doc).ConfigureAwait(false);
            await ctx.SetUcsAsync(doc, Matrix3d.Rotation(Math.PI / 2, Vector3d.ZAxis, Point3d.Origin)
                * Matrix3d.Rotation(0.4, Vector3d.XAxis, Point3d.Origin)).ConfigureAwait(false);
            var tilted = await ReadAllAsync(ctx, doc).ConfigureAwait(false);
            r.Measurements["số khối chèn"] = plain.Count;
            r.Measurements["lệch BlockTransform"] = plain.Max(p => p.Offset).ToString("E2", CultureInfo.InvariantCulture);
            r.Measurements["UnitFactor của khối mm"] = plain.Last().Note;
            if (!plain.Select(p => p.Json).SequenceEqual(tilted.Select(p => p.Json))) failures.Add("đổi UCS làm đổi object đọc ra");
            failures.AddRange(plain.Where(p => p.Error != null).Select(p => p.Error!));

            // Lệnh INSERT gõ dưới UCS xoay 90 độ quanh Z.
            await ctx.SetUcsAsync(doc, Matrix3d.Rotation(Math.PI / 2, Vector3d.ZAxis, Point3d.Origin)).ConfigureAwait(false);
            await ctx.SendCommandAsync(doc, "-INSERT", "_.-INSERT CGT_MM\n700,0\n2\n3\n30\n").ConfigureAwait(false);
            await ctx.SetUcsAsync(doc, Matrix3d.Identity).ConfigureAwait(false);
            var inserted = (await ReadAllAsync(ctx, doc).ConfigureAwait(false)).Last();
            r.Measurements["INSERT dưới UCS xoay"] = inserted.Note;
            if (inserted.Error != null) failures.Add("INSERT dưới UCS xoay: " + inserted.Error);

            // Khối "tỉ lệ đều": đặt tỉ lệ không đều hay tỉ lệ lật thì sao.
            r.Measurements["khối tỉ lệ đều"] = await ctx.OnUi(doc, () => UniformScaling(doc)).ConfigureAwait(false);
            // Bên ghi: khối cùng nội dung nhưng chỉ nhận tỉ lệ đều thì phải tạo biến thể.
            string written = await ctx.OnUi(doc, () => WriteOverUniform(doc, failures)).ConfigureAwait(false);
            r.Measurements["ghi lên khối tỉ lệ đều"] = written;

            string before = await RecordsAsync(ctx, doc).ConfigureAwait(false);
            r.Measurements["GetTransformedCopy"] = await ctx.OnUi(doc, () => TransformedCopies(doc)).ConfigureAwait(false);
            await GhostsAsync(ctx, r, doc, failures).ConfigureAwait(false);
            if (await RecordsAsync(ctx, doc).ConfigureAwait(false) != before) failures.Add("dựng hình tạm làm đổi các bảng của bản vẽ");
            Finish(failures);
        }

        private sealed class Placed
        {
            public string Json = string.Empty;
            public string Note = string.Empty;
            public string? Error;
            public double Offset;
        }

        private static Task<List<Placed>> ReadAllAsync(Ctx ctx, Document doc) =>
            ctx.OnUiRead(doc, () =>
            {
                var result = new List<Placed>();
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                    foreach (ObjectId id in model)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference reference)) continue;
                        ReadEntity read = AcadReader.Read(reference, tr);
                        var origin = ((BlockTableRecord)tr.GetObject(reference.BlockTableRecord, OpenMode.ForRead)).Origin;
                        double[] formula = BlockPlacement.Matrix(new AcadBlockReference
                        {
                            X = reference.Position.X, Y = reference.Position.Y, Z = reference.Position.Z, Rotation = reference.Rotation,
                            Sx = reference.ScaleFactors.X, Sy = reference.ScaleFactors.Y, Sz = reference.ScaleFactors.Z,
                            Bx = origin.X, By = origin.Y, Bz = origin.Z,
                            Nx = reference.Normal.X, Ny = reference.Normal.Y, Nz = reference.Normal.Z,
                        });
                        result.Add(new Placed
                        {
                            Json = read.Geom?.ToString(Newtonsoft.Json.Formatting.None) ?? string.Empty,
                            Error = read.Unsupported ? "khối chèn " + result.Count + ": " + read.UnsupportedReason : null,
                            Offset = reference.BlockTransform.ToArray().Zip(formula, (a, b) => Math.Abs(a - b)).Max(),
                            Note = "tỉ lệ " + reference.ScaleFactors + ", UnitFactor " + Num(reference.UnitFactor) + ", góc " + Num(reference.Rotation)
                                + ", ma trận " + string.Join(";", reference.BlockTransform.ToArray().Take(8).Select(Num)),
                        });
                    }
                    tr.Commit();
                }
                return result;
            });

        private static string UniformScaling(Document doc)
        {
            var db = doc.Database;
            var notes = new List<string>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                ObjectId block = Define(db, tr, "CGT_DEU", Point3d.Origin, new Entity[] { new Line(Point3d.Origin, new Point3d(1, 1, 0)) },
                    b => b.BlockScaling = BlockScaling.Uniform);
                var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                var reference = new BlockReference(new Point3d(800, 0, 0), block);
                model.AppendEntity(reference);
                tr.AddNewlyCreatedDBObject(reference, true);
                foreach (var scale in new[] { new Scale3d(2, 2, 2), new Scale3d(2, -2, 2), new Scale3d(1, 2, 1) })
                {
                    try
                    {
                        reference.ScaleFactors = scale;
                        notes.Add(scale + " → " + reference.ScaleFactors);
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception ex)
                    {
                        notes.Add(scale + " → " + ex.ErrorStatus);
                    }
                }
                reference.Erase();
                tr.Commit();
            }
            return string.Join(", ", notes);
        }

        /// <summary>Ghi hai lần chèn cùng nội dung với khối `CGT_DEU`: tỉ lệ đều dùng lại, không đều thì tạo biến thể.</summary>
        private static string WriteOverUniform(Document doc, List<string> failures)
        {
            JObject Geom(double y, params double[] scale) => new JObject
            {
                ["name"] = "cgt_deu", ["position"] = new JArray(800.0, y, 0.0), ["rotation"] = 0.5, ["scale"] = new JArray(scale[0], scale[1], scale[2]),
                ["parts"] = new JArray
                {
                    new JArray("Line", "0", new JObject { ["start"] = new JArray(0.0, 0.0, 0.0), ["end"] = new JArray(1.0, 1.0, 0.0) }, Props()),
                },
            };
            var tree = new AcadWorkingTree(doc.Database);
            var geoms = new[] { Geom(10, 2, -2, 2), Geom(20, 1, 2, 1), Geom(30, 3, 2, 1) };
            tree.ApplyOperations(geoms.Select(g => WtOperation.Create(Guid.NewGuid().ToString(), Layer, "BlockReference", g, Props())).ToList());
            var names = new List<string>();
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                for (int i = 0; i < geoms.Length; i++)
                {
                    var reference = (BlockReference)tr.GetObject(Ctx.IdOf(doc.Database, tree.WrittenHandles[i]), OpenMode.ForRead);
                    names.Add(((BlockTableRecord)tr.GetObject(reference.BlockTableRecord, OpenMode.ForRead)).Name);
                    if (Hash(AcadReader.Read(reference, tr).Geom) != Hash(geoms[i])) failures.Add("ghi rồi đọc lại khối tỉ lệ đều " + i + " ra khác");
                    reference.UpgradeOpen();
                    reference.Erase();
                }
                tr.Commit();
            }
            if (names[0] != "CGT_DEU" || !names[1].StartsWith("cgt_deu$cg", StringComparison.Ordinal) || names[2] != names[1])
                failures.Add("chọn định nghĩa khối sai: " + string.Join(", ", names));
            return string.Join(", ", names);
        }

        private static JObject Props() => new JObject { ["color"] = "bylayer", ["linetype"] = "bylayer", ["lineweight"] = "bylayer" };

        private static string Hash(JObject? geom) =>
            geom == null ? "(không đọc được)" : EntityConverter.ToBlob(new JObject { ["type"] = "BlockReference", ["geom"] = geom, ["props"] = Props() }).Hash;

        private static JObject TransformedCopies(Document doc)
        {
            var table = new JObject();
            var transforms = new (string Name, Matrix3d Matrix)[]
            {
                ("xoay", Matrix3d.Rotation(0.5, Vector3d.ZAxis, Point3d.Origin)),
                ("đều", Matrix3d.Scaling(2.0, Point3d.Origin)),
                ("lật", Matrix3d.Mirroring(new Line3d(Point3d.Origin, Vector3d.YAxis))),
                ("không đều", new Matrix3d(new double[] { 2, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 })),
            };
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (Entity source in SingleDocScenarios.AllTypes(doc.Database, tr))
                {
                    using (source)
                    {
                        string name = source.GetType().Name;
                        while (table[name] != null) name += "'";
                        table[name] = string.Join(", ", transforms.Select(t =>
                        {
                            try
                            {
                                using (Entity copy = source.GetTransformedCopy(t.Matrix)) return t.Name + " " + copy.GetType().Name;
                            }
                            catch (Autodesk.AutoCAD.Runtime.Exception ex)
                            {
                                return t.Name + " " + ex.ErrorStatus;
                            }
                        }));
                    }
                }
                tr.Commit();
            }
            return table;
        }

        /// <summary>Hình tạm của mỗi khối chèn phải chồng khít lên khối chèn thật.</summary>
        internal static async Task GhostsAsync(Ctx ctx, ScenarioResult r, Document doc, List<string> failures)
        {
            JArray rows = await ctx.OnUiRead(doc, () =>
            {
                var result = new JArray();
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var ghosts = new GhostFactory(doc.Database, tr);
                    var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                    foreach (ObjectId id in model)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference reference)) continue;
                        ReadEntity read = AcadReader.Read(reference, tr);
                        if (read.Unsupported) continue;
                        var shapes = ghosts.CreateAll(new JObject { ["type"] = read.Type, ["geom"] = read.Geom, ["props"] = read.Props });
                        try
                        {
                            int parts = ((JArray)read.Geom!["parts"]!).Count;
                            Extents3d real = reference.GeometryExtentsBestFit();
                            Extents3d? drawn = GhostFactory.Union(shapes);
                            double gap = drawn.HasValue
                                ? Math.Max(real.MinPoint.DistanceTo(drawn.Value.MinPoint), real.MaxPoint.DistanceTo(drawn.Value.MaxPoint))
                                : double.NaN;
                            result.Add("vẽ " + shapes.Count + "/" + parts + " phần, khung lệch " + Num(gap));
                            Scale3d scale = reference.ScaleFactors;
                            bool uniform = Math.Abs(scale.X) == Math.Abs(scale.Y) && Math.Abs(scale.Y) == Math.Abs(scale.Z);
                            if (uniform && (shapes.Count != parts || !(gap <= 1e-3)))
                                failures.Add("hình tạm của khối chèn " + reference.Handle + ": " + result.Last);
                            if (uniform) continue;
                            // Tỉ lệ không đều: vài phần tách thành nhiều mảnh, chữ chỉ gần đúng và khung của AutoCAD
                            // không khít; so thẳng hai đầu của từng nét với phép đặt của khối chèn thật.
                            var ends = shapes.OfType<Curve>().SelectMany(c => new[] { c.StartPoint, c.EndPoint }).ToList();
                            int curves = 0;
                            double off = 0;
                            foreach (ObjectId partId in (BlockTableRecord)tr.GetObject(reference.BlockTableRecord, OpenMode.ForRead))
                            {
                                if (!(tr.GetObject(partId, OpenMode.ForRead) is Curve curve) || curve.Closed) continue;
                                curves++;
                                foreach (Point3d end in new[] { curve.StartPoint, curve.EndPoint })
                                    off = Math.Max(off, ends.Min(e => e.DistanceTo(end.TransformBy(reference.BlockTransform))));
                            }
                            result.Add("  " + curves + " nét, hai đầu lệch " + Num(off));
                            if (shapes.Count < parts || curves == 0 || !(off <= 1e-5))
                                failures.Add("hình tạm của khối chèn tỉ lệ không đều " + reference.Handle + ": " + result.Last);
                            if (shapes.Count == 0) failures.Add("khối chèn " + reference.Handle + " không có hình tạm nào");
                        }
                        finally
                        {
                            foreach (var shape in shapes) shape.Dispose();
                        }
                    }
                    tr.Commit();
                }
                return result;
            }).ConfigureAwait(false);
            r.Measurements["hình tạm"] = rows;
        }

        // ================================================================ block-roundtrip

        /// <summary>Mười kiểu trong một khối: commit, lưu và mở lại, COPY, clone sang bản vẽ trống, mở lại.</summary>
        internal static async Task RoundtripAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            string remote = ctx.RequireRemote();
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            List<string> handles = await ctx.AddEntitiesAsync(a, Layer, (db, tr) => Placements(DefineFull(db, tr, "CGT_Cây"))).ConfigureAwait(false);
            LocalRepo repoA = await ctx.InitAsync(a, new[] { Layer }, remote).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repoA, "selftest: khối").ConfigureAwait(false);
            if (Blobs(repoA).Count != handles.Count) failures.Add("commit phải có " + handles.Count + " object, có " + Blobs(repoA).Count);
            await CheckAsync(ctx, r, "A sau commit", a, repoA, failures).ConfigureAwait(false);
            await ctx.QsaveAsync(a).ConfigureAwait(false);
            a = await ctx.OpenPathAsync(await ctx.CloseDiscardAsync(a).ConfigureAwait(false)).ConfigureAwait(false);
            await CheckAsync(ctx, r, "A mở lại", a, repoA, failures).ConfigureAwait(false);

            // COPY bằng lệnh thật: XData đi theo nên bản sao mang oid cũ, phải thành object mới.
            await ctx.SendCommandAsync(a, "COPY", "_.COPY (handent \"" + handles[0] + "\") \n0,0\n0,-100\n\n").ConfigureAwait(false);
            StatusResult copied = await ctx.StatusAsync(a, repoA).ConfigureAwait(false);
            r.Measurements["sau COPY"] = Ctx.Describe(copied);
            if (copied.Items.Count != 1 || copied.Items[0].Kind != StatusKind.New) failures.Add("COPY phải cho đúng 1 new, được " + Ctx.Describe(copied));
            else await ctx.CommitAllAsync(a, repoA, "selftest: chép khối").ConfigureAwait(false);
            await CheckAsync(ctx, r, "A sau COPY và commit", a, repoA, failures).ConfigureAwait(false);
            if (Blobs(repoA).Count != handles.Count + 1) failures.Add("sau COPY phải có " + (handles.Count + 1) + " object");
            await ctx.PushAsync(repoA, ct).ConfigureAwait(false);

            Document b = await ctx.OpenAsync("b").ConfigureAwait(false);
            LocalRepo repoB = await ctx.CloneAsync(b, remote, ct).ConfigureAwait(false);
            await CheckAsync(ctx, r, "B sau clone", b, repoB, failures).ConfigureAwait(false);
            r.Measurements["khối ở B"] = await BlockNamesAsync(ctx, b).ConfigureAwait(false);
            if ((string)r.Measurements["khối ở B"]! != "cgt_cây") failures.Add("bản clone phải có đúng một định nghĩa khối, có " + r.Measurements["khối ở B"]);
            var placedA = await PlacedAsync(ctx, a).ConfigureAwait(false);
            ComparePlaced("A và B", placedA, await PlacedAsync(ctx, b).ConfigureAwait(false), r, failures);
            await GhostsAsync(ctx, r, b, failures).ConfigureAwait(false);
            b = await ctx.OpenPathAsync(await ctx.CloseDiscardAsync(b).ConfigureAwait(false)).ConfigureAwait(false);
            await CheckAsync(ctx, r, "B mở lại", b, repoB, failures).ConfigureAwait(false);
            Finish(failures);
        }

        // ================================================================ block-unsupported

        /// <summary>
        /// Khối không ghi được thì cả lần chèn là unsupported, có tên khối và nguyên nhân; khối đã theo dõi trở thành
        /// unsupported thì không bị coi là đã xóa; bản vẽ theo dõi từ trước chỉ thấy khối là new.
        /// </summary>
        internal static async Task UnsupportedAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            Document other = await ctx.OpenAsync("b").ConfigureAwait(false);
            string xref = await ctx.CloseDiscardAsync(other).ConfigureAwait(false);
            Document a = await ctx.OpenAsync("a").ConfigureAwait(false);
            string expected = string.Empty;
            await ctx.AddEntitiesAsync(a, "HONG", (db, tr) =>
            {
                var list = new List<Entity>();
                var reasons = new List<string>();
                void Bad(string name, string cause, ObjectId id, Entity? entity = null)
                {
                    list.Add(entity ?? At(id, list.Count * 20, 0));
                    reasons.Add("khối \"" + name + "\": " + cause);
                }
                Line Part() => new Line(Point3d.Origin, new Point3d(1, 1, 0));
                ObjectId simple = Define(db, tr, "CGT_DON", Point3d.Origin, new Entity[] { Part() });
                Bad("CGT_LONG", BlockUnsupported.Nested, Define(db, tr, "CGT_LONG", Point3d.Origin, new Entity[] { Part(), At(simple, 1, 1) }));
                Bad("CGT_ATT", BlockUnsupported.Attributes, Define(db, tr, "CGT_ATT", Point3d.Origin, new Entity[]
                {
                    Part(), new AttributeDefinition(Point3d.Origin, "x", "SO", "Số hiệu", db.Textstyle),
                }));
                Bad("CGT_RONG", BlockUnsupported.Empty, Define(db, tr, "CGT_RONG", Point3d.Origin, new Entity[0]));
                Bad("CGT_HATCH", BlockUnsupported.Part("Hatch", null), Define(db, tr, "CGT_HATCH", Point3d.Origin, new Entity[] { Part(), NewHatch() }));
                Bad("CGT_ANNO", BlockUnsupported.Annotative, Define(db, tr, "CGT_ANNO", Point3d.Origin, new Entity[] { Part() },
                    b => b.Annotative = AnnotativeStates.True));
                Bad("CGT_X$cg0123ABCD", BlockUnsupported.BadName, Define(db, tr, "CGT_X$cg0123ABCD", Point3d.Origin, new Entity[] { Part() }));
                Bad("CGT_DON", BlockUnsupported.MInsert, simple,
                    new MInsertBlock(new Point3d(list.Count * 20, 0, 0), simple, 2, 2, 5.0, 5.0));
                ObjectId anonymous = Define(db, tr, "*U", Point3d.Origin, new Entity[] { Part() });
                Bad(((BlockTableRecord)tr.GetObject(anonymous, OpenMode.ForRead)).Name, BlockUnsupported.Anonymous, anonymous);
                Bad("CGT_XREF", BlockUnsupported.Xref, db.AttachXref(xref, "CGT_XREF"));
                // Tỉ lệ vượt miền số của format: chỉ khối này không ghi được, không được làm hỏng cả lần quét.
                Bad("CGT_DON", "giá trị vượt 2^52, không làm tròn chính xác được", simple,
                    Reference(simple, new Point3d(list.Count * 20, 0, 0), new Scale3d(5e6), 0.0, Vector3d.ZAxis));
                Bad("CGT_NHIEU", "số phần của khối quá giới hạn", Define(db, tr, "CGT_NHIEU", Point3d.Origin,
                    Enumerable.Range(0, Entities.MaxBlockParts + 1).Select(i => (Entity)new Line(Point3d.Origin, new Point3d(1, i, 0)))));
                string? dynamic = ImportDynamic(db, tr, out ObjectId dynamicId);
                if (dynamic != null) Bad(dynamic, BlockUnsupported.Dynamic, dynamicId);
                r.Measurements["khối động mẫu"] = dynamic ?? "(không có tệp mẫu của AutoCAD)";
                expected = string.Join("\n", reasons.OrderBy(x => x, StringComparer.Ordinal));
                return list;
            }).ConfigureAwait(false);
            string got = await ctx.OnUiRead(a, () => string.Join("\n", new AcadWorkingTree(a.Database).ListEntities(new[] { "HONG" })
                .Select(e => e.Unsupported ? e.UnsupportedReason ?? "(không lý do)" : "ĐƯỢC HỖ TRỢ " + e.Handle)
                .OrderBy(x => x, StringComparer.Ordinal))).ConfigureAwait(false);
            r.Measurements["lý do"] = got;
            if (got != expected) failures.Add("lý do unsupported phải là:\n" + expected + "\nđược:\n" + got);

            // Bản vẽ đã theo dõi từ trước: các đường đã có trong kho, khối chèn là new, không có gì khác đổi.
            List<string> lines = await ctx.AddEntitiesAsync(a, Layer, (db, tr) => new Entity[]
            {
                new Line(Point3d.Origin, new Point3d(10, 0, 0)), new Line(new Point3d(0, 5, 0), new Point3d(10, 5, 0)),
            }).ConfigureAwait(false);
            LocalRepo repo = await ctx.InitAsync(a, new[] { Layer }, null).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: trước khi có khối").ConfigureAwait(false);
            Dictionary<string, string> old = Blobs(repo);
            List<string> refs = await ctx.AddEntitiesAsync(a, Layer, (db, tr) =>
            {
                ObjectId id = Define(db, tr, "CGT_CAY", Point3d.Origin, new Entity[] { new Circle(Point3d.Origin, Vector3d.ZAxis, 2.0) });
                return new Entity[] { At(id, 0, 50), At(id, 20, 50) };
            }).ConfigureAwait(false);
            StatusResult status = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["bản vẽ cũ"] = Ctx.Describe(status);
            if (status.Items.Count != 2 || status.Items.Any(i => i.Kind != StatusKind.New || !refs.Contains(i.Handle!)))
                failures.Add("bản vẽ cũ phải có đúng 2 khối chèn new, được " + Ctx.Describe(status));
            await ctx.CommitAllAsync(a, repo, "selftest: thêm khối").ConfigureAwait(false);
            if (old.Any(p => Blobs(repo)[p.Key] != p.Value)) failures.Add("commit khối làm đổi mã băm của object cũ");
            await CheckAsync(ctx, r, "sau commit khối", a, repo, failures).ConfigureAwait(false);

            // Nhánh `phu` dời khối thứ nhất.
            var service = new SyncService(null!, NullSyncUi.Instance);
            Task<string> Switch(string branch) => ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.SwitchAsync(repo, new AcadWorkingTree(a.Database), branch, ct)));
            await ctx.OnUi(a, () => AsyncRunner.AwaitLocal(service.BranchAsync(repo, "phu"))).ConfigureAwait(false);
            await Switch("phu").ConfigureAwait(false);
            await ctx.MoveAsync(a, refs[0], new Vector3d(0, 7, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(a, repo, "selftest: phu dời khối").ConfigureAwait(false);
            await Switch("main").ConfigureAwait(false);
            await CheckAsync(ctx, r, "về main", a, repo, failures).ConfigureAwait(false);

            // Thêm Hatch vào khối đã theo dõi.
            await EditDefinitionAsync(ctx, a, "CGT_CAY", Adding(NewHatch)).ConfigureAwait(false);
            status = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["thêm Hatch"] = Ctx.Describe(status) + "; cảnh báo: " + string.Join(" / ", status.Warnings);
            if (status.Items.Count != 2 || status.Items.Any(i => i.Kind != StatusKind.Unsupported))
                failures.Add("thêm Hatch thì hai khối phải là unsupported, được " + Ctx.Describe(status));
            if (!status.Warnings.Any(w => w.Contains("CGT_CAY") && w.Contains("Hatch"))) failures.Add("cảnh báo không nêu khối CGT_CAY và Hatch");
            string headBefore = repo.Refs.ReadHead().Hash!;
            string refused = "không bị từ chối";
            try
            {
                await Switch("phu").ConfigureAwait(false);
            }
            catch (CoreException ex) when (ex.Code == CoreErrorCode.DirtyConflict)
            {
                refused = ex.Message;
            }
            r.Measurements["chuyển nhánh khi có Hatch"] = refused;
            if (refused == "không bị từ chối" || repo.Refs.ReadHead().Hash != headBefore) failures.Add("chuyển sang nhánh đụng khối unsupported phải bị từ chối");
            await EditDefinitionAsync(ctx, a, "CGT_CAY", (db, tr, record) =>
            {
                foreach (ObjectId id in record)
                    if (tr.GetObject(id, OpenMode.ForRead) is Hatch hatch) { hatch.UpgradeOpen(); hatch.Erase(); }
            }).ConfigureAwait(false);
            await CheckAsync(ctx, r, "bỏ Hatch", a, repo, failures).ConfigureAwait(false);

            // Khối vẫn có Hatch: xóa một lần chèn rồi revert thì object trong kho quay lại.
            await EditDefinitionAsync(ctx, a, "CGT_CAY", Adding(NewHatch)).ConfigureAwait(false);
            await ctx.EraseAsync(a, refs[0]).ConfigureAwait(false);
            status = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            var deleted = status.Items.Where(i => i.Kind == StatusKind.Deleted).Select(i => i.Id).ToList();
            if (deleted.Count != 1) failures.Add("xóa một khối chèn phải có 1 deleted, được " + Ctx.Describe(status));
            await ctx.OnUi(a, () => { RevertCommand.RevertIds(a, repo, deleted); return true; }).ConfigureAwait(false);
            status = await ctx.StatusAsync(a, repo).ConfigureAwait(false);
            r.Measurements["revert"] = Ctx.Describe(status) + "; khối " + await BlockNamesAsync(ctx, a).ConfigureAwait(false);
            if (status.Items.Count != 1 || status.Items[0].Kind != StatusKind.Unsupported) failures.Add("sau revert chỉ còn khối thứ hai unsupported, được " + Ctx.Describe(status));
            Finish(failures);
        }

        private static Entity NewHatch()
        {
            var hatch = new Hatch();
            hatch.SetHatchPattern(HatchPatternType.PreDefined, "SOLID");
            hatch.AppendLoop(HatchLoopTypes.Default,
                new Point2dCollection(new[] { new Point2d(0, 0), new Point2d(1, 0), new Point2d(1, 1), new Point2d(0, 0) }),
                new DoubleCollection(new[] { 0.0, 0.0, 0.0, 0.0 }));
            return hatch;
        }

        /// <summary>Chép một khối động từ tệp mẫu đi kèm AutoCAD; null khi máy không có tệp đó.</summary>
        private static string? ImportDynamic(Database db, Transaction tr, out ObjectId blockId)
        {
            blockId = ObjectId.Null;
            string dir = Path.GetDirectoryName(System.Diagnostics.Process.GetCurrentProcess().MainModule!.FileName)!;
            string sample = Path.Combine(dir, "Sample", "en-us", "Dynamic Blocks", "Civil - Metric.dwg");
            if (!File.Exists(sample)) return null;
            using (var source = new Database(false, true))
            {
                source.ReadDwgFile(sample, FileOpenMode.OpenForReadAndAllShare, true, null);
                string? name = null;
                var ids = new ObjectIdCollection();
                using (var read = source.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in (BlockTable)read.GetObject(source.BlockTableId, OpenMode.ForRead))
                    {
                        var record = (BlockTableRecord)read.GetObject(id, OpenMode.ForRead);
                        if (!record.IsDynamicBlock) continue;
                        name = record.Name;
                        ids.Add(id);
                        break;
                    }
                    read.Commit();
                }
                if (name == null) return null;
                source.WblockCloneObjects(ids, db.BlockTableId, new IdMapping(), DuplicateRecordCloning.Ignore, false);
                blockId = BlockId(db, tr, name);
                return name;
            }
        }

        // ================================================================ block-pull

        /// <summary>
        /// Người khác sửa nội dung khối: pull sửa tại chỗ (giữ handle, giữ tên khối), UNDO trả lại định nghĩa và tên cũ,
        /// khối chèn ở layout giữ định nghĩa cũ.
        /// </summary>
        internal static async Task PullAsync(Ctx ctx, ScenarioResult r, CancellationToken ct)
        {
            var failures = new List<string>();
            var s = await MultiDocScenarios.SetupSharedAsync(ctx, ct, new[]
            {
                MultiDocScenarios.Part(Layer, (db, tr) =>
                {
                    ObjectId id = Define(db, tr, "CGT_COT", new Point3d(1, 1, 0), new Entity[]
                    {
                        new Line(Point3d.Origin, new Point3d(3, 0, 0)), new Circle(Point3d.Origin, Vector3d.ZAxis, 1.0),
                    });
                    return new Entity[] { At(id, 0, 0), Reference(id, new Point3d(20, 0, 0), new Scale3d(2), 0.5, Vector3d.ZAxis) };
                }),
            }).ConfigureAwait(false);
            var handlesB = new List<string>();
            foreach (string handle in s.HandlesA) handlesB.Add(await ctx.SameObjectAsync(s.A, handle, s.B).ConfigureAwait(false));

            async Task<string> StateB()
            {
                var names = new List<string>();
                foreach (string handle in handlesB) names.Add(await DefinitionNameAsync(ctx, s.B, handle).ConfigureAwait(false));
                return "khối " + await BlockNamesAsync(ctx, s.B).ConfigureAwait(false) + "; " + await PartsAsync(ctx, s.B, handlesB[0]).ConfigureAwait(false)
                    + " phần; hai lần chèn " + string.Join(", ", names);
            }
            async Task ChangeAsync(double radius, string message)
            {
                await EditDefinitionAsync(ctx, s.A, "CGT_COT", Adding(() => new Circle(Point3d.Origin, Vector3d.ZAxis, radius))).ConfigureAwait(false);
                await ctx.CommitAllAsync(s.A, s.RepoA, message).ConfigureAwait(false);
                await ctx.PushAsync(s.RepoA, ct).ConfigureAwait(false);
            }

            string before = await StateB().ConfigureAwait(false);
            r.Measurements["B trước pull"] = before;
            await ChangeAsync(2.0, "selftest: A sửa khối").ConfigureAwait(false);
            await ctx.PreviewPullAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);
            await ctx.ActivateAsync(s.B).ConfigureAwait(false);
            await ctx.RunAsCommandAsync(s.B, () => PullCommand.ApplyPullCore(s.B, s.RepoB, ctx.AuthorB, false)).ConfigureAwait(false);
            string after = await StateB().ConfigureAwait(false);
            r.Measurements["B sau pull"] = after;
            // Định nghĩa cũ không còn ai dùng: nội dung mới mang tên `cgt_cot`, nội dung cũ mang đuôi.
            if (!after.EndsWith("; hai lần chèn cgt_cot, cgt_cot", StringComparison.Ordinal) || !after.Contains("cgt_cot$cg"))
                failures.Add("sau pull khối mới phải mang tên cgt_cot, định nghĩa cũ mang đuôi: " + after);
            StatusResult pulled = await ctx.StatusReadAsync(s.B, s.RepoB).ConfigureAwait(false);
            if (pulled.Items.Count != 0) failures.Add("B sau pull phải sạch, được " + Ctx.Describe(pulled));

            // U ngay sau lệnh pull: định nghĩa, tên và chỗ trỏ của hai lần chèn đều như trước.
            await ctx.SendCommandAsync(s.B, "U").ConfigureAwait(false);
            string undone = await StateB().ConfigureAwait(false);
            r.Measurements["B sau U"] = undone;
            if (undone != before) failures.Add("U sau pull phải trả lại '" + before + "', được '" + undone + "'");
            await ctx.OnUi(s.B, () =>
            {
                var tree = new AcadWorkingTree(s.B.Database);
                ReapplyPlanner.Apply(s.RepoB, tree, ReapplyPlanner.Build(s.RepoB, tree, s.RepoB.Refs.ReadHead().Hash!));
                return true;
            }).ConfigureAwait(false);
            await CheckAsync(ctx, r, "B sau Áp lại HEAD", s.B, s.RepoB, failures).ConfigureAwait(false);
            for (int i = 0; i < handlesB.Count; i++)
                if (await ctx.SameObjectAsync(s.A, s.HandlesA[i], s.B).ConfigureAwait(false) != handlesB[i]) failures.Add("pull đổi handle của khối chèn " + i);

            // Một lần chèn ở layout: định nghĩa cũ còn người dùng nên không được đổi nội dung.
            string paper = await ctx.OnUi(s.B, () =>
            {
                var db = s.B.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var used = ((BlockReference)tr.GetObject(Ctx.IdOf(db, handlesB[0]), OpenMode.ForRead)).BlockTableRecord;
                    var space = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockPaperSpaceId(db), OpenMode.ForWrite);
                    var reference = At(used, 5, 5);
                    space.AppendEntity(reference);
                    tr.AddNewlyCreatedDBObject(reference, true);
                    tr.Commit();
                    return reference.Handle.ToString();
                }
            }).ConfigureAwait(false);
            string paperName = await DefinitionNameAsync(ctx, s.B, paper).ConfigureAwait(false);
            int paperParts = await PartsAsync(ctx, s.B, paper).ConfigureAwait(false);
            await ChangeAsync(3.0, "selftest: A sửa khối lần hai").ConfigureAwait(false);
            await ctx.PreviewPullAsync(s.RepoB, ct, ctx.TokenB).ConfigureAwait(false);
            await ctx.ApplyPullAsync(s.B, s.RepoB, ctx.AuthorB).ConfigureAwait(false);
            await CheckAsync(ctx, r, "B sau pull lần hai", s.B, s.RepoB, failures).ConfigureAwait(false);
            r.Measurements["B có khối ở layout"] = await StateB().ConfigureAwait(false) + "; ở layout " + await DefinitionNameAsync(ctx, s.B, paper).ConfigureAwait(false);
            if (await DefinitionNameAsync(ctx, s.B, paper).ConfigureAwait(false) != paperName || await PartsAsync(ctx, s.B, paper).ConfigureAwait(false) != paperParts)
                failures.Add("khối chèn ở layout bị đổi định nghĩa");
            if (await PartsAsync(ctx, s.B, handlesB[0]).ConfigureAwait(false) != paperParts + 1) failures.Add("khối chèn ở model chưa có nội dung mới");
            ComparePlaced("A và B", await PlacedAsync(ctx, s.A).ConfigureAwait(false), await PlacedAsync(ctx, s.B).ConfigureAwait(false), r, failures);

            // B sửa tiếp trên định nghĩa đang mang đuôi `$cg…`: tên trong blob không có đuôi đó.
            await ctx.QsaveAsync(s.B).ConfigureAwait(false);
            await ctx.MoveAsync(s.B, handlesB[1], new Vector3d(1, 0, 0)).ConfigureAwait(false);
            await ctx.CommitAllAsync(s.B, s.RepoB, "selftest: B dời khối", ctx.AuthorB).ConfigureAwait(false);
            string body = s.RepoB.Objects.Get(Blobs(s.RepoB)[(await ctx.ReadOidAsync(s.B, handlesB[1]).ConfigureAwait(false))!]).Body;
            if (!body.Contains("\"name\":\"cgt_cot\"")) failures.Add("blob của B phải ghi tên cgt_cot");
            Finish(failures);
        }

        private static Task<int> PartsAsync(Ctx ctx, Document doc, string handle) =>
            ctx.OnUiRead(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var reference = (BlockReference)tr.GetObject(Ctx.IdOf(doc.Database, handle), OpenMode.ForRead);
                    int count = ((BlockTableRecord)tr.GetObject(reference.BlockTableRecord, OpenMode.ForRead)).Cast<ObjectId>().Count(id => !id.IsErased);
                    tr.Commit();
                    return count;
                }
            });
    }
}
