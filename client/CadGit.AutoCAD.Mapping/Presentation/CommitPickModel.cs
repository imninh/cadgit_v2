using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CadGit.Core;

namespace CadGit.AutoCAD.Mapping.Presentation
{
    /// <summary>Hộp "Chọn hai commit để so" (thuần, test được): danh sách, mặc định, kiểm trước khi so.</summary>
    public sealed class CommitPickModel
    {
        public IReadOnlyList<string> Hashes { get; }

        /// <summary>Mặc định của "Từ": cha đầu tiên của commit "Tới"; -1 khi commit đó không có cha.</summary>
        public int From { get; }

        /// <summary>Mặc định của "Tới": commit đang chọn trong CG_LOG.</summary>
        public int To { get; }

        /// <param name="log">Lịch sử, mới nhất trước.</param>
        /// <param name="selected">Commit đang chọn; null thì lấy commit mới nhất.</param>
        /// <param name="parentsOf">Các cha của một commit.</param>
        public CommitPickModel(IReadOnlyList<string> log, string? selected, Func<string, IReadOnlyList<string>> parentsOf)
        {
            var hashes = log.ToList();
            string? to = selected ?? hashes.FirstOrDefault();
            string? from = to == null ? null : parentsOf(to).FirstOrDefault();
            // Lịch sử có thể bị cắt, hoặc HEAD đã sang nhánh khác từ lúc mở CG_LOG.
            foreach (string? needed in new[] { to, from })
            {
                if (needed != null && !hashes.Contains(needed)) hashes.Add(needed);
            }
            Hashes = hashes;
            To = to == null ? -1 : hashes.IndexOf(to);
            From = from == null ? -1 : hashes.IndexOf(from);
        }

        /// <summary>Lỗi phải báo khi bấm So sánh; null là được.</summary>
        public static string? Validate(int from, int to)
        {
            if (from < 0) return "Hãy chọn commit ở ô Từ.";
            if (to < 0) return "Hãy chọn commit ở ô Tới.";
            return from == to ? "Hai ô đang chọn cùng một commit. Hãy chọn hai commit khác nhau." : null;
        }

        public static string Label(string hash, CommitBody? commit, TimeZoneInfo zone)
        {
            string label = hash.Substring(0, 8);
            if (commit == null) return label;
            string message = commit.Message.Split('\n')[0].TrimEnd('\r');
            return label + "  " + TimeText(commit.Time, zone) + "  " + commit.AuthorName + "  " + message;
        }

        /// <summary>Giờ của commit (UTC trong kho) theo giờ máy; không đọc được thì giữ nguyên chữ.</summary>
        private static string TimeText(string time, TimeZoneInfo zone) =>
            DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at)
                ? TimeZoneInfo.ConvertTime(at, zone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
                : time;
    }
}
