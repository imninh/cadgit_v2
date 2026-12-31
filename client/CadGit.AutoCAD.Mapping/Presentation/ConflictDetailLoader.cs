using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CadGit.AutoCAD.Mapping.Presentation
{
    /// <summary>
    /// Đọc chi tiết của mọi dòng ở luồng nền để bảng mở ngay: mỗi xung đột phải mở tới ba tệp blob,
    /// vài nghìn xung đột thì mất nhiều giây. Luồng nền không sửa dòng nào; `Take` mới ghi kết quả
    /// vào dòng, nên chỉ được gọi từ luồng đang hiện bảng.
    /// </summary>
    public sealed class ConflictDetailLoader
    {
        private const int MaxParallelReads = 4;

        private readonly ConcurrentQueue<(ConflictRow Row, ConflictDetail Detail)> _done =
            new ConcurrentQueue<(ConflictRow, ConflictDetail)>();
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private readonly Task _task;

        /// <param name="nowMs">
        /// Các dòng đầu được đọc ngay trên luồng gọi trong chừng ấy mili giây (ít xung đột thì bảng mở ra đã
        /// đủ chữ); các dòng còn lại đọc ở luồng nền.
        /// </param>
        public ConflictDetailLoader(IReadOnlyList<ConflictRow> rows, Func<ConflictRow, ConflictDetail> read, int nowMs)
        {
            int next = 0;
            for (var clock = Stopwatch.StartNew(); next < rows.Count && clock.ElapsedMilliseconds < nowMs; next++)
                read(rows[next]).ApplyTo(rows[next]);
            var left = rows.Skip(next).ToList();
            var options = new ParallelOptions { MaxDegreeOfParallelism = MaxParallelReads };
            _task = Task.Run(() => Parallel.ForEach(left, options, (row, state) =>
            {
                if (_cancel.IsCancellationRequested) state.Stop();
                else _done.Enqueue((row, read(row)));
            }));
        }

        /// <summary>Không còn dòng nào đang đọc; `Take` lần kế tiếp lấy nốt phần còn lại.</summary>
        public bool Finished => _task.IsCompleted;

        public void Cancel() => _cancel.Cancel();

        /// <summary>Ghi các kết quả đã có vào dòng; trả các dòng vừa đổi.</summary>
        public IReadOnlyList<ConflictRow> Take()
        {
            var changed = new List<ConflictRow>();
            while (_done.TryDequeue(out var item))
            {
                item.Detail.ApplyTo(item.Row);
                changed.Add(item.Row);
            }
            return changed;
        }
    }
}
