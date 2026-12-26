using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CadGit.Core.Net;

/// <summary>Đăng nhập ở một máy chủ: token và tài khoản của nó (`AuthorId` 0 khi chưa biết).</summary>
public sealed class ServerLogin
{
    public string Token { get; }
    public long AuthorId { get; }
    public string AuthorName { get; }

    public ServerLogin(string token, long authorId = 0, string authorName = "")
    {
        Token = token;
        AuthorId = authorId;
        AuthorName = authorName;
    }
}

/// <summary>
/// Token theo địa chỉ máy chủ: token của máy chủ này không bao giờ được
/// trả ra cho máy chủ khác. Chỉ là phần nội dung; nơi gọi mã hóa rồi mới ghi ra đĩa.
///
/// Đọc được cả nội dung kiểu cũ (đúng một token, không ghi máy chủ): token đó nằm ở `Legacy`
/// tới khi nơi gọi gắn nó vào máy chủ đang cấu hình bằng `BindLegacy`.
/// </summary>
public sealed class ServerTokens
{
    private readonly Dictionary<string, ServerLogin> _logins = new Dictionary<string, ServerLogin>();

    /// <summary>Token kiểu cũ chưa gắn máy chủ.</summary>
    public string? Legacy { get; private set; }

    public bool IsEmpty => _logins.Count == 0 && Legacy == null;

    public static ServerTokens Parse(string? content)
    {
        var result = new ServerTokens();
        var text = (content ?? string.Empty).Trim();
        if (text.Length == 0) return result;
        if (text[0] != '{')
        {
            result.Legacy = text;
            return result;
        }
        try
        {
            if (JObject.Parse(text)["servers"] is JObject servers)
            {
                foreach (var pair in servers)
                {
                    var token = (pair.Value as JObject)?.Value<string>("token");
                    if (string.IsNullOrEmpty(token)) continue;
                    result._logins[pair.Key] = new ServerLogin(token!,
                        pair.Value!.Value<long?>("id") ?? 0, pair.Value!.Value<string>("login") ?? string.Empty);
                }
            }
        }
        catch (JsonException)
        {
            return new ServerTokens();
        }
        return result;
    }

    public ServerLogin? Find(string? serverUrl) =>
        _logins.TryGetValue(ServerUrl.Key(serverUrl), out var login) ? login : null;

    /// <summary>Địa chỉ không hợp lệ thì không lưu (trả false).</summary>
    public bool Set(string serverUrl, ServerLogin login)
    {
        var key = ServerUrl.Key(serverUrl);
        if (key.Length == 0) return false;
        _logins[key] = login;
        return true;
    }

    public bool Remove(string serverUrl) => _logins.Remove(ServerUrl.Key(serverUrl));

    /// <summary>
    /// Gắn token kiểu cũ vào máy chủ đang cấu hình. Trả true khi nội dung đổi (cần ghi lại).
    /// Chưa cấu hình máy chủ thì để nguyên; đã có đăng nhập ở đó thì bỏ token cũ.
    /// </summary>
    public bool BindLegacy(string configuredServer, long authorId = 0, string authorName = "")
    {
        if (Legacy == null || ServerUrl.Key(configuredServer).Length == 0) return false;
        if (Find(configuredServer) == null) Set(configuredServer, new ServerLogin(Legacy, authorId, authorName));
        Legacy = null;
        return true;
    }

    /// <summary>Bỏ token kiểu cũ không biết của máy chủ nào.</summary>
    public void DropLegacy() => Legacy = null;

    public string Format()
    {
        if (Legacy != null && _logins.Count == 0) return Legacy;
        var servers = new JObject();
        foreach (var pair in _logins)
        {
            servers[pair.Key] = new JObject
            {
                ["token"] = pair.Value.Token,
                ["id"] = pair.Value.AuthorId,
                ["login"] = pair.Value.AuthorName,
            };
        }
        return new JObject { ["servers"] = servers }.ToString(Formatting.None);
    }
}
