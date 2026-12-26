using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadGit.AutoCAD.Mapping.Presentation;
using CadGit.AutoCAD.Wt;
using CadGit.Core.Net;
using CadGit.Core.Repo;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadGit.AutoCAD.Commands
{
    /// <summary>
    /// `CG_BLAME`: chọn một entity, hiện bảng lịch sử (commit, tác giả, thời
    /// gian, loại thay đổi). Online (`GET objects/{oid}/history`) khi có
    /// mạng; rớt mạng thì dùng lịch sử cục bộ (quét log HEAD). Object chưa
    /// từng push (không oid / không có trong lịch sử) thì nói rõ.
    /// </summary>
    public class BlameCommand
    {
        [CommandMethod("CG_BLAME")]
        public void Blame()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                string? repoDir = FetchPushCommands.RequireRepo(doc);
                if (repoDir == null) return;
                var pick = ed.GetEntity("\nChọn entity cần xem lịch sử: ");
                if (pick.Status != PromptStatus.OK) return;
                string? oid;
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var entity = (Autodesk.AutoCAD.DatabaseServices.Entity)tr.GetObject(pick.ObjectId, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead);
                    oid = OidXData.ReadOid(entity, tr);
                    tr.Commit();
                }
                if (oid == null || oid.Length == 0)
                {
                    ed.WriteMessage("\nEntity chưa có oid (chưa CG_ADD/commit lần nào).\n");
                    return;
                }
                var repo = LocalRepo.Open(repoDir);
                string serverUrl = RepoServer.UrlOf(repo);
                string token = RepoServer.TokenFor(serverUrl);
                string? owner = repo.Config.Remote != null ? repo.Config.Remote.Owner : null;
                string? repoName = repo.Config.Remote != null ? repo.Config.Remote.Repo : null;
                if (owner == null || repoName == null || string.IsNullOrEmpty(token))
                {
                    ShowLocal(doc, repo, oid);
                    return;
                }
                AsyncRunner.RunWithToken<IReadOnlyList<BlameRow>>(
                    doc,
                    "cadgit - Lịch sử object",
                    serverUrl,
                    token,
                    async (client, ct, progress) =>
                    {
                        try
                        {
                            var history = await client.GetObjectHistoryAsync(owner, repoName, oid, ct).ConfigureAwait(false);
                            return ToRows(history);
                        }
                        catch (CadGitApiException ex) when (!AsyncRunner.IsCancelled(ex))
                        {
                            // Rớt mạng / object chưa từng push: lịch sử cục bộ.
                            return LocalRows(repo, oid);
                        }
                    },
                    rows => "Tìm thấy " + rows.Count + " phiên bản.",
                    (active, rows) => ShowDialog(rows, true),
                    clearTokenOn401: false,
                    describeError: FetchPushCommands.FriendlyError,
                    lockApply: false);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nLỗi: " + ex.Message + "\n");
                CadGitLog.Error("CG_BLAME: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void ShowLocal(Document doc, LocalRepo repo, string oid)
        {
            var rows = LocalRows(repo, oid);
            ShowDialog(rows, false);
        }

        /// <summary>Bảng lịch sử cục bộ (quét log HEAD); `CG_SELFTEST` dùng chung.</summary>
        internal static List<BlameRow> LocalRows(LocalRepo repo, string oid)
        {
            var rows = new List<BlameRow>();
            var head = repo.Refs.ReadHead().Hash;
            if (head == null) return rows;
            string? lastBlob = null;
            string? lastLayer = null;
            bool seen = false;
            // `Log` trả mới trước; phải duyệt từ cũ tới mới thì commit đầu
            // tiên có object mới là "Thêm" (trước đây nhãn Thêm/Sửa bị đảo).
            var history = new List<string>(repo.Log(head, 200));
            history.Reverse();
            foreach (var hash in history)
            {
                var snapshot = repo.LoadSnapshot(hash);
                if (!snapshot.Objects.TryGetValue(oid, out CadGit.Core.SnapshotObject? obj) || obj == null)
                {
                    if (seen)
                    {
                        var commit = repo.ReadCommit(hash);
                        rows.Add(new BlameRow(hash, commit.Message, commit.AuthorName, commit.Time, "Xóa", lastLayer));
                        seen = false;
                        lastBlob = null;
                    }
                    continue;
                }
                var commitNow = repo.ReadCommit(hash);
                if (!seen)
                {
                    rows.Add(new BlameRow(hash, commitNow.Message, commitNow.AuthorName, commitNow.Time, "Thêm", obj.Layer));
                }
                else if (obj.Blob != lastBlob || obj.Layer != lastLayer)
                {
                    rows.Add(new BlameRow(hash, commitNow.Message, commitNow.AuthorName, commitNow.Time,
                        obj.Layer != lastLayer ? "Đổi layer" : "Sửa", obj.Layer));
                }
                seen = true;
                lastBlob = obj.Blob;
                lastLayer = obj.Layer;
            }
            rows.Reverse();
            return rows;
        }

        /// <summary>Bảng lịch sử từ API server; `CG_SELFTEST` dùng chung.</summary>
        internal static List<BlameRow> ToRows(IReadOnlyList<ObjectHistoryEntry> history)
        {
            var rows = new List<BlameRow>();
            foreach (var entry in history)
            {
                string kind = entry.Change == "add" ? "Thêm"
                    : entry.Change == "delete" ? "Xóa"
                    : entry.Change == "move" ? "Đổi layer" : "Sửa";
                rows.Add(new BlameRow(entry.Commit.Hash, entry.Commit.Message,
                    entry.Commit.Author.Name, entry.Commit.Time, kind, entry.Layer));
            }
            return rows;
        }

        private static void ShowDialog(IReadOnlyList<BlameRow> rows, bool online)
        {
            using (var dialog = new BlameDialog(rows, online))
            {
                AcApp.ShowModalDialog(dialog);
            }
        }

        internal sealed class BlameRow
        {
            public string Hash { get; }
            public string Message { get; }
            public string Author { get; }
            public string Time { get; }
            public string Kind { get; }
            public string? Layer { get; }

            public BlameRow(string hash, string message, string author, string time, string kind, string? layer)
            {
                Hash = hash;
                Message = message;
                Author = author;
                Time = time;
                Kind = kind;
                Layer = layer;
            }
        }

        private sealed class BlameDialog : Form
        {
            public BlameDialog(IReadOnlyList<BlameRow> rows, bool online)
            {
                Text = "cadgit - Lịch sử object" + (online ? string.Empty : " (cục bộ)");
                FormBorderStyle = FormBorderStyle.Sizable;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(560, 360);
                MinimizeBox = false;
                MaximizeBox = false;
                ShowInTaskbar = false;
                Font = new Font("Segoe UI", 9f);
                AutoScaleDimensions = new SizeF(96f, 96f);
                AutoScaleMode = AutoScaleMode.Dpi;

                var list = new ListView
                {
                    Dock = DockStyle.Fill,
                    View = View.Details,
                    FullRowSelect = true,
                    HideSelection = false,
                };
                list.Columns.Add("Commit", 70);
                list.Columns.Add("Tác giả", 100);
                list.Columns.Add("Loại", 80);
                list.Columns.Add("Lời nhắn", 280);
                // Cột theo tỉ lệ bề rộng danh sách: ListView không tự co giãn cột theo DPI.
                System.EventHandler fitColumns = (s, e) =>
                {
                    int total = list.ClientSize.Width;
                    if (total <= 0) return;
                    list.Columns[0].Width = total * 14 / 100;
                    list.Columns[1].Width = total * 22 / 100;
                    list.Columns[2].Width = total * 12 / 100;
                    list.Columns[3].Width = total - list.Columns[0].Width - list.Columns[1].Width - list.Columns[2].Width;
                };
                list.Resize += fitColumns;
                list.HandleCreated += fitColumns;
                if (rows.Count == 0)
                {
                    list.Items.Add(new ListViewItem(new[] { "-", "-", "-", "Object chưa từng được push (không có lịch sử)." }));
                }
                foreach (var row in rows)
                {
                    list.Items.Add(new ListViewItem(new[]
                    {
                        row.Hash.Length <= 8 ? row.Hash : row.Hash.Substring(0, 8),
                        row.Author, row.Kind, row.Message + " (" + row.Time + ")",
                    }));
                }
                var bottom = new Panel { Dock = DockStyle.Bottom, Height = 40 };
                var closeButton = new Button { Text = "Đóng", DialogResult = DialogResult.Cancel, Location = new Point(468, 6), Size = new Size(76, 28) };
                bottom.Controls.Add(closeButton);

                Controls.Add(list);
                Controls.Add(bottom);
                CancelButton = closeButton;
            }
        }
    }
}
