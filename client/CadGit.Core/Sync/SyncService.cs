using System;
using System.Collections.Generic;
using System.Threading;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Wt;

namespace CadGit.Core.Sync;

/// <summary>
/// Toàn bộ luồng cộng tác (clone, fetch, pull, push, merge, resolve, switch,
/// branch, commit, revert) gom một chỗ để CLI và plugin AutoCAD dùng chung.
///
/// Mọi thay đổi working tree đi qua `ApplyPlanner`; điểm đồng bộ của bản vẽ
/// (`WriteSyncCommit`) và `sync.json` được ghi sau cùng
/// (hỏng giữa chừng thì lần `status` sau phát hiện lệch).
/// </summary>
public sealed class SyncService
{
    private readonly CadGitClient _client;
    private readonly ISyncUi _ui;

    public SyncService(CadGitClient client, ISyncUi ui)
    {
        _client = client;
        _ui = ui;
    }

    // ---------------------------------------------------------------- clone

    /// <summary>
    /// Clone: lấy repo, tải toàn bộ object tới đầu nhánh, dựng kho + bản vẽ.
    /// `wt` là working tree trống đã tạo với đúng units (CLI tạo sau khi biết
    /// units từ server). Theo dõi tất cả layer có trong HEAD.
    /// </summary>
    public async System.Threading.Tasks.Task<string> CloneAsync(
        LocalRepo repo, IWorkingTree wt, string owner, string repoName, CancellationToken ct = default)
    {
        var info = await _client.GetRepoAsync(owner, repoName, ct, _ui.Progress).ConfigureAwait(false);
        if (wt.Units != info.Units)
            throw new CoreException(CoreErrorCode.UnitsMismatch, "đơn vị bản vẽ khác kho bản vẽ");
        var head = await CloneFetchAsync(repo, owner, repoName, info, ct).ConfigureAwait(false);
        ApplyClone(repo, wt, head);
        return head;
    }

    /// <summary>
    /// Nửa mạng của clone: tải object/ref, ghi kho + config. KHÔNG chạm
    /// working tree, nên chạy được trên luồng nền với plugin AutoCAD.
    /// </summary>
    public async System.Threading.Tasks.Task<string> CloneFetchAsync(
        LocalRepo repo, string owner, string repoName, RepoInfo info, CancellationToken ct = default)
    {
        var (_, head) = await FetchAllAsync(repo, owner, repoName, info, ct).ConfigureAwait(false);
        CheckOut(repo, owner, repoName, info.DefaultBranch, head, "clone");
        return head;
    }

    /// <summary>
    /// Tải toàn bộ lịch sử của mọi nhánh vào kho mới và ghi `origin/*`. Tải mọi nhánh (như `git clone`)
    /// để chuyển sang hay gộp một nhánh chỉ có trên máy chủ mà không cần mạng nữa.
    /// </summary>
    private async System.Threading.Tasks.Task<(List<RefInfo> Refs, string DefaultHead)> FetchAllAsync(
        LocalRepo repo, string owner, string repoName, RepoInfo info, CancellationToken ct)
    {
        var refs = await _client.GetRefsAsync(owner, repoName, ct, _ui.Progress).ConfigureAwait(false);
        var head = FindRef(refs, "refs/heads/" + info.DefaultBranch);
        if (head == null)
            throw TreeErrors.InvalidSnapshot("nhánh mặc định chưa có commit");
        var storable = StorableRefs(repo, refs, info.DefaultBranch);
        var want = new List<string>();
        foreach (var r in storable)
        {
            if (!want.Contains(r.Commit)) want.Add(r.Commit);
        }
        var fetched = await _client.FetchAsync(owner, repoName, want, new List<string>(), ct, _ui.Progress).ConfigureAwait(false);
        StoreObjects(repo, fetched, ct);
        StoreRemotes(repo, storable);
        return (storable, head);
    }

    /// <summary>Đặt HEAD của kho vừa tải vào `commit` của `branch`, ghi remote và theo dõi mọi layer của commit đó.</summary>
    private void CheckOut(LocalRepo repo, string owner, string repoName, string branch, string commit, string note)
    {
        repo.Refs.WriteBranch(branch, commit, note);
        repo.Refs.SetHeadToBranch(branch, note);
        repo.Config.Remote = new RemoteConfig { Url = _client.ServerAddress, Owner = owner, Repo = repoName };
        repo.Config.TrackedLayers.Clear();
        foreach (var key in repo.LoadSnapshot(commit).Layers.Keys)
            repo.Config.TrackedLayers.Add(key);
        repo.SaveConfig();
    }

    /// <summary>
    /// Nửa mạng của gắn lại kho cho bản vẽ còn entity nhưng mất `.cadgit`: tải mọi nhánh rồi
    /// tìm commit mà bản vẽ đang phản ánh (`drawingCommit`, lưu trong bản vẽ). Tìm ở nhánh đã lưu
    /// trước, rồi nhánh mặc định, rồi các nhánh khác. Chưa đặt HEAD: nơi gọi xem `Found`, hỏi người
    /// dùng nếu cần, rồi gọi `CompleteAttach`.
    /// </summary>
    public async System.Threading.Tasks.Task<AttachPoint> AttachFetchAsync(
        LocalRepo repo, string owner, string repoName, RepoInfo info,
        string? drawingCommit, string? drawingBranch, CancellationToken ct = default)
    {
        var (refs, defaultHead) = await FetchAllAsync(repo, owner, repoName, info, ct).ConfigureAwait(false);
        if (drawingCommit != null)
        {
            int Rank(RefInfo r) => ShortName(r.Name) == drawingBranch ? 0 : ShortName(r.Name) == info.DefaultBranch ? 1 : 2;
            refs.Sort((a, b) => Rank(a) != Rank(b) ? Rank(a) - Rank(b) : Names.CompareCodePoints(a.Name, b.Name));
            var known = new Dictionary<string, IReadOnlyList<string>>();
            Func<string, IReadOnlyList<string>> parents = hash =>
            {
                ct.ThrowIfCancellationRequested();
                if (!known.TryGetValue(hash, out var list)) known[hash] = list = repo.ReadCommit(hash).Parents;
                return list;
            };
            foreach (var r in refs)
            {
                if (CommitGraph.IsAncestor(drawingCommit, r.Commit, parents))
                    return new AttachPoint(owner, repoName, ShortName(r.Name), drawingCommit, r.Commit, true);
            }
        }
        return new AttachPoint(owner, repoName, info.DefaultBranch, defaultHead, defaultHead, false);
    }

    /// <summary>
    /// Đặt HEAD, nhánh và `sync.json` vào đúng commit của `point`; `origin/*` đã ở commit mới nên
    /// pull sau đó lấy phần còn thiếu. Không chạm bản vẽ.
    /// </summary>
    public void CompleteAttach(LocalRepo repo, AttachPoint point)
    {
        CheckOut(repo, point.Owner, point.RepoName, point.Branch, point.Commit, "attach");
        repo.WriteSync(new SyncState { Commit = point.Commit });
    }

    /// <summary>
    /// Nửa áp của clone: ghi cây vào working tree + điểm đồng bộ. Gọi trên
    /// luồng có quyền sửa bản vẽ (plugin: luồng chính + LockDocument).
    /// </summary>
    public void ApplyClone(LocalRepo repo, IWorkingTree wt, string head)
    {
        ApplyAndSync(repo, WorkingTreeScan.Of(wt), head, head, "clone");
    }

    /// <summary>
    /// Ghi object vừa tải vào kho. Hủy giữa chừng thì dừng: object đã ghi vô hại
    /// (chưa ref nào trỏ tới), nơi gọi chưa ghi ref nên lần sau tải lại từ đầu.
    /// </summary>
    public static void StoreObjects(LocalRepo repo, FetchResult fetched, CancellationToken ct)
    {
        foreach (var wire in fetched.Objects)
        {
            ct.ThrowIfCancellationRequested();
            repo.Objects.Put(wire.ToObjectKind(), wire.Body);
        }
        ct.ThrowIfCancellationRequested();
    }

    // ---------------------------------------------------------------- fetch

    /// <summary>Tải object còn thiếu và cập nhật `refs/remotes/origin/*`.</summary>
    public async System.Threading.Tasks.Task FetchAsync(LocalRepo repo, string owner, string repoName, CancellationToken ct = default)
    {
        var remote = RemoteOf(repo);
        var refs = await _client.GetRefsAsync(remote.Owner, remote.Repo, ct, _ui.Progress).ConfigureAwait(false);
        var storable = StorableRefs(repo, refs, repo.Refs.ReadHead().Branch);
        var localHeads = CollectLocalHeads(repo);
        var want = new List<string>();
        foreach (var r in storable)
        {
            if (!repo.Objects.Has(r.Commit)) want.Add(r.Commit);
        }
        if (want.Count > 0)
        {
            var fetched = await _client.FetchAsync(remote.Owner, remote.Repo, want, localHeads, ct, _ui.Progress).ConfigureAwait(false);
            StoreObjects(repo, fetched, ct);
        }
        StoreRemotes(repo, storable);
    }

