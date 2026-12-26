using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace CadGit.Core.Repo;

/// <summary>Kết quả đọc HEAD: trỏ nhánh hay tách rời (detached).</summary>
public sealed class HeadState
{
    /// <summary>Null khi nhánh chưa có commit nào (unborn).</summary>
    public string? Hash { get; }

    /// <summary>Tên nhánh khi HEAD trỏ nhánh, null khi detached.</summary>
    public string? Branch { get; }

    public HeadState(string? hash, string? branch)
    {
        Hash = hash;
        Branch = branch;
    }
}

/// <summary>
/// Ref của kho (spec/protocol.md §1, plan §6.3): HEAD, `refs/heads/*`,
/// `refs/remotes/origin/*` và reflog `logs/HEAD`.
///
/// HEAD là `ref: refs/heads/main` hoặc hash trần (detached).
/// </summary>
public sealed class RefStore
{
    private static readonly Regex BranchPattern =
        new Regex("^[A-Za-z0-9][A-Za-z0-9._/-]{0,98}[A-Za-z0-9_]\\z", RegexOptions.Compiled);

    private static readonly Regex SingleCharPattern =
        new Regex("^[A-Za-z0-9]\\z", RegexOptions.Compiled);

    private readonly string _repoDir;
    private readonly string _logsDir;

    public RefStore(string repoDir)
    {
        _repoDir = repoDir;
        _logsDir = Path.Combine(repoDir, "logs");
    }

