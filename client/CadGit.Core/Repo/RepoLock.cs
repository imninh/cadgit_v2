using System;
using System.IO;
using System.Text;
using System.Threading;

namespace CadGit.Core.Repo;

/// <summary>Ghi tệp nguyên tử: ghi file tạm cùng thư mục rồi đổi tên.
/// Mọi tệp trong kho đều ghi bằng cách này (không có tệp nào ghi trực tiếp).</summary>
internal static class AtomicFile
{
    private const int MaxAttempts = 6;
    private const int RetryDelayMs = 20;
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    /// <summary>
    /// Ghi đè (hoặc tạo mới) một tệp: file tạm + đổi tên nguyên tử. `flush` đẩy dữ liệu xuống
    /// đĩa trước khi đổi tên: thiếu bước này, mất điện ngay sau đó có thể để lại tệp đúng tên
    /// mà nội dung rỗng (hệ thống tệp ghi việc đổi tên trước dữ liệu).
    /// </summary>
    public static void WriteAllText(string path, string content, bool flush = true)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var bytes = Utf8.GetBytes(content);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                if (flush) stream.Flush(true);
            }
            Retry(() => MoveOver(temp, path));
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void MoveOver(string temp, string path)
    {
        if (File.Exists(path))
            File.Replace(temp, path, null);
        else
            File.Move(temp, path);
    }

    /// <summary>
    /// Windows: đổi tên đè tệp đang được trình diệt virus hay bộ đánh chỉ mục mở thì thất bại,
    /// lúc là lỗi vào ra, lúc là từ chối truy cập. Thử lại, chờ gấp đôi mỗi lần (tổng 0,6 giây).
    /// </summary>
    internal static void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < MaxAttempts && (ex is IOException || ex is UnauthorizedAccessException))
            {
                Thread.Sleep(RetryDelayMs << (attempt - 1));
            }
        }
    }

    public static string ReadAllText(string path)
    {
        return File.ReadAllText(path);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // File tạm sót lại vô hại (P2-06/CLI có thể dọn sau).
        }
    }
}

/// <summary>
/// Khóa ghi của kho: hai tiến trình (hoặc hai luồng) không ghi cùng lúc.
/// Mutex đặt tên theo mã băm đường dẫn kho nên hai `LocalRepo` trên cùng thư
/// mục dùng chung một khóa. Giữ khóa trong suốt một thao tác ghi (kể cả cặp
/// đọc–ghi như cập nhật ref) để không xen kẽ.
/// </summary>
public sealed class RepoLock : IDisposable
{
    private readonly Mutex _mutex;
    private bool _disposed;

    private RepoLock(Mutex mutex)
    {
        _mutex = mutex;
    }

    /// <summary>Giữ khóa ghi của kho; hết timeout thì ném `sync_mismatch`.</summary>
    public static RepoLock Acquire(string repoDir, TimeSpan timeout)
    {
        var name = MutexName(repoDir);
        var mutex = new Mutex(false, name);
        bool taken = false;
        try
        {
            taken = mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            // Tiến trình giữ khóa chết giữa chừng: khóa đã thuộc về ta.
            taken = true;
        }
        if (!taken)
        {
            mutex.Dispose();
            throw new CoreException(CoreErrorCode.SyncMismatch, "kho đang được ghi bởi tiến trình khác");
        }
        return new RepoLock(mutex);
    }

    /// <summary>
    /// Tên mutex chỉ gồm hex nên hợp lệ trên mọi đường dẫn, kể cả dấu cách và tiếng Việt. Windows
    /// không phân biệt hoa thường trong đường dẫn, nên gấp về chữ hoa trước khi băm. Trên Linux hai
    /// kho chỉ khác hoa thường dùng chung khóa: chỉ phải chờ nhau, không sai.
    /// </summary>
    internal static string MutexName(string repoDir)
    {
        var full = Path.GetFullPath(repoDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        using var sha = System.Security.Cryptography.SHA256.Create();
        var bytes = System.Text.Encoding.UTF8.GetBytes(full);
        var hash = sha.ComputeHash(bytes);
        var sb = new System.Text.StringBuilder("Local\\CadGit_");
        foreach (var b in hash) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Không giữ khóa (đã timeout ở lần acquire lỗi) — bỏ qua.
        }
        _mutex.Dispose();
    }
}