    /// <summary>
    /// Bỏ khỏi `refs` những nhánh không lưu được cùng lúc với nhánh khác (máy chủ cũ còn cặp tên như
    /// vậy, xem `RefStore.Clashes`), kèm cảnh báo nêu cả hai tên; phần còn lại vẫn dùng được. Ưu tiên
    /// `first` (nhánh đang làm), rồi nhánh đã lưu lần trước, rồi nhánh mặc định.
    /// </summary>
    private List<RefInfo> StorableRefs(LocalRepo repo, RefsResponse refs, string? first)
    {
        var stored = new HashSet<string>(repo.Refs.ListRemotes());
        int Rank(string name) => name == first ? 0 : stored.Contains(name) ? 1 : name == refs.DefaultBranch ? 2 : 3;
        var ordered = new List<RefInfo>(refs.Refs);
        ordered.Sort((a, b) =>
        {
            int rank = Rank(ShortName(a.Name)) - Rank(ShortName(b.Name));
            return rank != 0 ? rank : Names.CompareCodePoints(a.Name, b.Name);
        });
        var kept = new List<RefInfo>();
        foreach (var candidate in ordered)
        {
            var name = ShortName(candidate.Name);
            var other = kept.Find(k => RefStore.Clashes(name, ShortName(k.Name)));
            if (other == null) kept.Add(candidate);
            else _ui.Warn("bỏ qua origin/" + name + ": " + RefStore.ClashMessage(name, ShortName(other.Name)) + ". Hãy đổi tên một trong hai nhánh trên máy chủ.");
        }
        return kept;
    }

    /// <summary>Ghi `origin/*`; bản cũ của nhánh đã xóa trên máy chủ mà đụng tên thì nhường chỗ.</summary>
    private static void StoreRemotes(LocalRepo repo, List<RefInfo> refs)
    {
        foreach (var old in repo.Refs.ListRemotes())
        {
            if (refs.Exists(r => RefStore.Clashes(old, ShortName(r.Name)))) repo.Refs.DeleteRemote(old);
        }
        foreach (var r in refs)
            repo.Refs.WriteRemote(ShortName(r.Name), r.Commit);
    }

    // ---------------------------------------------------------------- push

