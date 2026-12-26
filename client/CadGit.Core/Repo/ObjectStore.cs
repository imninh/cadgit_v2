using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace CadGit.Core.Repo;

/// <summary>
/// Kho object bất biến theo nội dung.
/// Mỗi object một tệp `objects/aa/bbbb….json` (aa = 2 ký tự hash đầu):
/// dòng 1 là `kind`, phần còn lại là `body` (chuỗi JSON chuẩn hóa).
/// </summary>
public sealed class ObjectStore
{
    /// <summary>
    /// Số tệp đọc cùng lúc. Trên Windows, lần đầu mở một tệp thì trình diệt virus quét
    /// nó khoảng 3 ms trên một nhân trong khi ổ đĩa gần như rỗi, nên đọc song song nhanh gần
    /// theo số luồng; chặn ở 8 để còn nhân cho việc khác. Ghi thì không: đã đo 1 và 8 luồng
    /// nhanh như nhau, vì lúc ghi trình diệt virus đã dùng gần hết CPU.
    /// </summary>
    private static readonly int MaxParallelReads = Math.Max(2, Math.Min(8, Environment.ProcessorCount));

    private readonly string _objectsDir;

    public ObjectStore(string repoDir)
    {
        _objectsDir = Path.Combine(repoDir, "objects");
    }

    private string PathOf(string hash)
    {
        return Path.Combine(_objectsDir, hash.Substring(0, 2), hash.Substring(2) + ".json");
    }

    /// <summary>
    /// Ghi một object: kiểm tra chuẩn hóa, tự tính hash. Ghi trùng không lỗi
    /// (lũy đẳng — bỏ qua nếu tệp đã có và đúng nội dung).
    /// </summary>
    public string Put(ObjectKind kind, string body)
    {
        // Kiểm tra chuẩn hóa trước khi băm (mọi kind đều là JSON chuẩn hóa).
        CanonicalJson.ParseCanonical(body);
        var hash = ObjectHash.Hash(kind, body);
        PutBuilt(hash, kind, body);
        return hash;
    }

    /// <summary>
    /// Ghi object mà chính Core vừa chuẩn hóa và băm (`EntityConverter.ToBlob`, `TreeBuilder`),
    /// nên không kiểm và băm lại. Nội dung từ nơi khác phải đi qua `Put`.
    /// </summary>
    internal void PutBuilt(string hash, ObjectKind kind, string body)
    {
        var path = PathOf(hash);
        var content = kind.ToString().ToLowerInvariant() + "\n" + body;
        if (HasContent(path, content)) return;
        // Đẩy từng blob xuống đĩa làm commit 50.000 object chậm thêm 44% (đo ở P5-27), nên chỉ làm với
        // commit và tree. Blob hỏng vì mất điện được phát hiện khi đọc và ghi lại ở lần `Put` sau.
        AtomicFile.WriteAllText(path, content, flush: kind != ObjectKind.Blob);
    }

    /// <summary>
    /// Tệp đã có đúng nội dung. Mất điện giữa chừng có thể để lại tệp rỗng hay toàn byte 0 đúng độ
    /// dài, nên so cả nội dung: có bản đúng trong tay thì ghi lại, thay vì giữ tệp hỏng mãi.
    /// </summary>
    private static bool HasContent(string path, string content)
    {
        if (!File.Exists(path)) return false;
        try
        {
            return File.ReadAllText(path) == content;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // Không đọc được thì chưa biết đúng hay hỏng: ghi lại (cùng nội dung nên vô hại).
            return false;
        }
    }

    /// <summary>
    /// Đọc nhiều object, song song có giới hạn; thứ tự kết quả như `hashes`. Kiểm và báo lỗi
    /// như `Get`. Cả kết quả nằm trong bộ nhớ, nên nơi gọi chia nhóm.
    /// </summary>
    internal StoredObject[] GetMany(IReadOnlyList<string> hashes, CancellationToken ct = default)
    {
        var result = new StoredObject[hashes.Count];
        try
        {
            Parallel.For(0, hashes.Count,
                new ParallelOptions { MaxDegreeOfParallelism = MaxParallelReads, CancellationToken = ct },
                i => result[i] = Get(hashes[i]));
        }
        catch (AggregateException ex)
        {
            // Nơi gọi bắt `CoreException` như khi đọc từng tệp.
            ExceptionDispatchInfo.Capture(ex.GetBaseException()).Throw();
        }
        return result;
    }

    /// <summary>Đọc một object; thiếu thì `missing_reference`, hỏng thì `hash_mismatch`.</summary>
    public StoredObject Get(string hash)
    {
        if (!Names.HashPattern.IsMatch(hash))
            throw TreeErrors.BadObject("bad_hash_format", "mã băm không hợp lệ",
                new Dictionary<string, object?> { ["hash"] = hash });
        var path = PathOf(hash);
        if (!File.Exists(path))
            throw TreeErrors.MissingObject(hash);
        string content;
        try
        {
            content = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            throw TreeErrors.BadObject("hash_mismatch", "không đọc được object: " + ex.Message,
                new Dictionary<string, object?> { ["hash"] = hash });
        }
        var newline = content.IndexOf('\n');
        if (newline < 0)
            throw TreeErrors.BadObject("hash_mismatch", "object bi cat cut",
                new Dictionary<string, object?> { ["hash"] = hash });
        var kindName = content.Substring(0, newline);
        var body = content.Substring(newline + 1);
        var kind = ParseKindName(kindName, hash);
        var actual = ObjectHash.Hash(kind, body);
        if (actual != hash)
        {
            throw TreeErrors.BadObject("hash_mismatch", "object bi hong",
                new Dictionary<string, object?> { ["hash"] = hash });
        }
        return new StoredObject(kind, body);
    }

    /// <summary>Object đã có trong kho chưa (tệp rỗng do mất điện coi như chưa có).</summary>
    public bool Has(string hash)
    {
        if (!Names.HashPattern.IsMatch(hash)) return false;
        var file = new FileInfo(PathOf(hash));
        return file.Exists && file.Length > 0;
    }

    /// <summary>Liệt kê mọi object trong kho (hash theo thứ tự byte).</summary>
    public List<KeyValuePair<string, ObjectKind>> Enumerate()
    {
        var result = new List<KeyValuePair<string, ObjectKind>>();
        if (!Directory.Exists(_objectsDir)) return result;
        foreach (var file in Directory.EnumerateFiles(_objectsDir, "*.json", SearchOption.AllDirectories))
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            var dirName = Path.GetFileName(Path.GetDirectoryName(file));
            if (dirName == null || dirName.Length != 2 || fileName.Length != 62) continue;
            var hash = dirName + fileName;
            if (!Names.HashPattern.IsMatch(hash)) continue;
            var firstLine = ReadFirstLine(file);
            if (firstLine == null) continue;
            ObjectKind kind;
            try
            {
                kind = ParseKindName(firstLine, hash);
            }
            catch (CoreException)
            {
                continue;
            }
            result.Add(new KeyValuePair<string, ObjectKind>(hash, kind));
        }
        result.Sort((a, b) => Names.CompareCodePoints(a.Key, b.Key));
        return result;
    }

    private static string? ReadFirstLine(string path)
    {
        try
        {
            using var reader = new StreamReader(path);
            return reader.ReadLine();
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static ObjectKind ParseKindName(string kindName, string hash)
    {
        switch (kindName)
        {
            case "blob": return ObjectKind.Blob;
            case "tree": return ObjectKind.Tree;
            case "commit": return ObjectKind.Commit;
            default:
                throw TreeErrors.BadSchema("kind không hợp lệ: " + kindName);
        }
    }
}
