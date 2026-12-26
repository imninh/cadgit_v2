using System;

namespace CadGit.Core.Net
{
    /// <summary>
    /// Chuẩn hóa URL server dùng chung cho CLI và plugin AutoCAD.
    /// Logic thuần (không phụ thuộc API CAD hay thư viện giao diện) để test được.
    /// </summary>
    public static class ServerUrl
    {
        /// <summary>Chuẩn hóa URL: bắt buộc http/https, bỏ `/` cuối.</summary>
        public static bool TryNormalize(string? input, out string normalized, out string error)
        {
            normalized = string.Empty;
            error = string.Empty;
            var text = (input ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                error = "Địa chỉ máy chủ không được để trống.";
                return false;
            }
            if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                error = "Địa chỉ phải bắt đầu bằng http:// hoặc https://.";
                return false;
            }
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                error = "Địa chỉ máy chủ không hợp lệ.";
                return false;
            }
            normalized = text.TrimEnd('/');
            return true;
        }

        /// <summary>
        /// Khóa so sánh hai địa chỉ: chữ thường ở giao thức và tên máy, bỏ cổng mặc định và `/`
        /// cuối. Không phân giải tên: `localhost` và `127.0.0.1` là hai máy chủ khác nhau.
        /// Rỗng khi địa chỉ không hợp lệ.
        /// </summary>
        public static string Key(string? url)
        {
            if (!TryNormalize(url, out var text, out _)) return string.Empty;
            var uri = new Uri(text);
            return uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped).ToLowerInvariant()
                + uri.AbsolutePath.TrimEnd('/');
        }

        /// <summary>
        /// Máy chủ mà lệnh mạng của một kho phải tới: `url` ghi trong kho; kho cũ chưa ghi thì
        /// máy chủ đang cấu hình. `differs`: kho dùng máy chủ khác máy chủ đang cấu hình.
        /// </summary>
        public static string OfRepo(string? repoUrl, string configured, out bool differs)
        {
            differs = false;
            if (string.IsNullOrWhiteSpace(repoUrl)) return configured;
            differs = Key(repoUrl) != Key(configured);
            return repoUrl!.Trim().TrimEnd('/');
        }

        /// <summary>Đường dẫn kiểm tra sức khỏe (`GET /api/v1/health`).</summary>
        public static string HealthUrl(string normalizedServerUrl) =>
            normalizedServerUrl.TrimEnd('/') + "/api/v1/health";
    }
}
