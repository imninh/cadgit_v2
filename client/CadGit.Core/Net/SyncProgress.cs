namespace CadGit.Core.Net;

/// <summary>Tiến độ đồng bộ, báo qua `IProgress&lt;SyncProgress&gt;`.</summary>
public sealed class SyncProgress
{
    /// <summary>Giai đoạn: `has`, `upload`, `fetch`.</summary>
    public string Phase { get; }

    public int Done { get; }
    public int Total { get; }

    public SyncProgress(string phase, int done, int total)
    {
        Phase = phase;
        Done = done;
        Total = total;
    }

    /// <summary>
    /// Dòng tiến độ cho người dùng. Khi tải về, máy chủ không báo tổng số object,
    /// nên chỉ nêu số đã nhận.
    /// </summary>
    public string Describe()
    {
        switch (Phase)
        {
            case "upload":
                return "Đang gửi: " + Done + "/" + Total + " object";
            case "fetch":
                return Done == 0 ? "Đang tải về…" : "Đang tải về: đã nhận " + Done + " object";
            default:
                return "Đang hỏi máy chủ…";
        }
    }
}
