using System;
using Newtonsoft.Json.Linq;

namespace CadGit.Core.Wt;

/// <summary>
/// Một entity trong working tree (bản vẽ, trừu tượng hóa AutoCAD).
/// Ảnh chụp chỉ đọc: `JsonWorkingTree` đổi bằng `AssignOid`/`ApplyOperations`.
/// </summary>
public sealed class WtEntity
{
    /// <summary>Handle: định danh trong bản vẽ (AutoCAD) hay khóa trong file (JSON).</summary>
    public string Handle { get; }

    /// <summary>KEY của layer chứa (đã gấp chữ).</summary>
    public string LayerKey { get; }

    /// <summary>`oid` trong XData (vắng nghĩa là entity mới).</summary>
    public string? Oid { get; }

    /// <summary>Kiểu entity (`Line`, `Hatch`...).</summary>
    public string Type { get; }

    /// <summary>Hình học dạng working tree (số thực); vắng khi kiểu không hỗ trợ.</summary>
    public JToken? Geom => _buildGeom == null ? _geom : _buildGeom();

    /// <summary>Thuộc tính (màu, linetype, lineweight); có thể vắng.</summary>
    public JObject? Props => _buildProps == null ? _props : _buildProps();

    /// <summary>True khi entity không ghi được thành object của spec/format.md §6.</summary>
    public bool Unsupported { get; }

    /// <summary>Lý do không đọc/chuyển được entity (null khi chỉ là kiểu chưa hỗ trợ).</summary>
    public string? UnsupportedReason { get; }

    public WtEntity(string handle, string layerKey, string? oid, string type, JToken? geom, JObject? props, bool unsupported, string? unsupportedReason = null)
    {
        Handle = handle;
        LayerKey = layerKey;
        Oid = oid;
        Type = type;
        _geom = geom;
        _props = props;
        Unsupported = unsupported;
        UnsupportedReason = unsupportedReason;
    }

    /// <summary>
    /// Entity hỗ trợ được mà `geom`, `props` chỉ dựng khi cần: cây JSON của một
    /// polyline tốn vài KB, giữ cho cả bản vẽ 500.000 object thì hết vài GB. Hai hàm dựng phải
    /// chép sẵn giá trị lúc quét, không giữ tham chiếu tới entity còn sửa được.
    /// </summary>
    public WtEntity(string handle, string layerKey, string? oid, string type, Func<JObject> buildGeom, Func<JObject> buildProps)
    {
        Handle = handle;
        LayerKey = layerKey;
        Oid = oid;
        Type = type;
        _buildGeom = buildGeom;
        _buildProps = buildProps;
    }

    private readonly JToken? _geom;
    private readonly JObject? _props;
    private readonly Func<JObject>? _buildGeom;
    private readonly Func<JObject>? _buildProps;

    private bool _converted;
    private string? _blobBody;
    private string? _blobHash;
    private string? _blobError;

    /// <summary>
    /// Blob của entity, tính một lần rồi nhớ. False khi entity không đưa vào kho
    /// được; `error` là lý do chuyển lỗi, null khi chính entity là `Unsupported`.
    /// </summary>
    internal bool TryGetBlob(out string body, out string hash, out string? error)
    {
        if (!_converted && !Unsupported)
        {
            try
            {
                (_blobBody, _blobHash) = EntityConverter.ToBlob(ToWorkingTreeObject());
            }
            catch (CoreException ex)
            {
                _blobError = ex.Message;
            }
            _converted = true;
        }
        body = _blobBody ?? string.Empty;
        hash = _blobHash ?? string.Empty;
        error = _blobError;
        return _blobHash != null;
    }

    /// <summary>Mã băm blob, null khi entity không đưa vào kho được.</summary>
    public string? BlobHash => TryGetBlob(out _, out var hash, out _) ? hash : null;

    /// <summary>Cùng nội dung, khác `oid` (blob không chứa `oid` nên mã băm đã tính vẫn đúng).</summary>
    internal WtEntity WithOid(string oid)
    {
        var copy = _buildGeom != null && _buildProps != null
            ? new WtEntity(Handle, LayerKey, oid, Type, _buildGeom, _buildProps)
            : new WtEntity(Handle, LayerKey, oid, Type, _geom, _props, Unsupported, UnsupportedReason);
        copy._converted = _converted;
        copy._blobBody = _blobBody;
        copy._blobHash = _blobHash;
        copy._blobError = _blobError;
        return copy;
    }

    /// <summary>Đối tượng working tree cho `EntityConverter.ToBlob` (không gồm handle).</summary>
    public JObject ToWorkingTreeObject()
    {
        return new JObject
        {
            ["type"] = Type,
            ["geom"] = _buildGeom == null ? _geom?.DeepClone() : _buildGeom(),
            ["props"] = _buildProps == null ? _props?.DeepClone() ?? new JObject() : _buildProps(),
        };
    }
}
