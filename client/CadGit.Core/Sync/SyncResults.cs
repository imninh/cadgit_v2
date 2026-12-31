using System.Collections.Generic;
using CadGit.Core.Wt;

namespace CadGit.Core.Sync;

/// <summary>Kết quả pull: cập nhật, gộp sạch, hoặc dừng ở xung đột.</summary>
public enum PullOutcome
{
    UpToDate,
    FastForward,
    Merged,
    Conflicts,
}

/// <summary>Kết quả `SyncService.PullAsync`.</summary>
public sealed class PullResult
{
    public PullOutcome Outcome { get; }
    public string Head { get; }
    public MergeSession? Session { get; }

    public PullResult(PullOutcome outcome, string head, MergeSession? session)
    {
        Outcome = outcome;
        Head = head;
        Session = session;
    }
}

/// <summary>Kết quả `SyncService.PushAsync`.</summary>
public sealed class PushResult
{
    /// <summary>False khi đã cập nhật (không gửi gì).</summary>
    public bool Pushed { get; }

    public int SentObjects { get; }
    public string Head { get; }

    /// <summary>
    /// Thời gian từng pha (ms), chỉ để chẩn đoán hiệu năng: `collect`,
    /// `has`, `upload`, `refs`, `total`. Rỗng khi không bật `CADGIT_TIMING`.
    /// </summary>
    public IReadOnlyDictionary<string, long> Timings { get; }

    public PushResult(bool pushed, int sentObjects, string head,
        IReadOnlyDictionary<string, long>? timings = null)
    {
        Pushed = pushed;
        SentObjects = sentObjects;
        Head = head;
        Timings = timings ?? new Dictionary<string, long>();
    }
}

/// <summary>Chỗ gắn lại kho cho một bản vẽ (`SyncService.AttachFetchAsync`).</summary>
public sealed class AttachPoint
{
    public string Owner { get; }
    public string RepoName { get; }

    /// <summary>Nhánh cục bộ sẽ đứng.</summary>
    public string Branch { get; }

    /// <summary>Commit mà HEAD và `sync.json` sẽ trỏ tới.</summary>
    public string Commit { get; }

    /// <summary>Commit mới nhất của nhánh trên máy chủ.</summary>
    public string RemoteHead { get; }

    /// <summary>
    /// Tìm thấy commit của bản vẽ trong lịch sử. False thì `Commit` là commit mới nhất của nhánh mặc
    /// định: gắn vào đó thì mọi chỗ bản vẽ khác nó đều thành thay đổi của người dùng, nên phải hỏi.
    /// </summary>
    public bool Found { get; }

    public AttachPoint(string owner, string repoName, string branch, string commit, string remoteHead, bool found)
    {
        Owner = owner;
        RepoName = repoName;
        Branch = branch;
        Commit = commit;
        RemoteHead = remoteHead;
        Found = found;
    }
}

/// <summary>
/// Phiên merge đang dở (sống trong `MERGE_HEAD` + `conflicts.json` +
/// `resolutions.json` nên CLI gọi nhiều tiến trình vẫn tiếp tục được). Tải lại bằng `MergeSession.Load`.
/// </summary>
public sealed class MergeSession
{
    public string Base { get; }
    public string Head { get; }
    public string Theirs { get; }

    /// <summary>Xung đột CÒN LẠI (chưa có lựa chọn nào được áp).</summary>
    public IReadOnlyList<Conflict> Conflicts { get; }

    /// <summary>Lựa chọn đã áp, để mở lại thì điền sẵn.</summary>
    public IReadOnlyList<Repo.MergeResolution> Resolutions { get; }

    public MergeSession(string @base, string head, string theirs, IReadOnlyList<Conflict> conflicts,
        IReadOnlyList<Repo.MergeResolution>? resolutions = null)
    {
        Resolutions = resolutions ?? new List<Repo.MergeResolution>();
        Base = @base;
        Head = head;
        Theirs = theirs;
        Conflicts = conflicts;
    }

    /// <summary>
    /// Tải phiên merge đang dở từ kho (null khi không merge).
    /// Gốc chung tính lại từ đồ thị (khớp lần merge ban đầu). `Conflicts` không gồm mục mà bản cũ
    /// ghi là xung đột nhưng nay tự gộp nội dung được; lần giải hay hoàn tất tới sẽ áp bản gộp.
    /// </summary>
    public static MergeSession? Load(Repo.LocalRepo repo)
    {
        var theirs = repo.ReadMergeHead();
        if (theirs == null) return null;
        var headHash = repo.Refs.ReadHead().Hash;
        if (headHash == null)
            throw TreeErrors.InvalidSnapshot("HEAD chưa có commit");
        var mergeBase = repo.MergeBase(headHash, theirs);
        return new MergeSession(
            mergeBase ?? EmptySnapshotRoot(repo),
            headHash,
            theirs,
            SyncService.WithoutMergeable(repo, repo.ReadConflicts()),
            ProgressOf(repo, headHash, theirs)?.Resolutions);
    }

    /// <summary>`resolutions.json` của đúng lần merge này; tệp của lần khác coi như không có.</summary>
    internal static Repo.MergeProgress? ProgressOf(Repo.LocalRepo repo, string head, string theirs)
    {
        var progress = repo.ReadMergeProgress();
        return progress != null && progress.Head == head && progress.Theirs == theirs ? progress : null;
    }

    /// <summary>Khóa lựa chọn của một xung đột: `oid`, hoặc `layer:KEY`.</summary>
    public static string KeyOf(Conflict conflict) => conflict.Oid ?? ("layer:" + conflict.Layer);

    private static string EmptySnapshotRoot(Repo.LocalRepo repo)
    {
        var empty = new Snapshot(
            new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance),
            new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance));
        var built = TreeBuilder.BuildTree(empty);
        foreach (var treeObject in built.Objects)
            repo.Objects.Put(treeObject.Kind, treeObject.Body);
        return built.Root;
    }
}
