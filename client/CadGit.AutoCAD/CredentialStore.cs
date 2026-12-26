using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using CadGit.Core.Net;

namespace CadGit.AutoCAD
{
    /// <summary>
    /// Kho token (`%APPDATA%\cadgit\credentials.dat`): mã hóa DPAPI phạm vi
    /// `CurrentUser` (chỉ tài khoản Windows này đọc được).
    ///
    /// Mỗi máy chủ một token (nội dung ở `ServerTokens`): đổi máy chủ không gửi token
    /// của máy chủ cũ sang máy chủ mới.
    ///
    /// Tệp KHÔNG BAO GIỜ chứa token dạng thô (test quét byte). Trên .NET
    /// Framework, `ProtectedData` nằm sẵn trong System.Security.dll.
    /// </summary>
    public sealed class CredentialStore
    {
        public static string FilePath() => Path.Combine(PluginSettings.AppDataDirectory(), "credentials.dat");

        /// <summary>Lưu đăng nhập của một máy chủ; máy chủ khác giữ nguyên. Chỉ gọi sau khi máy chủ đã xác nhận token.</summary>
        public static void SaveToken(string serverUrl, string token, long authorId, string authorName)
        {
            if (string.IsNullOrEmpty(token)) throw new ArgumentException("empty token", nameof(token));
            var tokens = Read();
            if (!tokens.Set(serverUrl, new ServerLogin(token, authorId, authorName)))
                throw new ArgumentException("địa chỉ máy chủ không hợp lệ", nameof(serverUrl));
            Write(tokens);
        }

        /// <summary>Token của đúng máy chủ này; null khi chưa đăng nhập ở đó.</summary>
        public static string? LoadToken(string serverUrl) => Find(serverUrl)?.Token;

        public static ServerLogin? Find(string serverUrl) => Read().Find(serverUrl);

        /// <summary>
        /// Xóa token bị máy chủ từ chối. Chỉ xóa khi token đang lưu cho máy chủ đó chính là nó
        /// (đăng nhập hỏng không được làm mất token tốt đã có). Trả true khi đã xóa.
        /// </summary>
        public static bool Forget(string serverUrl, string token)
        {
            var tokens = Read();
            if (tokens.Find(serverUrl)?.Token != token) return false;
            tokens.Remove(serverUrl);
            if (tokens.IsEmpty) Clear();
            else Write(tokens);
            return true;
        }

        /// <summary>
        /// Gọi trước khi đổi máy chủ trong cài đặt: token kiểu cũ gắn vào máy chủ đang cấu hình;
        /// không biết là của máy chủ nào thì bỏ, để không gửi nhầm sang máy chủ mới.
        /// </summary>
        public static void BeforeServerChange()
        {
            var tokens = Read();
            if (tokens.Legacy == null) return;
            tokens.DropLegacy();
            if (tokens.IsEmpty) Clear();
            else Write(tokens);
        }

        /// <summary>Đọc kho; tệp kiểu cũ (một token) được gắn vào máy chủ đang cấu hình và ghi lại ngay.</summary>
        private static ServerTokens Read()
        {
            var tokens = ServerTokens.Parse(ReadPayload());
            if (tokens.Legacy == null) return tokens;
            var settings = PluginSettings.Load();
            if (tokens.BindLegacy(settings.ServerUrl, settings.AuthorId, settings.AuthorName)) Write(tokens);
            return tokens;
        }

        private static void Write(ServerTokens tokens)
        {
            var dir = PluginSettings.AppDataDirectory();
            Directory.CreateDirectory(dir);
            var raw = Encoding.UTF8.GetBytes(tokens.Format());
            var blob = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
            Array.Clear(raw, 0, raw.Length);
            var path = FilePath();
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temp, Encoding.ASCII.GetBytes(Convert.ToBase64String(blob)));
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
        }

        private static string? ReadPayload()
        {
            var path = FilePath();
            if (!File.Exists(path)) return null;
            try
            {
                var text = File.ReadAllText(path).Trim();
                var blob = Convert.FromBase64String(text);
                var raw = ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser);
                var payload = Encoding.UTF8.GetString(raw);
                Array.Clear(raw, 0, raw.Length);
                return payload;
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is CryptographicException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Đăng xuất khỏi mọi máy chủ.</summary>
        public static void Clear()
        {
            var path = FilePath();
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }
    }
}
