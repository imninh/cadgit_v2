using System;
using System.Collections.Generic;
using System.Linq;
using CadGit.Core;
using CadGit.Core.Wt;
using netDxf;
using netDxf.Blocks;
using netDxf.Entities;
using netDxf.Tables;
using netDxf.Units;
using Newtonsoft.Json.Linq;

namespace CadGit.Dxf;

/// <summary>
/// Khối chèn trên đường DXF (spec/format.md §6.1): đọc một INSERT cùng nội dung khối
/// thành một `BlockReference`, và ghi ngược lại mà không sửa định nghĩa nào đang có.
///
/// netDxf nhân sẵn hệ số đổi đơn vị khối sang đơn vị bản vẽ vào `Insert.Scale` lúc nạp và ghi,
/// nên tỉ lệ thật (nhóm 41, 42, 43) là `Insert.Scale` nhân hệ số đó.
/// </summary>
internal sealed class DxfBlocks
{
    private readonly DxfDocument _doc;
    private readonly DxfFacts? _facts;
    private readonly Dictionary<Block, Definition> _definitions = new Dictionary<Block, Definition>();

    /// <summary>Nội dung một định nghĩa. Chỉ giữ giá trị đã chép, không giữ entity netDxf.</summary>
    private sealed class Definition
    {
        /// <summary>Vì sao không ghi được thành object; null khi ghi được.</summary>
        public string? Reason;
        public string Name = string.Empty;
        public Vector3 Base;
        public string? Key;
        public List<(string Type, string Layer, Func<JObject> Geom, Func<JObject> Props)> Parts = new();
    }

    private DxfBlocks(DxfDocument doc, DxfFacts? facts)
    {
        _doc = doc;
        _facts = facts;
    }

    /// <summary>Bản vẽ vừa nạp từ tệp; chỉ đọc lại tệp khi có định nghĩa khối của người dùng.</summary>
    public static DxfBlocks ForFile(DxfDocument doc, string path)
        => new DxfBlocks(doc, doc.Blocks.Any(block => !IsLayout(block)) ? DxfFacts.Read(path) : null);

    /// <summary>Bản vẽ mới tạo trong bộ nhớ.</summary>
    public static DxfBlocks ForNew(DxfDocument doc) => new DxfBlocks(doc, null);

    public bool IsGrid(Insert insert) => _facts != null && _facts.IsGrid(insert.Handle);

    public bool HasZeroScale(Insert insert) => _facts != null && _facts.HasZeroScale(insert.Handle);

