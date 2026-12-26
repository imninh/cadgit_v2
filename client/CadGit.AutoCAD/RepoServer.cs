using CadGit.Core.Net;
using CadGit.Core.Repo;

namespace CadGit.AutoCAD
{
    /// <summary>
    /// Máy chủ, token và tác giả cho lệnh chạy trên một kho. Kho nhớ máy
    /// chủ của nó (`remote.url`); kho cũ chưa ghi thì dùng máy chủ đang cấu hình. Token luôn
    /// lấy theo địa chỉ sẽ gửi tới, không bao giờ lấy của máy chủ khác.
    /// </summary>
    internal static class RepoServer
    {
        internal static string UrlOf(LocalRepo repo) =>
            ServerUrl.OfRepo(repo.Config.Remote?.Url, PluginSettings.Load().ServerUrl, out _);

        internal static string TokenFor(string serverUrl) => CredentialStore.LoadToken(serverUrl) ?? string.Empty;

        /// <summary>
        /// Tác giả commit: tài khoản đã đăng nhập ở máy chủ của kho; không có thì lần đăng nhập
        /// gần nhất (commit được khi mất mạng hay đã đăng xuất). Null khi chưa đăng nhập lần nào.
        /// </summary>
        internal static CommitAuthor? AuthorFor(LocalRepo repo)
        {
            var login = CredentialStore.Find(UrlOf(repo));
            if (login != null && login.AuthorId > 0 && login.AuthorName.Length > 0)
                return new CommitAuthor(login.AuthorId, login.AuthorName);
            var settings = PluginSettings.Load();
            return settings.AuthorId > 0 && !string.IsNullOrEmpty(settings.AuthorName)
                ? new CommitAuthor(settings.AuthorId, settings.AuthorName)
                : null;
        }

        /// <summary>Lệnh sắp tới một máy chủ khác máy chủ đang cấu hình.</summary>
        internal static bool DiffersFromConfigured(string serverUrl, out string configured)
        {
            configured = PluginSettings.Load().ServerUrl;
            return ServerUrl.Key(serverUrl) != ServerUrl.Key(configured);
        }
    }
}
