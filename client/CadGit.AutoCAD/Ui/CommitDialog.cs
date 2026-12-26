using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using CadGit.AutoCAD.Mapping.Presentation;

namespace CadGit.AutoCAD.Ui
{
    /// <summary>
    /// Hộp Commit (modal ngắn, 3 pha đọc→hỏi→áp): cây thay đổi nhóm theo
    /// layer, mỗi dòng một ô tick (trừ `unsupported`/`conflicted`), nút
    /// Chọn/Bỏ hết, bấm đúp zoom + tô sáng, ô lời nhắn bắt buộc + 10 lời
    /// nhắn gần nhất. Không giữ transaction khi mở.
    /// </summary>
    public sealed class CommitDialog : Form
    {
        private readonly ChangeList _list;
        private readonly ComboBox _messageBox;
        private readonly Label _errorLabel;
        private readonly IReadOnlyList<CommitRow> _rows;

        public event EventHandler<string>? RowZoom;

        /// <summary>Lệnh đặt: kiểm các mục đã tick trước khi đóng hộp; trả câu báo, null khi được.</summary>
        public Func<IReadOnlyList<string>, string?>? CheckTicked { get; set; }

        public IReadOnlyList<string> TickedIds
        {
            get
            {
                var ids = new List<string>();
                for (int i = 0; i < _rows.Count; i++)
                {
                    if (_list.IsTicked(i)) ids.Add(_rows[i].Id);
                }
                return ids;
            }
        }

        public string Message => _messageBox.Text.Trim();

        public CommitDialog(IReadOnlyList<CommitRow> rows, IReadOnlyList<string> recentMessages)
        {
            _rows = rows;
            Text = "cadgit - Commit";
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 440);
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Segoe UI", 9f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;

            _list = new ChangeList
            {
                Location = new Point(12, 12),
                Size = new Size(536, 280),
                CheckBoxes = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
            };
            _list.Columns.Add("Trạng thái", 100);
            _list.Columns.Add("Layer", 120);
            _list.Columns.Add("Oid", 80);
            _list.Columns.Add("Mô tả", 220);
            // Độ rộng cột theo tỉ lệ bề rộng danh sách: ListView không tự co giãn cột theo DPI (cột bị cắt chữ ở 150%).
            System.EventHandler fitColumns = (s, e) =>
            {
                int total = _list.ClientSize.Width;
                if (total <= 0) return;
                _list.Columns[0].Width = total * 18 / 100;
                _list.Columns[1].Width = total * 24 / 100;
                _list.Columns[2].Width = total * 14 / 100;
                _list.Columns[3].Width = total - _list.Columns[0].Width - _list.Columns[1].Width - _list.Columns[2].Width;
            };
            _list.Resize += fitColumns;
            _list.HandleCreated += fitColumns;
            _list.RowActivated += (s, handle) => RowZoom?.Invoke(this, handle);
            // Ô tick phản ánh mặc định; dòng không tick được thì khóa ô.
            var view = new List<ChangeListRow>(rows.Count);
            foreach (var item in rows)
            {
                view.Add(new ChangeListRow(
                    new[] { item.KindText, item.LayerName, item.OidShort, item.Description },
                    item.LayerName, item.Handle, canTick: item.CanTick, ticked: item.Ticked));
            }
            _list.ShowRows(view);

            var allButton = new Button { Text = "Chọn tất cả", Location = new Point(12, 300), Size = new Size(110, 28), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            var noneButton = new Button { Text = "Bỏ chọn", Location = new Point(130, 300), Size = new Size(96, 28), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            allButton.Click += (s, e) => _list.TickAll(true);
            noneButton.Click += (s, e) => _list.TickAll(false);

            var messageLabel = new Label { Text = "Lời nhắn (bắt buộc):", Location = new Point(12, 336), Size = new Size(536, 18), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            _messageBox = new ComboBox { Location = new Point(12, 356), Size = new Size(536, 24), DropDownStyle = ComboBoxStyle.DropDown, Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            foreach (var recent in recentMessages)
                _messageBox.Items.Add(recent);
            _errorLabel = new Label { Text = string.Empty, Location = new Point(12, 384), Size = new Size(536, 20), AutoEllipsis = true, ForeColor = Color.FromArgb(180, 40, 40), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };

            var okButton = new Button { Text = "Commit", DialogResult = DialogResult.OK, Location = new Point(372, 404), Size = new Size(96, 28), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            var cancelButton = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Location = new Point(476, 404), Size = new Size(72, 28), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            okButton.Click += (s, e) =>
            {
                var ticked = new List<CommitRow>();
                for (int i = 0; i < _rows.Count; i++)
                {
                    bool on = _list.IsTicked(i) && _rows[i].CanTick;
                    _rows[i].Ticked = on;
                    if (on) ticked.Add(_rows[i]);
                }
                string? error = CommitModel.Validate(ticked, _messageBox.Text)
                    ?? CheckTicked?.Invoke(ticked.ConvertAll(row => row.Id));
                if (error != null)
                {
                    _errorLabel.Text = error;
                    DialogResult = DialogResult.None;
                }
            };

            Controls.Add(_list);
            Controls.Add(allButton);
            Controls.Add(noneButton);
            Controls.Add(messageLabel);
            Controls.Add(_messageBox);
            Controls.Add(_errorLabel);
            Controls.Add(okButton);
            Controls.Add(cancelButton);
            AcceptButton = okButton;
            CancelButton = cancelButton;
        }
    }
}
