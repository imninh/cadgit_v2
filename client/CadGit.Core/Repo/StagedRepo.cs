using System;
using System.IO;
using System.Threading;

namespace CadGit.Core.Repo;

/// <summary>
/// Kho `.cadgit` đang dựng dở (clone, init): nằm ở thư mục tạm cạnh đích và chỉ
/// thành `.cadgit` khi `Publish`. Bỏ dở ở bất kỳ bước nào trước `Complete` thì
/// `Dispose` xóa sạch, nên hủy hay rớt mạng không để lại kho dở chặn lần sau.
/// </summary>
public sealed class StagedRepo : IDisposable
{
    private readonly string _target;
    private string? _owned;

    /// <summary>Kho ở vị trí hiện tại: thư mục tạm, hoặc đích sau `Publish`.</summary>
    public LocalRepo Repo { get; private set; }

    private StagedRepo(string target, string staging, LocalRepo repo)
    {
        _target = target;
        _owned = staging;
        Repo = repo;
    }

    /// <summary>Tạo kho tạm cho đích `repoDir` (cùng thư mục cha, để đổi tên là một thao tác).</summary>
    public static StagedRepo Create(string repoDir, RepoConfig config)
    {
        var target = Path.GetFullPath(repoDir);
        var staging = target + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        try
        {
            return new StagedRepo(target, staging, LocalRepo.Init(staging, config));
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    /// <summary>
    /// Đổi tên thư mục tạm thành đích (`repoDir` khi bản vẽ đã được lưu sang tên khác).
    /// `LocalRepo` gắn với đường dẫn nên trả kho mở lại; dùng kho này, không dùng kho cũ.
    /// </summary>
    public LocalRepo Publish(string? repoDir = null)
    {
        if (_owned == null) throw new InvalidOperationException("kho tạm đã được dùng hoặc đã xóa");
        var target = repoDir == null ? _target : Path.GetFullPath(repoDir);
        if (Directory.Exists(target))
            throw TreeErrors.InvalidSnapshot("đã có kho ở " + target);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(_owned, target);
                break;
            }
            catch (Exception ex) when (attempt < 5 && (ex is IOException || ex is UnauthorizedAccessException))
            {
                // Windows: trình diệt virus hay bộ đánh chỉ mục có thể đang mở tệp vừa ghi.
                Thread.Sleep(100);
            }
        }
        _owned = target;
        Repo = LocalRepo.Open(target);
        return Repo;
    }

    /// <summary>Việc dùng kho đã xong trọn vẹn: `Dispose` sau đó giữ kho lại.</summary>
    public void Complete()
    {
        _owned = null;
    }

    public void Dispose()
    {
        if (_owned == null) return;
        TryDelete(_owned);
        _owned = null;
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // Không che lỗi gốc; thư mục `.tmp-*` còn lại không chặn lần clone sau.
        }
    }
}
