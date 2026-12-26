using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Wt;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Bài 9 bước của P5-08 (suite `smoke`, mặc định): config → login → clone
    /// `mo-than-a/hien-trang` → status sạch → dời 1 entity layer NHA (status
    /// đúng 1 modified) → commit → push → fetch → pull UpToDate. Bước lỗi thì
    /// dừng. Chuyển nguyên từ `SelfTestCommand`, không đổi hành vi.
    /// </summary>
    internal static class SmokeSuite
    {
        internal static async Task RunAsync(Document doc, SelfTestConfig cfg)
        {
            var steps = new List<StepResult>();
            DateTimeOffset started = DateTimeOffset.Now;
            LocalRepo repo = null!;
            string commitId = string.Empty;
            CommitAuthor author = new CommitAuthor(0, string.Empty);

            bool ok = await SelfTestCommand.ConfigAndLoginAsync(steps, cfg, a => author = a).ConfigureAwait(false);

            if (ok)
            {
                ok = await SelfTestRunner.StepAsync(steps, "clone", cfg, async ct =>
                {
                    await SelfTestCommand.EnsureExpectedDrawingOpenAsync(doc, cfg.DwgPath).ConfigureAwait(false);
                    string repoDir = cfg.DwgPath + ".cadgit";
                    if (Directory.Exists(repoDir)) Directory.Delete(repoDir, true);
                    using (var client = new CadGitClient(cfg.ServerUrl, cfg.Token))
                    {
                        RepoInfo info = await client.GetRepoAsync(cfg.Owner, cfg.Repo, ct).ConfigureAwait(false);
                        repo = LocalRepo.Init(repoDir, new RepoConfig
                        {
                            Remote = null,
                            TrackedLayers = new List<string>(),
                            Units = info.Units,
                            AutoSave = true,
                            Format = 1,
                        });
                        var ui = new CloneCommand.CollectingSyncUi();
                        string head = await CloneCommand.FetchCloneAsync(
                            client, repo, cfg.Owner, cfg.Repo, info, ct, ui).ConfigureAwait(false);
                        var target = repo;
                        await SelfTestRunner.RunOnUiAndWaitCommandAsync(doc, "QSAVE", cfg.StepTimeoutSeconds, () =>
                            CloneCommand.ApplyCloneToDrawing(doc, target, head, cfg.Owner, cfg.Repo,
                                info.DefaultBranch, false))
                            .ConfigureAwait(false);
                        foreach (string warning in ui.Warnings)
                            CadGitLog.Warn("SELFTEST clone: " + warning);
                    }
                }).ConfigureAwait(false);
            }

            if (ok)
            {
                ok = await SelfTestRunner.StepAsync(steps, "status-clean", cfg, async ct =>
                {
                    int count = await UiThread.InvokeAsync(() =>
                    {
                        var tree = new AcadWorkingTree(doc.Database);
                        return StatusService.Compute(repo, tree).Items.Count;
                    }).ConfigureAwait(false);
                    if (count != 0)
                        throw new InvalidOperationException("status sau clone phải 0 mục, được " + count);
                }).ConfigureAwait(false);
            }

            if (ok)
            {
                ok = await SelfTestRunner.StepAsync(steps, "modify-status", cfg, async ct =>
                {
                    var moved = await UiThread.InvokeAsync(() => MoveOneOnLayer(doc, "NHA", repo))
                        .ConfigureAwait(false);
                    commitId = moved.CommitId;
                    if (moved.ModifiedCount != 1)
                        throw new InvalidOperationException(
                            "status sau khi dời phải đúng 1 modified, được " + moved.ModifiedCount
                            + " (tổng " + moved.Total + " mục, handle " + moved.Handle + ")");
                }).ConfigureAwait(false);
            }

            if (ok)
            {
                ok = await SelfTestRunner.StepAsync(steps, "commit", cfg, async ct =>
                {
                    if (string.IsNullOrEmpty(commitId))
                        throw new InvalidOperationException("chưa có id mục để commit");
                    var who = author;
                    // CommitSelected ghi NOD của bản vẽ: phải nằm trong LockDocument
                    // (khi người dùng gõ CG_COMMIT thì AutoCAD tự khóa; ở đây là ngữ
                    // cảnh ứng dụng nên tự khóa). Khối using đóng TRƯỚC khi action
                    // trả về; QSAVE do SendStringToExecute xếp hàng nên chạy sau khi
                    // khóa đã nhả.
                    await SelfTestRunner.RunOnUiAndWaitCommandAsync(doc, "QSAVE", cfg.StepTimeoutSeconds, () =>
                    {
                        using (doc.LockDocument())
                        {
                            CommitCommand.CommitSelected(doc, repo, new[] { commitId },
                                "smoke: dời 1 object layer NHA", who);
                        }
                    }).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }

            if (ok)
            {
                ok = await SelfTestRunner.StepAsync(steps, "push", cfg, async ct =>
                {
                    using (var client = new CadGitClient(cfg.ServerUrl, cfg.Token))
                    {
                        var service = new SyncService(client, NullSyncUi.Instance);
                        await FetchPushCommands.PushCore(service, repo, ct).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }

            if (ok)
            {
                ok = await SelfTestRunner.StepAsync(steps, "fetch", cfg, async ct =>
                {
                    using (var client = new CadGitClient(cfg.ServerUrl, cfg.Token))
                    {
                        var service = new SyncService(client, NullSyncUi.Instance);
                        await FetchPushCommands.FetchCore(
                            service, repo, cfg.Owner, cfg.Repo, ct).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }

            if (ok)
            {
                ok = await SelfTestRunner.StepAsync(steps, "pull", cfg, async ct =>
                {
                    using (var client = new CadGitClient(cfg.ServerUrl, cfg.Token))
                    {
                        var service = new SyncService(client, NullSyncUi.Instance);
                        await service.FetchAsync(repo, cfg.Owner, cfg.Repo, ct).ConfigureAwait(false);
                        var who = author;
                        PullResult pull = await UiThread.InvokeAsync(() =>
                            PullCommand.ApplyPullCore(doc, repo, who, true)).ConfigureAwait(false);
                        if (pull.Outcome != PullOutcome.UpToDate)
                            throw new InvalidOperationException("pull phải UpToDate, được " + pull.Outcome);
                    }
                }).ConfigureAwait(false);
            }

            // Bộ dò chạy suốt bài; nếu có tín hiệu sai luồng/ngoại lệ thì bài
            // vẫn FAIL dù 9 bước đều xanh (script cũng đọc log để chắc chắn).
            if (!SelfTestRunner.AddDiagnostics(steps)) ok = false;

            SelfTestRunner.WriteResult(cfg, steps, null, ok, started);
        }

        /// <summary>
        /// Dời một entity hỗ trợ của layer NHA bằng API AutoCAD trong
        /// `LockDocument`, rồi trả trạng thái ngay sau đó.
        /// </summary>
        private static (string Handle, string CommitId, int ModifiedCount, int Total) MoveOneOnLayer(
            Document doc, string layerName, LocalRepo repo)
        {
            UiThread.AssertOnUiThread("SelfTest.MoveOneOnLayer");
            string handle = string.Empty;
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var modelId = SymbolUtilityServices.GetBlockModelSpaceId(doc.Database);
                var model = (BlockTableRecord)tr.GetObject(modelId, OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity entity)) continue;
                    var layer = (LayerTableRecord)tr.GetObject(entity.LayerId, OpenMode.ForRead);
                    if (!string.Equals(layer.Name, layerName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (AcadReader.Read(entity, tr).Unsupported) continue;
                    entity.UpgradeOpen();
                    entity.TransformBy(Matrix3d.Displacement(new Vector3d(1.0, 1.0, 0.0)));
                    handle = entity.Handle.ToString();
                    break;
                }
                tr.Commit();
            }
            if (handle.Length == 0)
                throw new InvalidOperationException("không có entity hỗ trợ trên layer " + layerName);

            var tree = new AcadWorkingTree(doc.Database);
            StatusResult status = StatusService.Compute(repo, tree);
            var modified = status.Items.Where(item => item.Kind == StatusKind.Modified).ToList();
            string commitId = modified.Count == 1 ? modified[0].Id : string.Empty;
            return (handle, commitId, modified.Count, status.Items.Count);
        }
    }
}