    /// <summary>Tên nhánh hợp lệ (spec/protocol.md §1).</summary>
    public static bool IsValidBranchName(string name)
    {
        if (SingleCharPattern.IsMatch(name)) return true;
        if (!BranchPattern.IsMatch(name)) return false;
        if (name.Contains("//")) return false;
        if (name.Contains("..")) return false;
        foreach (var part in name.Split('/'))
        {
            if (part.EndsWith(".lock", StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private string HeadPath => Path.Combine(_repoDir, "HEAD");
    private string HeadsDir => Path.Combine(_repoDir, "refs", "heads");
    private string RemotesDir => Path.Combine(_repoDir, "refs", "remotes", "origin");
    private string BranchPath(string name) => Path.Combine(HeadsDir, name.Replace('/', Path.DirectorySeparatorChar));
    private string RemotePath(string name) => Path.Combine(RemotesDir, name.Replace('/', Path.DirectorySeparatorChar));

    private static string ReadHashFile(string path)
    {
        var content = AtomicFile.ReadAllText(path).Trim();
        if (!Names.HashPattern.IsMatch(content))
            throw TreeErrors.BadSchema("ref không trỏ tới commit hợp lệ: " + path);
        return content;
    }

    /// <summary>Đọc HEAD: hash đang trỏ tới (null khi nhánh chưa có commit) + tên nhánh.</summary>
    public HeadState ReadHead()
    {
        if (!File.Exists(HeadPath))
            throw TreeErrors.InvalidSnapshot("thieu HEAD");
        var content = AtomicFile.ReadAllText(HeadPath).Trim();
        if (content.StartsWith("ref: "))
        {
            var target = content.Substring("ref: ".Length).Trim();
            if (!target.StartsWith("refs/heads/"))
                throw TreeErrors.BadSchema("HEAD tro toi ref la: " + target);
            var branch = target.Substring("refs/heads/".Length);
            if (!IsValidBranchName(branch))
                throw TreeErrors.BadSchema("tên nhánh trong HEAD không hợp lệ: " + branch);
            var path = BranchPath(branch);
            if (!File.Exists(path)) return new HeadState(null, branch);
            return new HeadState(ReadHashFile(path), branch);
        }
        if (!Names.HashPattern.IsMatch(content))
            throw TreeErrors.BadSchema("HEAD không hợp lệ");
        return new HeadState(content, null);
    }

    /// <summary>HEAD trỏ sang nhánh (ghi reflog). Từ chối tên nhánh không hợp lệ.</summary>
    public void SetHeadToBranch(string branch, string note)
    {
        RequireValidBranch(branch);
        var before = ReadHead().Hash ?? Reflog.ZeroHash;
        AtomicFile.WriteAllText(HeadPath, "ref: refs/heads/" + branch + "\n");
        var after = ReadHead().Hash ?? Reflog.ZeroHash;
        Reflog.Append(Path.Combine(_logsDir, "HEAD"), before, after, note);
    }

    /// <summary>HEAD tách rời tại một commit (ghi reflog).</summary>
    public void SetHeadDetached(string hash, string note)
    {
        RequireHash(hash);
        var before = ReadHead().Hash ?? Reflog.ZeroHash;
        AtomicFile.WriteAllText(HeadPath, hash + "\n");
        Reflog.Append(Path.Combine(_logsDir, "HEAD"), before, hash, note);
    }

    /// <summary>Đọc một nhánh (null khi chưa có).</summary>
    public string? ReadBranch(string name)
    {
        RequireValidBranch(name);
        return ReadExact(HeadsDir, name);
    }

    /// <summary>Ghi một nhánh (ghi reflog khi là nhánh đang checkout).</summary>
    public void WriteBranch(string name, string hash, string note)
    {
        RequireValidBranch(name);
        RequireHash(hash);
        var path = BranchPath(name);
        var head = ReadHead();
        // Kho cũ trên Windows có thể có HEAD `Main` trỏ vào tệp `main`: vẫn commit được như trước.
        if (head.Branch != name || !File.Exists(path)) PrepareWrite(HeadsDir, name);
        var before = File.Exists(path) ? ReadHashFile(path) : Reflog.ZeroHash;
        AtomicFile.WriteAllText(path, hash + "\n");
        if (head.Branch == name)
            Reflog.Append(Path.Combine(_logsDir, "HEAD"), before, hash, note);
    }

    /// <summary>Xóa một nhánh; không xóa được nhánh đang checkout.</summary>
    public void DeleteBranch(string name)
    {
        RequireValidBranch(name);
        var head = ReadHead();
        if (head.Branch == name)
            throw TreeErrors.InvalidSnapshot("không xóa được nhánh đang checkout: " + name);
        var path = BranchPath(name);
        if (!ExistsExact(HeadsDir, name))
            throw TreeErrors.InvalidSnapshot("nhánh không tồn tại: " + name,
                new Dictionary<string, object?> { ["branch"] = name });
        File.Delete(path);
    }

    /// <summary>Liệt kê các nhánh (sắp theo byte).</summary>
    public List<string> ListBranches()
    {
        return ListUnder(HeadsDir);
    }

    /// <summary>Đọc ref remote `refs/remotes/origin/*` (null khi chưa có).</summary>
    public string? ReadRemote(string name)
    {
        RequireValidBranch(name);
        return ReadExact(RemotesDir, name);
    }

    /// <summary>Ghi ref remote (cập nhật khi fetch/pull).</summary>
    public void WriteRemote(string name, string hash)
    {
        RequireValidBranch(name);
        RequireHash(hash);
        PrepareWrite(RemotesDir, name);
        AtomicFile.WriteAllText(RemotePath(name), hash + "\n");
    }

    /// <summary>Quên một nhánh remote (không còn trên máy chủ); chưa có thì thôi.</summary>
    public void DeleteRemote(string name)
    {
        RequireValidBranch(name);
        if (ExistsExact(RemotesDir, name)) File.Delete(RemotePath(name));
    }

    /// <summary>Liệt kê các nhánh remote đã fetch (sắp theo byte).</summary>
    public List<string> ListRemotes()
    {
        return ListUnder(RemotesDir);
    }

    /// <summary>
    /// Hai tên nhánh khác nhau mà không lưu được cùng lúc: mỗi nhánh là một tệp, nên trên Windows
    /// hai tên chỉ khác hoa thường (ở bất kỳ đoạn nào) là một, và `dev` không vừa là tệp vừa là
    /// thư mục của `dev/x`. Kiểm giống nhau trên mọi hệ điều hành.
    /// </summary>
    public static bool Clashes(string a, string b)
    {
        if (a == b) return false;
        var left = a.Split('/');
        var right = b.Split('/');
        for (int i = 0; i < left.Length && i < right.Length; i++)
        {
            if (left[i] == right[i]) continue;
            return string.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    /// <summary>Ném lỗi nêu cả hai tên khi nhánh cục bộ `name` không lưu được cạnh các nhánh đang có.</summary>
    public void RequireStorableBranch(string name)
    {
        RequireValidBranch(name);
        RequireNoClash(HeadsDir, name);
    }

    /// <summary>Lời báo chung cho một cặp tên đụng nhau.</summary>
    public static string ClashMessage(string name, string existing) =>
        "nhánh '" + name + "' không lưu được cùng lúc với nhánh '" + existing
        + "' (tên hay phần thư mục chỉ khác hoa thường, hoặc tên này là thư mục của tên kia)";

    private static void RequireNoClash(string directory, string name)
    {
        foreach (var existing in ListUnder(directory))
        {
            if (Clashes(name, existing))
                throw TreeErrors.InvalidSnapshot(ClashMessage(name, existing),
                    new Dictionary<string, object?> { ["branch"] = name, ["existing"] = existing });
        }
    }

    /// <summary>Từ chối tên đụng với nhánh đã có, và dọn thư mục rỗng đang chiếm chỗ của tệp ref.</summary>
    private static void PrepareWrite(string directory, string name)
    {
        RequireNoClash(directory, name);
        var path = Path.Combine(directory, name.Replace('/', Path.DirectorySeparatorChar));
        if (Directory.Exists(path) && Directory.GetFiles(path, "*", SearchOption.AllDirectories).Length == 0)
            Directory.Delete(path, true);
    }

    private static string? ReadExact(string directory, string name) =>
        ExistsExact(directory, name)
            ? ReadHashFile(Path.Combine(directory, name.Replace('/', Path.DirectorySeparatorChar)))
            : null;

    /// <summary>Như `File.Exists` nhưng phân biệt hoa thường cả trên Windows: hỏi `Main` không được trả `main`.</summary>
    private static bool ExistsExact(string directory, string name)
    {
        if (!File.Exists(Path.Combine(directory, name.Replace('/', Path.DirectorySeparatorChar)))) return false;
        foreach (var part in name.Split('/'))
        {
            var found = false;
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory, part))
                found |= Path.GetFileName(entry) == part;
            if (!found) return false;
            directory = Path.Combine(directory, part);
        }
        return true;
    }

    private static List<string> ListUnder(string directory)
    {
        var result = new List<string>();
        if (!Directory.Exists(directory)) return result;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var relative = file.Substring(directory.Length).TrimStart(Path.DirectorySeparatorChar);
            var name = relative.Replace(Path.DirectorySeparatorChar, '/');
            if (name.EndsWith(".lock")) continue;
            if (IsValidBranchName(name)) result.Add(name);
        }
        result.Sort(Names.CompareCodePoints);
        return result;
    }

    private static void RequireValidBranch(string name)
    {
        if (!IsValidBranchName(name))
            throw TreeErrors.BadSchema("tên nhánh không hợp lệ: " + name);
    }

    private static void RequireHash(string hash)
    {
        if (!Names.HashPattern.IsMatch(hash))
            throw TreeErrors.BadSchema("mã băm commit không hợp lệ");
    }
}
