using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadGit.AutoCAD.Commands;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.AutoCAD.Wt;
using CadGit.Core;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using CadGit.Core.Sync;
using CadGit.Core.Wt;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.SelfTest
{
    /// <summary>
    /// Ngữ cảnh một kịch bản: mở bản vẽ riêng, gọi
    /// phần "làm" của lệnh thật trên luồng chính trong `LockDocument` của đúng
    /// tài liệu, đóng bản vẽ ở cuối. Không giữ khóa qua lời gọi HTTP.
    ///
    /// Suite `multi` có hai vai: A là tài khoản chính (`Token`, `Author`), B là
    /// tài khoản thứ hai (`TokenB`, `AuthorB`). Mỗi lời gọi mạng nhận token của
    /// đúng vai, không đụng token chung của plugin.
    /// </summary>
    internal sealed class Ctx
    {
        private readonly SelfTestConfig _cfg;
        private readonly string _id;
        private readonly List<Document> _opened = new List<Document>();

        public Ctx(SelfTestConfig cfg, string id, CommitAuthor author, CommitAuthor? authorB = null)
        {
            _cfg = cfg;
            _id = id;
            Author = author;
            AuthorB = authorB ?? author;
        }

        public CommitAuthor Author { get; }

        /// <summary>Tác giả của vai B (suite `multi`).</summary>
        public CommitAuthor AuthorB { get; }

        public string Token => _cfg.Token;

        public string TokenB => _cfg.TokenB.Length > 0 ? _cfg.TokenB : _cfg.Token;

        public string ServerUrl => _cfg.ServerUrl;

        public string RemoteOwner => _cfg.OwnerOf(_id);

        /// <summary>Thư mục của lần chạy.</summary>
        public string WorkDir => _cfg.WorkDir;

        public int StepTimeoutSeconds => _cfg.StepTimeoutSeconds;

        public string RequireRemote()
        {
            if (!_cfg.RemoteRepos.TryGetValue(_id, out string? name) || string.IsNullOrEmpty(name))
                throw new ScenarioFailure("script chưa tạo kho bản vẽ dùng một lần cho " + _id);
            return name;
        }

        public Task<T> OnUi<T>(Document doc, Func<T> func) =>
            UiThread.InvokeAsync(() =>
            {
                using (doc.LockDocument())
                {
                    return func();
                }
            });

        /// <summary>Mở `&lt;id&gt;-&lt;suffix&gt;.dwg` do script tạo sẵn (ngữ cảnh ứng dụng) và kích hoạt.</summary>
        public Task<Document> OpenAsync(string suffix)
        {
            string path = Path.Combine(_cfg.ScenarioDir, _id + "-" + suffix + ".dwg");
            if (!File.Exists(path)) throw new ScenarioFailure("thiếu bản vẽ " + path);
            return OpenPathAsync(path);
        }

        /// <summary>Mở lại một bản vẽ đã đóng (cùng đường dẫn).</summary>
        public async Task<Document> OpenPathAsync(string path)
        {
            Document doc = await UiThread.InvokeAsync(() =>
            {
                var opened = AcApp.DocumentManager.Open(path, false);
                AcApp.DocumentManager.MdiActiveDocument = opened;
                return opened;
            }).ConfigureAwait(false);
            _opened.Add(doc);
            CadGitLog.Info("SELFTEST " + _id + ": opened " + path);
            return doc;
        }

        /// <summary>Đóng bỏ một bản vẽ (không lưu); trả đường dẫn để mở lại.</summary>
        public async Task<string> CloseDiscardAsync(Document doc)
        {
            string path = await UiThread.InvokeAsync(() => doc.Name).ConfigureAwait(false);
            await UiThread.InvokeAsync(() => doc.CloseAndDiscard()).ConfigureAwait(false);
            _opened.Remove(doc);
            CadGitLog.Info("SELFTEST " + _id + ": closed (discard) " + path);
            return path;
        }

        /// <summary>Kịch bản tự đóng bản vẽ này, hoặc cố ý để nó mở.</summary>
        public void Forget(Document doc) => _opened.Remove(doc);

        public async Task CloseAllAsync()
        {
            for (int i = _opened.Count - 1; i >= 0; i--)
            {
                var doc = _opened[i];
                try
                {
                    await UiThread.InvokeAsync(() => doc.CloseAndDiscard()).ConfigureAwait(false);
                }
                catch (System.Exception ex)
                {
                    CadGitLog.Warn("SELFTEST " + _id + ": close drawing failed: " + ex.GetType().Name + ": " + ex.Message);
                }
            }
            _opened.Clear();
        }

        public Task<bool> ActivateAsync(Document doc) =>
            UiThread.InvokeAsync(() =>
            {
                if (AcApp.DocumentManager.MdiActiveDocument != doc)
                    AcApp.DocumentManager.MdiActiveDocument = doc;
                return true;
            });

        /// <summary>QSAVE bản vẽ (kích hoạt trước) và chờ `CommandEnded` của đúng tài liệu.</summary>
        public async Task QsaveAsync(Document doc)
        {
            await ActivateAsync(doc).ConfigureAwait(false);
            await SelfTestRunner.RunOnUiAndWaitCommandAsync(doc, "QSAVE", _cfg.StepTimeoutSeconds,
                () => CommandHelpers.Qsave(doc)).ConfigureAwait(false);
        }

        /// <summary>Gửi một lệnh AutoCAD (ví dụ `U`) vào bản vẽ đang kích hoạt và chờ nó kết thúc.</summary>
        public Task SendCommandAsync(Document doc, string command) =>
            SendCommandAsync(doc, command, "_." + command + " ");

        /// <summary>Gửi chuỗi lệnh `input` và chờ `CommandEnded` của lệnh `command`.</summary>
        public async Task SendCommandAsync(Document doc, string command, string input)
        {
            await ActivateAsync(doc).ConfigureAwait(false);
            await SelfTestRunner.RunOnUiAndWaitCommandAsync(doc, command, _cfg.StepTimeoutSeconds,
                () => doc.SendStringToExecute(input, true, false, false)).ConfigureAwait(false);
        }

        /// <summary>
        /// Chạy một thao tác như một lệnh có tên (`command`) đối với UNDO: khóa
        /// tài liệu kèm tên lệnh, nên `U` hoàn tác đúng thao tác này như hoàn tác
        /// lệnh thật (thao tác của bộ tự kiểm chạy ngoài lệnh).
        /// </summary>
        public Task<T> AsCommandAsync<T>(Document doc, string command, Func<T> func) =>
            UiThread.InvokeAsync(() =>
            {
                using (doc.LockDocument(DocumentLockMode.Write, command, command, false))
                {
                    return func();
                }
            });

        /// <summary>
        /// Chạy `func` bên trong lệnh AutoCAD thật `CGT_RUN`: đặt việc,
        /// gửi lệnh bằng `SendStringToExecute`, chờ `CommandEnded` của đúng tài
        /// liệu. Lệnh thật có nhóm UNDO riêng, nên `U` gửi sau đó hoàn tác đúng
        /// việc này như với người dùng.
        /// </summary>
        public async Task<T> RunAsCommandAsync<T>(Document doc, Func<T> func)
        {
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            SelfTestCommand.SetPending(() =>
            {
                try
                {
                    result.TrySetResult(func());
                }
                catch (System.Exception ex)
                {
                    result.TrySetException(ex);
                }
            });
            try
            {
                await SendCommandAsync(doc, SelfTestCommand.RunCommandName).ConfigureAwait(false);
            }
            finally
            {
                SelfTestCommand.ClearPending();
            }
            if (!result.Task.IsCompleted)
                throw new ScenarioFailure("lệnh " + SelfTestCommand.RunCommandName + " kết thúc mà việc chưa chạy");
            return await result.Task.ConfigureAwait(false);
        }

        /// <summary>Thêm entity vào model space trên layer (tạo layer nếu thiếu), một transaction.</summary>
        public Task<List<string>> AddEntitiesAsync(Document doc, string layer, Func<Database, Transaction, IEnumerable<Entity>> make) =>
            OnUi(doc, () =>
            {
                var db = doc.Database;
                var handles = new List<string>();
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    ObjectId layerId = EnsureLayer(db, tr, layer);
                    var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    foreach (Entity entity in make(db, tr))
                    {
                        // Chữ đã gọi SetDatabaseDefaults trước khi đặt cỡ/kiểu chữ ở hàm dựng.
                        if (!(entity is DBText) && !(entity is MText)) entity.SetDatabaseDefaults(db);
                        entity.LayerId = layerId;
                        model.AppendEntity(entity);
                        tr.AddNewlyCreatedDBObject(entity, true);
                        if (entity is DBText text && (text.HorizontalMode != TextHorizontalMode.TextLeft
                            || text.VerticalMode != TextVerticalMode.TextBase))
                            text.AdjustAlignment(db);
                        handles.Add(entity.Handle.ToString());
                    }
                    tr.Commit();
                }
                return handles;
            });

        /// <summary>
        /// Như `CG_INIT` (bản vẽ đơn vị mét, kho có hoặc không có remote) rồi
        /// `CG_ADD` từng layer.
        /// </summary>
        public Task<LocalRepo> InitAsync(Document doc, IEnumerable<string> layers, string? remoteRepo) =>
            OnUi(doc, () =>
            {
                doc.Database.Insunits = UnitsValue.Meters;
                var config = new RepoConfig
                {
                    Remote = remoteRepo == null
                        ? null
                        : new RemoteConfig { Url = string.Empty, Owner = RemoteOwner, Repo = remoteRepo },
                    TrackedLayers = new List<string>(),
                    Units = "m",
                    AutoSave = false,
                    Format = 1,
                };
                string url = remoteRepo == null ? "selftest/" + _id : RemoteOwner + "/" + remoteRepo;
                LocalRepo repo = InitCommand.CreateLocalRepo(doc, config, url, "main");
                var tree = new AcadWorkingTree(doc.Database);
                foreach (string layer in layers)
                    AddService.AddLayer(repo, tree, layer);
                return repo;
            });

        public Task<StatusResult> StatusAsync(Document doc, LocalRepo repo) =>
            OnUi(doc, () => StatusService.Compute(repo, new AcadWorkingTree(doc.Database)));

        /// <summary>
        /// Chạy việc CHỈ ĐỌC trên luồng chính với khóa đọc. Khóa ghi từ
        /// ngữ cảnh ứng dụng mở một nhóm UNDO (kể cả khi không sửa gì), nên một
        /// lần đọc kiểu `OnUi` chen giữa lệnh và `U` sẽ bị `U` hoàn tác thay cho
        /// lệnh đó. Người dùng thật không có bước đọc chen giữa như vậy.
        /// </summary>
        public Task<T> OnUiRead<T>(Document doc, Func<T> func) =>
            UiThread.InvokeAsync(() =>
            {
                using (doc.LockDocument(DocumentLockMode.Read, null, null, false))
                {
                    return func();
                }
            });

        /// <summary>Như `StatusAsync` nhưng chỉ giữ khóa đọc (không mở nhóm UNDO).</summary>
        public Task<StatusResult> StatusReadAsync(Document doc, LocalRepo repo) =>
            OnUiRead(doc, () => StatusService.Compute(repo, new AcadWorkingTree(doc.Database)));

        /// <summary>
        /// Như pha 3 của `CG_COMMIT`. Kho có `autoSave` (bản clone) thì lệnh
        /// gửi QSAVE: chờ QSAVE của đúng tài liệu kết thúc rồi mới đi tiếp.
        /// </summary>
        public async Task<string> CommitAsync(Document doc, LocalRepo repo, IReadOnlyCollection<string> ids, string message, CommitAuthor? author = null)
        {
            CommitAuthor who = author ?? Author;
            if (!CommitCommand.SavesAfterCommit(repo))
                return await OnUi(doc, () => CommitCommand.CommitSelected(doc, repo, ids, message, who)).ConfigureAwait(false);
            string? hash = null;
            await ActivateAsync(doc).ConfigureAwait(false);
            await SelfTestRunner.RunOnUiAndWaitCommandAsync(doc, "QSAVE", _cfg.StepTimeoutSeconds, () =>
            {
                using (doc.LockDocument())
                {
                    hash = CommitCommand.CommitSelected(doc, repo, ids, message, who);
                }
            }).ConfigureAwait(false);
            return hash!;
        }

        /// <summary>Commit mọi mục commit được (như tick tất cả trong hộp CG_COMMIT).</summary>
        public async Task<string> CommitAllAsync(Document doc, LocalRepo repo, string message, CommitAuthor? author = null)
        {
            StatusResult status = await StatusAsync(doc, repo).ConfigureAwait(false);
            var ids = status.Items.Where(i => CommitModel.IsCommittable(i.Kind)).Select(i => i.Id).ToList();
            if (ids.Count == 0) throw new ScenarioFailure("không có gì để commit: " + Describe(status));
            return await CommitAsync(doc, repo, ids, message, author).ConfigureAwait(false);
        }

        public async Task<PushResult> PushAsync(LocalRepo repo, CancellationToken ct, string? token = null, ISyncUi? ui = null)
        {
            using (var client = new CadGitClient(_cfg.ServerUrl, token ?? _cfg.Token))
            {
                var service = new SyncService(client, ui ?? NullSyncUi.Instance);
                PushResult pushed = await FetchPushCommands.PushCore(service, repo, ct).ConfigureAwait(false);
                CadGitLog.Info("SELFTEST " + _id + ": pushed " + pushed.SentObjects + " objects");
                return pushed;
            }
        }

        /// <summary>Như `CG_FETCH`: tải về, trả dòng tóm tắt theo layer (rỗng khi không có gì mới).</summary>
        public async Task<string> FetchAsync(LocalRepo repo, CancellationToken ct, string? token = null)
        {
            using (var client = new CadGitClient(_cfg.ServerUrl, token ?? _cfg.Token))
            {
                var service = new SyncService(client, NullSyncUi.Instance);
                await FetchPushCommands.FetchCore(service, repo,
                    FetchPushCommands.RemoteOwner(repo), FetchPushCommands.RemoteName(repo), ct).ConfigureAwait(false);
                return FetchPushCommands.SummaryText(repo);
            }
        }

        /// <summary>Pha 1 của `CG_PULL` (mạng nền, không đụng bản vẽ).</summary>
        public async Task<PullCommand.PullPreview> PreviewPullAsync(LocalRepo repo, CancellationToken ct, string? token = null, CadGitClient? client = null)
        {
            if (client != null)
                return await PullCommand.PreviewAsync(client, repo, ct).ConfigureAwait(false);
            using (var own = new CadGitClient(_cfg.ServerUrl, token ?? _cfg.Token))
            {
                return await PullCommand.PreviewAsync(own, repo, ct).ConfigureAwait(false);
            }
        }

        /// <summary>Pha 3 của `CG_PULL` (luồng chính, không mạng, không QSAVE).</summary>
        public Task<PullResult> ApplyPullAsync(Document doc, LocalRepo repo, CommitAuthor? author = null) =>
            OnUi(doc, () => PullCommand.ApplyPullCore(doc, repo, author ?? Author, false));

        /// <summary>Như `CG_CLONE` vào bản vẽ trống `target` (mạng nền, áp trên luồng chính, chờ QSAVE).</summary>
        public async Task<LocalRepo> CloneAsync(Document target, string remoteRepo, CancellationToken ct, string? token = null)
        {
            string repoDir = CommandHelpers.RepoDirOf(target.Name);
            using (var client = new CadGitClient(_cfg.ServerUrl, token ?? _cfg.Token))
            {
                RepoInfo info = await client.GetRepoAsync(RemoteOwner, remoteRepo, ct).ConfigureAwait(false);
                var repo = LocalRepo.Init(repoDir, new RepoConfig
                {
                    Remote = null,
                    TrackedLayers = new List<string>(),
                    Units = info.Units,
                    AutoSave = true,
                    Format = 1,
                });
                var ui = new CloneCommand.CollectingSyncUi();
                string head = await CloneCommand.FetchCloneAsync(
                    client, repo, RemoteOwner, remoteRepo, info, ct, ui).ConfigureAwait(false);
                await ActivateAsync(target).ConfigureAwait(false);
                await SelfTestRunner.RunOnUiAndWaitCommandAsync(target, "QSAVE", _cfg.StepTimeoutSeconds, () =>
                    CloneCommand.ApplyCloneToDrawing(target, repo, head, RemoteOwner, remoteRepo,
                        info.DefaultBranch, false)).ConfigureAwait(false);
                foreach (string warning in ui.Warnings)
                    CadGitLog.Warn("SELFTEST " + _id + " clone: " + warning);
                return repo;
            }
        }

        /// <summary>GET một đường dẫn API (`/api/v1/...`) bằng token của vai, trả JSON.</summary>
        public async Task<JToken> ApiGetAsync(string path, string token, CancellationToken ct)
        {
            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromSeconds(30);
                using (var request = new HttpRequestMessage(HttpMethod.Get, _cfg.ServerUrl.TrimEnd('/') + "/api/v1" + path))
                {
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                    using (var response = await http.SendAsync(request, ct).ConfigureAwait(false))
                    {
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                            throw new ScenarioFailure("API GET " + path + " trả " + (int)response.StatusCode + ": " + body);
                        return JToken.Parse(body);
                    }
                }
            }
        }

        public Task<bool> MoveAsync(Document doc, string handle, Vector3d offset) =>
            OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var entity = (Entity)tr.GetObject(IdOf(doc.Database, handle), OpenMode.ForWrite);
                    entity.TransformBy(Matrix3d.Displacement(offset));
                    tr.Commit();
                }
                return true;
            });

        public Task<bool> EraseAsync(Document doc, string handle) =>
            OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var entity = (Entity)tr.GetObject(IdOf(doc.Database, handle), OpenMode.ForWrite);
                    entity.Erase();
                    tr.Commit();
                }
                return true;
            });

        /// <summary>Sửa một entity theo handle trong một transaction (mở ForWrite).</summary>
        public Task<bool> EditAsync(Document doc, string handle, Action<Entity, Transaction> edit) =>
            OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var entity = (Entity)tr.GetObject(IdOf(doc.Database, handle), OpenMode.ForWrite);
                    edit(entity, tr);
                    tr.Commit();
                }
                return true;
            });

        /// <summary>Đọc một giá trị của entity theo handle (ForRead).</summary>
        public Task<T> ReadAsync<T>(Document doc, string handle, Func<Entity, Transaction, T> read) =>
            OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var entity = (Entity)tr.GetObject(IdOf(doc.Database, handle), OpenMode.ForRead);
                    T value = read(entity, tr);
                    tr.Commit();
                    return value;
                }
            });

        public Task<string?> ReadOidAsync(Document doc, string handle) =>
            OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var entity = (Entity)tr.GetObject(IdOf(doc.Database, handle), OpenMode.ForRead);
                    string? oid = OidXData.ReadOid(entity, tr);
                    tr.Commit();
                    return oid;
                }
            });

        public Task<string?> FindHandleByOidAsync(Document doc, string oid) =>
            OnUi(doc, () =>
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                    string? found = null;
                    foreach (ObjectId id in model)
                    {
                        if (tr.GetObject(id, OpenMode.ForRead) is Entity entity && OidXData.ReadOid(entity, tr) == oid)
                        {
                            found = entity.Handle.ToString();
                            break;
                        }
                    }
                    tr.Commit();
                    return found;
                }
            });

        /// <summary>Handle theo oid ở bản vẽ thứ hai: tra oid ở `from`, tìm cùng oid ở `to`.</summary>
        public async Task<string> SameObjectAsync(Document from, string handle, Document to)
        {
            string? oid = await ReadOidAsync(from, handle).ConfigureAwait(false);
            if (oid == null) throw new ScenarioFailure("entity " + handle + " chưa có oid");
            string? other = await FindHandleByOidAsync(to, oid).ConfigureAwait(false);
            if (other == null) throw new ScenarioFailure("bản vẽ kia không có object oid " + oid.Substring(0, 8));
            return other;
        }

        /// <summary>oid → mã băm blob (JSON chuẩn hóa) của từng entity đang theo dõi.</summary>
        public Task<Dictionary<string, string>> BlobsByOidAsync(Document doc, LocalRepo repo) =>
            OnUi(doc, () =>
            {
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                var tree = new AcadWorkingTree(doc.Database);
                foreach (WtEntity entity in tree.ListEntities(repo.Config.TrackedLayers))
                {
                    if (entity.Oid == null || entity.Unsupported) continue;
                    result[entity.Oid] = EntityConverter.ToBlob(entity.ToWorkingTreeObject()).Hash;
                }
                return result;
            });

        /// <summary>Với mỗi mục status: JSON working tree hiện tại và blob ở HEAD (để chẩn đoán).</summary>
        public Task<JArray> DirtyDetailsAsync(Document doc, LocalRepo repo, StatusResult status) =>
            OnUi(doc, () =>
            {
                var tree = new AcadWorkingTree(doc.Database);
                var byHandle = tree.ListEntities(repo.Config.TrackedLayers).ToDictionary(e => e.Handle, StringComparer.Ordinal);
                var list = new JArray();
                foreach (StatusItem item in status.Items)
                {
                    string now = item.Handle != null && byHandle.TryGetValue(item.Handle, out WtEntity? e)
                        ? e.ToWorkingTreeObject().ToString(Formatting.None)
                        : "(không có)";
                    string head = item.OldBlob != null && repo.Objects.Has(item.OldBlob)
                        ? repo.Objects.Get(item.OldBlob).Body
                        : "(không có)";
                    list.Add(item.Kind + " " + (item.Handle ?? item.Oid) + " wt=" + now + " head=" + head);
                }
                return list;
            });

        public Task<string> EntityJsonAsync(Document doc, LocalRepo repo, string handle) =>
            OnUi(doc, () => EntityJson(doc, repo, handle));

        /// <summary>Như `EntityJsonAsync` nhưng chỉ giữ khóa đọc (không mở nhóm UNDO).</summary>
        public Task<string> EntityJsonReadAsync(Document doc, LocalRepo repo, string handle) =>
            OnUiRead(doc, () => EntityJson(doc, repo, handle));

        private static string EntityJson(Document doc, LocalRepo repo, string handle)
        {
            var tree = new AcadWorkingTree(doc.Database);
            WtEntity? entity = tree.ListEntities(repo.Config.TrackedLayers).FirstOrDefault(e => e.Handle == handle);
            return entity == null ? "(không thấy)" : entity.ToWorkingTreeObject().ToString(Formatting.None);
        }

        public Task<List<double>> Polyline2dBulgesAsync(Document doc) =>
            OnUi(doc, () =>
            {
                var bulges = new List<double>();
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)tr.GetObject(
                        SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForRead);
                    foreach (ObjectId id in model)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is Polyline2d poly)) continue;
                        foreach (ObjectId vid in poly)
                        {
                            var vertex = (Vertex2d)tr.GetObject(vid, OpenMode.ForRead);
                            bulges.Add(vertex.Bulge);
                        }
                        break;
                    }
                    tr.Commit();
                }
                return bulges;
            });

        /// <summary>Đặt UCS hiện hành của bản vẽ (phải là tài liệu đang kích hoạt).</summary>
        public Task<bool> SetUcsAsync(Document doc, Matrix3d ucs) =>
            OnUi(doc, () =>
            {
                if (AcApp.DocumentManager.MdiActiveDocument != doc)
                    AcApp.DocumentManager.MdiActiveDocument = doc;
                doc.Editor.CurrentUserCoordinateSystem = ucs;
                return true;
            });

        internal static ObjectId IdOf(Database db, string handle) =>
            db.GetObjectId(false, new Handle(Convert.ToInt64(handle, 16)), 0);

        internal static string Describe(StatusResult status)
        {
            if (status.Items.Count == 0) return "sạch";
            return string.Join(", ", status.Items
                .GroupBy(i => i.Kind)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Count() + " " + g.Key));
        }

        /// <summary>Danh sách file (đường dẫn tương đối, cỡ, thời gian ghi) trong kho `.cadgit`.</summary>
        internal static string Fingerprint(string repoDir)
        {
            var lines = Directory.GetFiles(repoDir, "*", SearchOption.AllDirectories)
                .Select(path =>
                {
                    var info = new FileInfo(path);
                    return path.Substring(repoDir.Length) + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
                })
                .OrderBy(s => s, StringComparer.Ordinal);
            return string.Join("\n", lines);
        }

        internal static ObjectId EnsureLayer(Database db, Transaction tr, string name)
        {
            var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (table.Has(name)) return table[name];
            table.UpgradeOpen();
            var record = new LayerTableRecord { Name = name };
            ObjectId id = table.Add(record);
            tr.AddNewlyCreatedDBObject(record, true);
            return id;
        }
    }
}