    /// <summary>
    /// Đẩy nhánh hiện tại: gửi object còn thiếu (theo thứ tự protocol §3) rồi
    /// cập nhật ref. 409 → ném `NonFastForwardException` ("hãy pull trước"),
    /// không để lại trạng thái dở (ref remote cục bộ không đổi).
    /// </summary>
    public async System.Threading.Tasks.Task<PushResult> PushAsync(LocalRepo repo, CancellationToken ct = default)
    {
        var remote = RemoteOf(repo);
        var head = repo.Refs.ReadHead();
        if (head.Hash == null || head.Branch == null)
            throw TreeErrors.InvalidSnapshot("HEAD chưa có commit để push");
        var timings = new Dictionary<string, long>
        {
            ["refs"] = 0,
            ["collect"] = 0,
            ["has"] = 0,
            ["read"] = 0,
            ["post"] = 0,
            ["upload"] = 0,
            ["total"] = 0,
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var serverRefs = await _client.GetRefsAsync(remote.Owner, remote.Repo, ct, _ui.Progress).ConfigureAwait(false);
        timings["refs"] = clock.ElapsedMilliseconds;
        clock.Restart();
        var serverHead = FindRef(serverRefs, "refs/heads/" + head.Branch);
        if (serverHead == head.Hash)
        {
            timings["total"] = timings["refs"];
            return new PushResult(false, 0, head.Hash, timings);
        }

        var unsent = await CollectUnsentAsync(repo, remote, head.Hash, ct).ConfigureAwait(false);
        var needed = unsent.Objects;
        timings["collect"] = clock.ElapsedMilliseconds;
        clock.Restart();
        // Chỉ cảnh báo trước khi gửi; người dùng chọn tiếp thì làm bình thường.
        if (_ui is IForeignLayerPrompt prompt && unsent.Commits.Count > 0)
        {
            var touched = new SortedSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var commitHash in unsent.Commits)
                {
                    var parents = repo.ReadCommit(commitHash).Parents;
                    var before = parents.Count == 0 ? EmptySnapshot() : repo.LoadSnapshot(parents[0]);
                    foreach (var key in ForeignLayers.TouchedLayers(Diff.DiffSnapshots(before, repo.LoadSnapshot(commitHash))))
                        touched.Add(key);
                }
            }
            catch (CoreException)
            {
                // Kho cục bộ thiếu cây mà server đã có: cảnh báo này không được chặn push.
                _ui.Warn("kho cục bộ thiếu dữ liệu của commit cũ, không kiểm tra đủ layer của đội khác");
            }
            var foreign = await CheckForeignLayersAsync(repo, touched, ct).ConfigureAwait(false);
            if (foreign.Count > 0 && !await prompt.ConfirmForeignLayersAsync(foreign, ct).ConfigureAwait(false))
                throw new OperationCanceledException("Đã dừng push theo yêu cầu (sửa layer của đội khác).", ct);
        }
        timings["collect"] = timings["collect"] + clock.ElapsedMilliseconds;
        clock.Restart();
        int sent = 0;
        if (needed.Count > 0)
        {
            var missing = await _client.HasObjectsAsync(remote.Owner, remote.Repo, needed, ct, _ui.Progress).ConfigureAwait(false);
            timings["has"] = clock.ElapsedMilliseconds;
            clock.Restart();
            if (missing.Count > 0)
            {
                // Giữ thứ tự của `needed` (tham chiếu đứng trước), dù máy chủ trả theo thứ tự nào.
                var wanted = new HashSet<string>(missing);
                var ordered = needed.FindAll(wanted.Contains);
                await SendObjectsAsync(repo, remote, ordered, timings, ct).ConfigureAwait(false);
                sent = ordered.Count;
            }
            timings["upload"] = timings["read"] + timings["post"];
            clock.Restart();
        }
        var updated = await _client.UpdateRefAsync(remote.Owner, remote.Repo, "refs/heads/" + head.Branch, serverHead, head.Hash, ct, _ui.Progress).ConfigureAwait(false);
        timings["refs"] = timings["refs"] + clock.ElapsedMilliseconds;
        StoreRemotes(repo, new List<RefInfo> { new RefInfo { Name = "refs/heads/" + head.Branch, Commit = updated.Commit ?? head.Hash } });
        timings["total"] = timings["refs"] + timings["collect"] + timings["has"] + timings["upload"];
        return new PushResult(true, sent, head.Hash, timings);
    }

    /// <summary>
    /// Đọc và gửi theo lô: chỉ giữ lô đang gửi và lô kế tiếp trong bộ nhớ, lô kế tiếp
    /// được đọc trong lúc gửi lô trước. `hashes` đã theo thứ tự phụ thuộc. `read` là thời gian
    /// chờ đọc, `post` là thời gian gửi. Dừng giữa chừng thì object đã gửi nằm lại trên máy chủ
    /// (chưa ref nào trỏ tới), lần push sau không gửi lại.
    /// </summary>
    private async System.Threading.Tasks.Task SendObjectsAsync(
        LocalRepo repo, RemoteConfig remote, List<string> hashes, Dictionary<string, long> timings, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int done = 0;
        var reading = ReadAhead(repo, hashes, 0, ct);
        try
        {
            while (true)
            {
                clock.Restart();
                var batch = await reading.ConfigureAwait(false);
                timings["read"] += clock.ElapsedMilliseconds;
                bool last = done + batch.Count >= hashes.Count;
                if (!last) reading = ReadAhead(repo, hashes, done + batch.Count, ct);
                clock.Restart();
                var progress = new BatchProgress(_ui.Progress, done, hashes.Count);
                await _client.PutObjectsAsync(remote.Owner, remote.Repo, batch, ct, progress).ConfigureAwait(false);
                timings["post"] += clock.ElapsedMilliseconds;
                done += batch.Count;
                if (last) return;
            }
        }
        catch
        {
            // Không bỏ lại luồng đọc đang chạy; lỗi của nó không che lỗi gốc.
            await System.Threading.Tasks.Task.WhenAny(reading).ConfigureAwait(false);
            _ = reading.Exception;
            throw;
        }
    }

    private static System.Threading.Tasks.Task<List<WireObject>> ReadAhead(LocalRepo repo, List<string> hashes, int start, CancellationToken ct) =>
        System.Threading.Tasks.Task.Run(() => ReadBatch(repo, hashes, start, ct), ct);

    /// <summary>Đọc từ `start` cho tới khi đủ một lô gửi. Đọc từng nhóm nhỏ vì chưa biết cỡ object trước khi đọc.</summary>
    private static List<WireObject> ReadBatch(LocalRepo repo, List<string> hashes, int start, CancellationToken ct)
    {
        const int group = 250;
        var batch = new List<WireObject>();
        long size = 0;
        while (start + batch.Count < hashes.Count && batch.Count < CadGitClient.MaxBatchObjects && size < CadGitClient.MaxBatchBytes)
        {
            int from = start + batch.Count;
            var slice = hashes.GetRange(from, Math.Min(group, hashes.Count - from));
            var stored = repo.Objects.GetMany(slice, ct);
            for (int i = 0; i < slice.Count; i++)
            {
                batch.Add(new WireObject { Hash = slice[i], Kind = stored[i].Kind.ToString().ToLowerInvariant(), Body = stored[i].Body });
                size += stored[i].Body.Length;
            }
        }
        return batch;
    }

    /// <summary>Đổi tiến độ của một lô thành tiến độ của cả lần push.</summary>
    private sealed class BatchProgress : IProgress<SyncProgress>
    {
        private readonly IProgress<SyncProgress> _inner;
        private readonly int _before;
        private readonly int _total;

        public BatchProgress(IProgress<SyncProgress> inner, int before, int total)
        {
            _inner = inner;
            _before = before;
            _total = total;
        }

        public void Report(SyncProgress value)
        {
            if (value.Done == 0 && _before > 0) return; // trùng dòng cuối của lô trước
            _inner.Report(new SyncProgress(value.Phase, _before + value.Done, _total));
        }
    }

    // ---------------------------------------------------------------- pull

    /// <summary>
    /// Pull = fetch + gộp nhánh remote vào nhánh hiện tại: fast-forward thì chỉ
    /// áp; ngược lại gộp ba chiều. Có xung đột → ghi `MERGE_HEAD` +
    /// `conflicts.json`, áp trạng thái gộp vào bản vẽ, trả `Conflicts`.
    /// Từ chối khi thay đổi chưa commit chồng lên nội dung sẽ bị ghi.
    /// </summary>
    public async System.Threading.Tasks.Task<PullResult> PullAsync(
        LocalRepo repo, IWorkingTree wt, CommitAuthor author, string? message = null, CancellationToken ct = default)
    {
        RejectWhileMerging(repo);
        var remote = RemoteOf(repo);
        var head = repo.Refs.ReadHead();
        if (head.Hash == null || head.Branch == null)
            throw TreeErrors.InvalidSnapshot("HEAD chưa có commit");
        await FetchAsync(repo, remote.Owner, remote.Repo, ct).ConfigureAwait(false);
        return PullApply(repo, wt, author, message);
    }

    /// <summary>
    /// Nửa áp của pull: chỉ dùng object/ref đã fetch (KHÔNG mạng), nên gọi
    /// được trên luồng chính của plugin. `PullAsync` = `FetchAsync` +
    /// `PullApply`.
    /// </summary>
    public PullResult PullApply(
        LocalRepo repo, IWorkingTree wt, CommitAuthor author, string? message = null)
    {
        wt = WorkingTreeScan.Of(wt); // cả lệnh chỉ quét bản vẽ một lần
        RejectWhileMerging(repo);
        var head = repo.Refs.ReadHead();
        if (head.Hash == null || head.Branch == null)
            throw TreeErrors.InvalidSnapshot("HEAD chưa có commit");

        var remoteHash = repo.Refs.ReadRemote(head.Branch);
        if (remoteHash == null)
            throw TreeErrors.InvalidSnapshot("nhánh remote chưa có: origin/" + head.Branch);
        if (remoteHash == head.Hash)
            return new PullResult(PullOutcome.UpToDate, head.Hash, null);

        if (CommitGraph.IsAncestor(head.Hash, remoteHash, ParentsOf(repo)))
            return FastForward(repo, wt, head.Branch, remoteHash);

        return MergeInto(repo, wt, author, message ?? "Merge branch '" + head.Branch + "'", head.Hash, remoteHash);
    }

    /// <summary>
    /// Gộp nhánh vào nhánh hiện tại (không fetch). Nhánh chỉ có ở `origin/*` thì tạo nhánh cục bộ
    /// từ đó khi gộp được.
    /// </summary>
    public System.Threading.Tasks.Task<PullResult> MergeAsync(
        LocalRepo repo, IWorkingTree wt, string branch, CommitAuthor author, string? message = null, CancellationToken ct = default)
    {
        wt = WorkingTreeScan.Of(wt); // cả lệnh chỉ quét bản vẽ một lần
        RejectWhileMerging(repo);
        var head = repo.Refs.ReadHead();
        if (head.Hash == null)
            throw TreeErrors.InvalidSnapshot("HEAD chưa có commit");
        var (theirs, remoteOnly) = FindBranch(repo, branch);
        PullResult result;
        if (theirs == head.Hash)
            result = new PullResult(PullOutcome.UpToDate, head.Hash, null);
        else if (CommitGraph.IsAncestor(head.Hash, theirs, ParentsOf(repo)))
            result = FastForward(repo, wt, head.Branch ?? branch, theirs);
        else
            result = MergeInto(repo, wt, author, message ?? "Merge branch '" + branch + "'", head.Hash, theirs);
        if (remoteOnly) repo.Refs.WriteBranch(branch, theirs, "branch " + branch + " từ origin/" + branch);
        return System.Threading.Tasks.Task.FromResult(result);
    }

    /// <summary>
    /// Commit của nhánh cục bộ, không có thì của `origin/&lt;nhánh&gt;` (`RemoteOnly`): nơi gọi tạo nhánh cục
    /// bộ sau khi áp xong. Mọi lý do không tạo được phải báo ở đây, trước khi bản vẽ bị đổi.
    /// </summary>
    private static (string Hash, bool RemoteOnly) FindBranch(LocalRepo repo, string name)
    {
        var local = repo.Refs.ReadBranch(name);
        if (local != null) return (local, false);
        var remote = repo.Refs.ReadRemote(name);
        if (remote == null)
            throw TreeErrors.InvalidSnapshot("nhánh không tồn tại: " + name);
        if (!repo.Objects.Has(remote))
            throw TreeErrors.InvalidSnapshot("nhánh " + name + " có trên máy chủ nhưng nội dung chưa tải về máy này: chạy CG_FETCH (dòng lệnh: cadgit fetch) rồi thử lại");
        repo.Refs.RequireStorableBranch(name);
        return (remote, true);
    }

    /// <summary>Tên các nhánh chỉ có ở `origin/*`, chưa có nhánh cục bộ (cho hộp chọn nhánh).</summary>
    public static List<string> RemoteOnlyBranches(LocalRepo repo)
    {
        var local = new HashSet<string>(repo.Refs.ListBranches());
        return repo.Refs.ListRemotes().FindAll(name => !local.Contains(name));
    }

    // ---------------------------------------------------------------- resolve

    /// <summary>
    /// Giải xung đột theo lựa chọn từng oid (`choices[oid]`; layer-props dùng
    /// khóa `"layer:KEY"`), cộng dồn với các lựa chọn đã áp trước đó, rồi áp kết
    /// quả vào bản vẽ. `newOid` sinh oid cho `keep-both` (mặc định Guid mới), chỉ
    /// một lần cho mỗi xung đột. Object không nằm trong `choices` mà người dùng đã
    /// sửa tay thì không bị ghi đè.
    /// </summary>
    public async System.Threading.Tasks.Task<Snapshot> ResolveAsync(
        LocalRepo repo, IWorkingTree wt, IReadOnlyDictionary<string, ConflictChoice> choices, Func<string>? newOid = null, CancellationToken ct = default)
    {
        wt = WorkingTreeScan.Of(wt); // cả lệnh chỉ quét bản vẽ một lần
        var session = RequireMerge(repo);
        var progress = MergeSession.ProgressOf(repo, session.Head, session.Theirs)
            ?? new MergeProgress { Head = session.Head, Theirs = session.Theirs };
        var merged = MergeOf(repo, session, progress.Resolutions);
        var chosen = new HashSet<string>();
        var recorded = new Dictionary<string, MergeResolution>();
        foreach (var resolution in progress.Resolutions)
        {
            if (!recorded.ContainsKey(resolution.Key)) recorded[resolution.Key] = resolution;
        }
        foreach (var conflict in merged.Conflicts)
        {
            var key = MergeSession.KeyOf(conflict);
            if (!choices.TryGetValue(key, out var choice)) continue;
            if (!recorded.TryGetValue(key, out var record))
            {
                record = new MergeResolution { Key = key, Kind = conflict.Kind };
                recorded[key] = record;
                progress.Resolutions.Add(record);
            }
            record.Choice = choice;
            if (choice == ConflictChoice.KeepBoth && record.NewOid == null)
                record.NewOid = (newOid ?? DefaultNewOid)();
            chosen.Add(key);
            if (record.NewOid != null) chosen.Add(record.NewOid);
        }
        var (target, remaining) = ApplyResolutions(merged, progress.Resolutions);
        var status = StatusService.Compute(repo, wt);
        wt.ApplyOperations(PlanMergeStep(repo, wt, status, target, TouchedKeys(repo, session.Head, target), chosen));
        // Ghi sau khi áp: áp lỗi thì lựa chọn chưa được coi là xong.
        repo.WriteMergeProgress(progress);
        repo.WriteConflicts(remaining);
        await System.Threading.Tasks.Task.CompletedTask.ConfigureAwait(false);
        return target;
    }

    /// <summary>
    /// Hoàn tất merge: yêu cầu hết xung đột, commit 2 cha (HEAD, MERGE_HEAD) với cây
    /// là kết quả gộp cộng các lựa chọn, xóa trạng thái merge, ghi điểm đồng bộ.
    ///
    /// Cây lấy từ kết quả gộp chứ không đọc ngược từ bản vẽ (spec/protocol.md §6.8,
    /// §6.9). Vì vậy entity không hỗ trợ, object mới vẽ và chỗ sửa tay không cản
    /// merge; chúng ở lại bản vẽ là thay đổi chưa commit.
    /// </summary>
    public System.Threading.Tasks.Task<string> FinishMergeAsync(
        LocalRepo repo, IWorkingTree wt, string message, CommitAuthor author, CancellationToken ct = default)
    {
        wt = WorkingTreeScan.Of(wt); // cả lệnh chỉ quét bản vẽ một lần
        var session = RequireMerge(repo);
        if (session.Conflicts.Count > 0)
            throw TreeErrors.InvalidSnapshot("còn " + session.Conflicts.Count + " xung đột chưa giải: " + MergeSession.KeyOf(session.Conflicts[0]));
        var (target, _) = ApplyResolutions(MergeOf(repo, session, session.Resolutions), session.Resolutions);
        var status = StatusService.Compute(repo, wt);
        var plan = PlanMergeStep(repo, wt, status, target, TouchedKeys(repo, session.Head, target), new HashSet<string>());
        var commit = repo.WriteCommitObject(target, new List<string> { session.Theirs }, author, message, Reflog.NowUtc());
        ApplyPlanAndSync(repo, wt, target, plan, commit, commit, "merge", session.Head, true);
        return System.Threading.Tasks.Task.FromResult(commit);
    }

    /// <summary>
    /// Hủy merge đang dở: đưa những gì lần merge đã chạm vào về HEAD và xóa trạng
    /// thái merge. Việc dở không liên quan ở lại; chỗ sửa tay trên object mà lần
    /// merge chạm vào thì mất (người gọi phải hỏi trước). Trả HEAD.
    /// </summary>
    public string AbortMerge(LocalRepo repo, IWorkingTree wt)
    {
        wt = WorkingTreeScan.Of(wt); // cả lệnh chỉ quét bản vẽ một lần
        var session = RequireMerge(repo);
        var head = repo.LoadSnapshot(session.Head);
        var progress = MergeSession.ProgressOf(repo, session.Head, session.Theirs);
        var merged = MergeOf(repo, session, session.Resolutions);
        var touched = TouchedKeys(repo, session.Head, merged.Merged);
        foreach (var conflict in merged.Conflicts) touched.Add(MergeSession.KeyOf(conflict));
        foreach (var resolution in session.Resolutions)
        {
            if (resolution.NewOid != null) touched.Add(resolution.NewOid);
        }
        var status = StatusService.Compute(repo, wt);
        wt.ApplyOperations(PlanMergeStep(repo, wt, status, head, new HashSet<string>(), touched));
        if (progress != null) UntrackEmptyLayers(repo, wt, progress.AddedLayers);
        repo.ClearMergeState();
        RebuildIndex(repo, wt);
        return session.Head;
    }

    private static MergeSession RequireMerge(LocalRepo repo) =>
        MergeSession.Load(repo) ?? throw TreeErrors.InvalidSnapshot("không có merge đang dở");

    /// <summary>
    /// Commit, chuyển nhánh hay gộp tiếp khi đang merge dở sẽ làm mất quan hệ hai
    /// cha hoặc ghi đè các xung đột đã giải.
    /// </summary>
    private static void RejectWhileMerging(LocalRepo repo)
    {
        if (repo.ReadMergeHead() != null)
            throw TreeErrors.InvalidSnapshot("đang có merge dở: chạy CG_RESOLVE (dòng lệnh: cadgit resolve) để hoàn tất, hoặc hủy merge (dòng lệnh: cadgit resolve --abort) trước");
    }

    /// <summary>
    /// Gộp hai commit của kho: ba chiều theo object rồi gộp nội dung (spec/protocol.md §6.2–§6.10).
    /// Nơi duy nhất tính merge ở client; chỉ đọc kho, không ghi `Blobs` (xem trước dùng được).
    /// </summary>
    public static MergeResult ComputeMerge(LocalRepo repo, string headHash, string theirsHash) =>
        ComputeMerge(repo, headHash, theirsHash, new List<MergeResolution>());

    /// <summary>
    /// Xung đột đã có lựa chọn trong `answered` thì không gộp nội dung nữa: merge dở do bản cũ tạo
    /// ra có thể đã giải object mà nay tự gộp được, lựa chọn đó của người dùng vẫn có hiệu lực.
    /// </summary>
    private static MergeResult ComputeMerge(
        LocalRepo repo, string headHash, string theirsHash, IReadOnlyList<MergeResolution> answered)
    {
        var mergeBase = repo.MergeBase(headHash, theirsHash);
        var plain = Merge.MergeSnapshots(
            mergeBase == null ? EmptySnapshot() : repo.LoadSnapshot(mergeBase),
            repo.LoadSnapshot(headHash), repo.LoadSnapshot(theirsHash));
        if (plain.Conflicts.Count == 0) return plain;

        var answeredKeys = new HashSet<string>();
        foreach (var resolution in answered) answeredKeys.Add(resolution.Key);
        var open = new List<Conflict>();
        foreach (var conflict in plain.Conflicts)
        {
            if (!answeredKeys.Contains(MergeSession.KeyOf(conflict))) open.Add(conflict);
        }
        var result = Merge.MergeContents(new MergeResult(plain.Merged, open), BlobReader(repo, open));
        if (open.Count == plain.Conflicts.Count) return result;

        var left = new HashSet<Conflict>(result.Conflicts);
        var conflicts = new List<Conflict>();
        foreach (var conflict in plain.Conflicts)
        {
            if (left.Contains(conflict) || answeredKeys.Contains(MergeSession.KeyOf(conflict))) conflicts.Add(conflict);
        }
        return new MergeResult(result.Merged, conflicts, result.Blobs);
    }

    private static MergeResult MergeOf(LocalRepo repo, MergeSession session, IReadOnlyList<MergeResolution> answered) =>
        StoreMerged(repo, ComputeMerge(repo, session.Head, session.Theirs, answered));

    /// <summary>Ghi blob mới vào kho; bắt buộc trước khi lập kế hoạch áp hay tạo commit từ `result`.</summary>
    private static MergeResult StoreMerged(LocalRepo repo, MergeResult result)
    {
        foreach (var blob in result.Blobs) repo.Objects.PutBuilt(blob.Hash, ObjectKind.Blob, blob.Body);
        return result;
    }

    /// <summary>Bỏ khỏi danh sách của merge dở do bản cũ ghi những xung đột nay tự gộp được.</summary>
    internal static List<Conflict> WithoutMergeable(LocalRepo repo, List<Conflict> conflicts)
    {
        var read = BlobReader(repo, conflicts);
        return conflicts.FindAll(conflict => Merge.TryMergeContent(conflict, read) == null);
    }

    /// <summary>
    /// Đọc blob của các xung đột theo nhóm, song song (`ObjectStore.GetMany`), vì bước gộp nội dung
    /// hỏi lần lượt đúng theo thứ tự `conflicts`.
    /// </summary>
    private static Func<string, string?> BlobReader(LocalRepo repo, IReadOnlyList<Conflict> conflicts)
    {
        const int group = 300;
        var hashes = new List<string>();
        foreach (var conflict in conflicts)
        {
            if (conflict.Kind == ConflictKind.EditEdit && conflict.Base is ObjectState b
                && conflict.Ours is ObjectState o && conflict.Theirs is ObjectState t)
                hashes.AddRange(new[] { b.Blob, o.Blob, t.Blob });
        }
        var next = 0;
        var loaded = new Dictionary<string, StoredObject>();
        return hash =>
        {
            StoredObject? stored;
            while (!loaded.TryGetValue(hash, out stored) && next < hashes.Count)
            {
                var slice = hashes.GetRange(next, Math.Min(group, hashes.Count - next));
                next += slice.Count;
                var objects = repo.Objects.GetMany(slice);
                loaded.Clear();
                for (int i = 0; i < slice.Count; i++) loaded[slice[i]] = objects[i];
            }
            stored ??= repo.Objects.Get(hash);
            if (stored.Kind != ObjectKind.Blob)
                throw TreeErrors.WrongKind(hash, "blob", stored.Kind.ToString().ToLowerInvariant());
            return stored.Body;
        };
    }

    private static (Snapshot Target, List<Conflict> Remaining) ApplyResolutions(
        MergeResult merged, IReadOnlyList<MergeResolution> resolutions)
    {
        var byKey = new Dictionary<string, MergeResolution>();
        foreach (var resolution in resolutions) byKey[resolution.Key] = resolution;
        var answered = new List<(Conflict, ConflictChoice, string?)>();
        var remaining = new List<Conflict>();
        foreach (var conflict in merged.Conflicts)
        {
            if (byKey.TryGetValue(MergeSession.KeyOf(conflict), out var resolution))
                answered.Add((conflict, resolution.Choice, resolution.NewOid));
            else
                remaining.Add(conflict);
        }
        return (Merge.ResolveConflicts(merged.Merged, answered), remaining);
    }

    /// <summary>
    /// Thao tác đưa bản vẽ tới `target` trong lúc merge dở, chỉ gồm: mục trong
    /// `forced` (người dùng vừa chọn), và mục merge thay đổi (`touched`) mà bản vẽ
    /// vẫn như HEAD (chưa áp, hoặc đã bị U hoàn tác). Mọi khác biệt còn lại là chỗ
    /// người dùng tự sửa nên giữ nguyên.
    /// </summary>
    private static IReadOnlyList<WtOperation> PlanMergeStep(
        LocalRepo repo, IWorkingTree wt, StatusResult status, Snapshot target, HashSet<string> touched, HashSet<string> forced)
    {
        var differsFromHead = new HashSet<string>();
        foreach (var item in status.Items)
        {
            // Mục conflicted có mặt cả khi bản vẽ vẫn như HEAD. Merge dở của bản cũ có thể ghi là xung
            // đột một object nay tự gộp: coi nó là sửa tay thì bản gộp không bao giờ vào bản vẽ.
            if (item.Kind == StatusKind.Conflicted && item.Layer == item.OldLayer && item.Blob == item.OldBlob) continue;
            if (item.Oid != null) differsFromHead.Add(item.Oid);
            else if (item.Kind == StatusKind.LayerModified) differsFromHead.Add("layer:" + item.Layer);
        }
        var plan = ApplyPlanner.Plan(
            WithoutCopies(status, wt.ListEntities(repo.Config.TrackedLayers)), wt.ListLayers(), target, LoaderOf(repo));
        var kept = new List<WtOperation>();
        foreach (var op in plan)
        {
            var key = op.Oid ?? "layer:" + op.Key;
            if (op.Kind == WtOperationKind.CreateLayer || forced.Contains(key)
                || (touched.Contains(key) && !differsFromHead.Contains(key)))
                kept.Add(op);
        }
        return kept;
    }

    /// <summary>
    /// Bỏ bản COPY chưa commit (mang cùng oid với bản gốc) khỏi danh sách, để thao
    /// tác của oid đó luôn nhắm vào bản gốc.
    /// </summary>
    private static List<WtEntity> WithoutCopies(StatusResult status, IReadOnlyList<WtEntity> entities)
    {
        var copies = new HashSet<string>();
        foreach (var item in status.Items)
        {
            if (item.Kind == StatusKind.New && item.Oid == null && item.Handle != null) copies.Add(item.Handle);
        }
        var originals = new List<WtEntity>();
        foreach (var entity in entities)
        {
            if (!copies.Contains(entity.Handle)) originals.Add(entity);
        }
        return originals;
    }

    /// <summary>Thôi theo dõi các layer do lần merge đã hủy thêm vào, trừ layer người dùng đã vẽ lên.</summary>
    private static void UntrackEmptyLayers(LocalRepo repo, IWorkingTree wt, List<string> layers)
    {
        var changed = false;
        foreach (var key in layers)
        {
            if (wt.ListEntities(new List<string> { key }).Count > 0) continue;
            changed |= repo.Config.TrackedLayers.Remove(key);
        }
        if (changed) repo.SaveConfig();
    }

    // ---------------------------------------------------------------- branch

    /// <summary>Tạo nhánh từ HEAD. Từ chối khi nhánh đã tồn tại (không dời nhánh cũ).</summary>
    public System.Threading.Tasks.Task<string> BranchAsync(LocalRepo repo, string name, CancellationToken ct = default)
    {
        var head = repo.Refs.ReadHead().Hash;
        if (head == null)
            throw TreeErrors.InvalidSnapshot("chưa có commit");
        if (repo.Refs.ReadBranch(name) != null)
            throw TreeErrors.InvalidSnapshot("nhánh đã tồn tại: " + name);
        repo.Refs.WriteBranch(name, head, "branch " + name);
        return System.Threading.Tasks.Task.FromResult(head);
    }

    /// <summary>
    /// Xóa nhánh cục bộ. Nhánh có commit chưa gộp (`IsBranchMerged` sai) thì
    /// từ chối, trừ khi `force` (người dùng đã xác nhận), như `git branch -d/-D`.
    /// </summary>
    public static void DeleteBranch(LocalRepo repo, string name, bool force = false)
    {
        if (!force && !IsBranchMerged(repo, name))
            throw TreeErrors.InvalidSnapshot("nhánh có commit chưa gộp: " + name);
        repo.Refs.DeleteBranch(name);
    }

    /// <summary>
    /// Mọi commit của nhánh đã có trong HEAD hoặc trong `origin/&lt;nhánh&gt;`, nên xóa
    /// nhánh không làm mất đường tới commit nào. Nhánh không tồn tại thì trả true
    /// (để `RefStore.DeleteBranch` báo lỗi).
    /// </summary>
    public static bool IsBranchMerged(LocalRepo repo, string name)
    {
        var tip = repo.Refs.ReadBranch(name);
        if (tip == null) return true;
        foreach (var into in new[] { repo.Refs.ReadHead().Hash, repo.Refs.ReadRemote(name) })
        {
            if (into == null) continue;
            if (into == tip) return true;
            if (repo.Objects.Has(into) && CommitGraph.IsAncestor(tip, into, ParentsOf(repo))) return true;
        }
        return false;
    }

    /// <summary>
    /// Chuyển nhánh: từ chối khi working copy bẩn chồng lên nội dung sẽ bị ghi;
    /// áp cây nhánh đích, đổi HEAD, ghi điểm đồng bộ. Nhánh chỉ có ở `origin/*` thì tạo nhánh
    /// cục bộ từ đó.
    /// </summary>
    public async System.Threading.Tasks.Task<string> SwitchAsync(LocalRepo repo, IWorkingTree wt, string name, CancellationToken ct = default)
    {
        wt = WorkingTreeScan.Of(wt); // cả lệnh chỉ quét bản vẽ một lần
        RejectWhileMerging(repo);
        var (target, remoteOnly) = FindBranch(repo, name);
        var head = repo.Refs.ReadHead();
        if (head.Hash == target)
        {
            if (remoteOnly) repo.Refs.WriteBranch(name, target, "branch " + name + " từ origin/" + name);
            repo.Refs.SetHeadToBranch(name, "switch " + name);
            return target;
        }
        var status = StatusService.Compute(repo, wt);
        var targetSnapshot = repo.LoadSnapshot(target);
        var plan = ApplyPlanner.Plan(
            wt.ListEntities(repo.Config.TrackedLayers), wt.ListLayers(), targetSnapshot, LoaderOf(repo));
        plan = GuardDirty(status, plan, DirtyRule.KeepUnsupported, TouchedKeys(repo, head.Hash, targetSnapshot));
        wt.ApplyOperations(plan);
        TrackNewLayers(repo, head.Hash, targetSnapshot);
        if (remoteOnly) repo.Refs.WriteBranch(name, target, "branch " + name + " từ origin/" + name);
        repo.Refs.SetHeadToBranch(name, "switch " + name);
        wt.WriteSyncCommit(target);
        repo.WriteSync(new SyncState { Commit = target });
        RebuildIndex(repo, wt);
        await System.Threading.Tasks.Task.CompletedTask.ConfigureAwait(false);
        return target;
    }

    // ---------------------------------------------------------------- local

    /// <summary>
    /// Commit cục bộ từ working tree: status → put blob → dựng snapshot theo
    /// lựa chọn → commit → ghi điểm đồng bộ. `selectedIds` null nghĩa là tất cả
    /// (trừ unsupported/conflicted).
    /// </summary>
    public async System.Threading.Tasks.Task<string> CommitAsync(
        LocalRepo repo, IWorkingTree wt, IReadOnlyCollection<string>? selectedIds, string message, CommitAuthor author, CancellationToken ct = default)
    {
        wt = WorkingTreeScan.Of(wt); // cả lệnh chỉ quét bản vẽ một lần
        RejectWhileMerging(repo);
        var head = repo.Refs.ReadHead();
        var headSnapshot = head.Hash == null ? EmptySnapshot() : repo.LoadSnapshot(head.Hash);
        var status = StatusService.Compute(repo, wt);
        var ids = new HashSet<string>();
        if (selectedIds == null)
        {
            foreach (var item in status.Items)
            {
                if (item.Kind != StatusKind.Unsupported && item.Kind != StatusKind.Conflicted)
                    ids.Add(item.Id);
            }
        }
        else
        {
            ids.UnionWith(selectedIds);
        }
        var byHandle = IndexEntities(wt, repo);
        foreach (var item in status.Items)
        {
            if (!ids.Contains(item.Id)) continue;
            if ((item.Kind == StatusKind.New || item.Kind == StatusKind.Modified || item.Kind == StatusKind.Moved) && item.Handle != null)
            {
                if (byHandle.TryGetValue(item.Handle, out var entity) && entity.TryGetBlob(out var blobBody, out var blobHash, out _))
                    repo.Objects.PutBuilt(blobHash, ObjectKind.Blob, blobBody);
            }
        }
        var merged = CommitSelector.BuildSnapshot(headSnapshot, status.Items, ids);
        AssignNewOids(wt, status, ids, merged, byHandle, headSnapshot);
        var extra = new List<string>();
        var hash = repo.CreateCommit(merged, extra, author, message, Reflog.NowUtc(), "commit");
        wt.WriteSyncCommit(hash);
        repo.WriteSync(new SyncState { Commit = hash });
        RebuildIndex(repo, wt);
        await System.Threading.Tasks.Task.CompletedTask.ConfigureAwait(false);
        return hash;
    }

    /// <summary>
    /// Gán `oid` cho object mới ngay trong bản vẽ, nếu không lần
    /// status sau vẫn thấy `new` và commit sau sẽ trùng lặp. Một lần ghi duy
    /// nhất (`AssignOids`); từ điển `(layer, blob) → hàng đợi oid` thay cho
    /// vòng quét O(n²); object đã có đúng `oid` thì bỏ qua.
    /// </summary>
    internal static void AssignNewOids(
        IWorkingTree wt,
        StatusResult status,
        HashSet<string> selected,
        Snapshot merged,
        Dictionary<string, WtEntity> byHandle,
        Snapshot head)
    {
        // Oid đã có trong HEAD không gán lại; hàng đợi theo (layer, blob) để
        // hai object giống hệt nhau vẫn nhận hai oid khác nhau.
        var usedOids = new HashSet<string>();
        foreach (var pair in head.Objects) usedOids.Add(pair.Key);
        var queueByContent = new Dictionary<(string Layer, string Blob), Queue<string>>();
        foreach (var pair in merged.Objects)
        {
            if (!queueByContent.TryGetValue((pair.Value.Layer, pair.Value.Blob), out var queue))
            {
                queue = new Queue<string>();
                queueByContent[(pair.Value.Layer, pair.Value.Blob)] = queue;
            }
            queue.Enqueue(pair.Key);
        }
        var assignments = new List<KeyValuePair<string, string>>();
        foreach (var item in status.Items)
        {
            var handle = item.Handle;
            if (handle == null || !selected.Contains(item.Id) || item.Kind != StatusKind.New) continue;
            if (item.Layer == null || item.Blob == null) continue;
            if (!queueByContent.TryGetValue((item.Layer, item.Blob), out var queue)) continue;
            string? chosen = null;
            while (queue.Count > 0)
            {
                var candidate = queue.Dequeue();
                if (usedOids.Add(candidate)) { chosen = candidate; break; }
            }
            if (chosen == null) continue;
            // Object đã có đúng oid (vd commit trước gán dở): bỏ qua ghi.
            if (byHandle.TryGetValue(handle, out var entity) && entity.Oid == chosen) continue;
            assignments.Add(new KeyValuePair<string, string>(handle, chosen));
        }
        if (assignments.Count > 0) wt.AssignOids(assignments);
    }

    /// <summary>Đưa mục được chọn về trạng thái HEAD (dùng `RevertService`).</summary>
    public async System.Threading.Tasks.Task<IReadOnlyList<WtOperation>> RevertAsync(
        LocalRepo repo, IWorkingTree wt, IReadOnlyList<string> selectedIds, CancellationToken ct = default)
    {
        wt = WorkingTreeScan.Of(wt); // cả lệnh chỉ quét bản vẽ một lần
        var status = StatusService.Compute(repo, wt);
        var ops = RevertService.Revert(repo, wt, status.Items, selectedIds);
        wt.ApplyOperations(ops);
        await System.Threading.Tasks.Task.CompletedTask.ConfigureAwait(false);
        return ops;
    }

    // ---------------------------------------------------------------- nen

    private PullResult FastForward(
        LocalRepo repo, IWorkingTree wt, string branch, string remoteHash)
    {
        var status = StatusService.Compute(repo, wt);
        var previousHead = repo.Refs.ReadHead().Hash;
        var target = repo.LoadSnapshot(remoteHash);
        var plan = ApplyPlanner.Plan(
            wt.ListEntities(repo.Config.TrackedLayers), wt.ListLayers(), target, LoaderOf(repo));
        plan = GuardDirty(status, plan, DirtyRule.KeepUnsupported, TouchedKeys(repo, previousHead, target));
        wt.ApplyOperations(plan);
        TrackNewLayers(repo, previousHead, target);
        repo.Refs.WriteBranch(branch, remoteHash, "fast-forward");
        wt.WriteSyncCommit(remoteHash);
        repo.WriteSync(new SyncState { Commit = remoteHash });
        RebuildIndex(repo, wt);
        return new PullResult(PullOutcome.FastForward, remoteHash, null);
    }

    private PullResult MergeInto(
        LocalRepo repo, IWorkingTree wt, CommitAuthor author, string message, string headHash, string theirsHash)
    {
        var result = StoreMerged(repo, ComputeMerge(repo, headHash, theirsHash));

        // Kiểm việc dở TRƯỚC khi tạo commit hay ghi MERGE_HEAD.
        var status = StatusService.Compute(repo, wt);
        var touched = TouchedKeys(repo, headHash, result.Merged);
        // Object xung đột giữ bản của mình nên không khác HEAD, nhưng bước giải sẽ ghi lên nó.
        foreach (var conflict in result.Conflicts) touched.Add(MergeSession.KeyOf(conflict));
        var plan = GuardDirty(status,
            ApplyPlanner.Plan(WithoutCopies(status, wt.ListEntities(repo.Config.TrackedLayers)),
                wt.ListLayers(), result.Merged, LoaderOf(repo)),
            DirtyRule.KeepAll, touched);
        if (result.Conflicts.Count == 0)
        {
            var commit = repo.WriteCommitObject(result.Merged, new List<string> { theirsHash }, author, message, Reflog.NowUtc());
            ApplyPlanAndSync(repo, wt, result.Merged, plan, commit, commit, "merge", headHash);
            return new PullResult(PullOutcome.Merged, commit, null);
        }
        // Trạng thái merge ghi trước khi áp: sập giữa chừng thì bản vẽ đã gộp không bị
        // hiểu nhầm là việc của mình. `MERGE_HEAD` ghi sau cùng (xem `ClearMergeState`).
        repo.WriteMergeProgress(new MergeProgress
        {
            Head = headHash,
            Theirs = theirsHash,
            AddedLayers = NewLayers(repo, headHash, result.Merged),
        });
        repo.WriteConflicts(new List<Conflict>(result.Conflicts));
        repo.WriteMergeHead(theirsHash);
        try
        {
            wt.ApplyOperations(plan);
        }
        catch
        {
            repo.ClearMergeState();
            throw;
        }
        TrackNewLayers(repo, headHash, result.Merged);
        return new PullResult(PullOutcome.Conflicts, headHash,
            new MergeSession(repo.MergeBase(headHash, theirsHash) ?? EmptyRoot(repo), headHash, theirsHash, new List<Conflict>(result.Conflicts)));
    }

    private void ApplyAndSync(
        LocalRepo repo, IWorkingTree wt, string newHead, string syncCommit, string note, string? previousHead = null)
    {
        var snapshot = repo.LoadSnapshot(newHead);
        var plan = ApplyPlanner.Plan(
            wt.ListEntities(repo.Config.TrackedLayers), wt.ListLayers(), snapshot, LoaderOf(repo));
        ApplyPlanAndSync(repo, wt, snapshot, plan, newHead, syncCommit, note, previousHead);
    }

    private static void ApplyPlanAndSync(
        LocalRepo repo, IWorkingTree wt, Snapshot snapshot, IReadOnlyList<WtOperation> plan,
        string newHead, string syncCommit, string note, string? previousHead, bool finishesMerge = false)
    {
        wt.ApplyOperations(plan);
        if (previousHead != null) TrackNewLayers(repo, previousHead, snapshot);
        wt.WriteSyncCommit(syncCommit);
        // Áp xong mới dời HEAD: áp lỗi thì HEAD, `MERGE_HEAD` và bản vẽ còn như cũ, chạy lại được.
        if (repo.Refs.ReadHead().Hash != newHead) repo.MoveHead(newHead, note);
        if (finishesMerge) repo.ClearMergeState();
        repo.WriteSync(new SyncState { Commit = syncCommit });
        RebuildIndex(repo, wt);
    }

    /// <summary>Số object chặn nêu tên trong lời từ chối; còn lại chỉ đếm.</summary>
    private const int DirtyOverlapListLimit = 10;

    /// <summary>Việc dở không bị cây đích đụng tới thì được giữ lại (bỏ khỏi kế hoạch) hay chặn.</summary>
    private enum DirtyRule
    {
        /// <summary>
        /// Chỉ giữ entity `unsupported` có oid: nó không commit hay revert được,
        /// nên chặn thì người dùng không có lối ra, còn áp thì mất entity.
        /// </summary>
        KeepUnsupported,

        /// <summary>Giữ mọi việc dở không liên quan (gộp ba chiều).</summary>
        KeepAll,
    }

    /// <summary>Khóa của những gì cây đích đổi so với HEAD: `oid` và `layer:KEY`.</summary>
    private static HashSet<string> TouchedKeys(LocalRepo repo, string? headHash, Snapshot target)
    {
        var diff = Diff.DiffSnapshots(headHash == null ? EmptySnapshot() : repo.LoadSnapshot(headHash), target);
        var touched = new HashSet<string>();
        foreach (var change in diff.Changes) touched.Add(change.Oid);
        foreach (var change in diff.LayerChanges) touched.Add("layer:" + change.Layer);
        return touched;
    }

    /// <summary>
    /// Từ chối khi thay đổi chưa commit chồng lên thao tác sẽ áp; trả kế hoạch đã
    /// bỏ các thao tác trên việc dở được giữ lại (`rule`, `touched`). Gom đủ mọi
    /// mục chặn rồi mới ném, để người dùng biết hết những gì cần commit hoặc
    /// revert (CG_SWITCH, CG_PULL, CG_MERGE): nêu tối đa 10 mục đầu và tổng số.
    /// </summary>
    private static IReadOnlyList<WtOperation> GuardDirty(
        StatusResult status, IReadOnlyList<WtOperation> plan, DirtyRule rule, HashSet<string>? touched)
    {
        var unsupportedOids = new HashSet<string>();
        var dirtyOids = new HashSet<string>();
        var dirtyHandles = new HashSet<string>();
        var dirtyLayers = new HashSet<string>();
        foreach (var item in status.Items)
        {
            if (item.Kind == StatusKind.Conflicted) continue;
            if (item.Kind == StatusKind.Unsupported)
            {
                if (item.Oid != null) unsupportedOids.Add(item.Oid);
                continue;
            }
            if (item.Oid != null) dirtyOids.Add(item.Oid);
            if (item.Handle != null) dirtyHandles.Add(item.Handle);
            if (item.Kind == StatusKind.LayerModified && item.Layer != null) dirtyLayers.Add(item.Layer);
        }
        var blocking = new List<string>();
        var seen = new HashSet<string>();
        var kept = new List<WtOperation>();
        foreach (var op in plan)
        {
            string? label = null;
            var unsupported = op.Oid != null && unsupportedOids.Contains(op.Oid);
            if (unsupported)
                label = op.Oid;
            else if (op.Oid != null && dirtyOids.Contains(op.Oid))
                label = op.Oid;
            else if (op.Handle != null && dirtyHandles.Contains(op.Handle))
                label = "handle " + op.Handle;
            else if ((op.Kind == WtOperationKind.CreateLayer || op.Kind == WtOperationKind.UpdateLayerProps) && op.Key != null && dirtyLayers.Contains(op.Key))
                label = "layer " + op.Key;
            if (label == null)
            {
                kept.Add(op);
                continue;
            }
            var canKeep = rule == DirtyRule.KeepAll || (rule == DirtyRule.KeepUnsupported && unsupported);
            if (canKeep && touched != null && !touched.Contains(op.Oid ?? "layer:" + op.Key)) continue;
            if (seen.Add(label)) blocking.Add(label);
        }
        if (blocking.Count == 0) return kept;
        string message;
        if (blocking.Count <= DirtyOverlapListLimit)
        {
            message = "bản vẽ có thay đổi chưa commit trùng vào " + string.Join(", ", blocking);
        }
        else
        {
            message = "bản vẽ có thay đổi chưa commit trùng vào " + blocking.Count + " mục, "
                + DirtyOverlapListLimit + " mục đầu: "
                + string.Join(", ", blocking.GetRange(0, DirtyOverlapListLimit))
                + " (và " + (blocking.Count - DirtyOverlapListLimit) + " mục khác)";
        }
        throw new CoreException(CoreErrorCode.DirtyConflict, message,
            new Dictionary<string, object?> { ["count"] = blocking.Count, ["items"] = blocking });
    }

    /// <summary>
    /// Theo dõi các layer mà cây đích mang tới lần đầu (chưa có trong cây
    /// `previousHead`), như clone theo dõi mọi layer của HEAD. Cần vì status
    /// coi object của HEAD không còn thấy trên layer được theo dõi là deleted:
    /// không có bước này, pull về layer mới của người khác thì commit
    /// sau sẽ xóa object của họ. Layer đã có trong `previousHead` mà không được
    /// theo dõi là layer người dùng đã CG_UNTRACK, nên giữ nguyên.
    /// </summary>
    private static void TrackNewLayers(LocalRepo repo, string? previousHead, Snapshot target)
    {
        var added = NewLayers(repo, previousHead, target);
        if (added.Count == 0) return;
        repo.Config.TrackedLayers.AddRange(added);
        repo.SaveConfig();
    }

    /// <summary>Layer của cây đích chưa có trong `previousHead` và chưa được theo dõi.</summary>
    private static List<string> NewLayers(LocalRepo repo, string? previousHead, Snapshot target)
    {
        var previous = previousHead == null ? EmptySnapshot() : repo.LoadSnapshot(previousHead);
        var added = new List<string>();
        foreach (var key in target.Layers.Keys)
        {
            if (!previous.Layers.ContainsKey(key) && !repo.Config.TrackedLayers.Contains(key)) added.Add(key);
        }
        return added;
    }

    private static void RebuildIndex(LocalRepo repo, IWorkingTree wt)
    {
        var layers = wt.ListLayers();
        var layerKeys = new List<string>(layers.Keys);
        var index = new Dictionary<string, IndexEntry>();
        Dictionary<string, IndexEntry>? previous = null;
        foreach (var entity in wt.ListEntities(layerKeys))
        {
            if (entity.Oid == null) continue;
            var blob = entity.BlobHash ?? string.Empty;
            long? handle = null;
            if (long.TryParse(entity.Handle, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                handle = parsed;
            if (index.TryGetValue(entity.Oid, out var other))
            {
                // Bản COPY chưa commit còn mang oid của bản gốc: index phải trỏ vào bản gốc.
                previous ??= repo.ReadIndex();
                previous.TryGetValue(entity.Oid, out var known);
                if (known?.Handle != null && other.Handle == known.Handle) continue;
                if ((known?.Handle == null || handle != known.Handle) && other.Handle <= handle) continue;
            }
            index[entity.Oid] = new IndexEntry { Handle = handle, Layer = entity.LayerKey, Blob = blob };
        }
        repo.WriteIndex(index);
    }

    private static Dictionary<string, WtEntity> IndexEntities(IWorkingTree wt, LocalRepo repo)
    {
        var result = new Dictionary<string, WtEntity>();
        foreach (var entity in wt.ListEntities(new List<string>(repo.Config.TrackedLayers)))
        {
            if (entity.Handle != null && !result.ContainsKey(entity.Handle))
                result[entity.Handle] = entity;
        }
        return result;
    }

    private static string DefaultNewOid() => Guid.NewGuid().ToString("D");

    private static Func<string, string?> LoaderOf(LocalRepo repo)
    {
        return hash => repo.Objects.Has(hash) ? repo.Objects.Get(hash).Body : null;
    }

    private static Func<string, IReadOnlyList<string>> ParentsOf(LocalRepo repo)
    {
        return hash => repo.ReadCommit(hash).Parents;
    }

    private static Snapshot EmptySnapshot()
    {
        return new Snapshot(
            new SortedDictionary<string, LayerInfo>(Utf8StringComparer.Instance),
            new SortedDictionary<string, SnapshotObject>(Utf8StringComparer.Instance));
    }

    private static string EmptyRoot(LocalRepo repo)
    {
        var built = TreeBuilder.BuildTree(EmptySnapshot());
        foreach (var treeObject in built.Objects)
            repo.Objects.Put(treeObject.Kind, treeObject.Body);
        return built.Root;
    }

    private static RemoteConfig RemoteOf(LocalRepo repo)
    {
        if (repo.Config.Remote == null)
            throw TreeErrors.InvalidSnapshot("kho bản vẽ chưa có remote");
        return repo.Config.Remote;
    }

    /// <summary>
    /// Commit đã có đủ object, để làm `have` khi fetch: HEAD, các nhánh, và `origin/*`. Phải kèm
    /// `origin/*`: máy chủ bỏ qua hash nó không biết, nên khi HEAD chưa push thì chỉ `origin/*` cho
    /// nó biết ta đã có lịch sử cũ. Object của một commit được ghi trước chính commit (protocol §5
    /// bước 4), nên có tệp commit là có đủ; kho clone bằng bản cũ có tên `origin/*` mà thiếu object.
    /// </summary>
    private static List<string> CollectLocalHeads(LocalRepo repo)
    {
        var heads = new HashSet<string>();
        var head = repo.Refs.ReadHead().Hash;
        if (head != null) heads.Add(head);
        foreach (var branch in repo.Refs.ListBranches())
        {
            var hash = repo.Refs.ReadBranch(branch);
            if (hash != null) heads.Add(hash);
        }
        foreach (var remote in repo.Refs.ListRemotes())
        {
            var hash = repo.Refs.ReadRemote(remote);
            if (hash != null && repo.Objects.Has(hash)) heads.Add(hash);
        }
        return new List<string>(heads);
    }

    /// <summary>Object cần hỏi server (theo thứ tự gửi) và các commit chưa gửi.</summary>
    private sealed class UnsentSet
    {
        public List<string> Objects = new List<string>();
        public List<string> Commits = new List<string>();
    }

    /// <summary>
    /// Kiểm trước: trong các khóa layer, những layer có chủ mà người gọi không
    /// thuộc chủ đó. KHÔNG BAO GIỜ làm hỏng việc chính: mất mạng, hết hạn 8 giây, server cũ
    /// chưa có endpoint, hay lỗi bất kỳ đều trả danh sách rỗng. Chỉ việc người dùng hủy mới ném.
    /// </summary>
    public async System.Threading.Tasks.Task<IReadOnlyList<ForeignLayerInfo>> CheckForeignLayersAsync(
        LocalRepo repo, IReadOnlyCollection<string> layerKeys, CancellationToken ct = default)
    {
        var none = new List<ForeignLayerInfo>();
        if (layerKeys.Count == 0 || repo.Config.Remote == null) return none;
        var remote = repo.Config.Remote;
        using (var limited = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limited.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                return await _client.CheckLayerOwnersAsync(remote.Owner, remote.Repo, new List<string>(layerKeys), limited.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                ct.ThrowIfCancellationRequested();
                return none;
            }
        }
    }

    /// <summary>
    /// Liệt kê object cần gửi: đi lùi từ HEAD cho tới commit server đã có,
    /// thu tree và blob mà các commit chưa có tham chiếu (protocol §6.7 bước 2).
    /// </summary>
    private async System.Threading.Tasks.Task<UnsentSet> CollectUnsentAsync(LocalRepo repo, RemoteConfig remote, string head, CancellationToken ct)
    {
        var unknown = new List<string>();
        var commits = new Dictionary<string, CommitBody>();
        var visited = new HashSet<string>();
        var stack = new List<string> { head };
        while (stack.Count > 0)
        {
            var hash = stack[stack.Count - 1];
            stack.RemoveAt(stack.Count - 1);
            if (!visited.Add(hash)) continue;
            var missing = await _client.HasObjectsAsync(remote.Owner, remote.Repo, new List<string> { hash }, ct, _ui.Progress).ConfigureAwait(false);
            if (missing.Count == 0) continue;
            unknown.Add(hash);
            var body = repo.ReadCommit(hash);
            commits[hash] = body;
            foreach (var parent in body.Parents)
                stack.Add(parent);
        }

        // So cây của từng commit với cây của các cha, cha trước con: cây của cha thì server đã
        // có đủ (nhận commit nào là có đủ cây của nó, protocol §3) hoặc đã liệt kê ở vòng trước. Đi theo
        // cây đã lưu và chỉ đọc nhánh khác nhau: không dựng lại cây (và băm lại) chỉ để biết mã băm.
        var ordered = ParentsFirst(unknown, commits);
        var seen = new HashSet<string>();
        var roots = new List<string>();
        var layers = new List<string>();
        var buckets = new List<string>();
        var all = new List<string>();
        foreach (var commitHash in ordered)
        {
            var body = commits[commitHash];
            var old = ParentTrees(repo, body, commits);
            if (old.Contains(body.Tree) || !seen.Add(body.Tree)) continue;
            var fresh = new List<string> { body.Tree };
            roots.AddRange(fresh);
            fresh = NewChildren(repo, fresh, ref old, seen, ct, tree => TreeReader.ReadRoot(tree.Key, _ => tree.Value).Layers);
            layers.AddRange(fresh);
            fresh = NewChildren(repo, fresh, ref old, seen, ct, tree => TreeReader.ReadLayer(tree.Key, _ => tree.Value).Buckets);
            buckets.AddRange(fresh);
            fresh = NewChildren(repo, fresh, ref old, seen, ct, tree => TreeReader.ReadBucket(tree.Key, _ => tree.Value).Objects);
            all.AddRange(fresh);
        }
        // Thứ tự gửi của spec/protocol.md §3.
        all.AddRange(buckets);
        all.AddRange(layers);
        all.AddRange(roots);
        all.AddRange(ordered);
        return new UnsentSet { Objects = all, Commits = unknown };
    }

    /// <summary>Cây gốc của các commit cha. Kho cục bộ không đọc được commit cha thì bỏ qua cha đó.</summary>
    private static List<string> ParentTrees(LocalRepo repo, CommitBody commit, Dictionary<string, CommitBody> commits)
    {
        var trees = new List<string>();
        foreach (var parent in commit.Parents)
        {
            try
            {
                trees.Add((commits.TryGetValue(parent, out var known) ? known : repo.ReadCommit(parent)).Tree);
            }
            catch (CoreException)
            {
            }
        }
        return trees;
    }

    /// <summary>
    /// Xuống một mức: con của `fresh` mà `old` (cây của các cha) không có và chưa liệt kê. `old` đổi
    /// thành các con của nó không còn ở phía mới, tức những nhánh đã sửa hay xóa. Bỏ sót ở `old` chỉ
    /// làm hỏi thừa, nên kho cục bộ thiếu cây cũ thì coi như không biết gì và liệt kê đủ.
    /// </summary>
    private static List<string> NewChildren(
        LocalRepo repo, List<string> fresh, ref List<string> old, HashSet<string> seen, CancellationToken ct,
        Func<KeyValuePair<string, StoredObject>, IReadOnlyList<KeyValuePair<string, string>>> childrenOf)
    {
        if (fresh.Count == 0) return new List<string>();
        var children = ReadChildren(repo, fresh, ct, childrenOf);
        var known = new HashSet<string>();
        try
        {
            known = ReadChildren(repo, old, ct, childrenOf);
        }
        catch (CoreException)
        {
        }
        old = new List<string>(known);
        old.RemoveAll(children.Contains);
        var result = new List<string>();
        foreach (var child in children)
        {
            if (!known.Contains(child) && seen.Add(child)) result.Add(child);
        }
        return result;
    }

    /// <summary>Mã băm con của các object cây `parents`.</summary>
    private static HashSet<string> ReadChildren(
        LocalRepo repo, List<string> parents, CancellationToken ct,
        Func<KeyValuePair<string, StoredObject>, IReadOnlyList<KeyValuePair<string, string>>> childrenOf)
    {
        const int group = 500;
        var children = new HashSet<string>();
        for (int from = 0; from < parents.Count; from += group)
        {
            var slice = parents.GetRange(from, Math.Min(group, parents.Count - from));
            var stored = repo.Objects.GetMany(slice, ct);
            for (int i = 0; i < slice.Count; i++)
            {
                foreach (var child in childrenOf(new KeyValuePair<string, StoredObject>(slice[i], stored[i])))
                    children.Add(child.Value);
            }
        }
        return children;
    }

    /// <summary>Xếp commit cha trước commit con (cha ngoài danh sách thì máy chủ đã có).</summary>
    private static List<string> ParentsFirst(List<string> unknown, Dictionary<string, CommitBody> commits)
    {
        var result = new List<string>(unknown.Count);
        var opened = new HashSet<string>();
        var closed = new HashSet<string>();
        var stack = new Stack<string>();
        foreach (var start in unknown)
        {
            stack.Push(start);
            while (stack.Count > 0)
            {
                var hash = stack.Peek();
                if (opened.Add(hash))
                {
                    foreach (var parent in commits[hash].Parents)
                    {
                        if (commits.ContainsKey(parent) && !opened.Contains(parent)) stack.Push(parent);
                    }
                    continue;
                }
                stack.Pop();
                if (closed.Add(hash)) result.Add(hash);
            }
        }
        return result;
    }

    private static string? FindRef(RefsResponse refs, string name)
    {
        foreach (var r in refs.Refs)
        {
            if (r.Name == name) return r.Commit;
        }
        return null;
    }

    private static string ShortName(string full)
    {
        const string heads = "refs/heads/";
        const string remotes = "refs/remotes/origin/";
        if (full.StartsWith(heads)) return full.Substring(heads.Length);
        if (full.StartsWith(remotes)) return full.Substring(remotes.Length);
        return full;
    }
}
