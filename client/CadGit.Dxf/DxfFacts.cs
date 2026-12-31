using System;
using System.Collections.Generic;
using System.IO;
using netDxf.Blocks;

namespace CadGit.Dxf;

/// <summary>Bản ghi thô của một định nghĩa khối trong section `BLOCKS`.</summary>
internal sealed class DxfRawBlock
{
    /// <summary>Số entity trong khối, không kể bản ghi phụ (`VERTEX`, `ATTRIB`, `SEQEND`).</summary>
    public int Count;

    /// <summary>Loại DXF đầu tiên không làm được một phần của `BlockReference`; null khi không có.</summary>
    public string? Foreign;

    /// <summary>True khi định nghĩa mang dữ liệu khối động (`ACAD_ENHANCEDBLOCK`).</summary>
    public bool Dynamic;
}

/// <summary>
/// Những gì có trong tệp DXF mà netDxf bỏ qua khi nạp: số hàng, cột của MINSERT, tỉ lệ 0
/// (nạp thành 1), entity lạ trong định nghĩa khối, dữ liệu khối động. Không biết chúng thì một
/// khối sẽ bị ghi thiếu nội dung mà không ai hay (spec/format.md §6.1).
/// </summary>
internal sealed class DxfFacts
{
    private static readonly HashSet<string> PartTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "LINE", "POINT", "CIRCLE", "ARC", "ELLIPSE", "LWPOLYLINE", "POLYLINE", "TEXT", "MTEXT",
    };

    private static readonly HashSet<string> SubRecords = new HashSet<string>(StringComparer.Ordinal)
    {
        "VERTEX", "ATTRIB", "SEQEND",
    };

    private readonly HashSet<string> _gridInserts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _zeroScaleInserts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DxfRawBlock> _byRecord = new Dictionary<string, DxfRawBlock>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DxfRawBlock> _byName = new Dictionary<string, DxfRawBlock>(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _insertHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private bool _lossWithoutHandle;

    public bool IsGrid(string handle) => _gridInserts.Contains(handle);

    public bool HasZeroScale(string handle) => _zeroScaleInserts.Contains(handle);

    /// <summary>
    /// True khi tệp có MINSERT hay tỉ lệ 0 ở một INSERT không ghi handle, và `handle` là cái netDxf
    /// tự cấp: không biết được lần chèn này có phải chính nó không.
    /// </summary>
    public bool IsAmbiguous(string handle) => _lossWithoutHandle && !_insertHandles.Contains(handle);

    /// <summary>Bản ghi thô của khối; null khi tệp không có (khối thêm vào sau khi mở).</summary>
    public DxfRawBlock? Find(Block block)
        => _byRecord.TryGetValue(block.Record.Handle, out var raw) || _byName.TryGetValue(block.Name, out raw) ? raw : null;

    public static DxfFacts Read(string path)
    {
        using var reader = new StreamReader(path);
        return Read(reader);
    }

    public static DxfFacts Read(TextReader reader)
    {
        var facts = new DxfFacts();
        var dynamicRecords = new List<string>();
        var dictionaryOwner = string.Empty;
        DxfRawBlock? block = null;
        string? handle = null;
        string? subclass = null;
        bool grid = false, zeroScale = false;

        void EndRecord()
        {
            if (handle != null)
            {
                facts._insertHandles.Add(handle);
                if (grid) facts._gridInserts.Add(handle);
                if (zeroScale) facts._zeroScaleInserts.Add(handle);
            }
            else if (grid || zeroScale) facts._lossWithoutHandle = true;
            handle = null;
            grid = zeroScale = false;
        }

        foreach (var (section, record, code, value) in DxfSections.Records(reader))
        {
            if (code == "0")
            {
                EndRecord();
                subclass = null;
                dictionaryOwner = string.Empty;
                if (section != "BLOCKS") continue;
                if (value == "BLOCK") block = new DxfRawBlock();
                else if (value == "ENDBLK") block = null;
                else if (block != null && !SubRecords.Contains(value))
                {
                    block.Count++;
                    if (block.Foreign == null && !PartTypes.Contains(value)) block.Foreign = value;
                }
                continue;
            }
            if (code == "100") subclass = value;
            switch (record)
            {
                case "INSERT":
                    if (code == "5") handle = value;
                    else if (DxfSections.IsGridCode(code, value)) grid = true;
                    else if (DxfSections.IsZeroScaleCode(code, value)) zeroScale = true;
                    break;
                case "BLOCK" when block != null:
                    // Nhóm 330 trước `AcDbEntity` là handle của BLOCK_RECORD, nhóm 2 là tên.
                    if (code == "330" && subclass == null) facts._byRecord[value] = block;
                    else if (code == "2") facts._byName[value] = block;
                    break;
                case "DICTIONARY":
                    if (code == "330" && subclass == null) dictionaryOwner = value;
                    else if (code == "3" && value == "ACAD_ENHANCEDBLOCK") dynamicRecords.Add(dictionaryOwner);
                    break;
            }
        }
        EndRecord();
        foreach (var record in dynamicRecords)
        {
            if (facts._byRecord.TryGetValue(record, out var raw)) raw.Dynamic = true;
        }
        return facts;
    }
}