    private static bool IsLayout(Block block)
        => block.Name.StartsWith("*Model_Space", StringComparison.OrdinalIgnoreCase)
            || block.Name.StartsWith("*Paper_Space", StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- đọc

    public WtEntity Read(Insert insert, string layerKey, string? oid, Func<JObject> props)
    {
        var definition = DefinitionOf(insert.Block);
        var scale = FileScale(insert);
        string? reason = definition.Reason ?? ReasonOf(insert, scale);
        if (reason != null)
            return new WtEntity(insert.Handle, layerKey, oid, Entities.BlockReference, null, props(), true, reason);

        var position = insert.Position;
        var rotation = insert.Rotation;
        var normal = insert.Normal;
        return new WtEntity(insert.Handle, layerKey, oid, Entities.BlockReference,
            () => GeomOf(definition, position, rotation, scale, normal), props);
    }

    private string? ReasonOf(Insert insert, Vector3 scale)
    {
        if (IsGrid(insert)) return Reason(insert.Block, "chèn theo lưới (MINSERT)");
        if (insert.Attributes.Count > 0) return Reason(insert.Block, "có thuộc tính (ATTRIB)");
        if (_facts != null && _facts.IsAmbiguous(insert.Handle)) return Reason(insert.Block, "không đối chiếu được với tệp DXF");
        try
        {
            if (HasZeroScale(insert) || Numbers.Q9(scale.X) == 0 || Numbers.Q9(scale.Y) == 0 || Numbers.Q9(scale.Z) == 0)
                return Reason(insert.Block, "tỉ lệ bằng 0");
        }
        catch (CoreException ex)
        {
            return Reason(insert.Block, "tỉ lệ quá giới hạn: " + ex.Message);
        }
        return null;
    }

    private static string Reason(Block block, string cause) => "khối \"" + block.Name + "\": " + cause;

    private static JObject GeomOf(Definition definition, Vector3 position, double rotation, Vector3 scale, Vector3 normal)
    {
        var parts = new JArray();
        foreach (var part in definition.Parts)
            parts.Add(new JArray(part.Type, part.Layer, part.Geom(), part.Props()));
        return DxfConvert.WithNormal(new JObject
        {
            ["name"] = definition.Name,
            ["position"] = DxfConvert.Pt(position),
            ["rotation"] = DxfConvert.Rad(rotation),
            ["scale"] = DxfConvert.Pt(scale),
            ["base"] = DxfConvert.Pt(definition.Base),
            ["parts"] = parts,
        }, normal);
    }

    private double UnitFactor(Block block)
        => UnitHelper.ConversionFactor(block.Record.Units, _doc.DrawingVariables.InsUnits);

    private Vector3 FileScale(Insert insert) => insert.Scale * UnitFactor(insert.Block);

    private Definition DefinitionOf(Block block)
    {
        if (_definitions.TryGetValue(block, out var known)) return known;
        var definition = new Definition();
        string? cause = StructureProblem(block) ?? ReadContent(block, definition);
        if (cause != null) definition = new Definition { Reason = Reason(block, cause) };
        _definitions[block] = definition;
        return definition;
    }

    /// <summary>Những thứ làm cả khối không ghi được mà không cần đọc từng phần.</summary>
    private string? StructureProblem(Block block)
    {
        if (block.Name.StartsWith("*", StringComparison.Ordinal)) return "khối vô danh";
        const BlockTypeFlags external = BlockTypeFlags.XRef | BlockTypeFlags.XRefOverlay | BlockTypeFlags.ExternallyDependent;
        if (block.IsXRef || (block.Flags & external) != 0) return "tham chiếu ngoài (xref)";
        var raw = _facts?.Find(block);
        if (raw == null) return "không đối chiếu được với tệp DXF";
        if (raw.Dynamic) return "khối động";
        if (IsAnnotative(block)) return "khối annotative";
        if (block.AttributeDefinitions.Count > 0 || raw.Foreign == "ATTDEF") return "có thuộc tính (ATTDEF)";
        if (raw.Foreign == "INSERT") return "có khối lồng bên trong";
        if (raw.Foreign != null) return "có phần kiểu " + raw.Foreign + " chưa hỗ trợ";
        if (raw.Count == 0) return "định nghĩa rỗng";
        if (raw.Count > Entities.MaxBlockParts)
            return "có " + raw.Count + " phần, quá giới hạn " + Entities.MaxBlockParts;
        if (raw.Count != block.Entities.Count)
            return "chỉ đọc được " + block.Entities.Count + " trên " + raw.Count + " phần";
        return null;
    }

    private static bool IsAnnotative(Block block)
    {
        if (!block.Record.XData.TryGetValue("AcadAnnotative", out var data)) return false;
        // Hai nhóm 1070: phiên bản, rồi cờ bật (1) hay tắt (0).
        var last = data.XDataRecord.LastOrDefault(record => record.Code == XDataCode.Int16);
        return last != null && Convert.ToInt32(last.Value, System.Globalization.CultureInfo.InvariantCulture) != 0;
    }

    private static string? ReadContent(Block block, Definition definition)
    {
        definition.Name = Names.StripBlockSuffix(block.Name);
        definition.Base = block.Origin;
        try
        {
            foreach (var entity in block.Entities)
            {
                var (type, geom) = DxfConvert.ReadSimple(entity);
                if (geom == null) return "có phần kiểu " + type + " chưa hỗ trợ";
                definition.Parts.Add((type, entity.Layer.Name, geom, DxfConvert.PropsOf(entity)));
            }
            // Kiểm cả định nghĩa một lần bằng luật của Core, để lý do mang tên khối.
            var probe = GeomOf(definition, Vector3.Zero, 0.0, new Vector3(1.0, 1.0, 1.0), Vector3.UnitZ);
            EntityConverter.ToBlob(new JObject
            {
                ["type"] = Entities.BlockReference,
                ["geom"] = probe,
                ["props"] = new JObject { ["color"] = "bylayer", ["linetype"] = "bylayer", ["lineweight"] = "bylayer" },
            });
            definition.Key = BlockContent.KeyOf(probe);
            return null;
        }
        catch (CoreException ex)
        {
            return ex.Message;
        }
    }

    // ---------------------------------------------------------------- ghi

    /// <summary>INSERT mới theo `geom`; định nghĩa khối được dùng lại hoặc tạo thêm.</summary>
    public Insert Create(JObject geom)
    {
        var insert = new Insert(Resolve(geom));
        Place(insert, geom);
        return insert;
    }

    /// <summary>
    /// Sửa INSERT theo `geom`. Chỉ đổi phép đặt thì sửa tại chỗ. netDxf không cho đổi `Insert.Block`,
    /// nên khi nội dung hay tên khối đổi thì INSERT được thay bằng cái mới (handle mới), giữ
    /// layer, XData, nhóm và các thuộc tính netDxf đọc được.
    /// </summary>
    public Insert Update(Insert insert, JObject geom)
    {
        var current = DefinitionOf(insert.Block);
        if (current.Key != null && Fold(Names.StripBlockSuffix(insert.Block.Name)) == Fold((string)geom["name"]!)
            && current.Key == BlockContent.KeyOf(geom))
        {
            Place(insert, geom);
            return insert;
        }

        var replacement = new Insert(Resolve(geom))
        {
            Layer = insert.Layer,
            LinetypeScale = insert.LinetypeScale,
            Transparency = insert.Transparency,
            IsVisible = insert.IsVisible,
        };
        Place(replacement, geom);
        foreach (var data in insert.XData.Values)
            replacement.XData.Add((XData)data.Clone());

        // netDxf từ chối xóa entity còn nằm trong nhóm.
        var groups = _doc.Groups.Where(group => group.Entities.Contains(insert)).ToList();
        foreach (var group in groups) group.Entities.Remove(insert);
        if (!_doc.Entities.Remove(insert))
            throw new CoreException(CoreErrorCode.InvalidSnapshot, "không thay được khối chèn có handle: " + insert.Handle);
        _doc.Entities.Add(replacement);
        foreach (var group in groups) group.Entities.Add(replacement);
        return replacement;
    }

    /// <summary>Tên như trong blob: `geom` đọc thẳng từ bản vẽ khác (nhập DXF) còn nguyên chữ hoa.</summary>
    private static string Fold(string name) => Names.LowerAscii(name.Normalize(System.Text.NormalizationForm.FormC));

    private void Place(Insert insert, JObject geom)
    {
        var scale = geom["scale"] == null ? new Vector3(1.0, 1.0, 1.0) : DxfConvert.ToVector3(geom["scale"]!, "scale");
        insert.Normal = DxfConvert.ReadNormal(geom["normal"]);
        insert.Position = DxfConvert.ToVector3(geom["position"]!, "position");
        insert.Scale = scale / UnitFactor(insert.Block);
        insert.Rotation = DxfConvert.Deg(DxfConvert.ToDouble(geom["rotation"]!, "rotation"));
    }

    private Block Resolve(JObject geom)
    {
        var key = BlockContent.KeyOf(geom);
        var choice = BlockContent.Choose(Fold((string)geom["name"]!), key, Find);
        return choice.Reuse ? _doc.Blocks[choice.Name] : Define(choice.Name, key, geom);
    }

    private ExistingBlock? Find(string name)
        => _doc.Blocks.TryGetValue(name, out var block) ? new ExistingBlock(block.Name, DefinitionOf(block).Key) : null;

    private Block Define(string name, string key, JObject geom)
    {
        var block = new Block(name)
        {
            Origin = geom["base"] == null ? Vector3.Zero : DxfConvert.ToVector3(geom["base"]!, "base"),
        };
        block.Record.Units = DrawingUnits.Unitless;
        foreach (var part in (JArray)geom["parts"]!)
        {
            block.Entities.Add(DxfConvert.CreateEntity(_doc, PartLayer((string)part[1]!), (string)part[0]!,
                (JObject)part[2]!, (JObject)part[3]!));
        }
        _doc.Blocks.Add(block);

        // Khóa là của nội dung cần ghi: vài kiểu đọc lại từ DXF ra khác (Polyline2d, xem spec/format.md mục 6).
        var definition = new Definition();
        ReadContent(block, definition);
        definition.Key = key;
        _definitions[block] = definition;
        return block;
    }

    /// <summary>Layer của một phần, theo KEY; chưa có thì tạo với thuộc tính mặc định.</summary>
    private Layer PartLayer(string name)
    {
        if (!_doc.Layers.TryGetValue(name, out var layer)) return _doc.Layers.Add(new Layer(name));
        // netDxf (như AutoCAD) coi `Đ` và `đ` là một tên, cadgit thì không.
        if (Names.LayerKey(layer.Name) != Names.LayerKey(name))
            throw new CoreException(CoreErrorCode.InvalidSnapshot,
                "không tạo được layer \"" + name + "\" cho phần của khối: bản vẽ đã có layer \"" + layer.Name + "\"");
        return layer;
    }
}
