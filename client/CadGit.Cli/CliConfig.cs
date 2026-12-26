using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CadGit.Cli;

/// <summary>Cấu hình người dùng (`~/.cadgit/config.json`, ghi đè bằng `CADGIT_HOME`).
/// Token mã hóa DPAPI trên Windows, nơi khác lưu file quyền 600.</summary>
public sealed class CliConfig
{
    private readonly ITokenProtector? _protector;

    /// <summary>Token bản cũ để lại mà chưa mã hóa lại được; không ghi ra tệp.</summary>
    private string? _plainToken;

    public CliConfig() : this(DefaultProtector)
    {
    }

    /// <summary>`protector` null: lưu token nguyên dạng (ngoài Windows, dựa vào quyền 600 của tệp).</summary>
    public CliConfig(ITokenProtector? protector)
    {
        _protector = protector;
    }

    public string? Server { get; set; }
    public string? TokenProtected { get; set; }
    public long AuthorId { get; set; }
    public string AuthorName { get; set; } = string.Empty;

    public static string HomeDir()
    {
        var fromEnv = Environment.GetEnvironmentVariable("CADGIT_HOME");
        if (!string.IsNullOrEmpty(fromEnv)) return fromEnv;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home)) home = Directory.GetCurrentDirectory();
        return Path.Combine(home, ".cadgit");
    }

    public static string ConfigPath() => Path.Combine(HomeDir(), "config.json");

    /// <summary>
    /// Đọc cấu hình. Bản trước P5-27 ghi thêm token dạng thường (khóa `Token`): vẫn dùng được, và tệp
    /// được ghi lại ngay không còn token đó. Ghi lại hỏng thì chỉ cảnh báo ra `warn`.
    /// </summary>
    public static CliConfig Load(TextWriter? warn = null) => Load(DefaultProtector, warn);

    public static CliConfig Load(ITokenProtector? protector, TextWriter? warn)
    {
        var path = ConfigPath();
        if (!File.Exists(path)) return new CliConfig(protector);
        CliConfig config;
        string? plain;
        try
        {
            config = Parse(File.ReadAllText(path), protector, out plain);
        }
        catch (Exception ex) when (ex is IOException || ex is JsonException)
        {
            return new CliConfig(protector);
        }
        if (plain == null) return config;
        try
        {
            config.Token ??= plain;
            config.Save();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is CryptographicException)
        {
            config._plainToken = plain;
            warn?.WriteLine("Cảnh báo: chưa xóa được token dạng thường khỏi " + path + " (" + ex.Message + ").");
        }
        return config;
    }

    /// <summary>Đọc nội dung tệp; `plainToken` là token dạng thường do bản cũ để lại, null khi không có.</summary>
    public static CliConfig Parse(string content, ITokenProtector? protector, out string? plainToken)
    {
        var config = new CliConfig(protector);
        JsonConvert.PopulateObject(content, config);
        plainToken = JObject.Parse(content)["Token"] is JValue { Value: string { Length: > 0 } text } ? text : null;
        return config;
    }

    /// <summary>Nội dung ghi ra tệp. Có bộ mã hóa thì không chứa token dạng thường.</summary>
    public string Serialize() => JsonConvert.SerializeObject(this, Formatting.Indented);

    public void Save()
    {
        var dir = HomeDir();
        Directory.CreateDirectory(dir);
        var path = ConfigPath();
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, Serialize());
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
        }
        finally
        {
            File.Delete(temp);
        }
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
            {
            }
        }
    }

    /// <summary>Token dạng thường, chỉ ở trong bộ nhớ: ghi ra tệp là `TokenProtected`.</summary>
    [JsonIgnore]
    public string? Token
    {
        get
        {
            if (_plainToken != null) return _plainToken;
            if (string.IsNullOrEmpty(TokenProtected)) return null;
            return _protector == null ? TokenProtected : _protector.Unprotect(TokenProtected);
        }
        set
        {
            _plainToken = null;
            TokenProtected = value == null || _protector == null ? value : _protector.Protect(value);
        }
    }

    private static ITokenProtector? DefaultProtector =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? new DpapiProtector() : null;

    private sealed class DpapiProtector : ITokenProtector
    {
#pragma warning disable CA1416 // chỉ tạo trên Windows (DefaultProtector)
        public string Protect(string token) => Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));

        public string? Unprotect(string stored)
        {
            try
            {
                return Encoding.UTF8.GetString(
                    ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is FormatException || ex is CryptographicException)
            {
                return null;
            }
        }
#pragma warning restore CA1416
    }
}

/// <summary>Mã hóa token trước khi ghi ra tệp; tách riêng để test được ngoài Windows.</summary>
public interface ITokenProtector
{
    string Protect(string token);

    /// <summary>Null khi không giải mã được.</summary>
    string? Unprotect(string stored);
}
